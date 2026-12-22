using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Report;
using LightCalcs.Visualization;

namespace LightCalcs.Harness
{
    /// <summary>
    /// Invariants every job must satisfy, independent of the scenario:
    /// result bookkeeping, finite values, and that both heatmap pipelines
    /// (viewer bitmap and Revit filled regions) show every receiver with a value exactly once
    /// in the colour its value maps to, and that synthetic test data is labelled as such.
    /// </summary>
    public static class VisualChecks
    {
        /// <summary>Every quantity of the output the heatmap can show (the registry's selectable ones).</summary>
        public static ResultQuantity[] HeatmapModes(CalculationJobOutput output) =>
            output.Quantities.Where(q => QuantityRegistry.IsRegistered(q) && QuantityRegistry.Get(q).Selectable).ToArray();

        public static void Run(CalculationJobInput input, CalculationJobOutput output,
            double viewerGridSpacing, CheckContext ctx)
        {
            var results = output.Results;

            // ---- Compute bookkeeping -------------------------------------------------
            ctx.Assert("compute: one result per receiver", results.Count == input.Receivers.Count,
                $"{results.Count} results for {input.Receivers.Count} receivers");
            if (results.Count == 0) return;

            bool sorted = results.Select((r, i) => r.ReceiverIndex == input.Receivers[i].Index).All(b => b);
            ctx.Assert("compute: results ordered by receiver index", sorted, "");

            // Every result has one value per quantity; a value is finite or missing (NaN), never infinite
            int badLength = results.Count(r => r.Values == null || r.Values.Length != output.Quantities.Count);
            ctx.Assert("compute: one value per quantity in every result", badLength == 0,
                $"{badLength} result(s) with another number of values than [{string.Join(", ", output.Quantities)}]");
            int infinite = results.Count(r => r.Values != null && r.Values.Any(double.IsInfinity));
            ctx.Assert("compute: values finite or missing (NaN), never infinite", infinite == 0, $"{infinite} result(s)");
            ctx.Assert("compute: every quantity registered, with a summary of its finite values",
                output.Quantities.All(QuantityRegistry.IsRegistered) &&
                output.Quantities.All(q => output.SummaryOf(q) != null &&
                    output.SummaryOf(q).Count == output.ValuesOf(q).Count(v => !double.IsNaN(v) && !double.IsInfinity(v))),
                string.Join(", ", output.Quantities));

            // Made-up values must say so wherever they are drawn
            foreach (ResultQuantity q in output.Quantities.Where(QuantityRegistry.IsRegistered))
            {
                QuantityInfo qi = QuantityRegistry.Get(q);
                if (!qi.IsSyntheticTestData) continue;
                ctx.Assert($"{qi.Key}: synthetic data labelled in the legend title and the PNG legends",
                    qi.LegendTitle == QuantityRegistry.SyntheticTestLabel &&
                    string.Join(" – ", ViewerImage.LegendTitleLines(qi)) == QuantityRegistry.SyntheticTestLabel &&
                    ViewerImage.Notice(q) == QuantityRegistry.SyntheticTestLabel,
                    qi.LegendTitle);
            }

            // ---- Per-mode heatmap checks ---------------------------------------------
            var viewerFailures = new List<string>();
            var revitFailures = new List<string>();
            var legendFailures = new List<string>();

            foreach (ResultQuantity mode in HeatmapModes(output))
            {
                double[] vals = output.ValuesOf(mode);
                CheckViewer(results, vals, mode, viewerGridSpacing, viewerFailures);
                CheckRevit(output, vals, mode, revitFailures, legendFailures);
            }

            ctx.Assert("viewer: every receiver gets its own pixel in its gradient colour (all modes)",
                viewerFailures.Count == 0, string.Join("; ", viewerFailures.Take(6)));
            ctx.Assert("revit: filled-region strips tile every receiver cell exactly once in its band (all modes)",
                revitFailures.Count == 0, string.Join("; ", revitFailures.Take(6)));
            ctx.Assert("revit: legend bands contiguous, span the rendered range, categories per band (all modes)",
                legendFailures.Count == 0, string.Join("; ", legendFailures.Take(6)));
        }

