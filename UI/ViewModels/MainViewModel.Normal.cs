using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Report;
using LightCalcs.UI.Language;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>One room of a normal lighting result on the Results page.</summary>
    public class RoomResultRow
    {
        public string RoomName { get; set; } = "";
        public string Detail { get; set; } = "";
        public string Verdict { get; set; } = "";
        public bool IsPassed { get; set; }
        public bool IsFailed { get; set; }
    }

    /// <summary>What the active area calculates, and the settings and results of normal lighting (EN 12464-1).</summary>
    public partial class MainViewModel
    {
        private CalculationMode _mode = CalculationMode.Emergency;
        private NormalLighting _normal = new NormalLighting();

        /// <summary>What a number field of normal or outdoor lighting may hold; a wrong entry keeps the last valid value stored.</summary>
        private class NumberField<T>
        {
            public double Min, Max;
            public string Unit = "";
            public bool IsOptional;
            public Func<T, double?> Get;
            public Action<T, double?> Set;
        }

        private static readonly Dictionary<string, NumberField<NormalLighting>> NormalFields = new Dictionary<string, NumberField<NormalLighting>>
        {
            [nameof(CeilingReflectanceText)] = Percent(n => n.CeilingReflectance, (n, v) => n.CeilingReflectance = v),
            [nameof(WallReflectanceText)] = Percent(n => n.WallReflectance, (n, v) => n.WallReflectance = v),
            [nameof(FloorReflectanceText)] = Percent(n => n.FloorReflectance, (n, v) => n.FloorReflectance = v),
            [nameof(CeilingHeightText)] = new NumberField<NormalLighting> { Min = 1, Max = 50, Unit = "m", IsOptional = true, Get = n => n.CeilingHeightM, Set = (n, v) => n.CeilingHeightM = v },
            [nameof(EyeHeightText)] = new NumberField<NormalLighting> { Min = 0.5, Max = 3, Unit = "m", Get = n => n.EyeHeightM, Set = (n, v) => n.EyeHeightM = v.Value },
            [nameof(RequiredAverageText)] = new NumberField<NormalLighting> { Min = 1, Max = 100000, Unit = "lx", IsOptional = true, Get = n => n.RequiredAverageLx, Set = (n, v) => n.RequiredAverageLx = v },
            [nameof(RequiredUniformityText)] = new NumberField<NormalLighting> { Min = 0.01, Max = 1, IsOptional = true, Get = n => n.RequiredUniformity, Set = (n, v) => n.RequiredUniformity = v },
            [nameof(HighestUgrText)] = new NumberField<NormalLighting> { Min = 10, Max = 40, IsOptional = true, Get = n => n.HighestUgr, Set = (n, v) => n.HighestUgr = v },
            [nameof(RequiredCylindricalText)] = Lux(n => n.RequiredCylindricalLx, (n, v) => n.RequiredCylindricalLx = v),
            [nameof(RequiredWallText)] = Lux(n => n.RequiredWallLx, (n, v) => n.RequiredWallLx = v),
            [nameof(RequiredCeilingText)] = Lux(n => n.RequiredCeilingLx, (n, v) => n.RequiredCeilingLx = v)
        };

        private static NumberField<NormalLighting> Lux(Func<NormalLighting, double?> get, Action<NormalLighting, double?> set) =>
            new NumberField<NormalLighting> { Min = 1, Max = 100000, Unit = "lx", IsOptional = true, Get = get, Set = set };

        private static NumberField<NormalLighting> Percent(Func<NormalLighting, double> get, Action<NormalLighting, double> set) => new NumberField<NormalLighting>
        {
            Min = 0, Max = NormalLighting.MaxReflectance * 100, Unit = "%",
            Get = n => Math.Round(get(n) * 100, 6), Set = (n, v) => set(n, v.Value / 100)
        };

        /// <summary>The fields as typed.</summary>
        private readonly Dictionary<string, string> _normalTexts = new Dictionary<string, string>();

        /// <summary>Whether <paramref name="property"/> is one of these fields (they are written when they lose the focus).</summary>
        public static bool IsNormalField(string property) => property != null && (NormalFields.ContainsKey(property) || ExteriorFields.ContainsKey(property));

        private string NormalText(string property) =>
            _normalTexts.TryGetValue(property, out string typed) ? typed
            : NormalFields[property].Get(_normal) is double v ? NumberInput.Format(v) : "";

        private void SetNormal(string property, string value)
        {
            NumberField<NormalLighting> f = NormalFields[property];
            string text = (value ?? "").Trim();
            bool number = NumberInput.TryParse(text, out double v), empty = text.Length == 0 && f.IsOptional;
            bool ok = InRange(property, empty ? f.Min : number ? v : double.NaN, f.Min, f.Max, f.Unit);
            if (ok)
            {
                f.Set(_normal, empty ? (double?)null : v);
                _normalTexts.Remove(property);
            }
            else _normalTexts[property] = text;
            OnPropertyChanged(property);
            OnPropertyChanged(nameof(SelectedRoomProfile));
            RefreshZones();
            RefreshPreflight();
        }

        public string CeilingReflectanceText { get => NormalText(nameof(CeilingReflectanceText)); set => SetNormal(nameof(CeilingReflectanceText), value); }
        public string WallReflectanceText { get => NormalText(nameof(WallReflectanceText)); set => SetNormal(nameof(WallReflectanceText), value); }
        public string FloorReflectanceText { get => NormalText(nameof(FloorReflectanceText)); set => SetNormal(nameof(FloorReflectanceText), value); }
        public string CeilingHeightText { get => NormalText(nameof(CeilingHeightText)); set => SetNormal(nameof(CeilingHeightText), value); }
        public string EyeHeightText { get => NormalText(nameof(EyeHeightText)); set => SetNormal(nameof(EyeHeightText), value); }
        public string RequiredAverageText { get => NormalText(nameof(RequiredAverageText)); set => SetNormal(nameof(RequiredAverageText), value); }
        public string RequiredUniformityText { get => NormalText(nameof(RequiredUniformityText)); set => SetNormal(nameof(RequiredUniformityText), value); }
        public string HighestUgrText { get => NormalText(nameof(HighestUgrText)); set => SetNormal(nameof(HighestUgrText), value); }
        public string RequiredCylindricalText { get => NormalText(nameof(RequiredCylindricalText)); set => SetNormal(nameof(RequiredCylindricalText), value); }
        public string RequiredWallText { get => NormalText(nameof(RequiredWallText)); set => SetNormal(nameof(RequiredWallText), value); }
        public string RequiredCeilingText { get => NormalText(nameof(RequiredCeilingText)); set => SetNormal(nameof(RequiredCeilingText), value); }

        public IReadOnlyList<RoomProfile> RoomProfileOptions => RoomProfiles.All;

        /// <summary>The row whose values the fields have now. Choosing one fills them in; editing a field afterwards leaves none chosen.</summary>
        public RoomProfile SelectedRoomProfile
        {
            get => RoomProfiles.Of(_normal) is RoomProfile p && p.Matches(_normal) && _normalTexts.Count == 0 ? p : null;
            set
            {
                if (value == null || value == SelectedRoomProfile) return;
                value.ApplyTo(_normal);
                ShowNormal();
                RefreshZones();
                RefreshPreflight();
                StatusMessage = $"{value.Name}: required values filled in from {RoomProfiles.Edition}, row {value.Key}." +
                    (value.OnFloor && ReceiverHeight != 0 ? " They count on the floor: set the calculation height to 0 m." : "");
            }
        }

        /// <summary>What the room is used for, as the author names it; only printed in the report.</summary>
        public string UtilisationProfileText
        {
            get => _normal.UtilisationProfile ?? "";
            set
            {
                _normal.UtilisationProfile = (value ?? "").Trim();
                OnPropertyChanged(nameof(UtilisationProfileText));
                OnPropertyChanged(nameof(SelectedRoomProfile));
            }
        }

        public bool IsEmergencyLighting
        {
            get => _mode == CalculationMode.Emergency;
            set { if (value) SetMode(CalculationMode.Emergency); }
        }

        public bool IsNormalLighting
        {
            get => _mode == CalculationMode.Normal;
            set { if (value) SetMode(CalculationMode.Normal); }
        }

        /// <summary>
        /// Shows the area's other lighting with its own luminaire ticks, grid, maintenance factor and results
        /// (<see cref="AnalysisArea.SwitchTo"/>).
        /// </summary>
        private void SetMode(CalculationMode mode)
        {
            if (_mode == mode || _project == null) return;
            if (!CanEditAreas) { StatusMessage = "The lighting can be changed when the calculation has finished."; ShowNormal(); return; }
            _saveTimer.Stop();
            SaveSettingsCore();
            ClearUndo();            // undoing would bring the other lighting's ticks back
            AnalysisArea area = _project.ActiveArea;
            string name = LightingName(mode);
            if (!area.CanSwitchTo(mode))
            {
                StatusMessage = $"{name}: an area holds two kinds of lighting, and this one has two others already. Add another area for it.";
                ShowNormal();
                return;
            }
            area.SwitchTo(mode);
            ApplyArea(area);
            ProjectStore.Save(_project);
            RefreshAreaItems();
            // With every type ticked in both, nothing tells the luminaires of the two apart
            bool isMixed = LuminaireGroups.Count > 1 && LuminaireGroups.All(g => g.IsUsed) && !(area.Other?.LeftOutTypes.Count > 0);
            StatusMessage = isMixed ? $"{name}: every luminaire type is ticked. Untick on the Luminaires page those that are not {name.ToLowerInvariant()}, and the plan hides them."
                : $"{name}: the ticked luminaire types, the grid, the maintenance factor and the results are its own now.";
        }

        private void ApplyNormal(AnalysisArea area)
        {
            _mode = area.Mode;
            _normal = area.Normal ?? new NormalLighting();
            _exterior = area.Exterior ?? new ExteriorLighting();
            foreach (TaskAreaViewModel t in TaskAreas) t.PropertyChanged -= OnRowChanged;     // Clear() does not report the old rows
            TaskAreas.Clear();
            foreach (TaskArea t in ShownTaskAreas) TaskAreas.Add(new TaskAreaViewModel(t));
            SelectedTaskArea = null;
            ShowSceneRows(null);
            ShowEnergyFields();
            ShowNormal();
        }

        // ---- Task areas (Zones page) ----

        /// <summary>The task areas of the shown lighting (<see cref="ShownTaskAreas"/>), which holds the same objects.</summary>
        public ObservableCollection<TaskAreaViewModel> TaskAreas { get; } = new ObservableCollection<TaskAreaViewModel>();

        private TaskAreaViewModel _selectedTaskArea;
        public TaskAreaViewModel SelectedTaskArea
        {
            get => _selectedTaskArea;
            set { _selectedTaskArea = value; OnPropertyChanged(nameof(SelectedTaskArea)); OnPropertyChanged(nameof(HasSelectedTaskArea)); }
        }

        public bool HasSelectedTaskArea => _selectedTaskArea != null;

        private void StoreTaskAreas()
        {
            ShownTaskAreas = TaskAreas.Select(t => t.GetArea()).ToList();
            SaveSettingsCore();
            RefreshZones();
            RefreshPreflight();
        }

        /// <summary>Lets the user pick the lines around one or more task areas, such as desks.</summary>
        public void AddTaskAreas(Action hideWindow, Action showWindow)
        {
            List<WallSegment2D> lines = PickLines("Select the detail lines around the desks or other task areas, several at once if you like. Press Finish when done.", hideWindow, showWindow);
            if (lines == null) return;
            List<List<Vec2>> outlines = TaskAreaGeometry.Outlines(lines, out int open);
            if (outlines.Count == 0) { StatusMessage = "The lines do not enclose an area. Pick lines that join end to end all the way around."; return; }
            int n = 1;
            foreach (List<Vec2> outline in outlines)
            {
                while (TaskAreas.Any(t => string.Equals(t.TaskName, UiText.T("Task area {0}", n), StringComparison.OrdinalIgnoreCase))) n++;
                TaskAreas.Add(new TaskAreaViewModel(new TaskArea { Name = UiText.T("Task area {0}", n), Outline = outline }));
            }
            SelectedTaskArea = TaskAreas.Last();
            StoreTaskAreas();
            StatusMessage = (outlines.Count == 1 ? $"{SelectedTaskArea.TaskName}: {SelectedTaskArea.SizeText}." : UiText.T("{0} task areas added.", outlines.Count)) +
                            (open > 0 ? $" {open} group{(open == 1 ? "" : "s")} of lines did not enclose an area and {(open == 1 ? "was" : "were")} left out." : " Empty cells take the room's values.");
        }

        public void DeleteSelectedTaskArea()
        {
            TaskAreaViewModel row = SelectedTaskArea;
            if (row == null) return;
            int index = TaskAreas.IndexOf(row);
            string areaId = _project?.ActiveArea?.Id;
            TaskAreas.Remove(row);
            SelectedTaskArea = null;
            StoreTaskAreas();
            OfferUndo($"'{row.TaskName}' removed.", "Undo", () =>
            {
                if (_project?.ActiveArea?.Id != areaId) { StatusMessage = $"'{row.TaskName}' belongs to another area and was not restored."; return; }
                TaskAreas.Insert(Math.Min(index, TaskAreas.Count), row);
                StoreTaskAreas();
                StatusMessage = $"'{row.TaskName}' restored.";
            });
        }

        /// <summary>Shows the stored values in every field again.</summary>
        private void ShowNormal()
        {
            _normalTexts.Clear();
            ValidateNormal();
            foreach (string property in NormalFields.Keys) OnPropertyChanged(property);
            OnPropertyChanged(nameof(UtilisationProfileText));
            OnPropertyChanged(nameof(SelectedRoomProfile));
            OnPropertyChanged(nameof(IsEmergencyLighting));
            OnPropertyChanged(nameof(IsNormalLighting));
            ShowExterior();
        }

        private void ValidateNormal()
        {
            foreach (KeyValuePair<string, NumberField<NormalLighting>> f in NormalFields)
                if (!_normalTexts.ContainsKey(f.Key)) InRange(f.Key, f.Value.Get(_normal) ?? f.Value.Min, f.Value.Min, f.Value.Max, f.Value.Unit);
        }

        // ---- Results ----

        private List<RoomResultRow> _roomResults = new List<RoomResultRow>();
        /// <summary>Average, uniformity and glare of each room or outdoor area of the shown results; empty for emergency lighting.</summary>
        public List<RoomResultRow> RoomResults
        {
            get => _roomResults;
            private set { _roomResults = value; OnPropertyChanged(nameof(RoomResults)); OnPropertyChanged(nameof(RoomResultsTitle)); }
        }

        /// <summary>Which standard the list under it is judged by.</summary>
        public string RoomResultsTitle => IsExteriorLighting ? "Outdoor area (EN 12464-2)" : "Rooms (EN 12464-1)";

        private string _roomResultsNote = "";
        /// <summary>Why the rooms are not judged, and which UGR counts.</summary>
        public string RoomResultsNote
        {
            get => _roomResultsNote;
            private set { _roomResultsNote = value; OnPropertyChanged(nameof(RoomResultsNote)); }
        }

        /// <summary>Whether the page shows the zones' verdicts.</summary>
        public bool ShowZoneResults => IsEmergencyLighting && ResultZones.Count > 0;

        /// <summary>Whether there is something to draw in the Revit view besides the heatmap.</summary>
        public bool CanDrawZones => (IsEmergencyLighting && Zones.Count > 0) || (HasTaskAreas && TaskAreas.Count > 0);

        private CalculationJobOutput _roomStatisticsOf;
        /// <summary>The input of the shown results of normal or outdoor lighting; null when its file is gone.</summary>
        private CalculationJobInput _resultInput;
        private List<RoomStatistics> _roomStatistics = new List<RoomStatistics>();

        /// <summary>Compares the rooms with the required values as they are entered now, unless an input changed since the run.</summary>
        private void RefreshRoomResults(bool current)
        {
            OnPropertyChanged(nameof(ResultZones));
            OnPropertyChanged(nameof(ShowZoneResults));
            OnPropertyChanged(nameof(CanDrawZones));
            bool outdoors = En12464Part2.Applies(_lastOutput);
            if (!outdoors && !En12464.Applies(_lastOutput))
            {
                _roomStatisticsOf = null;
                _resultInput = null;
                if (_roomResults.Count > 0) RoomResults = new List<RoomResultRow>();
                RoomResultsNote = "";
                foreach (TaskAreaViewModel row in TaskAreas) row.Assessment = null;
                return;
            }
            if (_roomStatisticsOf != _lastOutput)
            {
                _resultInput = JobSerializer.TryLoadInput(_lastOutput.JobId);
                _roomStatistics = RoomStatisticsCalculator.Compute(_resultInput, _lastOutput);
                _roomStatisticsOf = _lastOutput;
            }
            bool outdated = !current || (outdoors ? !IsExteriorLighting : !IsNormalLighting) || _lastOutput.MaintenanceFactor != _maintenanceFactor ||
                            _errors.ContainsKey(nameof(MaintenanceFactorText)) || _normalTexts.Count > 0 || _exteriorTexts.Count > 0;
            var t = UiText.ReportWords;
            List<RoomAssessment> rooms = _roomStatistics.Select(r => outdoors ? En12464Part2.Assess(r, _lastOutput, _exterior, outdated, t) : En12464.Assess(r, _lastOutput, _normal, outdated, t)).ToList();
            // The height follows a change after the delayed save, so it is compared here as well
            List<TaskAreaAssessment> tasks = (outdoors ? En12464Part2.TaskAreas(_lastOutput, _exterior, null, !outdated, t) : En12464.TaskAreas(_lastOutput, _normal, null, !outdated, t))
                .Where(a => a.Area.Kind == TaskAreaKind.Stairs || a.Result.HeightM == (a.Area.HeightM ?? ReceiverHeight)).ToList();
            foreach (TaskAreaViewModel row in TaskAreas)
                row.Assessment = outdated ? null : tasks.FirstOrDefault(a => a.Area.Id == row.GetArea().Id);
            RoomResultRow Row(string name, string detail, RoomOutcome outcome, string verdict = null) => new RoomResultRow
            {
                RoomName = name, Detail = detail, Verdict = verdict ?? CriteriaEvaluator.OutcomeText(outcome, t),
                IsPassed = outcome == RoomOutcome.Pass, IsFailed = outcome == RoomOutcome.Fail
            };
            if (ShownRoom != null) rooms = rooms.Where(a => a.Room.RoomIndex == AreaMenu.IndexOf(_lastOutput.Rooms, ShownRoom)).ToList();
            RoomResults = rooms.SelectMany(a =>
            {
                List<TaskAreaAssessment> own = tasks.Where(x => x.Result.RoomIndex == a.Room.RoomIndex).ToList();
                string room = outdoors && rooms.Count == 1 ? ActiveAreaName : PlanFigureBuilder.RoomDisplayName(a.Room.Name);
                bool byTask = own.Any(x => x.Area.IsTask);
                return new[] { Row(room, outdoors ? En12464Part2.Line(a.Room, _lastOutput, _exterior, byTask) : En12464.Line(a.Room, _normal, byTask), a.Outcome) }.Concat(own.Select(x => Row(room + ": " + x.Area.Name, En12464.Line(x), x.Outcome, TaskAreaViewModel.IsValuesOnly(x) ? "" : null)));
            }).ToList();
            IEnumerable<string> notes = rooms.Select(a => a.Reason).Distinct().Select(r => outdoors ? t.OutdoorNotAssessedText(r) : t.RoomNotAssessedText(r));
            notes = notes.Concat(new[] { outdoors ? t.OutdoorNotChecked : t.GlareNote });
            RoomResultsNote = string.Join(" ", notes.Where(n => n.Length > 0));
        }
    }
}
