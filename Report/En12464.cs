using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;

namespace LightCalcs.Report
{
    /// <summary>Why a room of a normal lighting area has no pass or fail.</summary>
    public enum RoomNotAssessedReason
    {
        None,
        /// <summary>No required value was entered for the area.</summary>
        NoRequirements,
        /// <summary>An average is required, but the run had no maintenance factor.</summary>
        NoMaintenanceFactor,
        /// <summary>No values, or not at every point.</summary>
        NoValues,
        /// <summary>A highest UGR is required, but the tabular method gives none for the room (<see cref="TabularGlare"/>).</summary>
        NoGlare,
        /// <summary>The area's inputs changed after the run.</summary>
        Outdated
    }

    /// <summary>
    /// Compares the rooms of a normal lighting area with the values the user entered for it: the average
    /// illuminance Em, the uniformity U0 = lowest : average, and the highest UGR. EN 12464-1 sets these per task and room, so the plugin has
    /// no values of its own (<see cref="NormalLighting"/>).
    /// <para>
    /// Em is a maintained value, so it is not judged without a maintenance factor. UGR is judged by the tabular method, which the
    /// standard's limits are meant for, rounded to a whole number as DIALux does. UGR at the points shows where it glares and is
    /// information only.
    /// </para>
    /// </summary>
    public static class En12464
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Whether these results are of normal lighting.</summary>
        public static bool Applies(CalculationJobOutput output) => output?.Engine == RoomLightingEngine.EngineId && output.Has(ResultQuantity.Illuminance);

        public static RoomAssessment Assess(RoomStatistics room, CalculationJobOutput output, NormalLighting required, bool outdated, ReportText t)
        {
            var a = new RoomAssessment { Room = room };
            ModeStatistics e = room[ResultQuantity.Illuminance];
            RoomAssessment Not(RoomNotAssessedReason why) { a.Results.Clear(); a.Reason = why; return a; }

            if (required == null || !required.HasRequirements) return Not(RoomNotAssessedReason.NoRequirements);
            if (outdated) return Not(RoomNotAssessedReason.Outdated);
            if (e == null || e.Count == 0 || e.Count < room.ReceiverCount) return Not(RoomNotAssessedReason.NoValues);
            if (required.RequiredAverageLx != null && output.MaintenanceFactor == null) return Not(RoomNotAssessedReason.NoMaintenanceFactor);

            if (required.RequiredAverageLx is double lx)
                a.Results.Add(new CriterionResult { Name = t.CritEm, Target = "≥ " + Number(lx) + " lx", Value = Lux(e.Mean, lx) + " lx", Passed = e.Mean >= lx - 1e-9 });
            if (required.RequiredUniformity is double u)
                a.Results.Add(new CriterionResult { Name = t.CritU0, Target = "≥ " + Number(u), Value = Uniformity(e.UniformityMinToMean()), Passed = e.UniformityMinToMean() >= u - 1e-9 });
            bool noGlare = required.HighestUgr != null && room.TabularUgr == null;
            if (required.HighestUgr is double limit && room.TabularUgr is double ugr)
                a.Results.Add(new CriterionResult { Name = t.CritUgr, Target = "≤ " + Number(limit), Value = Tabular(ugr), Passed = Whole(ugr) <= limit + 1e-9 });
            a.Outcome = a.Results.Any(r => !r.Passed) ? RoomOutcome.Fail : noGlare ? RoomOutcome.NotAssessed : RoomOutcome.Pass;
            if (noGlare) a.Reason = RoomNotAssessedReason.NoGlare;
            return a;
        }

        /// <summary>The verdict on the entered values together with that on the project's own report criteria.</summary>
        public static RoomAssessment With(RoomAssessment required, RoomAssessment criteria)
        {
            if (criteria.Results.Count == 0) return required;
            required.Results.AddRange(criteria.Results);
            if (criteria.Outcome == RoomOutcome.Fail) required.Outcome = RoomOutcome.Fail;
            else if (required.Reason == RoomNotAssessedReason.NoRequirements) required.Outcome = criteria.Outcome;
            return required;
        }

        /// <summary>The room's numbers in one line for the Results page: "Em 512.3 lx (≥ 500), U0 0.64 (≥ 0.6), UGR 18 (≤ 19), at the points up to 19.4".</summary>
        public static string Line(RoomStatistics room, NormalLighting required)
        {
            string Limit(string sign, double? v) => v is double x ? $" ({sign} {Number(x)})" : "";
            ModeStatistics e = room[ResultQuantity.Illuminance], ugr = room[ResultQuantity.Ugr];
            if (e == null || e.Count == 0) return "";
            string line = $"Average {Lux(e.Mean, required?.RequiredAverageLx)} lx{Limit("≥", required?.RequiredAverageLx)}, uniformity {Uniformity(e.UniformityMinToMean())}{Limit("≥", required?.RequiredUniformity)}";
            line += room.TabularUgr is double u ? $", UGR {Tabular(u)}{Limit("≤", required?.HighestUgr)}" : ", UGR not calculated";
            return line + (ugr == null || ugr.Count == 0 ? "" : $", at the points up to {Glare(ugr.Max)}");
        }

        /// <summary>An average with one decimal; one just below what is required is cut off, so 499.97 does not read as 500.0.</summary>
        public static string Lux(double v, double? required = null)
        {
            if (double.IsNaN(v)) return "–";
            double shown = Math.Round(v, 1);
            return (v < required - 1e-9 && shown >= required ? Math.Floor(v * 10) / 10 : shown).ToString("0.0", Inv);
        }

        /// <summary>A uniformity with two decimals, cut off, so 0.598 does not read as 0.60.</summary>
        public static string Uniformity(double v) => double.IsNaN(v) ? "–" : ShownUniformity(v).ToString("0.00", Inv);

        /// <summary>The value <see cref="Uniformity"/> shows, for the CSV files in their own number format.</summary>
        internal static double ShownUniformity(double v) => Math.Floor(v * 100 + 1e-6) / 100;

        /// <summary>UGR of the tabular method as it is judged and shown: a whole number, halves up.</summary>
        public static double Whole(double ugr) => Math.Floor(ugr + 0.5 + 1e-9);

        /// <summary>The text of a <see cref="Whole"/> tabular UGR; 10 stands for everything below.</summary>
        public static string Tabular(double ugr) => (ugr <= GlareRating.Lowest ? "≤ " : "") + Number(Whole(ugr));

        /// <summary>UGR at points, with one decimal. The engine gives 10 for everything below.</summary>
        public static string Glare(double v)
        {
            if (double.IsNaN(v)) return "–";
            if (v <= GlareRating.Lowest) return "≤ " + Number(GlareRating.Lowest);
            return v.ToString("0.0", Inv);
        }

        public static string Number(double v) => v.ToString("0.###", Inv);
    }
}