        static void CheckViewer(List<ReceiverResult> results, double[] vals, ResultQuantity mode,
            double spacing, List<string> failures)
        {
            var (min, max) = HeatmapMath.ComputeViewerRange(vals, mode);
            if (!(max > min)) { failures.Add($"{mode}: empty range"); return; }

            HeatmapGrid grid = HeatmapMath.BuildViewerGrid(results, vals, min, max - min, spacing, QuantityRegistry.Get(mode));
            int filled = grid.Filled.Count(f => f);
            int withValue = vals.Count(IsFinite);
            if (grid.Collisions > 0 || grid.OutOfBounds > 0 || filled != withValue)
                failures.Add($"{mode}: {grid.Collisions} collisions, {grid.OutOfBounds} out of bounds, " +
                             $"{filled}/{withValue} pixels filled at spacing {spacing}");

            // Each receiver's pixel carries exactly the gradient colour of its value (points without one stay empty)
            int wrong = 0;
            for (int i = 0; i < results.Count; i++)
            {
                if (!IsFinite(vals[i])) continue;
                int col = (int)Math.Round((results[i].Position.X - grid.XMin) / grid.Spacing);
                int row = (int)Math.Round((results[i].Position.Y - grid.YMin) / grid.Spacing);
                Rgba expect = HeatmapMath.SampleGradient((vals[i] - min) / (max - min), QuantityRegistry.Get(mode));
                Rgba got = grid.Pixels[row * grid.Cols + col];
                if (got.R != expect.R || got.G != expect.G || got.B != expect.B) wrong++;
            }
            if (wrong > 0 && grid.Collisions == 0)
                failures.Add($"{mode}: {wrong} pixels in the wrong colour");

            // Largest value is drawn at the green end, smallest at the red end; the other way round when lower is better (UGR)
            bool up = QuantityRegistry.Get(mode).HigherIsBetter;
            double[] finite = vals.Where(IsFinite).ToArray();
            int iMax = Array.IndexOf(vals, finite.Max()), iMin = Array.IndexOf(vals, finite.Min());
            Rgba green = HeatmapMath.ViewerGradientStops[HeatmapMath.ViewerGradientStops.Length - 1], red = HeatmapMath.ViewerGradientStops[0];
            Rgba top = up ? green : red, bottom = up ? red : green;
            Rgba cMax = HeatmapMath.SampleGradient((vals[iMax] - min) / (max - min), QuantityRegistry.Get(mode));
            Rgba cMin = HeatmapMath.SampleGradient((vals[iMin] - min) / (max - min), QuantityRegistry.Get(mode));
            // Only when the extremes lie outside the displayed range (the usual case; not when
            // a near-flat field was widened around its midpoint)
            if (vals[iMax] >= max && (cMax.G != top.G || cMax.R != top.R))
                failures.Add($"{mode}: largest value not drawn at its end of the colours");
            if (vals[iMin] <= min && (cMin.R != bottom.R || cMin.G != bottom.G))
                failures.Add($"{mode}: smallest value not drawn at its end of the colours");
        }

