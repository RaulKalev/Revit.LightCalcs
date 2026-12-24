using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LightCalcs.Domain;

namespace LightCalcs.Report
{
    /// <summary>Why a zone has no pass or fail.</summary>
    public enum ZoneNotAssessedReason
    {
        None,
        /// <summary>The run had no maintenance factor.</summary>
        NoMaintenanceFactor,
        /// <summary>No values, or not at every point (an unfinished or too narrow zone).</summary>
        NoValues,
        /// <summary>The zone's kind has no rule here.</summary>
        NoRule,
        /// <summary>The area's inputs changed after the run.</summary>
        Outdated,
        /// <summary>The result is from a version that did not calculate everything the verdict needs.</summary>
        OlderResult,
        /// <summary>A high-risk task area without what its task needs in normal lighting.</summary>
        NoTaskIlluminance
    }

    /// <summary>The verdict on one zone. <see cref="Minimum"/> and <see cref="MaxToMin"/> are null when it was not assessed.</summary>
    public class ZoneAssessment
    {
        public ZoneResult Zone { get; set; }
        public RoomOutcome Outcome { get; set; } = RoomOutcome.NotAssessed;
        public ZoneNotAssessedReason Reason { get; set; }
        public ZoneCheck Minimum { get; set; }
        public ZoneCheck MaxToMin { get; set; }

        /// <summary>The light left when the strongest luminaire of the darkest point fails, lx. Escape routes only.</summary>
        public ZoneCheck SecondLuminaire { get; set; }

        /// <summary>The luminaire closest to (or furthest over) its intensity limit, cd; null when none lights the zone.</summary>
        public ZoneCheck Glare { get; set; }

        /// <summary>Distance in plan to the nearest luminaire that lights a place, metres (infinite when none does). Places only.</summary>
        public ZoneCheck Nearest { get; set; }
        public ZoneLuminaire GlareAt { get; set; }

        /// <summary>The luminaires over their intensity limit.</summary>
        public List<ZoneLuminaire> Glaring { get; set; } = new List<ZoneLuminaire>();
    }

    public class ZoneCheck
    {
        /// <summary>Clause of EN 1838:2024 the limit is from.</summary>
        public string Clause { get; set; } = "";
        public double Limit { get; set; }
        public double Value { get; set; }
        public bool Passed { get; set; }
    }

    /// <summary>
    /// Judges escape routes, open areas and high-risk task areas by EN 1838:2024 (in Estonia EVS-EN 1838:2025): the lowest illuminance
    /// on the floor over the evaluated part (<see cref="ZoneGeometry"/>), and the max : min ratio, which is taken along the
    /// centre line of a route (5.1.2) and over the evaluated part of an open area (5.2.2). Every part of a route needs light
    /// from two luminaires (5.1.8), and no luminaire that lights a zone may be brighter near the horizontal than table 3
    /// allows at its height (5.1.3, 5.2.3; drawn routes are taken as level). Limits and clauses were checked
    /// against the text of EVS-EN 1838:2025 on 2026-12-22 (docs/roadmap.md, 7). They are applied only to zones the user marked as one of these.
    /// <para>
    /// Clause 4.2: equipment needs 5 lx on its vertical surface. Places (exits, stairs, turns, crossings) have to be lit, without
    /// a number in the standard. By the project owner's decision (2026-12-22) one passes when a luminaire within 2 m in plan,
    /// which is what "near" means there, lights it, and the floor has at least the 1 lx of an escape route.
    /// </para>
    /// <para>
    /// A stair is judged as an escape route on its treads and landings: 1 lx (5.1.1), max : min halfway across (5.1.2), two luminaires (5.1.8), and
    /// table 3 for the intensity in every direction, because it is not level (5.1.3). Its points are on the front edges as well, where annex B has
    /// a stair measured; since only direct light is counted, 1 lx everywhere also means direct light on each flight (4.2). A calculation surface has no rule: its values are
    /// shown without a verdict. Checked against the same text on 2026-12-24.
    /// </para>
    /// <para>
    /// A high-risk task area (5.3) is judged on its whole working surface: the lowest illuminance against 10 % of what the task needs
    /// in normal lighting and at least 15 lx (5.3.2), max : min of 10 (5.3.3) and twice the intensities of the other zones (5.3.4,
    /// table 3). The user enters what the task needs; without it there is no verdict. Checked against the same text on 2026-12-23.
    /// </para>
    /// <para>
    /// The standard asks for maintained values, so a run without a maintenance factor is not judged.
    /// </para>
    /// </summary>
    public static class En1838
    {
        public const string Edition = "EN 1838:2024";
        public const double RouteMinimumLx = 1.0, OpenAreaMinimumLx = 0.5, MaxToMinLimit = 40;

