using System.ComponentModel;
using System.Globalization;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Report;
using LightCalcs.UI.Language;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>A row of the Zones page for normal and outdoor lighting: a task area, calculation surface or stair, with its verdict from the last run.</summary>
    public class TaskAreaViewModel : INotifyPropertyChanged
    {
        private readonly TaskArea _area;
        private TaskAreaAssessment _assessment;

        public TaskAreaViewModel(TaskArea area) { _area = area; }

        public TaskArea GetArea() => _area;

        public string TaskName
        {
            get => _area.Name;
            set
            {
                if (!string.IsNullOrWhiteSpace(value)) _area.Name = value.Trim();
                Changed(nameof(TaskName));
            }
        }

        public bool IsStairs => _area.Kind == TaskAreaKind.Stairs;
        public string KindName => UiText.T(IsStairs ? "Stairs" : _area.Kind == TaskAreaKind.Surface ? "Surface" : "Task area");

        // An empty cell means "as the room"; text that is no number in the range leaves the value as it was
        public string TaskHeightText { get => IsStairs ? "–" : Show(_area.HeightM); set { if (!IsStairs) _area.HeightM = Read(value, 0, 10, _area.HeightM); Changed(nameof(TaskHeightText)); } }
        public string TaskLuxText { get => Show(_area.RequiredAverageLx); set { _area.RequiredAverageLx = Read(value, 1, 100000, _area.RequiredAverageLx); Changed(nameof(TaskLuxText)); } }
        public string TaskUniformityText { get => Show(_area.RequiredUniformity); set { _area.RequiredUniformity = Read(value, 0.01, 1, _area.RequiredUniformity); Changed(nameof(TaskUniformityText)); } }

        private static string Show(double? v) => v is double d ? NumberInput.Format(d) : "";
        private static double? Read(string text, double min, double max, double? before) =>
            string.IsNullOrWhiteSpace(text) ? (double?)null : NumberInput.TryParse(text, out double v) && v >= min && v <= max ? v : before;

        public string SizeText => IsStairs ? ZoneViewModel.StepsText(_area.Treads) : TaskAreaGeometry.AreaM2(_area).ToString("0.0", CultureInfo.InvariantCulture) + " m²";

        /// <summary>Whether a change of this property is an edit to save (<see cref="ZoneViewModel.IsEdit"/>).</summary>
        public static bool IsEdit(string property) =>
            property == nameof(TaskName) || property == nameof(TaskHeightText) || property == nameof(TaskLuxText) || property == nameof(TaskUniformityText);

        /// <summary>The verdict of the shown results; null when they do not have this task area as it is now.</summary>
        public TaskAreaAssessment Assessment
        {
            get => _assessment;
            set
            {
                if (ReferenceEquals(_assessment, value)) return;
                _assessment = value;
                foreach (string p in new[] { nameof(Verdict), nameof(VerdictDetail), nameof(IsPassed), nameof(IsFailed) }) Changed(p);
            }
        }

        public bool IsPassed => _assessment?.Outcome == RoomOutcome.Pass;
        public bool IsFailed => _assessment?.Outcome == RoomOutcome.Fail;
        public string Verdict => _assessment == null ? "No result" : IsValuesOnly(_assessment) ? "Ē " + En12464.Lux(_assessment.Result.Task.AverageLx) + " lx" : IsPassed ? "Pass" : IsFailed ? "Fail" : "Not assessed";

        /// <summary>Whether it is a calculation surface without required values: its average is shown instead of a verdict.</summary>
        internal static bool IsValuesOnly(TaskAreaAssessment a) => a.Area.Kind == TaskAreaKind.Surface && a.RequiredLx == null && a.RequiredUniformity == null;
        public string VerdictDetail => _assessment == null ? "Run the calculation to judge it" : En12464.Line(_assessment);

        public event PropertyChangedEventHandler PropertyChanged;
        private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
