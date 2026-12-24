using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI.Selection;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Revit;
using LightCalcs.UI.Language;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>
    /// The Zones page: calculation surfaces the user draws or takes from a table of the model, and stairs. In emergency lighting they are zones,
    /// in normal and outdoor lighting they stand among the task areas.
    /// </summary>
    public partial class MainViewModel
    {
        /// <summary>Lets the user click the corners of a surface to calculate, two for a rectangle.</summary>
        public void DrawSurface(Action hideWindow, Action showWindow)
        {
            List<Vec2> outline = DrawOutline(hideWindow, showWindow);
            if (outline == null) return;
            if (HasTaskAreas)
            {
                string name = AddPart(new TaskArea { Kind = TaskAreaKind.Surface, Outline = outline }, "Surface {0}");
                StatusMessage = $"{name}: {SelectedTaskArea.SizeText}. An empty height is the height on the Grid page.";
            }
            else AddZone(new CalculationZone { Kind = ZoneKind.General, Outline = outline, Source = "Picked" }, "Surface", "It is on the floor. Enter its height in the table if it is higher.");
        }

        /// <summary>Lets the user click the corners of a task area instead of picking detail lines.</summary>
        public void DrawTaskArea(Action hideWindow, Action showWindow)
        {
            List<Vec2> outline = DrawOutline(hideWindow, showWindow);
            if (outline == null) return;
            string name = AddPart(new TaskArea { Outline = outline }, "Task area {0}");
            StatusMessage = $"{name}: {SelectedTaskArea.SizeText}. Empty cells take the room's values.";
        }

        /// <summary>The outline the user clicks in the plan; null (with a status message) when there is none.</summary>
        private List<Vec2> DrawOutline(Action hideWindow, Action showWindow)
        {
            var corners = new List<Vec2>();
            string error = PickPoints(hideWindow, showWindow, pick =>
            {
                corners.Add(pick("Click the first corner of the surface."));
                corners.Add(pick("Click the opposite corner of the rectangle, or the next corner of another shape."));
                while (true) corners.Add(pick("Press Esc when done, or click more corners one after the other around the surface."));
            });
            if (error != null) { StatusMessage = error; return null; }
            if (corners.Count < 2) { StatusMessage = "Selection cancelled."; return null; }
            XYZ right = _uiApp.ActiveUIDocument.ActiveView.RightDirection;
            List<Vec2> outline = StairGeometry.Drawn(corners, new Vec2(right.X, right.Y));
            if (outline == null) StatusMessage = "The corners do not enclose an area. Click them in order, so that no side crosses another.";
            return outline;
        }

        /// <summary>Lets the user click tables or other furniture; each gives a surface at the height of its top.</summary>
        public void PickTables(Action hideWindow, Action showWindow)
        {
            if (!(AnalysisLevelElevation() is double floor)) { StatusMessage = "Choose the rooms or the boundary on the Model page first."; return; }
            List<Reference> picked = PickInModel("Click tables or other furniture, one after the other, also in a linked model. Press Esc when done.", hideWindow, showWindow);
            if (picked == null) return;
            var reader = new RevitDataCollector(_uiApp.ActiveUIDocument.Document);
            var names = new List<string>();
            var tops = new List<(double Z, List<Vec2> Outline)?>();
            foreach (Reference r in Distinct(picked))
            {
                var top = StairGeometry.Top(reader.UpwardFaces(r));
                if (top != null) { tops.Add(top); continue; }
                // A linked drawing was clicked, perhaps several times: the furniture itself is found under each click
                foreach (Vec2 at in Clicks(picked, r))
                    tops.Add(StairGeometry.TopAt(reader.UpwardFacesAt(at, floor, floor + StairGeometry.HeadroomM,
                        BuiltInCategory.OST_Furniture, BuiltInCategory.OST_FurnitureSystems, BuiltInCategory.OST_Casework), at, floor));
            }
            // Two clicks on one table
            tops = tops.GroupBy(t => t == null ? (object)new object() : (t.Value.Z, t.Value.Outline[0])).Select(g => g.First()).ToList();
            foreach (var top in tops)
            {
                double height = top == null ? double.NaN : Math.Round(top.Value.Z - floor, 3);
                if (!(height > -0.05 && height <= 10)) continue;
                height = Math.Max(0, height);
                if (HasTaskAreas) names.Add(AddPart(new TaskArea { Kind = TaskAreaKind.Surface, Outline = top.Value.Outline, HeightM = height }, "Surface {0}"));
                else
                {
                    AddZone(new CalculationZone { Kind = ZoneKind.General, Outline = top.Value.Outline, TaskHeightM = height, Source = "Model" }, "Surface", "");
                    names.Add(SelectedZone.ZoneName);
                }
            }
            int without = tops.Count - names.Count;
            StatusMessage = names.Count == 0 ? "No level top on this floor was found on what you clicked. Draw the surface instead."
                : (names.Count == 1 ? $"{names[0]} added at the height of the table's top." : $"{names.Count} surfaces added at the height of the tables' tops.") +
                  (without > 0 ? $" {without} without a level top on this floor left out." : "");
        }

        /// <summary>Lets the user click the flights and landings of one stair; its treads are read from the model.</summary>
        public void PickStairs(Action hideWindow, Action showWindow)
        {
            if (!(AnalysisLevelElevation() is double floor)) { StatusMessage = "Choose the rooms or the boundary on the Model page first."; return; }
            List<Reference> picked = PickInModel("Click every flight and landing of one stair, also in a linked model. Press Esc when done.", hideWindow, showWindow);
            if (picked == null) return;
            var reader = new RevitDataCollector(_uiApp.ActiveUIDocument.Document);
            double? next = reader.NextLevelM(floor);
            List<StairTread> all = StairGeometry.Treads(Distinct(picked).SelectMany(reader.UpwardFaces).ToList());
            if (all.All(t => t.IsLanding))
                // A linked drawing or something else over the stair was clicked: the stair itself is found under each click
                all = StairGeometry.Treads(Distinct(picked).SelectMany(r => Clicks(picked, r))
                    .SelectMany(at => StairGeometry.Fullest(reader.UpwardFacesAt(at, floor, next ?? double.MaxValue, BuiltInCategory.OST_Stairs), floor, next) ?? new List<(double, List<Vec2>)>()).ToList());
            List<StairTread> treads = StairGeometry.OnStorey(all, floor, next);
            FileLogger.Log($"Stairs: {all.Count} treads and landings, {treads.Count} of them on this floor at {floor:F2} m.");
            if (treads.All(t => t.IsLanding))
            {
                StatusMessage = all.Count == 0 ? "No treads were found where you clicked. Click the stair itself." : "The stair has no treads on this floor.";
                return;
            }
            List<Vec2> around = StairGeometry.Around(treads);
            int steps = treads.Count(t => !t.IsLanding), landings = treads.Count - steps;
            string found = $"Treads found: {steps}, landings: {landings}. Check them in the plan.";
            if (HasTaskAreas)
            {
                string name = AddPart(new TaskArea { Kind = TaskAreaKind.Stairs, Outline = around, Treads = treads }, "Stairs {0}");
                StatusMessage = $"{name}: {SelectedTaskArea.SizeText}. {found}";
            }
            else AddZone(new CalculationZone { Kind = ZoneKind.Stairs, Outline = around, Treads = treads, Source = "Model" }, "Stairs", found);
        }

        /// <summary>Adds a task area, surface or stair under the first free name and selects it. Returns the name.</summary>
        private string AddPart(TaskArea part, string stem)
        {
            int n = 1;
            while (TaskAreas.Any(t => string.Equals(t.TaskName, UiText.T(stem, n), StringComparison.OrdinalIgnoreCase))) n++;
            part.Name = UiText.T(stem, n);
            TaskAreas.Add(new TaskAreaViewModel(part));
            SelectedTaskArea = TaskAreas.Last();
            StoreTaskAreas();
            return part.Name;
        }

        /// <summary>Elements of the open model or its links, clicked one after the other until Esc; null (with a status message) without any.</summary>
        private List<Reference> PickInModel(string prompt, Action hideWindow, Action showWindow)
        {
            if (_uiApp.ActiveUIDocument?.Document == null) { StatusMessage = "No active document."; return null; }
            var picked = new List<Reference>();
            try
            {
                hideWindow();
                while (true) picked.Add(_uiApp.ActiveUIDocument.Selection.PickObject(ObjectType.PointOnElement, UiText.T(prompt)));
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException) { }
            catch (Exception ex) { StatusMessage = $"Pick failed: {ex.Message}"; return null; }
            finally { showWindow(); }
            if (picked.Count > 0) return picked;
            StatusMessage = "Selection cancelled.";
            return null;
        }

        /// <summary>Where in the plan the user clicked the element of <paramref name="on"/>, metres.</summary>
        private static List<Vec2> Clicks(IEnumerable<Reference> picked, Reference on) =>
            picked.Where(r => r.ElementId == on.ElementId && r.LinkedElementId == on.LinkedElementId && r.GlobalPoint != null)
                .Select(r => UnitConversion.XyzToVec3(r.GlobalPoint)).Select(p => new Vec2(p.X, p.Y)).ToList();

        private static List<Reference> Distinct(IEnumerable<Reference> picked) =>
            picked.GroupBy(r => (RevitCompat.GetIdValue(r.ElementId), RevitCompat.GetIdValue(r.LinkedElementId))).Select(g => g.First()).ToList();
    }
}
