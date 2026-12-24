using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using LightCalcs.Domain;
using LightCalcs.Revit;

namespace LightCalcs.UI.ViewModels
{
    // Safety equipment read from the model's families: the marked types belong to the project, their pieces are zones of the areas they stand
    // in (SafetyEquipment). The window is SafetyWindow with SafetyViewModel.
    public partial class MainViewModel
    {
        private const string OtherProjectActive = "Another project is active in Revit now. Close this window and open it again.";

        /// <summary>What the window lists.</summary>
        public class SafetyReading
        {
            public List<PlacedType> Types = new List<PlacedType>();
            public List<string> UnloadedLinks = new List<string>();
            public List<SafetyFamily> Marked = new List<SafetyFamily>();
            internal LightCalcsProject Project;
        }

        private bool HasSafetyFamilies => _project?.SafetyFamilies.Count > 0;

        /// <summary>The family types placed in the model and its links, and the ones marked before.</summary>
        public Task<SafetyReading> ReadSafetyTypes()
        {
            LightCalcsProject project = _project ?? throw new InvalidOperationException("No active document.");
            return AskRevit(project, doc =>
            {
                List<PlacedType> types = new RevitDataCollector(doc).PlacedTypes(out List<string> unloaded);
                return new SafetyReading { Types = types, UnloadedLinks = unloaded, Marked = project.SafetyFamilies.Select(f => f.Clone()).ToList(), Project = project };
            }, OtherProjectActive);
        }

        /// <summary>Marks these types and brings the zones of all the project's areas in step with them.</summary>
        public Task<bool> UseSafetyFamilies(SafetyReading reading, List<SafetyFamily> families)
        {
            LightCalcsProject project = reading.Project;
            return AskRevit(project, doc =>
            {
                if (!CanEditAreas) throw new InvalidOperationException("A calculation is running. Change the equipment when it has ended.");
                SaveSettingsCore();                                       // the stored areas are as the window shows them
                CurrentProject(out string key, out _);
                var areas = project.Areas.Where(a => string.IsNullOrEmpty(a.LayoutProjectKey) || string.Equals(a.LayoutProjectKey, key, StringComparison.OrdinalIgnoreCase)).ToList();
                List<SafetyFamily> familiesBefore = project.SafetyFamilies;
                Dictionary<AnalysisArea, SafetyFollowResult> found = new AreaModelReader(doc).SafetyZones(areas, families, familiesBefore);
                var zonesBefore = areas.ToDictionary(a => a.Id, a => a.Zones.Where(z => z.IsFromModel).ToList());

                TakeSafety(project, families, found.ToDictionary(f => f.Key.Id, f => f.Value.Zones.Where(z => z.IsFromModel).ToList()));
                int count = found.Values.Sum(r => r.Count), inAreas = found.Values.Count(r => r.Count > 0), noHeight = found.Values.SelectMany(r => r.Zones).Count(z => z.IsFromModel && !(z.HeightM > 0));
                string text = families.Count == 0 ? "No equipment is read from families."
                    : count == 0 ? "None of the marked equipment is in the areas’ rooms."
                    : $"{count} piece(s) of equipment in {inAreas} area(s). Run the calculation to see the light on their fronts." +
                      (noHeight > 0 ? $" {noHeight} have no height in the model: enter it in the table." : "");
                OfferUndo(text, "Undo", () =>
                {
                    if (_project != project) { StatusMessage = "The equipment belongs to another project and was not restored."; return; }
                    SaveSettingsCore();
                    TakeSafety(project, familiesBefore, zonesBefore);
                    StatusMessage = "Equipment restored.";
                });
                return true;
            }, OtherProjectActive);
        }

        /// <summary>Stores the marked types and, by area id, the zones made from them. The user's own zones stay.</summary>
        private void TakeSafety(LightCalcsProject project, List<SafetyFamily> families, Dictionary<string, List<CalculationZone>> zones)
        {
            project.SafetyFamilies = families;
            foreach (AnalysisArea a in project.Areas)
            {
                if (!zones.TryGetValue(a.Id, out List<CalculationZone> of)) continue;
                a.Zones = a.Zones.Where(z => !z.IsFromModel).Concat(of).ToList();
                if (a.Id == project.ActiveArea?.Id) ShowModelZones(of);
            }
            SaveSettingsCore();
            RefreshPreflight();
        }

        /// <summary>Shows these zones in place of the ones that came from the model. The rows of the user's own zones stay the same objects.</summary>
        private void ShowModelZones(IEnumerable<CalculationZone> zones)
        {
            string selected = SelectedZone?.GetZone().Id;
            foreach (ZoneViewModel z in Zones.Where(z => z.GetZone().IsFromModel).ToList()) Zones.Remove(z);
            foreach (CalculationZone z in zones.Where(z => z.IsFromModel)) Zones.Add(new ZoneViewModel(z.Clone()));
            SelectedZone = Zones.FirstOrDefault(z => z.GetZone().Id == selected);
        }

        /// <summary>
        /// Brings the shown area's equipment in step with the model after its rooms or walls changed. Returns a sentence for the status line; empty when
        /// no types are marked or none of their pieces is or was in the area. The caller saves. Call in Revit's API context.
        /// </summary>
        private string FollowSafetyEquipment(Document doc)
        {
            if (!HasSafetyFamilies || !FromCurrentProject(_layoutProjectKey, _layoutProjectName, "boundary", out _)) return "";
            AnalysisArea shown = ShownArea();
            SafetyFollowResult r = new AreaModelReader(doc).SafetyZones(new[] { shown }, _project.SafetyFamilies)[shown];
            if (r.HasChanges) ShowModelZones(r.Zones);
            return r.Count == 0 && !r.HasChanges ? "" : $" {r.Count} piece(s) of safety equipment.";
        }

        /// <summary>The same after a step that ran outside Revit's API context.</summary>
        private void FollowSafetyEquipmentLater()
        {
            if (!HasSafetyFamilies) return;
            string areaId = _project.ActiveArea?.Id;
            InRevit("Reading the safety equipment", app =>
            {
                Document doc = app.ActiveUIDocument?.Document;
                if (doc == null || _project?.ActiveArea?.Id != areaId) return;
                string text = FollowSafetyEquipment(doc);
                if (text.Length == 0) return;
                SaveSettingsCore();
                RefreshPreflight();
                StatusMessage += text;
            });
        }
    }
}