        static void CheckRevit(CalculationJobOutput output, double[] vals, ResultQuantity mode,
            List<string> failures, List<string> legendFailures)
        {
            QuantityInfo info = QuantityRegistry.Get(mode);
            FilledRegionPlan plan = HeatmapMath.PlanFilledRegions(output, mode, null);
            if (plan == null) { failures.Add($"{mode}: nothing planned"); return; }

            double s = plan.GridSpacingM;
            var strips = plan.Strips.SelectMany(kv => kv.Value.Select(r => (Band: kv.Key, Rect: r))).ToList();

            double area = strips.Sum(x => (x.Rect.x1 - x.Rect.x0) * (x.Rect.y1 - x.Rect.y0));
            double expected = plan.Results.Count * s * s;
            if (Math.Abs(area - expected) > 1e-6 * Math.Max(1, expected))
                failures.Add($"{mode}: strip area {area:F3} m² != {plan.Results.Count} cells × {s}² = {expected:F3} m²");

            int uncovered = 0, multi = 0, wrongBand = 0;
            for (int i = 0; i < plan.Results.Count; i++)
            {
                double x = plan.Results[i].Position.X, y = plan.Results[i].Position.Y;
                int hits = 0, band = -1;
                foreach (var st in strips)
                {
                    if (x > st.Rect.x0 && x < st.Rect.x1 && y > st.Rect.y0 && y < st.Rect.y1)
                    { hits++; band = st.Band; }
                }
                if (hits == 0) uncovered++;
                else if (hits > 1) multi++;
                else if (band != plan.BandIndex[i]) wrongBand++;

                // The plan's results are the drawn ones (thresholded, without NaN): take their own values
                int expectBand = HeatmapMath.ValueToBand(plan.Results[i].ValueAt(output.IndexOf(mode)), plan.MinVal, plan.MaxVal, plan.NumBands);
                if (expectBand != plan.BandIndex[i]) wrongBand++;
            }
            if (uncovered + multi + wrongBand > 0)
                failures.Add($"{mode}: {uncovered} receivers uncovered, {multi} covered twice, {wrongBand} in wrong band");

            // Legend: highest band first, contiguous, spanning [min, max]
            var legend = HeatmapMath.GetLegendBands(plan.MinVal, plan.MaxVal, info);
            var ranges = legend.Select(l => ParseRange(l.Label)).ToList();
            bool ok = legend.Count == plan.NumBands &&
                      legend.Select(l => l.Band).SequenceEqual(Enumerable.Range(0, plan.NumBands).Reverse());
            string fmt = info.HasCategories ? "F" + info.Decimals : "F1";
            ok &= ranges[0].Hi.ToString(fmt, CultureInfo.InvariantCulture) == plan.MaxVal.ToString(fmt, CultureInfo.InvariantCulture);
            ok &= ranges[ranges.Count - 1].Lo.ToString(fmt, CultureInfo.InvariantCulture) == plan.MinVal.ToString(fmt, CultureInfo.InvariantCulture);
            for (int i = 0; i + 1 < ranges.Count; i++)
                ok &= Math.Abs(ranges[i].Lo - ranges[i + 1].Hi) < 1e-9;
            if (info.HasCategories)
            {
                double step = (plan.MaxVal - plan.MinVal) / plan.NumBands;
                foreach (var l in legend)
                {
                    // exact band edges (the label text is rounded)
                    double lo = plan.MinVal + l.Band * step;
                    double hi = l.Band == plan.NumBands - 1 ? plan.MaxVal : plan.MinVal + (l.Band + 1) * step;
                    ok &= l.Label.EndsWith($"({info.CategoryNameOf((lo + hi) / 2)})");
                }
            }
            if (!ok)
                legendFailures.Add($"{mode}: [{string.Join(" | ", legend.Select(l => l.Label))}] for range {plan.MinVal:F2}..{plan.MaxVal:F2}");
        }

        static (double Lo, double Hi) ParseRange(string label)
        {
            // "12.3 – 45.6 lx" / "0.40 – 0.52 (Fair)"
            string[] parts = label.Split('–');
            // Legend labels always use a decimal point (HeatmapMath formats them with the invariant culture)
            double lo = double.Parse(parts[0].Trim(), CultureInfo.InvariantCulture);
            string hiTxt = new string(parts[1].Trim().TakeWhile(c => char.IsDigit(c) || c == '.' || c == ',' || c == '-').ToArray());
            double hi = double.Parse(hiTxt, CultureInfo.InvariantCulture);
            return (lo, hi);
        }

        /// <summary>The Revit drawing of the zones: every zone labelled once, labels readable, nothing in another verdict's colour.</summary>
        public static void Zones(List<FigureZone> zones, ZoneDrawingPlan plan, CheckContext ctx)
        {
            ctx.Assert("revit zones: one label per zone with its name", plan.Labels.Count == zones.Count &&
                zones.All(z => plan.Labels.Count(l => l.Text.StartsWith(z.Label, StringComparison.Ordinal) && l.Outcome == z.Outcome) == 1),
                $"{plan.Labels.Count} labels for {zones.Count} zones");
            int overlaps = plan.Labels.Select((a, i) => plan.Labels.Skip(i + 1).Count(b =>
                a.Left < b.Left + b.Width && b.Left < a.Left + a.Width && a.Bottom < b.Bottom + b.Height && b.Bottom < a.Bottom + a.Height)).Sum();
            ctx.Assert("revit zones: no label on another", overlaps == 0, $"{overlaps} overlap(s)");
            ctx.Assert("revit zones: a ring for every luminaire over its limit", plan.Rings.Count == zones.Sum(z => z.Glaring.Count), $"{plan.Rings.Count}");
        }

        static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
    }
}
