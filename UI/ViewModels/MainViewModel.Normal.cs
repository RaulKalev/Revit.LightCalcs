using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Report;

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

        /// <summary>What each number field of normal lighting may hold; a wrong entry keeps the last valid value stored.</summary>
        private class NormalField
        {
            public double Min, Max;
            public string Unit = "";
            public bool IsOptional;
            public Func<NormalLighting, double?> Get;
            public Action<NormalLighting, double?> Set;
        }

        private static readonly Dictionary<string, NormalField> NormalFields = new Dictionary<string, NormalField>
        {
            [nameof(CeilingReflectanceText)] = Percent(n => n.CeilingReflectance, (n, v) => n.CeilingReflectance = v),
            [nameof(WallReflectanceText)] = Percent(n => n.WallReflectance, (n, v) => n.WallReflectance = v),
            [nameof(FloorReflectanceText)] = Percent(n => n.FloorReflectance, (n, v) => n.FloorReflectance = v),
            [nameof(CeilingHeightText)] = new NormalField { Min = 1, Max = 50, Unit = "m", IsOptional = true, Get = n => n.CeilingHeightM, Set = (n, v) => n.CeilingHeightM = v },
            [nameof(EyeHeightText)] = new NormalField { Min = 0.5, Max = 3, Unit = "m", Get = n => n.EyeHeightM, Set = (n, v) => n.EyeHeightM = v.Value },
            [nameof(RequiredAverageText)] = new NormalField { Min = 1, Max = 100000, Unit = "lx", IsOptional = true, Get = n => n.RequiredAverageLx, Set = (n, v) => n.RequiredAverageLx = v },
            [nameof(RequiredUniformityText)] = new NormalField { Min = 0.01, Max = 1, IsOptional = true, Get = n => n.RequiredUniformity, Set = (n, v) => n.RequiredUniformity = v },
            [nameof(HighestUgrText)] = new NormalField { Min = 10, Max = 40, IsOptional = true, Get = n => n.HighestUgr, Set = (n, v) => n.HighestUgr = v }
        };

        private static NormalField Percent(Func<NormalLighting, double> get, Action<NormalLighting, double> set) => new NormalField
        {
            Min = 0, Max = NormalLighting.MaxReflectance * 100, Unit = "%",
            Get = n => Math.Round(get(n) * 100, 6), Set = (n, v) => set(n, v.Value / 100)
        };

        /// <summary>The fields as typed.</summary>
        private readonly Dictionary<string, string> _normalTexts = new Dictionary<string, string>();

        /// <summary>Whether <paramref name="property"/> is one of these fields (they are written when they lose the focus).</summary>
        public static bool IsNormalField(string property) => property != null && NormalFields.ContainsKey(property);

        private string NormalText(string property) =>
            _normalTexts.TryGetValue(property, out string typed) ? typed
            : NormalFields[property].Get(_normal) is double v ? NumberInput.Format(v) : "";

        private void SetNormal(string property, string value)
        {
            NormalField f = NormalFields[property];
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

        /// <summary>What the room is used for, as the author names it; only printed in the report.</summary>
        public string UtilisationProfileText
        {
            get => _normal.UtilisationProfile ?? "";
            set
            {
                _normal.UtilisationProfile = (value ?? "").Trim();
                OnPropertyChanged(nameof(UtilisationProfileText));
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
            area.SwitchTo(mode);
            ApplyArea(area);
            ProjectStore.Save(_project);
            RefreshAreaItems();
            StatusMessage = mode == CalculationMode.Normal
                ? "Normal lighting: this page, the ticked luminaire types and the results are its own now."
                : "Emergency lighting: this page, the ticked luminaire types and the results are its own now.";
        }

        private void ApplyNormal(AnalysisArea area)
        {
            _mode = area.Mode;
            _normal = area.Normal ?? new NormalLighting();
            ShowNormal();
        }

        /// <summary>Shows the stored values in every field again.</summary>
        private void ShowNormal()
        {
            _normalTexts.Clear();
            ValidateNormal();
            foreach (string property in NormalFields.Keys) OnPropertyChanged(property);
            OnPropertyChanged(nameof(UtilisationProfileText));
            OnPropertyChanged(nameof(IsEmergencyLighting));
            OnPropertyChanged(nameof(IsNormalLighting));
        }

        private void ValidateNormal()
        {
            foreach (KeyValuePair<string, NormalField> f in NormalFields)
                if (!_normalTexts.ContainsKey(f.Key)) InRange(f.Key, f.Value.Get(_normal) ?? f.Value.Min, f.Value.Min, f.Value.Max, f.Value.Unit);
        }

        // ---- Results ----

        private List<RoomResultRow> _roomResults = new List<RoomResultRow>();
        /// <summary>Average, uniformity and UGR of each room of the shown results; empty for emergency lighting.</summary>
        public List<RoomResultRow> RoomResults
        {
            get => _roomResults;
            private set { _roomResults = value; OnPropertyChanged(nameof(RoomResults)); }
        }

        private string _roomResultsNote = "";
        /// <summary>Why the rooms are not judged, and which UGR counts.</summary>
        public string RoomResultsNote
        {
            get => _roomResultsNote;
            private set { _roomResultsNote = value; OnPropertyChanged(nameof(RoomResultsNote)); }
        }

        /// <summary>Whether the page shows the zones' verdicts.</summary>
        public bool ShowZoneResults => IsEmergencyLighting && Zones.Count > 0;

        private CalculationJobOutput _roomStatisticsOf;
        private List<RoomStatistics> _roomStatistics = new List<RoomStatistics>();

        /// <summary>Compares the rooms with the required values as they are entered now, unless an input changed since the run.</summary>
        private void RefreshRoomResults(bool current)
        {
            OnPropertyChanged(nameof(ShowZoneResults));
            if (!En12464.Applies(_lastOutput))
            {
                _roomStatisticsOf = null;
                if (_roomResults.Count > 0) RoomResults = new List<RoomResultRow>();
                RoomResultsNote = "";
                return;
            }
            if (_roomStatisticsOf != _lastOutput)
            {
                _roomStatistics = RoomStatisticsCalculator.Compute(JobSerializer.TryLoadInput(_lastOutput.JobId), _lastOutput);
                _roomStatisticsOf = _lastOutput;
            }
            bool outdated = !current || !IsNormalLighting || _lastOutput.MaintenanceFactor != _maintenanceFactor ||
                            _errors.ContainsKey(nameof(MaintenanceFactorText)) || _normalTexts.Count > 0;
            var t = new ReportText(ReportLanguage.English);
            List<RoomAssessment> rooms = _roomStatistics.Select(r => En12464.Assess(r, _lastOutput, _normal, outdated, t)).ToList();
            RoomResults = rooms.Select(a => new RoomResultRow
            {
                RoomName = PlanFigureBuilder.RoomDisplayName(a.Room.Name),
                Detail = En12464.Line(a.Room, _normal),
                Verdict = CriteriaEvaluator.OutcomeText(a.Outcome, t),
                IsPassed = a.Outcome == RoomOutcome.Pass,
                IsFailed = a.Outcome == RoomOutcome.Fail
            }).ToList();
            IEnumerable<string> notes = rooms.Select(a => a.Reason).Distinct().Select(t.RoomNotAssessedText);
            notes = notes.Concat(new[] { t.GlareNote });
            RoomResultsNote = string.Join(" ", notes.Where(n => n.Length > 0));
        }
    }
}
