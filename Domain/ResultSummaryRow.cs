using System.Collections.Generic;

namespace LightCalcs.Domain
{
    /// <summary>
    /// One line of a job's result summary (Results page, run status): a quantity's range or average, formatted from
    /// the <see cref="QuantityRegistry"/>. Revit- and WPF-free.
    /// </summary>
    public class ResultSummaryRow
    {
        public ResultQuantity Quantity { get; set; }

        /// <summary>Row label on the Results page ("Illuminance").</summary>
        public string Label { get; set; } = "";

        /// <summary>Row value on the Results page ("0.5 – 12.0 lx").</summary>
        public string Value { get; set; } = "";

        public string ToolTip { get; set; }

        /// <summary>Compact label for the one-line run summary ("E lx", "E lx avg").</summary>
        public string ShortLabel { get; set; } = "";

        /// <summary>Compact value for the one-line run summary ("0.5–12.0 lx").</summary>
        public string ShortValue { get; set; } = "";

        /// <summary>One row per quantity of <paramref name="output"/> that its registry entry summarises, in the job's order.</summary>
        public static List<ResultSummaryRow> For(CalculationJobOutput output)
        {
            var rows = new List<ResultSummaryRow>();
            if (output?.Quantities == null) return rows;
            foreach (ResultQuantity q in output.Quantities)
            {
                if (!QuantityRegistry.IsRegistered(q)) continue;
                QuantityInfo info = QuantityRegistry.Get(q);
                FieldSummary s = output.SummaryOf(q);
                if (s == null || s.Count == 0 || info.SummaryStyle == QuantitySummaryStyle.None) continue;

                string unit = string.IsNullOrEmpty(info.Unit) ? "" : " " + info.Unit;
                // The compact form leaves out a unit its label already is
                string shortUnit = info.LegendTitle == info.Unit ? "" : unit;
                var row = new ResultSummaryRow { Quantity = q, Label = info.SummaryLabel, ToolTip = info.SummaryToolTip };
                if (info.SummaryStyle == QuantitySummaryStyle.Range)
                {
                    row.Value = info.Format(s.Min) + " – " + info.Format(s.Max) + unit;
                    row.ShortLabel = info.LegendTitle;
                    row.ShortValue = info.Format(s.Min) + "–" + info.Format(s.Max) + shortUnit;
                }
                else
                {
                    row.Value = info.Format(s.Avg) + unit;
                    row.ShortLabel = info.LegendTitle + " avg";
                    row.ShortValue = info.Format(s.Avg) + shortUnit;
                }
                rows.Add(row);
            }
            return rows;
        }
    }
}
