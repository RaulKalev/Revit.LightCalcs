using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Autodesk.Revit.DB;
using LightCalcs.Domain;
using LightCalcs.Report;
using LightCalcs.IO;
using LightCalcs.Revit;
using LightCalcs.Visualization;
using LightCalcs.UI.Language;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>The Zones page: escape routes, open areas, high-risk task areas and the maintenance factor of the active area.</summary>
    public partial class MainViewModel
    {
        public ObservableCollection<ZoneViewModel> Zones { get; } = new ObservableCollection<ZoneViewModel>();

        private ZoneViewModel _selectedZone;
        public ZoneViewModel SelectedZone
        {
            get => _selectedZone;
            set { _selectedZone = value; OnPropertyChanged(nameof(SelectedZone)); OnPropertyChanged(nameof(HasSelectedZone)); }
        }

        public bool HasSelectedZone => _selectedZone != null;

        private double? _maintenanceFactor;
        private string _maintenanceFactorText = "";

        /// <summary>The maintenance factor as typed; empty = not entered.</summary>
        public string MaintenanceFactorText
        {
            get => _maintenanceFactorText;
            set
            {
                string text = (value ?? "").Trim();
                bool number = NumberInput.TryParse(text, out double v);
                bool ok = InRange(nameof(MaintenanceFactorText), text.Length == 0 ? 1 : number ? v : double.NaN, 0.01, 1, "");
                if (ok) _maintenanceFactor = number ? v : (double?)null;   // a wrong entry keeps the last valid factor stored
                _maintenanceFactorText = ok && number ? NumberInput.Format(v) : text;
                OnPropertyChanged(nameof(MaintenanceFactorText));
                RefreshZones();
                RefreshPreflight();
            }
        }

        private List<FigureZone> _planZones = new List<FigureZone>();
        /// <summary>The zones as the plan viewer draws them.</summary>
        public List<FigureZone> PlanZones
        {
            get => _planZones;
            private set { _planZones = value; OnPropertyChanged(nameof(PlanZones)); }
        }

        /// <summary>What "Draw again" repeats after "Remove from view".</summary>
        private bool _drewZonesOnly;

        /// <summary>
        /// The zone drawing for a view, from the zones as they are shown now; null without zones. <paramref name="text"/> gives the
        /// status line's part about them for a view's name. The verdict's words are in the report's language.
        /// </summary>
        private Func<View, ZoneDrawingPlan> ZonePlanner(bool onHeatmap, out Func<string, string> text)
        {
            _drewZonesOnly = false;
            List<FigureZone> zones = PlanZones;
            bool outdated = HasTaskAreas ? TaskAreas.Count > 0 && TaskAreas.All(t => t.Assessment == null) && LastOutput?.TaskAreas?.Count > 0
                : Zones.Count > 0 && Zones.All(z => z.Assessment == null) && LastOutput?.ZoneResults?.Count > 0;
            text = viewName => ZoneDrawing.Summary(zones, outdated, viewName);
            if (zones.Count == 0) return null;
            var words = new ReportText(_project?.ReportOptions?.Language ?? ReportLanguage.English);
            List<Vec2> luminaires = LuminaireGroups.Where(g => g.IsUsed).SelectMany(g => g.GetGroup().Instances).Select(l => new Vec2(l.Position.X, l.Position.Y)).ToList();
            return view => ZoneDrawing.Plan(zones, view.Scale, words, luminaires, new Vec2(view.RightDirection.X, view.RightDirection.Y), onHeatmap);
        }

        /// <summary>Draws the zones with their verdicts in the active plan view, without a heatmap.</summary>
        public void VisualizeZones()
        {
            Func<View, ZoneDrawingPlan> planZones = ZonePlanner(false, out Func<string, string> text);
            if (planZones == null) { StatusMessage = "This area has no zones to draw."; return; }
            _drewZonesOnly = true;
            StatusMessage = "Drawing zones...";
            _dispatcher.Enqueue(uiApp =>
            {
                try
                {
                    Document doc = uiApp.ActiveUIDocument?.Document;
                    View view = doc?.ActiveView;
                    if (view == null) { SetStatusFromRevitThread("No active view found."); return; }
                    _renderer.RenderZones(doc, view, planZones(view));
                    SetStatusFromRevitThread(text(view.Name));
                }
                catch (Exception ex)
                {
                    FileLogger.Log($"Drawing zones failed: {ex}");
                    SetStatusFromRevitThread($"Drawing zones failed: {ex.Message}");
                }
            });
        }

        private void OnZonesChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            RefreshZones();
            OnInputCollectionChanged(sender, e);
        }

        /// <summary>Whether the shown area's results are from its inputs as they are now.</summary>
        private bool IsActiveAreaCurrent => Areas.FirstOrDefault(i => i.Id == _project?.ActiveArea?.Id)?.IsCurrent == true;

        /// <summary>
        /// Gives each zone its verdict from the shown results, unless any input of the area (luminaires, walls, zones, the factor)
        /// changed since. The area's status follows a change after the delayed save, so the width and the factor are compared here as well.
        /// </summary>
        private void RefreshZones()
        {
            bool current = IsActiveAreaCurrent;
            var results = En1838.Assess(_lastOutput).ToDictionary(a => a.Zone.ZoneId);
            foreach (ZoneViewModel z in Zones)
            {
                CalculationZone zone = z.GetZone();
                results.TryGetValue(zone.Id, out ZoneAssessment a);
                bool same = a != null && current && !_errors.ContainsKey(nameof(MaintenanceFactorText)) && _lastOutput.MaintenanceFactor == _maintenanceFactor && a.Zone.Kind == zone.Kind &&
                            (zone.Kind != ZoneKind.EscapeRoute || a.Zone.WidthM == zone.WidthM) &&
                            (zone.Kind != ZoneKind.Equipment || a.Zone.HeightM == zone.HeightM) &&
                            (zone.Kind != ZoneKind.General || a.Zone.HeightM == (zone.TaskHeightM ?? 0)) &&
                            (zone.Kind != ZoneKind.HighRiskTaskArea || a.Zone.HeightM == zone.TaskHeightM && a.Zone.TaskLx == zone.TaskLx);
                z.Assessment = same ? a : null;
            }
            RefreshRoomResults(current);
            RefreshScenes(current);
            RefreshEnergy(current);
            // Normal and outdoor lighting do not calculate the zones; they have task areas instead. Their verdicts are for the full light, not for a scene
            PlanZones = HasTaskAreas ? PlanFigureBuilder.TaskAreas(ShownTaskAreas, ShownScene != null ? null : TaskAreas.Where(x => x.Assessment != null).Select(x => x.Assessment)) : PlanFigureBuilder.Zones(Zones.Select(z => z.GetZone()), Zones.Where(z => z.Assessment != null).Select(z => z.Assessment));
        }

        private void ApplyZones(AnalysisArea area)
        {
            _maintenanceFactor = area.MaintenanceFactor;
            _maintenanceFactorText = area.MaintenanceFactor is double f ? NumberInput.Format(f) : "";
            OnPropertyChanged(nameof(MaintenanceFactorText));
            foreach (ZoneViewModel z in Zones) z.PropertyChanged -= OnRowChanged;     // Clear() does not report the old rows
            Zones.Clear();
            foreach (CalculationZone z in area.Zones) Zones.Add(new ZoneViewModel(z));
            SelectedZone = null;
        }

        private void AddZone(CalculationZone zone, string stem, string message)
        {
            bool Taken(string name) => Zones.Any(z => string.Equals(z.ZoneName, name, StringComparison.OrdinalIgnoreCase));
            int n = 1;
            stem = UiText.T(stem);
            while (Taken(stem + " " + n)) n++;
            // A zone made from a room comes with the room's name
            if (string.IsNullOrEmpty(zone.Name) || Taken(zone.Name)) zone.Name = stem + " " + n;
            var row = new ZoneViewModel(zone);
            Zones.Add(row);
            SelectedZone = row;
            SaveSettingsCore();
            StatusMessage = ZoneResult.IsPoint(zone.Kind) ? $"{zone.Name} added. {message}" : $"{zone.Name}: {row.SizeText}. {message}";
        }

        /// <summary>Lets the user pick the detail lines of an escape route's centre line.</summary>
        public void AddEscapeRoute(Action hideWindow, Action showWindow)
        {
            List<WallSegment2D> lines = PickLines("Select the detail lines along the middle of the escape route. Press Finish when done.", hideWindow, showWindow);
            if (lines == null) return;
            List<Vec2> centre = ZoneGeometry.Chain(lines);
            if (centre == null)
            {
                StatusMessage = "The lines do not form one route. Pick lines that join end to end, without branches or gaps. Add a branch as its own route.";
                return;
            }
            // The next route in an area is usually as wide as the last one; the first has to be entered
            double width = Zones.Where(z => z.IsRoute).Select(z => z.GetZone().WidthM).LastOrDefault();
            AddZone(new CalculationZone { Kind = ZoneKind.EscapeRoute, CentreLine = centre, WidthM = width, Source = "Detail lines" }, "Escape route",
                width > 0 ? $"Its width is {NumberInput.Format(width)} m, as the route before. Change it in the table if needed." : "Enter its width in the table.");
        }

        /// <summary>Makes the area's whole boundary an open area; with Revit rooms, each room that is not one yet.</summary>
        public void AddOpenAreaFromBoundary()
        {
            if (BoundaryFromRooms)
            {
                var added = DetectedRooms.Where(r => r.Vertices.Count >= 3 && !Zones.Any(z =>
                    z.GetZone().Kind == ZoneKind.OpenArea && (z.GetZone().RoomKey == r.ModelRoomKey || z.GetZone().Outline.SequenceEqual(r.Vertices)))).ToList();
                foreach (RoomPolygon r in added)
                    AddZone(new CalculationZone { Name = r.Name, Kind = ZoneKind.OpenArea, Outline = new List<Vec2>(r.Vertices), Source = "Room", RoomKey = r.ModelRoomKey }, "Open area", "The whole room.");
                if (added.Count == 0) StatusMessage = "Every room is an open area already.";
                else if (added.Count > 1) StatusMessage = $"{added.Count} rooms added as open areas.";
                return;
            }

            RoomPolygon boundary = DetectedRooms.FirstOrDefault(r => r.Vertices.Count >= 3);
            if (boundary == null) { StatusMessage = "Choose the rooms or the boundary on the Model page first."; return; }
            AddZone(new CalculationZone { Kind = ZoneKind.OpenArea, Outline = new List<Vec2>(boundary.Vertices), Source = "Boundary" }, "Open area", "The whole boundary.");
        }

        /// <summary>Lets the user pick the detail lines around an open area.</summary>
        public void AddOpenAreaFromLines(Action hideWindow, Action showWindow)
        {
            List<WallSegment2D> lines = PickLines("Select the detail lines around the open area. Press Finish when done.", hideWindow, showWindow);
            if (lines == null) return;
            if (lines.Count < 3) { StatusMessage = "Pick at least 3 lines around the open area."; return; }
            List<Vec2> outline = JobInputBuilder.BoundaryFromWalls(lines);
            if (outline == null || outline.Count < 3) { StatusMessage = "The lines do not enclose an area."; return; }
            AddZone(new CalculationZone { Kind = ZoneKind.OpenArea, Outline = outline, Source = "Detail lines" }, "Open area", "Check its outline in the plan.");
        }

        /// <summary>Lets the user pick the detail lines around machines or other places of dangerous work, several at once.</summary>
        public void AddHighRiskAreas(Action hideWindow, Action showWindow)
        {
            List<WallSegment2D> lines = PickLines("Select the detail lines around the dangerous work, several places at once if you like. Press Finish when done.", hideWindow, showWindow);
            if (lines == null) return;
            List<List<Vec2>> outlines = TaskAreaGeometry.Outlines(lines, out int open);
            if (outlines.Count == 0) { StatusMessage = "The lines do not enclose an area. Pick lines that join end to end all the way around."; return; }
            double? height = Zones.Where(z => z.IsHighRisk).Select(z => z.GetZone().TaskHeightM).LastOrDefault();
            foreach (List<Vec2> outline in outlines)
                AddZone(new CalculationZone { Kind = ZoneKind.HighRiskTaskArea, Outline = outline, TaskHeightM = height, Source = "Detail lines" }, "High-risk area",
                    height is double h ? $"Its height is {NumberInput.Format(h)} m, as the one before. Enter the lux its task needs in normal lighting."
                        : "Enter the height of the working surface and the lux its task needs in normal lighting.");
            if (outlines.Count > 1) StatusMessage = $"{outlines.Count} high-risk areas added. Enter the height and the lux of each in the table.";
            if (open > 0) StatusMessage += $" {open} group{(open == 1 ? "" : "s")} of lines did not enclose an area and {(open == 1 ? "was" : "were")} left out.";
        }

        /// <summary>Lets the user click places that have to be lit (exits, stairs, turns), one after the other until Esc.</summary>
        public void AddPlaces(Action hideWindow, Action showWindow)
        {
            var picked = new List<Vec2>();
            string error = PickPoints(hideWindow, showWindow, pick =>
            {
                while (true) picked.Add(pick("Click each exit, stair or turn on the floor, inside the room. Press Esc when done."));
            });
            foreach (Vec2 p in picked)
                AddZone(new CalculationZone { Kind = ZoneKind.Place, CentreLine = { p }, Source = "Picked" }, "Place", "Name it in the table.");
            if (error != null) StatusMessage = error;
            else if (picked.Count == 0) StatusMessage = "No places were picked.";
            else if (picked.Count > 1) StatusMessage = $"{picked.Count} places added. Name them in the table.";
        }

        /// <summary>Lets the user click one piece of equipment and then a point in front of it.</summary>
        public void AddEquipment(Action hideWindow, Action showWindow)
        {
            var picked = new List<Vec2>();
            string error = PickPoints(hideWindow, showWindow, pick =>
            {
                picked.Add(pick("Click the equipment on its wall (first aid, extinguisher, call point)."));
                picked.Add(pick("Click a point in front of it, in the direction it faces."));
            });
            if (error != null) { StatusMessage = error; return; }
            if (picked.Count < 2) { StatusMessage = "Selection cancelled."; return; }
            if (Vec2.Distance(picked[0], picked[1]) < 0.01) { StatusMessage = "The two points are the same. Click the equipment, then a point in front of it."; return; }
            picked[1] = ZoneGeometry.SquareToWall(picked[0], picked[1], WallLineGroups.SelectMany(w => w.GetGroup().Segments));
            double height = Zones.Where(z => z.IsEquipment && !z.GetZone().IsFromModel).Select(z => z.GetZone().HeightM).LastOrDefault();
            AddZone(new CalculationZone { Kind = ZoneKind.Equipment, CentreLine = picked, HeightM = height, Source = "Picked" }, "Equipment",
                height > 0 ? $"Its height is {NumberInput.Format(height)} m, as the one before. Change it in the table if needed." : "Enter its height above the floor in the table.");
        }

        /// <summary>
        /// Runs <paramref name="ask"/> with a function that asks for one point in the Revit view (metres), until it ends or the
        /// user presses Esc. Returns what went wrong, or null.
        /// </summary>
        private string PickPoints(Action hideWindow, Action showWindow, Action<Func<string, Vec2>> ask)
        {
            if (_uiApp.ActiveUIDocument?.Document == null) return "No active document.";
            if (!(_uiApp.ActiveUIDocument.ActiveView is ViewPlan)) return "Open a floor plan in Revit first.";
            try
            {
                hideWindow();
                ask(prompt =>
                {
                    Vec3 p = UnitConversion.XyzToVec3(_uiApp.ActiveUIDocument.Selection.PickPoint(UiText.T(prompt)));
                    return new Vec2(p.X, p.Y);
                });
                return null;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return null; }
            catch (Exception ex) { return $"Pick failed: {ex.Message}"; }
            finally { showWindow(); }
        }

        public void DeleteSelectedZone()
        {
            ZoneViewModel row = SelectedZone;
            if (row == null) return;
            int index = Zones.IndexOf(row);
            string areaId = _project?.ActiveArea?.Id;
            Zones.Remove(row);
            SelectedZone = null;
            SaveSettingsCore();
            bool fromModel = row.GetZone().IsFromModel;
            OfferUndo($"'{row.ZoneName}' removed." + (fromModel ? " It comes back at the next refresh from the model, unless its family is unticked under Equipment from model." : ""), "Undo", () =>
            {
                if (_project?.ActiveArea?.Id != areaId) { StatusMessage = $"'{row.ZoneName}' belongs to another area and was not restored."; return; }
                if (!fromModel || Zones.All(z => z.GetZone().ModelKey != row.GetZone().ModelKey)) Zones.Insert(Math.Min(index, Zones.Count), row);
                SaveSettingsCore();
                StatusMessage = $"'{row.ZoneName}' restored.";
            });
        }

        /// <summary>The segments of the detail lines the user picks; null (with a status message) when there are none.</summary>
        private List<WallSegment2D> PickLines(string prompt, Action hideWindow, Action showWindow)
        {
            Document doc = _uiApp.ActiveUIDocument?.Document;
            if (doc == null) { StatusMessage = "No active document."; return null; }
            IList<Autodesk.Revit.DB.Reference> picked;
            try
            {
                hideWindow();
                picked = _uiApp.ActiveUIDocument.Selection.PickObjects(
                    Autodesk.Revit.UI.Selection.ObjectType.Element, new DetailLineSelectionFilter(), UiText.T(prompt));
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                StatusMessage = "Selection cancelled.";
                return null;
            }
            catch (Exception ex)
            {
                StatusMessage = $"Pick failed: {ex.Message}";
                return null;
            }
            finally
            {
                showWindow();
            }
            var ids = picked.Select(r => RevitCompat.GetIdValue(r.ElementId)).ToList();
            var segments = new RevitDataCollector(doc).ReadBoundaryLines(ids, out _, out _).SelectMany(g => g.Segments).ToList();
            if (segments.Count > 0) return segments;
            StatusMessage = "No lines were picked.";
            return null;
        }
    }
}
