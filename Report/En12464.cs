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
        /// <summary>A highest UGR is required, but none was calculated.</summary>
        NoGlare,
        /// <summary>The area's inputs changed after the run.</summary>
        Outdated
    }

    /// <summary>
    /// Compares the rooms of a normal lighting area with the values the user entered for it: the average
    /// illuminance Em, the uniformity U0 = lowest : average, and the highest UGR. EN 12464-1 sets these per task and room, so the plugin has
    /// no values of its own (<see cref="NormalLighting"/>).
    /// <para>
    /// Em is a maintained value, so it is not judged without a maintenance factor. The standard's UGR limits are meant for the
    /// tabular method in a standard room; UGR at points shows where it glares but does not prove the limit is met. The page
    /// and the report say so wherever the check is shown.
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
            ModeStatistics e = room[ResultQuantity.Illuminance], ugr = room[ResultQuantity.Ugr];
            RoomAssessment Not(RoomNotAssessedReason why) { a.Results.Clear(); a.Reason = why; return a; }

            if (required == null || !required.HasRequirements) return Not(RoomNotAssessedReason.NoRequirements);
            if (outdated) return Not(RoomNotAssessedReason.Outdated);
            if (e == null || e.Count == 0 || e.Count < room.ReceiverCount) return Not(RoomNotAssessedReason.NoValues);
            if (required.RequiredAverageLx != null && output.MaintenanceFactor == null) return Not(RoomNotAssessedReason.NoMaintenanceFactor);

            if (required.RequiredAverageLx is double lx)
                a.Results.Add(new CriterionResult { Name = t.CritEm, Target = "≥ " + Number(lx) + " lx", Value = Lux(e.Mean, lx) + " lx", Passed = e.Mean >= lx - 1e-9 });
            if (required.RequiredUniformity is double u)
                a.Results.Add(new CriterionResult { Name = t.CritU0, Target = "≥ " + Number(u), Value = Uniformity(e.UniformityMinToMean()), Passed = e.UniformityMinToMean() >= u - 1e-9 });
            bool noGlare = false;
            if (required.HighestUgr is double limit)
            {
                noGlare = ugr == null || ugr.Count == 0 || ugr.Count < room.ReceiverCount;
                if (!noGlare)
                    a.Results.Add(new CriterionResult { Name = t.CritUgr, Target = "≤ " + Number(limit), Value = Glare(ugr.Max, limit), Passed = ugr.Max <= limit + 1e-9 });
            }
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

        /// <summary>The room's numbers in one line for the Results page: "Em 512.3 lx (≥ 500), U0 0.64 (≥ 0.6), UGR 18.2 (≤ 19)".</summary>
        public static string Line(RoomStatistics room, NormalLighting required)
        {
            string Limit(string sign, double? v) => v is double x ? $" ({sign} {Number(x)})" : "";
            ModeStatistics e = room[ResultQuantity.Illuminance], ugr = room[ResultQuantity.Ugr];
            if (e == null || e.Count == 0) return "";
            string line = $"Average {Lux(e.Mean, required?.RequiredAverageLx)} lx{Limit("≥", required?.RequiredAverageLx)}, uniformity {Uniformity(e.UniformityMinToMean())}{Limit("≥", required?.RequiredUniformity)}";
            return line + (ugr == null || ugr.Count == 0 ? ", UGR not calculated" : $", UGR {Glare(ugr.Max, required?.HighestUgr)}{Limit("≤", required?.HighestUgr)}");
        }

        /// <summary>An average with one decimal; one just below what is required is cut off, so 499.97 does not read as 500.0.</summary>
        public static string Lux(double v, double? required = null)
        {
            if (double.IsNaN(v)) return "–";
            double shown = Math.Round(v, 1);
            return (v < required - 1e-9 && shown >= required ? Math.Floor(v * 10) / 10 : shown).ToString("0.0", Inv);
        }

        /// <summary>A uniformity with two decimals, cut off, so 0.598 does not read as 0.60.</summary>
        public static string Uniformity(double v) => double.IsNaN(v) ? "–" : (Math.Floor(v * 100 + 1e-6) / 100).ToString("0.00", Inv);

        /// <summary>A highest UGR with one decimal; one just over the limit is rounded up, so 19.04 does not read as 19.0. The engine gives 10 for everything below.</summary>
        public static string Glare(double v, double? limit = null)
        {
            if (double.IsNaN(v)) return "–";
            if (v <= GlareRating.Lowest) return "≤ " + Number(GlareRating.Lowest);
            double shown = Math.Round(v, 1);
            return (v > limit + 1e-9 && shown <= limit ? Math.Ceiling(v * 10) / 10 : shown).ToString("0.0", Inv);
        }

        public static string Number(double v) => v.ToString("0.###", Inv);
    }
}
