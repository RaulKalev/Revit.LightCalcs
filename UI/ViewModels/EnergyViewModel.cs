using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Report;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>A way to switch by presence, as the list shows it.</summary>
    public class PresenceOption
    {
        public PresenceControl Value { get; set; }
        public string Name { get; set; } = "";
        public override string ToString() => Name;
    }

    /// <summary>A number the Energy page asks for in a list: the power of a type, or the time of a light scene.</summary>
    public class EnergyFieldViewModel : INotifyPropertyChanged
    {
        private readonly Func<double?> _get;
        private readonly Action<double?> _set;
        private readonly double _max;
        private readonly Action _changed;
        private readonly Action<string> _say;

        public EnergyFieldViewModel(string name, double max, Func<double?> get, Action<double?> set, Action changed, Action<string> say)
        {
            FieldName = name; _max = max; _get = get; _set = set; _changed = changed; _say = say;
        }

        public string FieldName { get; }

        /// <summary>Empty = not given. A text that is no such number leaves it as it was.</summary>
        public string EnergyValueText
        {
            get => _get() is double v ? NumberInput.Format(v) : "";
            set
            {
                EnergyViewModel.Take(value, 0, _max, _get(), v => { _set(v); _changed(); }, _say);
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EnergyValueText)));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    /// <summary>A room, or all of them, on the Energy page.</summary>
    public class EnergyRow
    {
        public string RoomName { get; set; } = "";
        public string Detail { get; set; } = "";
        public string Value { get; set; } = "";
    }

    /// <summary>The settings of the Energy page: an area's <see cref="EnergyUse"/>. A wrong entry brings the stored one back.</summary>
    public class EnergyViewModel : INotifyPropertyChanged
    {
        private readonly EnergyUse _use;
        private readonly Action _changed;
        private readonly Action<string> _say;

        public EnergyViewModel(EnergyUse use, Action changed, Action<string> say) { _use = use; _changed = changed; _say = say; }

        public EnergyUse GetUse() => _use;

        private void Set(string property, string value, double min, double max, double? now, Action<double?> set)
        {
            Take(value, min, max, now, v => { set(v); _changed(); }, _say);
            Show(property);
        }

        /// <summary>Hands a changed entry to <paramref name="set"/> (null for an empty one), or says which values are taken.</summary>
        internal static void Take(string text, double min, double max, double? now, Action<double?> set, Action<string> say)
        {
            double? value = null;
            if (!string.IsNullOrWhiteSpace(text))
            {
                if (!NumberInput.TryParse(text, out double v) || !(v >= min && v <= max))
                {
                    say(string.Format(CultureInfo.InvariantCulture, "Enter a value from {0:0.##} to {1:0.##}, or leave it empty.", min, max));
                    return;
                }
                value = v;
            }
            if (value != now) set(value);
        }

        private static string Text(double? v) => v is double x ? NumberInput.Format(x) : "";

        // ---- Hours ----

        public IReadOnlyList<EnergyDefault> BuildingOptions => EnergyDefaults.BuildingHours;

        /// <summary>The building type the hours are from; none once they are changed.</summary>
        public EnergyDefault SelectedBuilding
        {
            get => EnergyDefaults.Building(_use.BuildingKey);
            set
            {
                if (value == null || value == SelectedBuilding) return;
                _use.BuildingKey = value.Key;
                _use.DaylightHours = value.DaylightHours;
                _use.NightHours = value.NightHours;
                _changed();
                Show(nameof(SelectedBuilding), nameof(DaylightHoursText), nameof(NightHoursText));
            }
        }

        public string DaylightHoursText
        {
            get => Text(_use.DaylightHours);
            set => SetHours(nameof(DaylightHoursText), value, _use.DaylightHours, _use.NightHours, v => _use.DaylightHours = v);
        }

        public string NightHoursText
        {
            get => Text(_use.NightHours);
            set => SetHours(nameof(NightHoursText), value, _use.NightHours, _use.DaylightHours, v => _use.NightHours = v);
        }

        /// <summary>Both together fit in a year.</summary>
        private void SetHours(string property, string value, double? now, double? other, Action<double?> set)
        {
            Set(property, value, 0, EnergyDefaults.HoursPerYear - (other ?? 0), now, v => { set(v); _use.BuildingKey = ""; });
            Show(nameof(SelectedBuilding));
        }

        // ---- Controls ----

        public IReadOnlyList<PresenceOption> PresenceOptions { get; } = Enum.GetValues(typeof(PresenceControl)).Cast<PresenceControl>()
            .Select(c => new PresenceOption { Value = c, Name = new ReportText(ReportLanguage.English).PresenceName(c) }).ToList();

        public PresenceOption SelectedPresence
        {
            get => PresenceOptions.First(p => p.Value == _use.Presence);
            set
            {
                if (value == null || value.Value == _use.Presence) return;
                _use.Presence = value.Value;
                _changed();
                Show(nameof(SelectedPresence));
            }
        }

        public IReadOnlyList<EnergyDefault> AbsenceOptions => EnergyDefaults.Absences;

        /// <summary>The room type the absence is from; none once it is changed.</summary>
        public EnergyDefault SelectedAbsence
        {
            get => EnergyDefaults.Room(_use.AbsenceKey);
            set
            {
                if (value == null || value == SelectedAbsence) return;
                _use.AbsenceKey = value.Key;
                _use.Absence = value.Absence;
                _changed();
                Show(nameof(SelectedAbsence), nameof(AbsenceText));
            }
        }

        /// <summary>Per cent of the hours.</summary>
        public string AbsenceText
        {
            get => Text(Percent(_use.Absence));
            set
            {
                Set(nameof(AbsenceText), value, 0, 100, Percent(_use.Absence), v => { _use.Absence = v / 100; _use.AbsenceKey = ""; });
                Show(nameof(SelectedAbsence));
            }
        }

        private static double? Percent(double? share) => share is double s ? Math.Round(s * 100, 6) : (double?)null;

        public bool IsSwitchedTogether
        {
            get => _use.IsSwitchedTogether;
            set { if (_use.IsSwitchedTogether == value) return; _use.IsSwitchedTogether = value; _changed(); Show(nameof(IsSwitchedTogether)); }
        }

        public bool HasConstantLight
        {
            get => _use.HasConstantLight;
            set { if (_use.HasConstantLight == value) return; _use.HasConstantLight = value; _changed(); Show(nameof(HasConstantLight)); }
        }

        public string DaylightFactorText
        {
            get => Text(_use.DaylightFactor);
            set => Set(nameof(DaylightFactorText), value, 0, 1, _use.DaylightFactor, v => _use.DaylightFactor = v);
        }

        // ---- Standby ----

        public string ControlStandbyText
        {
            get => Text(_use.ControlStandbyW);
            set => Set(nameof(ControlStandbyText), value, 0, 100, _use.ControlStandbyW, v => _use.ControlStandbyW = v);
        }

        public string BatteryChargingText
        {
            get => Text(_use.BatteryChargingW);
            set => Set(nameof(BatteryChargingText), value, 0, 100000, _use.BatteryChargingW, v => _use.BatteryChargingW = v);
        }

        public bool UsesDefaultControlStandby
        {
            get => _use.UsesDefaultControlStandby;
            set { if (_use.UsesDefaultControlStandby == value) return; _use.UsesDefaultControlStandby = value; _changed(); Show(nameof(UsesDefaultControlStandby), nameof(TakesControlStandby)); }
        }

        public bool UsesDefaultBatteryCharging
        {
            get => _use.UsesDefaultBatteryCharging;
            set { if (_use.UsesDefaultBatteryCharging == value) return; _use.UsesDefaultBatteryCharging = value; _changed(); Show(nameof(UsesDefaultBatteryCharging), nameof(TakesBatteryCharging)); }
        }

        /// <summary>Whether the power typed counts.</summary>
        public bool TakesControlStandby => !_use.UsesDefaultControlStandby;
        public bool TakesBatteryCharging => !_use.UsesDefaultBatteryCharging;

        /// <summary>Fields that are written when they lose the focus (the window commits them before it closes).</summary>
        public static bool IsEdit(string property) => property == nameof(EnergyFieldViewModel.EnergyValueText) || property == nameof(DaylightHoursText) || property == nameof(NightHoursText) ||
            property == nameof(AbsenceText) || property == nameof(DaylightFactorText) || property == nameof(ControlStandbyText) || property == nameof(BatteryChargingText);

        public event PropertyChangedEventHandler PropertyChanged;
        private void Show(params string[] names) { foreach (string n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n)); }
    }
}
