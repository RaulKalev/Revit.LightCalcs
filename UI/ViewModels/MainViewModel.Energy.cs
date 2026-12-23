using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Report;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>The Energy page: the yearly energy of normal lighting after EN 15193-1 (<see cref="EnergyAssessment"/>).</summary>
    public partial class MainViewModel
    {
        private bool _energyPageShown;

        private EnergyViewModel _energy;
        public EnergyViewModel Energy
        {
            get => _energy;
            private set { _energy = value; OnPropertyChanged(nameof(Energy)); }
        }

        /// <summary>The types whose light file gives no power.</summary>
        public List<EnergyFieldViewModel> TypePowerRows { get; private set; } = new List<EnergyFieldViewModel>();
        public bool HasTypePowers => TypePowerRows.Count > 0;

        /// <summary>How long each light scene is on, per cent of the lit time.</summary>
        public List<EnergyFieldViewModel> SceneTimeRows { get; private set; } = new List<EnergyFieldViewModel>();
        public bool HasSceneTimes => SceneTimeRows.Count > 0;

        private List<EnergyRow> _energyRows = new List<EnergyRow>();
        public List<EnergyRow> EnergyRows
        {
            get => _energyRows;
            private set { _energyRows = value; OnPropertyChanged(nameof(EnergyRows)); }
        }

        private string _energyNote = "";
        /// <summary>What is missing, or what the result stands on.</summary>
        public string EnergyNote
        {
            get => _energyNote;
            private set { if (_energyNote == value) return; _energyNote = value; OnPropertyChanged(nameof(EnergyNote)); }
        }

        private bool _energyNeedsRun;
        public bool EnergyNeedsRun
        {
            get => _energyNeedsRun;
            private set { if (_energyNeedsRun == value) return; _energyNeedsRun = value; OnPropertyChanged(nameof(EnergyNeedsRun)); }
        }

        /// <summary>The Energy page is opened or left.</summary>
        public void ShowEnergyPage(bool shown)
        {
            if (_energyPageShown == shown) return;
            _energyPageShown = shown;
            if (shown) ShowEnergyFields();              // the scenes may have changed
        }

        /// <summary>Shows the area's settings in the page's fields.</summary>
        private void ShowEnergyFields()
        {
            Energy = new EnergyViewModel(_normal.Energy, OnEnergyChanged, SayEnergy);
            SceneTimeRows = _normal.LightGroups.Count == 0 ? new List<EnergyFieldViewModel>()
                : _normal.LightScenes.Select(s => new EnergyFieldViewModel(s.Name, 100, () => s.TimeShare * 100, v => s.TimeShare = v / 100, OnEnergyChanged, SayEnergy)).ToList();
            TypePowerRows = new List<EnergyFieldViewModel>();
            foreach (string p in new[] { nameof(SceneTimeRows), nameof(HasSceneTimes), nameof(TypePowerRows), nameof(HasTypePowers) }) OnPropertyChanged(p);
            RefreshEnergy(IsActiveAreaCurrent);
        }

        private void SayEnergy(string text) => StatusMessage = text;

        private void OnEnergyChanged()
        {
            ScheduleSave();
            RefreshEnergy(IsActiveAreaCurrent);
        }

        /// <summary>Works the energy out from the last results' rooms and luminaires; <paramref name="current"/>: no input changed since.</summary>
        private void RefreshEnergy(bool current)
        {
            if (!_energyPageShown) return;
            bool isNormal = IsNormalLighting && En12464.Applies(_lastOutput) && _resultInput != null;
            EnergyAssessment a = isNormal ? EnergyAssessment.Of(_resultInput, _lastOutput, _normal) : null;
            EnergyNeedsRun = IsNormalLighting && (!isNormal || !current);

            List<string> types = a?.WithoutPower.Select(p => p.TypeName).ToList() ?? new List<string>();
            if (!types.SequenceEqual(TypePowerRows.Select(r => r.FieldName)))
            {
                Dictionary<string, double> powers = _normal.Energy.TypePowers;
                TypePowerRows = types.Select(t => new EnergyFieldViewModel(t, 100000, () => powers.TryGetValue(t, out double w) ? w : (double?)null,
                    v => { if (v > 0) powers[t] = v.Value; else powers.Remove(t); }, OnEnergyChanged, SayEnergy)).ToList();
                OnPropertyChanged(nameof(TypePowerRows));
                OnPropertyChanged(nameof(HasTypePowers));
            }

            string N(double v, string format) => v.ToString(format, CultureInfo.InvariantCulture);
            EnergyRow Row(string name, RoomEnergy r) => new EnergyRow
            {
                RoomName = name, Value = $"LENI {N(r.Leni, "0.0")}",
                Detail = $"{N(r.TotalKWh, "0")} kWh a year: light {N(r.LightingKWh, "0")}, standby {N(r.StandbyKWh, "0")}. {N(r.PowerW, "0.#")} W on {N(r.AreaM2, "0.0")} m²" +
                         (r.SceneLeni is double s ? $". With the scenes' times {N(r.SceneTotalKWh.Value, "0")} kWh, LENI {N(s, "0.0")}" : "")
            };
            var rows = new List<EnergyRow>();
            if (a != null)
            {
                if (a.Rooms.Count > 1) rows.Add(Row(Language.UiText.ReportWords.AllRooms, EnergyAssessment.Sum(a.Rooms)));
                rows.AddRange(a.Rooms.Select(r => Row(PlanFigureBuilder.RoomDisplayName(r.Name), r)));
            }
            EnergyRows = rows;
            EnergyNote = a == null ? "Calculate the area once: the energy is worked out for its rooms and luminaires."
                : a.Problem != EnergyProblem.None ? Language.UiText.ReportWords.EnergyProblemText(a)
                : (current ? "" : "The area has changed since it was calculated. The values are from before the change. ") +
                  $"FO {N(a.OccupancyFactor, "0.00")}, FD {N(a.DaylightFactor, "0.00")}, FC {N(a.ConstantLightFactor, "0.00")}. LENI is in kWh per square metre a year; the standard sets no limit for it." +
                  (a.DarkRooms.Count > 0 ? $" {a.DarkRooms.Count} room(s) without a luminaire left out." : "");
        }
    }
}