        /// <summary>Lowest illuminance on the vertical surface of equipment, and how far "near" reaches in plan (4.2).</summary>
        public const double EquipmentMinimumLx = 5.0, NearM = 2.0;

        /// <summary>High-risk task areas: the part of the task's illuminance that must be left, its lowest limit and max : min (5.3).</summary>
        public const double HighRiskShare = 0.1, HighRiskMinimumLx = 15, HighRiskMaxToMinLimit = 10;

        /// <summary>The lowest illuminance allowed on a high-risk task area whose task needs <paramref name="taskLx"/> in normal lighting (5.3.2).</summary>
        public static double HighRiskLimitLx(double taskLx) => Math.Max(HighRiskMinimumLx, HighRiskShare * taskLx);

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Highest intensity allowed for a luminaire this high above the floor, cd (table 3).</summary>
        public static double GlareLimitCd(double heightM, ZoneKind kind) => GlareLimitCd(heightM) * (kind == ZoneKind.HighRiskTaskArea ? 2 : 1);

        /// <summary>The same for escape routes and open areas.</summary>
        public static double GlareLimitCd(double heightM)
        {
            double h = Math.Round(heightM, 3);                              // 2.4999 m from a model in feet is 2.5 m
            return h < 2.5 ? 500 : h < 3 ? 900 : h < 3.5 ? 1600 : h < 4 ? 2500 : h < 4.5 ? 3500 : 5000;
        }

