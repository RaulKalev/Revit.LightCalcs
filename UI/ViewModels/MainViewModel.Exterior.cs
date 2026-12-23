using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Report;
using LightCalcs.UI.Language;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>An environmental zone in the list of the Grid page; without a zone the light upwards is not judged.</summary>
    public class EnvironmentalZoneOption
    {
        public EnvironmentalZone? Zone { get; set; }
        public string Label { get; set; } = "";
        public override string ToString() => Label;
    }

    /// <summary>The settings and results of an outdoor area (EN 12464-2).</summary>
    public partial class MainViewModel
    {
        private ExteriorLighting _exterior = new ExteriorLighting();

        private static readonly Dictionary<string, NumberField<ExteriorLighting>> ExteriorFields = new Dictionary<string, NumberField<ExteriorLighting>>
        {
            [nameof(OutdoorEyeHeightText)] = new NumberField<ExteriorLighting> { Min = 0.5, Max = 3, Unit = "m", Get = e => e.EyeHeightM, Set = (e, v) => e.EyeHeightM = v.Value },
            [nameof(GroundReflectanceText)] = new NumberField<ExteriorLighting> { Min = 1, Max = NormalLighting.MaxReflectance * 100, Unit = "%", Get = e => Math.Round(e.GroundReflectance * 100, 6), Set = (e, v) => e.GroundReflectance = v.Value / 100 },
            [nameof(OutdoorAverageText)] = new NumberField<ExteriorLighting> { Min = 0.1, Max = 100000, Unit = "lx", IsOptional = true, Get = e => e.RequiredAverageLx, Set = (e, v) => e.RequiredAverageLx = v },
            [nameof(OutdoorUniformityText)] = new NumberField<ExteriorLighting> { Min = 0.01, Max = 1, IsOptional = true, Get = e => e.RequiredUniformity, Set = (e, v) => e.RequiredUniformity = v },
            [nameof(HighestRgText)] = new NumberField<ExteriorLighting> { Min = 10, Max = 90, IsOptional = true, Get = e => e.HighestGlare, Set = (e, v) => e.HighestGlare = v }
        };

        /// <summary>The fields with a wrong entry, as typed.</summary>
        private readonly Dictionary<string, string> _exteriorTexts = new Dictionary<string, string>();

        private string ExteriorText(string property) =>
            _exteriorTexts.TryGetValue(property, out string typed) ? typed
            : ExteriorFields[property].Get(_exterior) is double v ? NumberInput.Format(v) : "";

        private void SetExterior(string property, string value)
        {
            NumberField<ExteriorLighting> f = ExteriorFields[property];
            string text = (value ?? "").Trim();
            bool number = NumberInput.TryParse(text, out double v), empty = text.Length == 0 && f.IsOptional;
            if (InRange(property, empty ? f.Min : number ? v : double.NaN, f.Min, f.Max, f.Unit))
            {
                f.Set(_exterior, empty ? (double?)null : v);
                _exteriorTexts.Remove(property);
            }
            else _exteriorTexts[property] = text;
            OnPropertyChanged(property);
            OnPropertyChanged(nameof(SelectedExteriorProfile));
            RefreshZones();
            RefreshPreflight();
        }

        public string OutdoorEyeHeightText { get => ExteriorText(nameof(OutdoorEyeHeightText)); set => SetExterior(nameof(OutdoorEyeHeightText), value); }
        public string GroundReflectanceText { get => ExteriorText(nameof(GroundReflectanceText)); set => SetExterior(nameof(GroundReflectanceText), value); }
        public string OutdoorAverageText { get => ExteriorText(nameof(OutdoorAverageText)); set => SetExterior(nameof(OutdoorAverageText), value); }
        public string OutdoorUniformityText { get => ExteriorText(nameof(OutdoorUniformityText)); set => SetExterior(nameof(OutdoorUniformityText), value); }
        public string HighestRgText { get => ExteriorText(nameof(HighestRgText)); set => SetExterior(nameof(HighestRgText), value); }

        public IReadOnlyList<ExteriorProfile> ExteriorProfileOptions => ExteriorProfiles.All;

        /// <summary>The row whose values the fields have now. Choosing one fills them in; editing a field afterwards leaves none chosen.</summary>
        public ExteriorProfile SelectedExteriorProfile
        {
            get => ExteriorProfiles.Of(_exterior) is ExteriorProfile p && p.Matches(_exterior) && _exteriorTexts.Count == 0 ? p : null;
            set
            {
                if (value == null || value == SelectedExteriorProfile) return;
                value.ApplyTo(_exterior);
                ShowExterior();
                RefreshZones();
                RefreshPreflight();
                StatusMessage = $"{value.Name}: required values filled in from {ExteriorProfiles.Edition}, row {value.Key}.";
            }
        }

        public IReadOnlyList<EnvironmentalZoneOption> EnvironmentalZoneOptions { get; } = new[]
        {
            new EnvironmentalZoneOption { Label = "Not checked" },
            new EnvironmentalZoneOption { Zone = EnvironmentalZone.E0, Label = "E0: naturally dark, protected (0 %)" },
            new EnvironmentalZoneOption { Zone = EnvironmentalZone.E1, Label = "E1: dark, such as a national park (0 %)" },
            new EnvironmentalZoneOption { Zone = EnvironmentalZone.E2, Label = "E2: low brightness, such as the countryside (2.5 %)" },
            new EnvironmentalZoneOption { Zone = EnvironmentalZone.E3, Label = "E3: medium brightness, such as a suburb (5 %)" },
            new EnvironmentalZoneOption { Zone = EnvironmentalZone.E4, Label = "E4: high brightness, such as a town centre (15 %)" }
        };

        public EnvironmentalZoneOption SelectedEnvironmentalZone
        {
            get => EnvironmentalZoneOptions.First(o => o.Zone == _exterior.Zone);
            set
            {
                if (value == null || value.Zone == _exterior.Zone) return;
                _exterior.Zone = value.Zone;
                OnPropertyChanged(nameof(SelectedEnvironmentalZone));
                RefreshZones();
                RefreshPreflight();
            }
        }

        /// <summary>What the area is used for, as the author names it; only printed in the report.</summary>
        public string OutdoorProfileText
        {
            get => _exterior.UtilisationProfile ?? "";
            set
            {
                _exterior.UtilisationProfile = (value ?? "").Trim();
                OnPropertyChanged(nameof(OutdoorProfileText));
                OnPropertyChanged(nameof(SelectedExteriorProfile));
            }
        }

        public bool IsExteriorLighting
        {
            get => _mode == CalculationMode.Exterior;
            set { if (value) SetMode(CalculationMode.Exterior); }
        }

        /// <summary>The edge of an outdoor area, for the plan: outdoors there are often no walls that show it.</summary>
        public IEnumerable<RoomPolygon> PlanBoundary => IsExteriorLighting ? DetectedRooms : null;

        /// <summary>Normal and outdoor lighting have task areas on the Zones page.</summary>
        public bool HasTaskAreas => _mode != CalculationMode.Emergency;

        /// <summary>The tilt and the height of the light of a type, which outdoor luminaires need; shown indoors only when one is set.</summary>
        public bool ShowTilt => IsExteriorLighting || LuminaireGroups.Any(g => g.HasTiltOrHeight);

        /// <summary>The task areas of the shown lighting: a room's and an outdoor area's are kept apart.</summary>
        private List<TaskArea> ShownTaskAreas
        {
            get => IsExteriorLighting ? _exterior.TaskAreas : _normal.TaskAreas;
            set { if (IsExteriorLighting) _exterior.TaskAreas = value; else _normal.TaskAreas = value; }
        }

        internal static string LightingName(CalculationMode mode) =>
            mode == CalculationMode.Normal ? "Normal lighting" : mode == CalculationMode.Exterior ? "Outdoor lighting" : "Emergency lighting";

        /// <summary>Shows the stored values in every field again.</summary>
        private void ShowExterior()
        {
            _exteriorTexts.Clear();
            ValidateExterior();
            foreach (string property in ExteriorFields.Keys) OnPropertyChanged(property);
            foreach (string property in new[] { nameof(OutdoorProfileText), nameof(SelectedExteriorProfile), nameof(SelectedEnvironmentalZone), nameof(IsExteriorLighting), nameof(PlanBoundary), nameof(HasTaskAreas), nameof(ShowTilt) })
                OnPropertyChanged(property);
        }

        private void ValidateExterior()
        {
            foreach (KeyValuePair<string, NumberField<ExteriorLighting>> f in ExteriorFields)
                if (!_exteriorTexts.ContainsKey(f.Key)) InRange(f.Key, f.Value.Get(_exterior) ?? f.Value.Min, f.Value.Min, f.Value.Max, f.Value.Unit);
        }
    }
}
