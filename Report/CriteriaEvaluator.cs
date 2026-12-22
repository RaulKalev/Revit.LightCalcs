using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Visualization;

namespace LightCalcs.Report
{
    public enum RoomOutcome
    {
        Pass,
        Fail,
        NotAssessed
    }

    /// <summary>One criterion applied to one room.</summary>
    public class CriterionResult
    {
        public string Name { get; set; } = "";
        public string Target { get; set; } = "";
        public string Value { get; set; } = "";
        public bool Passed { get; set; }
    }

    public class RoomAssessment
    {
        public RoomStatistics Room { get; set; }
        public RoomOutcome Outcome { get; set; } = RoomOutcome.NotAssessed;
        public List<CriterionResult> Results { get; set; } = new List<CriterionResult>();

        /// <summary>Why a room of a normal lighting area is not judged on its required values (<see cref="En12464"/>).</summary>
        public RoomNotAssessedReason Reason { get; set; }
    }

    /// <summary>Judges rooms against <see cref="ReportCriteria"/> on its quantity. Revit-free.</summary>
    public static class CriteriaEvaluator
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static RoomAssessment Assess(RoomStatistics room, CalculationJobOutput output, ReportCriteria c, ReportText t)
        {
            var a = new RoomAssessment { Room = room };
            if (room.ReceiverCount == 0 || (c.SkipRoomsWithoutLuminaires && room.LuminaireCount == 0))
                return a;
            // A job without the criteria's quantity (or a quantity this version does not know) is not judged
            ResultQuantity m = c.Quantity;
            if (!QuantityRegistry.IsRegistered(m) || output == null || !output.Has(m)) return a;
            QuantityInfo info = QuantityRegistry.Get(m);
            string unit = string.IsNullOrEmpty(info.Unit) ? "" : " " + info.Unit;

            // Point criteria use the value that the required share of points reaches (the minimum at 100 %)
            double coverage = Math.Max(0.5, Math.Min(1.0, c.PointCoverage));
            double q = 1.0 - coverage;
            int k = output.IndexOf(m);
            double[] sorted = room.ResultIndices.Select(i => output.Results[i].ValueAt(k))
                .Where(v => !double.IsNaN(v) && !double.IsInfinity(v)).ToArray();
            Array.Sort(sorted);
            if (sorted.Length == 0) return a;
            string covNote = coverage < 1.0 ? string.Format(Inv, " (P{0:0})", q * 100) : "";

            if (c.CheckMinimum)
            {
                double v = RoomStatisticsCalculator.Percentile(sorted, q);
                a.Results.Add(new CriterionResult
                {
                    Name = t.CritMinimum, Target = "≥ " + info.Format(c.MinimumValue) + unit,
                    Value = info.Format(v) + unit + covNote, Passed = v >= c.MinimumValue - 1e-9
                });
            }
            if (c.CheckAverage)
            {
                double v = room[m]?.Mean ?? double.NaN;
                a.Results.Add(new CriterionResult
                {
                    Name = t.CritAverage, Target = "≥ " + info.Format(c.AverageMin) + unit,
                    Value = info.Format(v) + unit, Passed = v >= c.AverageMin - 1e-9
                });
            }
            if (c.CheckMaxToMin)
            {
                // The worst share left out at both ends, as for the point minimum
                double lo = RoomStatisticsCalculator.Percentile(sorted, q / 2), hi = RoomStatisticsCalculator.Percentile(sorted, 1 - q / 2);
                double ratio = lo > 0 ? hi / lo : double.PositiveInfinity;
                a.Results.Add(new CriterionResult
                {
                    Name = t.CritMaxToMin, Target = "≤ " + RatioText(c.MaxToMinLimit),
                    Value = RatioText(ratio) + covNote, Passed = ratio <= c.MaxToMinLimit + 1e-9
                });
            }

            a.Outcome = a.Results.Count == 0 ? RoomOutcome.NotAssessed
                : a.Results.All(r => r.Passed) ? RoomOutcome.Pass : RoomOutcome.Fail;
            return a;
        }

        /// <summary>A max : min ratio as "12.5 : 1" ("∞ : 1" when the minimum is not positive).</summary>
        public static string RatioText(double ratio) =>
            (double.IsInfinity(ratio) ? "∞" : double.IsNaN(ratio) ? "–" : ratio.ToString("0.#", Inv)) + " : 1";

        public static string OutcomeText(RoomOutcome o, ReportText t) =>
            o == RoomOutcome.Pass ? t.Pass : o == RoomOutcome.Fail ? t.Fail : t.NotAssessed;

        public static CellStatus OutcomeStatus(RoomOutcome o) =>
            o == RoomOutcome.Pass ? CellStatus.Pass : o == RoomOutcome.Fail ? CellStatus.Fail : CellStatus.Muted;
    }
}