        public static ZoneAssessment Assess(ZoneResult zone, double? maintenanceFactor)
        {
            var a = new ZoneAssessment { Zone = zone };
            bool route = ZoneResult.IsRoute(zone.Kind), risk = zone.Kind == ZoneKind.HighRiskTaskArea;
            if (!route && !risk && zone.Kind != ZoneKind.OpenArea && !ZoneResult.IsPoint(zone.Kind)) { a.Reason = ZoneNotAssessedReason.NoRule; return a; }
            if (zone.Summary == null || zone.Summary.Count == 0 || zone.MissingCount > 0) { a.Reason = ZoneNotAssessedReason.NoValues; return a; }
            if (maintenanceFactor == null) { a.Reason = ZoneNotAssessedReason.NoMaintenanceFactor; return a; }
            if (risk && zone.TaskLx == null) { a.Reason = ZoneNotAssessedReason.NoTaskIlluminance; return a; }
            if (zone.Luminaires == null || zone.ValuesWithoutStrongest == null) { a.Reason = ZoneNotAssessedReason.OlderResult; return a; }

            if (zone.Kind == ZoneKind.Equipment)
            {
                double lx = zone.Summary.Min;
                a.Minimum = new ZoneCheck { Clause = "4.2", Limit = EquipmentMinimumLx, Value = lx, Passed = lx >= EquipmentMinimumLx - 1e-9 };
                a.Outcome = a.Minimum.Passed ? RoomOutcome.Pass : RoomOutcome.Fail;
                return a;
            }
            if (zone.Kind == ZoneKind.Place)
            {
                double m = zone.Nearest == null ? double.PositiveInfinity : zone.NearestM;
                a.Nearest = new ZoneCheck { Clause = "4.2", Limit = NearM, Value = m, Passed = Math.Round(m, 3) <= NearM };
                a.Minimum = new ZoneCheck { Clause = "4.2", Limit = RouteMinimumLx, Value = zone.Summary.Min, Passed = zone.Summary.Min >= RouteMinimumLx - 1e-9 };
                a.Outcome = a.Nearest.Passed && a.Minimum.Passed ? RoomOutcome.Pass : RoomOutcome.Fail;
                return a;
            }

            double limit = route ? RouteMinimumLx : risk ? HighRiskLimitLx(zone.TaskLx.Value) : OpenAreaMinimumLx, ratio = zone.MaxToMinRatio();
            double ratioLimit = risk ? HighRiskMaxToMinLimit : MaxToMinLimit;
            string clause = route ? "5.1." : risk ? "5.3." : "5.2.";
            a.Minimum = new ZoneCheck { Clause = clause + (risk ? "2" : "1"), Limit = limit, Value = zone.Summary.Min, Passed = zone.Summary.Min >= limit - 1e-9 };
            a.MaxToMin = new ZoneCheck { Clause = clause + (risk ? "3" : "2"), Limit = ratioLimit, Value = ratio, Passed = ratio <= ratioLimit + 1e-9 };
            if (route)
                a.SecondLuminaire = new ZoneCheck
                {
                    Clause = "5.1.8", Limit = ZoneResult.DarkLx, Value = zone.MinWithoutStrongest, Passed = zone.MinWithoutStrongest >= ZoneResult.DarkLx
                };
            a.GlareAt = zone.Luminaires.OrderByDescending(l => l.MaxIntensityCd / GlareLimitCd(l.HeightM, zone.Kind)).FirstOrDefault();
            if (a.GlareAt != null)
            {
                bool Within(ZoneLuminaire l) => l.MaxIntensityCd <= GlareLimitCd(l.HeightM, zone.Kind) + 1e-6;
                a.Glare = new ZoneCheck { Clause = clause + (risk ? "4" : "3"), Limit = GlareLimitCd(a.GlareAt.HeightM, zone.Kind), Value = a.GlareAt.MaxIntensityCd, Passed = Within(a.GlareAt) };
                a.Glaring = zone.Luminaires.Where(l => !Within(l)).ToList();
            }
            a.Outcome = new[] { a.Minimum, a.MaxToMin, a.SecondLuminaire, a.Glare }.All(c => c == null || c.Passed) ? RoomOutcome.Pass : RoomOutcome.Fail;
            return a;
        }

        /// <summary>The verdicts on a job's zones; none when it holds no illuminance.</summary>
        public static List<ZoneAssessment> Assess(CalculationJobOutput output) =>
            output?.ZoneResults == null || !output.Has(ResultQuantity.Illuminance) ? new List<ZoneAssessment>()
                : output.ZoneResults.Select(z => Assess(z, output.MaintenanceFactor)).ToList();

        /// <summary>The same zones and values without a verdict, for an area whose inputs changed after the run.</summary>
        public static List<ZoneAssessment> WithoutVerdict(IEnumerable<ZoneAssessment> zones) =>
            zones.Select(z => new ZoneAssessment { Zone = z.Zone, Reason = ZoneNotAssessedReason.Outdated }).ToList();

        /// <summary>A lowest value with two decimals, cut off rather than rounded, so 0.997 does not read as 1.00.</summary>
        public static string Lux(double v) =>
            double.IsNaN(v) ? "–" : (Math.Floor(v * 100 + 1e-6) / 100).ToString("0.00", Inv);

        /// <summary>A distance with two decimals, rounded up, so 2.003 does not read as 2.00.</summary>
        public static string Metres(double v) => double.IsNaN(v) || double.IsInfinity(v) ? "–" : (Math.Ceiling(Math.Round(v, 3) * 100 - 1e-6) / 100).ToString("0.00", Inv);

        /// <summary>A highest intensity in whole candela, rounded up, so 900.2 does not read as 900.</summary>
        public static string Candela(double v) => Math.Ceiling(v - 1e-6).ToString("0", Inv);

        /// <summary>A max : min ratio with one decimal, rounded up, so 40.02 does not read as 40.</summary>
        public static string Ratio(double v) =>
            CriteriaEvaluator.RatioText(double.IsNaN(v) || double.IsInfinity(v) ? v : Math.Ceiling(v * 10 - 1e-6) / 10);
    }
}
