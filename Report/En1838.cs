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
        Outdated
    }

    /// <summary>The verdict on one zone. <see cref="Minimum"/> and <see cref="MaxToMin"/> are null when it was not assessed.</summary>
    public class ZoneAssessment
    {
        public ZoneResult Zone { get; set; }
        public RoomOutcome Outcome { get; set; } = RoomOutcome.NotAssessed;
        public ZoneNotAssessedReason Reason { get; set; }
        public ZoneCheck Minimum { get; set; }
        public ZoneCheck MaxToMin { get; set; }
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
    /// Judges escape routes and open areas by EN 1838:2024 (in Estonia EVS-EN 1838:2025): the lowest illuminance
    /// on the floor over the evaluated part (<see cref="ZoneGeometry"/>), and the max : min ratio, which is taken along the
    /// centre line of a route (5.1.2) and over the evaluated part of an open area (5.2.2). Limits and clauses were checked
    /// against the text of EVS-EN 1838:2025 on 2026-12-22 (docs/roadmap.md, 7). They are applied only to zones the user marked as an escape route or open area.
    /// <para>
    /// The standard asks for maintained values, so a run without a maintenance factor is not judged. High-risk task areas
    /// are not judged: their limit depends on the task's normal illuminance, which the plugin does not know.
    /// </para>
    /// </summary>
    public static class En1838
    {
        public const string Edition = "EN 1838:2024";
        public const double RouteMinimumLx = 1.0, OpenAreaMinimumLx = 0.5, MaxToMinLimit = 40;

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static ZoneAssessment Assess(ZoneResult zone, double? maintenanceFactor)
        {
            var a = new ZoneAssessment { Zone = zone };
            bool route = zone.Kind == ZoneKind.EscapeRoute;
            if (!route && zone.Kind != ZoneKind.OpenArea) { a.Reason = ZoneNotAssessedReason.NoRule; return a; }
            if (zone.Summary == null || zone.Summary.Count == 0 || zone.MissingCount > 0) { a.Reason = ZoneNotAssessedReason.NoValues; return a; }
            if (maintenanceFactor == null) { a.Reason = ZoneNotAssessedReason.NoMaintenanceFactor; return a; }

            double limit = route ? RouteMinimumLx : OpenAreaMinimumLx, ratio = zone.MaxToMinRatio();
            a.Minimum = new ZoneCheck { Clause = route ? "5.1.1" : "5.2.1", Limit = limit, Value = zone.Summary.Min, Passed = zone.Summary.Min >= limit - 1e-9 };
            a.MaxToMin = new ZoneCheck { Clause = route ? "5.1.2" : "5.2.2", Limit = MaxToMinLimit, Value = ratio, Passed = ratio <= MaxToMinLimit + 1e-9 };
            a.Outcome = a.Minimum.Passed && a.MaxToMin.Passed ? RoomOutcome.Pass : RoomOutcome.Fail;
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

        /// <summary>A max : min ratio with one decimal, rounded up, so 40.02 does not read as 40.</summary>
        public static string Ratio(double v) =>
            CriteriaEvaluator.RatioText(double.IsNaN(v) || double.IsInfinity(v) ? v : Math.Ceiling(v * 10 - 1e-6) / 10);
    }
}
