using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using LightCalcs.Compute;
using LightCalcs.Dialux;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Revit;
using LightCalcs.Visualization;

namespace LightCalcs.UI.ViewModels
{
    // The way to DIALux and back; the window is DialuxWindow with DialuxViewModel.
    public partial class MainViewModel
    {
        /// <summary>The name a file for DIALux gets when the user does not give another.</summary>
        public string SuggestedDialuxName
        {
            get
            {
                string name = string.Join(" - ", new[] { Path.GetFileNameWithoutExtension(_project?.ProjectName ?? ""), _project?.ActiveArea?.Name ?? "" }.Where(n => n.Length > 0));
                foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
                return name.Length > 0 ? name : "LightCalcs";
            }
        }

        public string AreaNameForDialux => _project?.ActiveArea?.Name ?? "";

        /// <summary>
        /// Writes the shown area as an STF file with its light files in a folder beside it, and keeps with the project what was sent. Fails with words
        /// for the user.
        /// </summary>
        public async Task<DialuxExport> SendToDialux(string path, bool columns, bool furniture)
        {
            if (HasErrors) throw new InvalidOperationException(InvalidEntryReason);
            AnalysisArea shown = _project?.ActiveArea ?? throw new InvalidOperationException("No active document.");
            LightCalcsProject project = _project;
            // The luminaires as they are in Revit now, also when they were moved there or changes were undone since the area read them
            if (CanRefreshLuminaires && FromCurrentProject(_luminairesProjectKey, _luminairesProjectName, "luminaire list", out _))
                await AskRevit(project, doc =>
                {
                    DialuxExport last = project.DialuxExports.LastOrDefault(e => e.AreaId == shown.Id);
                    if (last?.Before == null || !TakeUndone(doc, last, AsInModel(new RevitDataCollector(doc), last, out _))) TakePlaced(doc, new List<int>(), new List<int>(), null);
                    return true;
                });
            AnalysisArea area = ShownArea();
            area.Id = shown.Id;
            area.Name = shown.Name;
            CalculationJobInput input = JobInputBuilder.FromArea(area, "", project.ProjectKey, project.ProjectName, CalculationQuality.Full);
            DialuxExport.Of(input);                                       // says what is missing before the model is read

            List<SentBox> boxes = null;
            if (columns || furniture)
            {
                (Vec3 min, Vec3 max) = SceneFurnisher.BoxOf(input);
                Rendering.PhotoModel model = await ReadModelForPicture(input, AreaLuminaireKeys(), min, max, SceneFurnisher.Wanted(input));
                boxes = await Task.Run(() => DialuxBoxes.Of(model, input, columns, furniture));
            }
            DialuxExport export = await Task.Run(() =>
            {
                DialuxExport e = DialuxExport.Of(input, boxes);
                StfWriter.Write(e, path);
                e.Notes.AddRange(StfWriter.CopyLightFiles(e, LightFileFolder(path)));
                e.File = path;
                return e;
            });
            project.Keep(export);
            ProjectStore.Save(project);
            StatusMessage = $"Saved for DIALux: {export.Rooms.Count} room(s), {export.Luminaires.Count} luminaire(s).";
            return export;
        }

        /// <summary>Folder of the light files that belong to an STF file.</summary>
        public static string LightFileFolder(string stf) => Path.Combine(Path.GetDirectoryName(stf) ?? "", Path.GetFileNameWithoutExtension(stf) + " light files");

        /// <summary>A DIALux project beside what was sent, and what else there is to know before anything is changed.</summary>
        public class DialuxReading
        {
            public DialuxComparison Comparison;
            /// <summary>The luminaire types of the open model.</summary>
            public List<LoadedLuminaireType> Types = new List<LoadedLuminaireType>();
            /// <summary>Sent luminaires that are elsewhere in Revit now than they were then, and ones that are gone.</summary>
            public HashSet<string> MovedInRevit = new HashSet<string>(), GoneInRevit = new HashSet<string>();
            internal LightCalcsProject Project;
        }

        /// <summary>Reads a DIALux project and compares it with what was sent and with the model as it is now. Changes nothing.</summary>
        public async Task<DialuxReading> ReadDialux(string path)
        {
            LightCalcsProject project = _project ?? throw new InvalidOperationException("No active document.");
            List<DialuxExport> exports = project.DialuxExports.ToList();
            DialuxComparison comparison = await Task.Run(() =>
            {
                EvoProject evo = EvoProject.Read(path);
                DialuxExport sent = DialuxComparison.SourceOf(evo, exports);
                return sent == null ? null : DialuxComparison.Of(sent, evo);
            });
            if (comparison == null)
                throw new InvalidOperationException(exports.Count == 0
                    ? "Nothing was sent to DIALux from this Revit project yet. Save the area for DIALux first: the changes are found by comparing with it."
                    : "The rooms of this DIALux project are not ones that were sent from this Revit project.");
            return await BesideRevit(project, comparison);
        }

        /// <summary>The same DIALux project beside the model after changes were made.</summary>
        public Task<DialuxReading> CompareAgain(DialuxReading before) => BesideRevit(before.Project, DialuxComparison.Of(before.Comparison.Sent, before.Comparison.Project));

