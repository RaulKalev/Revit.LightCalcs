using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using LightCalcs.Domain;
using LightCalcs.Report;
using LightCalcs.UI.Language;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>A row of the Zones page: an escape route or open area, with its verdict from the last run.</summary>
    public class ZoneViewModel : INotifyPropertyChanged
    {
        private readonly CalculationZone _zone;
        private ZoneAssessment _assessment;

        public ZoneViewModel(CalculationZone zone) { _zone = zone; }

        public CalculationZone GetZone() => _zone;

        public bool IsRoute => _zone.Kind == ZoneKind.EscapeRoute;

        public string ZoneName
        {
            get => _zone.Name;
            set
            {
                if (string.IsNullOrWhiteSpace(value) || value.Trim() == _zone.Name) { Changed(nameof(ZoneName)); return; }
                _zone.Name = value.Trim();
                Changed(nameof(ZoneName));
            }
        }

        public bool IsEquipment => _zone.Kind == ZoneKind.Equipment;

        public string KindName => UiText.T(IsRoute ? "Route" : _zone.Kind == ZoneKind.OpenArea ? "Open area"
            : _zone.Kind == ZoneKind.Place ? "Place" : IsEquipment ? "Equipment" : "Other");

        /// <summary>Height of equipment above the floor in metres; null (an empty cell) for the others and until it is entered.</summary>
        public double? EquipmentHeight
        {
            get => IsEquipment && _zone.HeightM > 0 ? _zone.HeightM : (double?)null;
            set
            {
                if (IsEquipment && value > 0 && value <= 10) _zone.HeightM = value.Value;
                Changed(nameof(EquipmentHeight));
            }
        }

        /// <summary>Width of an escape route in metres; null (an empty cell) for areas and until it is entered.</summary>
        public double? RouteWidth
        {
            get => IsRoute && _zone.WidthM > 0 ? _zone.WidthM : (double?)null;
            set
            {
                if (IsRoute && value > 0 && value <= 100) _zone.WidthM = value.Value;
                Changed(nameof(RouteWidth));
            }
        }

        /// <summary>Length of a route, floor area of an open area.</summary>
        public string SizeText => ZoneResult.IsPoint(_zone.Kind) ? "–" : IsRoute
            ? ZoneGeometry.Length(_zone.CentreLine).ToString("0.0", CultureInfo.InvariantCulture) + " m"
            : new RoomPolygon { Vertices = _zone.Outline }.Area.ToString("0.0", CultureInfo.InvariantCulture) + " m²";

        /// <summary>Gives an open area a new outline (it follows its Revit room).</summary>
        internal void SetOutline(List<Vec2> outline)
        {
            _zone.Outline = outline;
            Changed(nameof(SizeText));
        }

        /// <summary>
        /// Whether a change of this property is an edit to save. A verdict is not: it is refreshed after every save, so saving
        /// again because of it would never end.
        /// </summary>
        public static bool IsEdit(string propertyName) => propertyName == nameof(ZoneName) || propertyName == nameof(RouteWidth) || propertyName == nameof(EquipmentHeight);

        /// <summary>The verdict of the shown results on this zone; null when they do not have it.</summary>
        public ZoneAssessment Assessment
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
        public string Verdict => _assessment == null ? "No result" : IsPassed ? "Pass" : IsFailed ? "Fail" : "Not assessed";

        /// <summary>The numbers behind the verdict with their limits and clauses, or why there is none.</summary>
        public string VerdictDetail
        {
            get
            {
                if (_assessment == null)
                    return IsEquipment && !(_zone.HeightM > 0) ? "Enter its height above the floor and run the calculation" : IsRoute && !(_zone.WidthM > 0) ? "Enter the route's width and run the calculation" : "Run the calculation to judge it";
                FieldSummary s = _assessment.Zone.Summary;
                bool point = ZoneResult.IsPoint(_zone.Kind);
                string values = s == null || s.Count == 0 ? "" : point ? $"{En1838.Lux(s.Min)} lx {(IsEquipment ? "on its vertical surface" : "on the floor")}" : $"Lowest {En1838.Lux(s.Min)} lx, max : min {En1838.Ratio(_assessment.Zone.MaxToMinRatio())}";
                switch (_assessment.Reason)
                {
                    case ZoneNotAssessedReason.NoMaintenanceFactor: return values + ". Enter the maintenance factor and run again";
                    case ZoneNotAssessedReason.NoValues: return "Not every point has a value";
                    case ZoneNotAssessedReason.OlderResult: return values + ". Calculated by an older version. Run again to judge it";
                    case ZoneNotAssessedReason.NoRule: return values + ". No rule for this kind of zone";
                }
                if (IsEquipment)
                    return string.Format(CultureInfo.InvariantCulture, "{0} (at least {1:0.0}, cl. {2})", values, _assessment.Minimum.Limit, _assessment.Minimum.Clause);
                if (point)
                    return (_assessment.Zone.Nearest == null ? "No luminaire lights it"
                               : $"Nearest luminaire that lights it is {En1838.Metres(_assessment.Zone.NearestM)} m away")
                           + string.Format(CultureInfo.InvariantCulture, " (at most {0:0.0} m, cl. {1}). {2} (at least {3:0.0}, as on a route)",
                               _assessment.Nearest.Limit, _assessment.Nearest.Clause, values, _assessment.Minimum.Limit);
                string line = double.IsNaN(_assessment.Zone.CentreLineMin) ? "" : $". Lowest on the centre line {En1838.Lux(_assessment.Zone.CentreLineMin)} lx";
                string second = "", glare = "";
                if (_assessment.SecondLuminaire is ZoneCheck two)
                {
                    int dark = _assessment.Zone.DarkWithoutStrongest.Count;
                    second = two.Passed ? $"\nIf one luminaire fails, at least {En1838.Lux(two.Value)} lx is left everywhere (cl. {two.Clause})"
                        : $"\nIf one luminaire fails, {dark} of {_assessment.Zone.Values.Length} points can go dark: two luminaires must light every part (cl. {two.Clause})";
                }
                if (_assessment.Glare is ZoneCheck g)
                    glare = string.Format(CultureInfo.InvariantCulture, "\nHighest intensity 60-90° from the vertical {0} cd (at most {1:0} at {2:0.00} m, cl. {3})",
                        En1838.Candela(g.Value), g.Limit, _assessment.GlareAt.HeightM, g.Clause)
                        + (_assessment.Glaring.Count > 0 ? $". Over the limit: {_assessment.Glaring.Count} luminaire{(_assessment.Glaring.Count == 1 ? "" : "s")}, ringed in the plan" : "");
                return string.Format(CultureInfo.InvariantCulture,
                    "Lowest {0} lx (at least {1:0.0}, cl. {2}), max : min {3}{7} (at most {4:0} : 1, cl. {5}){6}",
                    En1838.Lux(_assessment.Minimum.Value), _assessment.Minimum.Limit, _assessment.Minimum.Clause,
                    En1838.Ratio(_assessment.MaxToMin.Value), _assessment.MaxToMin.Limit, _assessment.MaxToMin.Clause, line,
                    line.Length > 0 ? " " + UiText.T("on the centre line") : "") + second + glare;
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