        private Task<DialuxReading> BesideRevit(LightCalcsProject project, DialuxComparison comparison) => AskRevit(project, doc =>
        {
            var collector = new RevitDataCollector(doc);
            DialuxExport asIn = AsInModel(collector, comparison.Sent, out Dictionary<string, LuminaireInstance> now);
            if (asIn != comparison.Sent)
            {
                TakeUndone(doc, comparison.Sent, asIn);
                comparison = DialuxComparison.Of(asIn, comparison.Project);
            }
            var reading = new DialuxReading { Comparison = comparison, Project = project, Types = collector.LoadedTypes(LuminaireCategoryName) };
            foreach (SentLuminaire l in comparison.Sent.Luminaires)
                if (!now.TryGetValue(l.Key, out LuminaireInstance here)) reading.GoneInRevit.Add(l.Key);
                else if (DialuxComparison.IsMovedSince(l, here)) reading.MovedInRevit.Add(l.Key);
            return reading;
        });

        /// <summary>The version of an export the model agrees with: an earlier one when the changes were undone in Revit.</summary>
        private static DialuxExport AsInModel(RevitDataCollector collector, DialuxExport export, out Dictionary<string, LuminaireInstance> now)
        {
            now = collector.CollectLuminairesById(export.Versions().SelectMany(v => v.Luminaires).Select(l => l.Key).Distinct(), "", out _).ToDictionary(l => l.Key);
            return export.AsIn(now);
        }

        /// <summary>After an undo in Revit: the area gets back the luminaires that are in the model again. False when it has nothing to follow.</summary>
        private bool TakeUndone(Document doc, DialuxExport newest, DialuxExport asIn)
        {
            if (asIn == newest || _project?.ActiveArea?.Id != newest.AreaId) return false;
            List<int> NotIn(DialuxExport these, DialuxExport those) => these.Luminaires.Select(l => l.Key).Except(those.Luminaires.Select(l => l.Key))
                .Select(k => LuminaireKeys.TryParse(k, out string link, out int id) && link.Length == 0 ? id : 0).Where(id => id != 0).ToList();
            TakePlaced(doc, NotIn(asIn, newest), NotIn(newest, asIn), null);
            return true;
        }

        /// <summary>Makes the chosen changes in the model, takes the luminaires into their area and remembers them, so that the next project is compared with this.</summary>
        public Task<DialuxApplied> ApplyDialux(DialuxReading reading, IReadOnlyCollection<DialuxChange> changes, Func<DialuxChange, string> typeOf) => AskRevit(reading.Project, doc =>
        {
            int IdOf(string key) => reading.Types.FirstOrDefault(t => t.TypeKey == key)?.TypeId ?? 0;
            DialuxComparison c = reading.Comparison;
            DialuxApplied done = new LuminairePlacer(doc, _uiApp.ActiveUIDocument.ActiveView).Apply(c, changes, x => (IdOf(typeOf(x)), typeOf(x)), KnownMappings());
            FileLogger.Log($"DIALux: {done.Made.Count} change(s) made, {done.Refused.Count} not");
            c.Remember(done.Made, typeOf);
            reading.Project.DialuxExports.RemoveAll(e => e.Versions().Contains(c.Sent));   // the newest of its area
            reading.Project.Keep(c.Sent);

            List<int> added = done.Made.Where(m => m.Key.Kind == DialuxChangeKind.Added).Select(m => m.Value.ElementId).ToList();
            var gone = new List<int>();
            foreach (DialuxChange r in done.Made.Keys.Where(k => k.Kind == DialuxChangeKind.Removed)) if (LuminaireKeys.TryParse(r.Sent.Key, out _, out int id)) gone.Add(id);
            if (_project == reading.Project && _project.ActiveArea?.Id == c.Sent.AreaId)
            {
                TakePlaced(doc, added, gone, null);
                foreach (LuminaireGroupViewModel type in LuminaireGroups.Where(g => done.Made.Keys.Any(k => k.Kind == DialuxChangeKind.Added && typeOf(k) == g.TypeKey))) type.IsUsed = true;
            }
            ProjectStore.Save(reading.Project);
            StatusMessage = $"{done.Made.Count} change(s) from DIALux made in Revit. Run the calculation to get the area’s results.";
            return done;
        });

        /// <summary>Runs something in Revit's API context on a project's model. The task fails with words for the user.</summary>
        private Task<T> AskRevit<T>(LightCalcsProject project, Func<Document, T> ask, string otherProject = "Another project is active in Revit now. Go back to the one the area was sent from.")
        {
            var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _dispatcher.Enqueue(app =>
            {
                try
                {
                    Document doc = app.ActiveUIDocument?.Document ?? throw new InvalidOperationException("No model is open in Revit.");
                    if (_project != project || !doc.Equals(_projectDocument)) throw new InvalidOperationException(otherProject);
                    answer.SetResult(ask(doc));
                }
                catch (Exception e)
                {
                    FileLogger.Log($"Asking Revit failed: {e}");
                    answer.SetException(e);
                }
            });
            return answer.Task;
        }
    }
}
