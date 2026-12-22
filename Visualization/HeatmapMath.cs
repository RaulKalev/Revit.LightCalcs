using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LightCalcs.Domain;

namespace LightCalcs.Visualization
{
    /// <summary>Plain RGBA colour, independent of SkiaSharp / Revit colour types.</summary>
    public struct Rgba
    {
        public readonly byte R, G, B, A;

        public Rgba(byte r, byte g, byte b, byte a = 255)
        {
            R = r; G = g; B = b; A = a;
        }

        public override string ToString() => $"#{R:X2}{G:X2}{B:X2}{A:X2}";
    }

    /// <summary>
    /// Receiver-to-pixel mapping produced for the in-panel viewer heatmap.
    /// One pixel per grid cell; <see cref="Filled"/> marks cells that hold a receiver.
    /// </summary>
    public class HeatmapGrid
    {
        public int Cols { get; set; }
        public int Rows { get; set; }
        public double XMin { get; set; }
        public double YMin { get; set; }
        public double XMax { get; set; }
        public double YMax { get; set; }
        public double Spacing { get; set; }

        /// <summary>Row-major pixel colours (index = row * Cols + col). Row 0 = lowest Y.</summary>
        public Rgba[] Pixels { get; set; }
        public bool[] Filled { get; set; }

        /// <summary>Row-major values of the receivers on each cell; NaN where <see cref="Filled"/> is false.</summary>
        public double[] Values { get; set; }

        /// <summary>Receivers that landed on a pixel already taken by another receiver.</summary>
        public int Collisions { get; set; }

        /// <summary>Receivers that fell outside the bitmap bounds.</summary>
        public int OutOfBounds { get; set; }

        /// <summary>World-space rectangle covered by the bitmap (cell edges, not centres).</summary>
        public double WorldLeft => XMin - Spacing * 0.5;
        public double WorldBottom => YMin - Spacing * 0.5;
        public double WorldRight => XMax + Spacing * 0.5;
        public double WorldTop => YMax + Spacing * 0.5;
    }

    /// <summary>
    /// Everything the FilledRegion renderer decides before touching the Revit API:
    /// value range, band per receiver and the merged rectangles per band.
    /// </summary>
    public class FilledRegionPlan
    {
        public List<ReceiverResult> Results { get; set; }
        public int[] BandIndex { get; set; }
        public double MinVal { get; set; }
        public double MaxVal { get; set; }
        public double GridSpacingM { get; set; }
        public int NumBands { get; set; }

        /// <summary>The quantity drawn; <see cref="Values"/> holds its value per entry of <see cref="Results"/>.</summary>
        public ResultQuantity Quantity { get; set; }
        public double[] Values { get; set; }
        public Dictionary<int, List<(double x0, double y0, double x1, double y1, double z)>> Strips { get; set; }
    }

    /// <summary>
    /// Pure colour-mapping and grid geometry shared by the WPF viewer
    /// (<c>PlanViewerControl</c>), the Revit <c>FilledRegionRenderer</c>,
    /// the headless harness and the unit tests. No Revit, WPF or SkiaSharp types.
    /// </summary>
    public static class HeatmapMath
    {
        // -------------------------------------------------------------------
        // Viewer palette: smooth gradient red (low) → green (high)
        // -------------------------------------------------------------------

        /// <summary>Stops are evenly spaced 0..1. <see cref="SampleGradient"/> lerps between them.</summary>
        public static readonly Rgba[] ViewerGradientStops =
        {
            new Rgba(0xCC, 0x00, 0x00),  // 0.00 – red        (lowest)
            new Rgba(0xFF, 0x44, 0x00),  // 0.17 – red-orange
            new Rgba(0xFF, 0xAA, 0x00),  // 0.33 – amber
            new Rgba(0xFF, 0xFF, 0x00),  // 0.50 – yellow
            new Rgba(0xAA, 0xFF, 0x00),  // 0.67 – yellow-green
            new Rgba(0x44, 0xDD, 0x00),  // 0.83 – lime
            new Rgba(0x00, 0xAA, 0x00),  // 1.00 – green      (highest)
        };

        /// <summary>Alpha used for heatmap pixels in the viewer.</summary>
        public const byte ViewerHeatAlpha = 210;

        /// <summary>Number of swatches in the viewer legend.</summary>
        public const int ViewerLegendBands = 8;

        public static Rgba SampleGradient(double t)
        {
            t = t < 0.0 ? 0.0 : t > 1.0 ? 1.0 : t;
            double scaled = t * (ViewerGradientStops.Length - 1);
            int lo = (int)scaled;
            int hi = lo + 1 < ViewerGradientStops.Length ? lo + 1 : lo;
            double frac = scaled - lo;
            Rgba a = ViewerGradientStops[lo], b = ViewerGradientStops[hi];
            return new Rgba(
                (byte)(a.R + (b.R - a.R) * frac),
                (byte)(a.G + (b.G - a.G) * frac),
                (byte)(a.B + (b.B - a.B) * frac),
                ViewerHeatAlpha);
        }

        /// <summary>
        /// The colour of a value at <paramref name="t"/> (0 = lowest, 1 = highest) of <paramref name="info"/>'s range: green is
        /// the good end, so a quantity where lower is better (UGR) is drawn the other way round.
        /// </summary>
        public static Rgba SampleGradient(double t, QuantityInfo info) => SampleGradient(info != null && !info.HigherIsBetter ? 1 - t : t);

        /// <summary>The Revit colour of band <paramref name="band"/> (0 = lowest) of <paramref name="info"/>.</summary>
        public static Rgba RevitBandColor(QuantityInfo info, int band)
        {
            var c = RevitBandColors[info != null && !info.HigherIsBetter ? RevitBandColors.Length - 1 - band : band];
            return new Rgba(c.R, c.G, c.B);
        }

        /// <summary>Opaque legend swatch colours, low → high.</summary>
        public static Rgba[] ViewerLegendColors(QuantityInfo info = null)
        {
            var colors = new Rgba[ViewerLegendBands];
            for (int i = 0; i < ViewerLegendBands; i++)
            {
                Rgba c = SampleGradient(i / (double)(ViewerLegendBands - 1), info);
                colors[i] = new Rgba(c.R, c.G, c.B);
            }
            return colors;
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>
        /// Label for one viewer legend swatch. Uses one decimal when a band is narrower than 2 units, so adjacent
        /// swatches never show identical ranges (or the quantity's fixed decimals). Always with a decimal point,
        /// like the report and the rest of the plugin's numbers.
        /// </summary>
        public static string ViewerLegendLabel(double lo, double hi, ResultQuantity quantity) =>
            ViewerLegendLabel(lo, hi, QuantityRegistry.Get(quantity));

        public static string ViewerLegendLabel(double lo, double hi, QuantityInfo info)
        {
            string fmt = info.ViewerLegendDecimals >= 0 ? "F" + info.ViewerLegendDecimals
                : hi - lo < 2.0 ? "F1" : "F0";
            return $"{lo.ToString(fmt, Inv)} \u2013 {hi.ToString(fmt, Inv)}{info.ViewerLegendSuffix}";
        }

        // -------------------------------------------------------------------
        // Revit FilledRegion palette: 8 discrete bands low (red) → high (green)
        // -------------------------------------------------------------------

        public static readonly (string Name, byte R, byte G, byte B)[] RevitBandColors =
        {
            ("Band0", 210,   0,   0),   // red         (low)
            ("Band1", 255,  60,   0),   // orange-red
            ("Band2", 255, 150,   0),   // amber
            ("Band3", 255, 210,   0),   // yellow
            ("Band4", 200, 220,   0),   // yellow-green
            ("Band5", 140, 220,  30),   // lime
            ("Band6",  60, 200,  30),   // green
            ("Band7",   0, 160,   0),   // dark green  (high)
        };

        /// <summary>
        /// Prefix of every filled-region type the plugin creates (and whose regions it deletes) in a Revit model. Distinctive
        /// on purpose and compared exactly (case-sensitive), so a user's or another tool's types are never taken for ours.
        /// </summary>
        public const string RegionTypePrefix = "LightCalcs_";

        /// <summary>
        /// Name of the Revit filled-region type of colour band <paramref name="index"/> (0 = lowest), e.g.
        /// "LightCalcs_E_0.5-1.0 lx #2", or with a category "LightCalcs_X_0.45-0.50 (Fair) #4". The index keeps names unique
        /// in narrow ranges.
        /// </summary>
        public static string RegionTypeName(QuantityInfo info, double lo, double hi, int index)
        {
            string fmt = "F" + Math.Max(1, info.Decimals);
            string name = $"{RegionTypePrefix}{info.Key}_{lo.ToString(fmt, Inv)}-{hi.ToString(fmt, Inv)}";
            if (!string.IsNullOrEmpty(info.Unit)) name += " " + info.Unit;
            if (info.HasCategories) name += " (" + info.CategoryNameOf((lo + hi) / 2) + ")";
            return name + " #" + (index + 1).ToString(Inv);
        }

        /// <summary>Whether a filled-region type name belongs to the plugin: it starts with exactly <see cref="RegionTypePrefix"/>.</summary>
        public static bool IsPluginRegionType(string name) =>
            name != null && name.StartsWith(RegionTypePrefix, StringComparison.Ordinal);

        // -------------------------------------------------------------------
        // Values
        // -------------------------------------------------------------------

        /// <summary>
        /// The scalar a receiver contributes to the heatmap: its value at <paramref name="index"/>
        /// (<see cref="CalculationJobOutput.IndexOf"/>), NaN when missing.
        /// </summary>
        public static double GetValue(ReceiverResult r, int index) => r.ValueAt(index);

        /// <summary>The value of <paramref name="quantity"/> at <paramref name="r"/>, a result of <paramref name="output"/>.</summary>
        public static double GetValue(CalculationJobOutput output, ReceiverResult r, ResultQuantity quantity) =>
            r.ValueAt(output.IndexOf(quantity));

        // -------------------------------------------------------------------
        // Viewer (SkiaSharp panel) pipeline
        // -------------------------------------------------------------------

        /// <summary>
        /// Colour range used by the viewer: 2nd–98th percentile of the values,
        /// widened around the midpoint when the spread is too small to be meaningful. A widened range never goes below
        /// the quantity's <see cref="QuantityInfo.MinValue"/> (no negative lux): the window is shifted up instead.
        /// </summary>
        public static (double Min, double Max) ComputeViewerRange(double[] vals, ResultQuantity quantity) =>
            ComputeViewerRange(vals, QuantityRegistry.Get(quantity));

        public static (double Min, double Max) ComputeViewerRange(double[] vals, QuantityInfo info)
        {
            double halfRange = info.HalfSpanWhenFlat;
            // Points without a value (NaN) have no colour and take no part in the range
            var sorted = vals.Where(IsFinite).ToArray();
            if (sorted.Length == 0) return KeepAboveMin(-halfRange, halfRange, info);
            Array.Sort(sorted);
            double min = sorted[Math.Max(0, (int)(sorted.Length * 0.02))];
            double max = sorted[Math.Min(sorted.Length - 1, (int)(sorted.Length * 0.98))];
            if (max - min < info.MinSpan)
            {
                double mid = (min + max) * 0.5;
                return KeepAboveMin(mid - halfRange, mid + halfRange, info);
            }
            return (min, max);
        }

        /// <summary>A padded window moved up (same width) so it does not start below the quantity's lower bound.</summary>
        static (double Min, double Max) KeepAboveMin(double min, double max, QuantityInfo info)
        {
            if (info.MinValue.HasValue && min < info.MinValue.Value)
            {
                max += info.MinValue.Value - min;
                min = info.MinValue.Value;
            }
            return (min, max);
        }

        /// <summary>
        /// Grid spacing the viewer uses for the bitmap: derived from the receiver positions
        /// so it always matches the spacing the results were computed with.
        /// </summary>
        public static double ViewerGridSpacing(List<ReceiverResult> results) => EstimateGridSpacing(results);

        // ── Plan viewer: wall picking ──────────────────────────────────────

        static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        /// <summary>Distance from (px, py) to the segment (ax, ay)–(bx, by); a zero-length segment is a point.</summary>
        public static double DistanceToSegment(double px, double py, double ax, double ay, double bx, double by)
        {
            double dx = bx - ax, dy = by - ay;
            double len2 = dx * dx + dy * dy;
            double t = len2 > 1e-18 ? ((px - ax) * dx + (py - ay) * dy) / len2 : 0.0;
            t = Math.Max(0.0, Math.Min(1.0, t));
            double cx = ax + t * dx - px, cy = ay + t * dy - py;
            return Math.Sqrt(cx * cx + cy * cy);
        }

        /// <summary>
        /// Index of the wall segment nearest to the world point (wx, wy) that lies within
        /// <paramref name="maxDist"/> (world units), or -1 when none does. Ties keep the first segment.
        /// </summary>
        public static int NearestWallSegment(IList<WallSegment2D> segments, double wx, double wy, double maxDist)
        {
            if (segments == null) return -1;
            int best = -1;
            double bestD = maxDist;
            for (int i = 0; i < segments.Count; i++)
            {
                var s = segments[i];
                if (s == null) continue;
                double d = DistanceToSegment(wx, wy, s.Start.X, s.Start.Y, s.End.X, s.End.Y);
                if (d <= bestD && (best < 0 || d < bestD)) { bestD = d; best = i; }
            }
            return best;
        }

        /// <summary>
        /// Place each receiver on a one-pixel-per-cell grid and colour it. A receiver without a value (NaN) leaves
        /// its pixel empty. Returns null when there are no results.
        /// </summary>
        public static HeatmapGrid BuildViewerGrid(
            List<ReceiverResult> results, double[] vals,
            double minVal, double range, double spacing, QuantityInfo info = null)
        {
            if (results.Count == 0) return null;
            if (spacing <= 0) spacing = 1.0;

            double xMin = double.MaxValue, xMax = double.MinValue;
            double yMin = double.MaxValue, yMax = double.MinValue;
            foreach (var r in results)
            {
                if (r.Position.X < xMin) xMin = r.Position.X;
                if (r.Position.X > xMax) xMax = r.Position.X;
                if (r.Position.Y < yMin) yMin = r.Position.Y;
                if (r.Position.Y > yMax) yMax = r.Position.Y;
            }

            int cols = Math.Max(1, (int)Math.Round((xMax - xMin) / spacing) + 1);
            int rows = Math.Max(1, (int)Math.Round((yMax - yMin) / spacing) + 1);

            var grid = new HeatmapGrid
            {
                Cols = cols,
                Rows = rows,
                XMin = xMin,
                YMin = yMin,
                XMax = xMax,
                YMax = yMax,
                Spacing = spacing,
                Pixels = new Rgba[cols * rows],
                Filled = new bool[cols * rows],
                Values = new double[cols * rows]
            };
            for (int i = 0; i < grid.Values.Length; i++) grid.Values[i] = double.NaN;

            for (int i = 0; i < results.Count; i++)
            {
                int col = (int)Math.Round((results[i].Position.X - xMin) / spacing);
                int row = (int)Math.Round((results[i].Position.Y - yMin) / spacing);
                if ((uint)col < (uint)cols && (uint)row < (uint)rows)
                {
                    if (!IsFinite(vals[i])) continue;
                    int idx = row * cols + col;
                    if (grid.Filled[idx]) grid.Collisions++;
                    grid.Filled[idx] = true;
                    grid.Values[idx] = vals[i];
                    grid.Pixels[idx] = SampleGradient((vals[i] - minVal) / range, info);
                }
                else
                {
                    grid.OutOfBounds++;
                }
            }

            return grid;
        }

        // -------------------------------------------------------------------
        // Revit FilledRegion pipeline
        // -------------------------------------------------------------------

        /// <summary>
        /// Decide range, per-receiver bands and merged rectangles for the Revit heatmap.
        /// Returns null when nothing is left to draw after filtering.
        /// </summary>
        public static FilledRegionPlan PlanFilledRegions(
            CalculationJobOutput output,
            ResultQuantity quantity,
            double? threshold)
        {
            QuantityInfo info = QuantityRegistry.Get(quantity);
            int k = output.IndexOf(quantity);
            IEnumerable<ReceiverResult> filtered = output.Results;

            // Hide points below the threshold, compared with the quantity the threshold is for
            if (threshold.HasValue && info.ThresholdQuantity.HasValue)
            {
                int t = output.IndexOf(info.ThresholdQuantity.Value);
                double thr = threshold.Value;
                filtered = filtered.Where(r => r.ValueAt(t) >= thr);
            }

            // Points without a value for this quantity are not drawn
            var results = filtered.Where(r => IsFinite(r.ValueAt(k))).ToList();

            if (results.Count == 0)
                return null;

            double gridSpacingM = EstimateGridSpacing(results);
            double halfM = gridSpacingM * 0.5;

            double[] values = new double[results.Count];
            for (int i = 0; i < results.Count; i++) values[i] = results[i].ValueAt(k);

            // Value range for banding: the drawn values' own min and max (never padded below them, so never below the
            // quantity's lower bound either)
            double minVal = values.Min();
            double maxVal = values.Max();
            int numBands = RevitBandColors.Length;
            if (!(maxVal > minVal)) maxVal = minVal + 1e-6;   // one value everywhere (a single receiver): widened upwards

            // --- Assign each receiver a band index ---
            int[] bandIndex = new int[results.Count];
            for (int i = 0; i < results.Count; i++)
                bandIndex[i] = ValueToBand(values[i], minVal, maxVal, numBands);

            // Stable grid origin for consistent quantisation across all bands
            double originX = results.Min(r => r.Position.X);
            double originY = results.Min(r => r.Position.Y);

            // Build row-strip rectangles then merge vertically to minimise
            // element count while keeping every region a simple rectangle
            // (100% reliable in Revit, unlike complex boundary extraction).
            var strips = BuildRowStrips(results, bandIndex, originX, originY,
                gridSpacingM, halfM, numBands);
            MergeStripsVertically(strips, numBands);

            return new FilledRegionPlan
            {
                Results = results,
                BandIndex = bandIndex,
                MinVal = minVal,
                MaxVal = maxVal,
                GridSpacingM = gridSpacingM,
                NumBands = numBands,
                Quantity = quantity,
                Values = values,
                Strips = strips
            };
        }

        /// <summary>
        /// Band info for the panel legend of <paramref name="quantity"/>: categories in the labels when it has them.
        /// Returns (bandIndex, colorHex, labelText) for each band, highest band first.
        /// </summary>
        public static List<(int Band, string ColorHex, string Label)> GetLegendBands(
            double minVal, double maxVal, QuantityInfo quantity) =>
            quantity.HasCategories
                ? GetCategoryLegendBands(minVal, maxVal, quantity)
                : GetLegendBands(minVal, maxVal, quantity.LegendSuffix, quantity);

        /// <summary>
        /// Get the band info for building a UI legend.
        /// Returns (bandIndex, colorHex, labelText) for each band, highest band first.
        /// </summary>
        public static List<(int Band, string ColorHex, string Label)> GetLegendBands(
            double minVal, double maxVal, string suffix, QuantityInfo info = null)
        {
            int n = RevitBandColors.Length;
            double range = maxVal - minVal;
            double step = n > 0 && range > 0 ? range / n : 0;

            var items = new List<(int, string, string)>(n);
            for (int i = 0; i < n; i++)
            {
                Rgba c = RevitBandColor(info, i);
                string hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
                double lo = minVal + i * step;
                // Last band always extends to maxVal exactly
                double hi = (i == n - 1) ? maxVal : minVal + (i + 1) * step;
                string label = $"{lo.ToString("F1", Inv)} – {hi.ToString("F1", Inv)}{suffix}";
                items.Add((i, hex, label));
            }
            items.Reverse(); // highest band first
            return items;
        }

        /// <summary>
        /// Band info for a quantity with categories: "lo – hi (category of the band's midpoint)".
        /// Returns (bandIndex, colorHex, labelText) for each band, highest band first.
        /// </summary>
        public static List<(int Band, string ColorHex, string Label)> GetCategoryLegendBands(
            double minVal, double maxVal, QuantityInfo quantity)
        {
            int n = RevitBandColors.Length;
            double range = maxVal - minVal;
            double step = n > 0 && range > 0 ? range / n : 0;
            string fmt = "F" + Math.Max(0, quantity.Decimals);

            var items = new List<(int, string, string)>(n);
            for (int i = 0; i < n; i++)
            {
                Rgba c = RevitBandColor(quantity, i);
                string hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
                double lo = minVal + i * step;
                // Last band always extends to maxVal exactly
                double hi = (i == n - 1) ? maxVal : minVal + (i + 1) * step;
                // Category of the band's midpoint value, not of its position in the colour ramp
                string category = quantity.CategoryNameOf((lo + hi) / 2);
                string label = $"{lo.ToString(fmt, Inv)} – {hi.ToString(fmt, Inv)} ({category})";
                items.Add((i, hex, label));
            }
            items.Reverse(); // highest band first
            return items;
        }

        /// <summary>
        /// Build row-strip rectangles: for each grid row, merge consecutive
        /// same-band cells into a single rectangle. Returns strips grouped by band.
        /// Each strip is (x0, y0, x1, y1, z) in metres — ready for CurveLoop.
        /// </summary>
        public static Dictionary<int, List<(double x0, double y0, double x1, double y1, double z)>>
            BuildRowStrips(
                List<ReceiverResult> results,
                int[] bandIndex,
                double originX, double originY,
                double gridSpacingM, double halfM,
                int numBands)
        {
            // Map each receiver to (col, row, band, z)
            var cellMap = new Dictionary<(int col, int row), (int band, double z)>(results.Count);

            for (int i = 0; i < results.Count; i++)
            {
                ReceiverResult r = results[i];
                int col = Quantise(r.Position.X, originX, gridSpacingM);
                int row = Quantise(r.Position.Y, originY, gridSpacingM);
                cellMap[(col, row)] = (bandIndex[i], r.Position.Z);
            }

            // Group cells by row
            var byRow = new SortedDictionary<int, SortedDictionary<int, (int band, double z)>>();
            foreach (var kv in cellMap)
            {
                int row = kv.Key.row;
                int col = kv.Key.col;
                if (!byRow.TryGetValue(row, out var rowCells))
                {
                    rowCells = new SortedDictionary<int, (int band, double z)>();
                    byRow[row] = rowCells;
                }
                rowCells[col] = kv.Value;
            }

            // Scan each row: merge consecutive same-band columns into strips
            var strips = new Dictionary<int, List<(double x0, double y0, double x1, double y1, double z)>>();
            for (int b = 0; b < numBands; b++)
                strips[b] = new List<(double, double, double, double, double)>();

            foreach (var rowKv in byRow)
            {
                int row = rowKv.Key;
                double yCenter = originY + row * gridSpacingM;
                double y0 = yCenter - halfM;
                double y1 = yCenter + halfM;

                var cols = rowKv.Value;
                int runBand = -1;
                int runStartCol = 0;
                int runEndCol = 0;
                double runZ = 0;
                bool inRun = false;

                foreach (var colKv in cols)
                {
                    int col = colKv.Key;
                    int band = colKv.Value.band;
                    double z = colKv.Value.z;

                    if (inRun && band == runBand && col == runEndCol + 1)
                    {
                        // Extend current run
                        runEndCol = col;
                    }
                    else
                    {
                        // Flush previous run
                        if (inRun)
                        {
                            double x0 = originX + runStartCol * gridSpacingM - halfM;
                            double x1 = originX + runEndCol * gridSpacingM + halfM;
                            strips[runBand].Add((x0, y0, x1, y1, runZ));
                        }

                        // Start new run
                        runBand = band;
                        runStartCol = col;
                        runEndCol = col;
                        runZ = z;
                        inRun = true;
                    }
                }

                // Flush final run
                if (inRun)
                {
                    double x0 = originX + runStartCol * gridSpacingM - halfM;
                    double x1 = originX + runEndCol * gridSpacingM + halfM;
                    strips[runBand].Add((x0, y0, x1, y1, runZ));
                }
            }

            return strips;
        }

        /// <summary>
        /// Second pass over row-strips: merge vertically adjacent strips that share
        /// the same x0 and x1 into taller rectangles. Reduces element count
        /// roughly 5–10× compared to row-strips alone while keeping all regions
        /// as simple rectangles (no complex boundary extraction).
        /// </summary>
        public static void MergeStripsVertically(
            Dictionary<int, List<(double x0, double y0, double x1, double y1, double z)>> strips,
            int numBands)
        {
            const double eps = 1e-6;

            for (int b = 0; b < numBands; b++)
            {
                if (!strips.ContainsKey(b) || strips[b].Count <= 1) continue;

                // Sort by x0, x1, then y0 so vertically stackable strips are adjacent
                strips[b].Sort((a, c) =>
                {
                    int cmpX0 = a.x0.CompareTo(c.x0);
                    if (cmpX0 != 0) return cmpX0;
                    int cmpX1 = a.x1.CompareTo(c.x1);
                    if (cmpX1 != 0) return cmpX1;
                    return a.y0.CompareTo(c.y0);
                });

                var merged = new List<(double x0, double y0, double x1, double y1, double z)>();
                var list = strips[b];

                var cur = list[0];
                for (int i = 1; i < list.Count; i++)
                {
                    var next = list[i];

                    // Same column span and vertically touching?
                    if (Math.Abs(cur.x0 - next.x0) < eps &&
                        Math.Abs(cur.x1 - next.x1) < eps &&
                        Math.Abs(cur.y1 - next.y0) < eps)
                    {
                        // Extend current strip downward (merge)
                        cur = (cur.x0, cur.y0, cur.x1, next.y1, cur.z);
                    }
                    else
                    {
                        merged.Add(cur);
                        cur = next;
                    }
                }
                merged.Add(cur);

                strips[b] = merged;
            }
        }

        // -------------------------------------------------------------------
        // Report figures: smooth bitmap, contour lines
        // -------------------------------------------------------------------

        /// <summary>
        /// The heatmap bitmap scaled to <paramref name="width"/> × <paramref name="height"/> pixels over the grid's world
        /// rectangle with bilinear filtering (what the viewer's SKFilterQuality.Medium does on screen), interpolating
        /// premultiplied colours so cells next to empty ones fade out instead of darkening. Row 0 is the top (largest Y).
        /// Colours are returned unpremultiplied.
        /// </summary>
        public static Rgba[] ResampleBilinear(HeatmapGrid grid, int width, int height)
        {
            var px = new Rgba[width * height];
            if (grid == null || width <= 0 || height <= 0) return px;
            for (int y = 0; y < height; y++)
            {
                // Texel coordinates: cell centres at integer positions, row 0 = lowest Y
                double v = (height - y - 0.5) / height * grid.Rows - 0.5;
                for (int x = 0; x < width; x++)
                {
                    double u = (x + 0.5) / width * grid.Cols - 0.5;
                    int c0 = (int)Math.Floor(u), r0 = (int)Math.Floor(v);
                    double fu = u - c0, fv = v - r0;
                    double a = 0, r = 0, g = 0, b = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        int c = c0 + (k & 1), rr = r0 + (k >> 1);
                        double w = ((k & 1) == 1 ? fu : 1 - fu) * ((k >> 1) == 1 ? fv : 1 - fv);
                        if (w <= 0) continue;
                        // Clamp to the edge like the GPU sampler does
                        c = c < 0 ? 0 : c >= grid.Cols ? grid.Cols - 1 : c;
                        rr = rr < 0 ? 0 : rr >= grid.Rows ? grid.Rows - 1 : rr;
                        int idx = rr * grid.Cols + c;
                        if (!grid.Filled[idx]) continue;
                        Rgba p = grid.Pixels[idx];
                        double pa = p.A / 255.0 * w;
                        a += pa; r += p.R * pa; g += p.G * pa; b += p.B * pa;
                    }
                    if (a <= 1e-6) continue;
                    px[y * width + x] = new Rgba(
                        (byte)Math.Min(255, Math.Round(r / a)), (byte)Math.Min(255, Math.Round(g / a)),
                        (byte)Math.Min(255, Math.Round(b / a)), (byte)Math.Min(255, Math.Round(a * 255)));
                }
            }
            return px;
        }

        /// <summary>
        /// A copy of <paramref name="grid"/> that keeps only the cells for which <paramref name="keep"/> (row-major cell
        /// index) is true; the others are empty. Used to draw and contour each room on its own, so colours and contour
        /// lines do not blend across the walls between rooms.
        /// </summary>
        public static HeatmapGrid MaskGrid(HeatmapGrid grid, Func<int, bool> keep)
        {
            var m = new HeatmapGrid
            {
                Cols = grid.Cols, Rows = grid.Rows, XMin = grid.XMin, YMin = grid.YMin, XMax = grid.XMax, YMax = grid.YMax,
                Spacing = grid.Spacing,
                Pixels = new Rgba[grid.Pixels.Length],
                Filled = new bool[grid.Filled.Length],
                Values = new double[grid.Filled.Length]
            };
            for (int i = 0; i < m.Filled.Length; i++)
            {
                bool k = grid.Filled[i] && keep(i);
                m.Filled[i] = k;
                m.Pixels[i] = k ? grid.Pixels[i] : default(Rgba);
                m.Values[i] = k && grid.Values != null ? grid.Values[i] : double.NaN;
            }
            return m;
        }

        /// <summary>The grid with <paramref name="cells"/> empty cells added on every side (room to grow into).</summary>
        public static HeatmapGrid Pad(HeatmapGrid grid, int cells)
        {
            int cols = grid.Cols + 2 * cells, rows = grid.Rows + 2 * cells;
            var g = new HeatmapGrid
            {
                Cols = cols, Rows = rows, Spacing = grid.Spacing,
                XMin = grid.XMin - cells * grid.Spacing, YMin = grid.YMin - cells * grid.Spacing,
                XMax = grid.XMax + cells * grid.Spacing, YMax = grid.YMax + cells * grid.Spacing,
                Pixels = new Rgba[cols * rows], Filled = new bool[cols * rows], Values = new double[cols * rows],
                Collisions = grid.Collisions, OutOfBounds = grid.OutOfBounds
            };
            for (int i = 0; i < g.Values.Length; i++) g.Values[i] = double.NaN;
            for (int r = 0; r < grid.Rows; r++)
                for (int c = 0; c < grid.Cols; c++)
                {
                    int from = r * grid.Cols + c, to = (r + cells) * cols + c + cells;
                    g.Pixels[to] = grid.Pixels[from];
                    g.Filled[to] = grid.Filled[from];
                    g.Values[to] = grid.Values != null ? grid.Values[from] : double.NaN;
                }
            return g;
        }

        /// <summary>
        /// Grows the filled cells outward by <paramref name="steps"/> cells: each empty cell next to filled ones takes
        /// their average colour. Clipped to a room outline afterwards, the colours then reach the walls instead of
        /// fading out in the half cell between the last receiver and the wall. Values are not extended.
        /// </summary>
        public static HeatmapGrid Dilate(HeatmapGrid grid, int steps)
        {
            var g = MaskGrid(grid, i => true);
            for (int step = 0; step < steps; step++)
            {
                var filled = (bool[])g.Filled.Clone();
                var pixels = (Rgba[])g.Pixels.Clone();
                for (int r = 0; r < g.Rows; r++)
                    for (int c = 0; c < g.Cols; c++)
                    {
                        int idx = r * g.Cols + c;
                        if (g.Filled[idx]) continue;
                        int n = 0, sr = 0, sg = 0, sb = 0, sa = 0;
                        for (int dr = -1; dr <= 1; dr++)
                            for (int dc = -1; dc <= 1; dc++)
                            {
                                int rr = r + dr, cc = c + dc;
                                if ((dr == 0 && dc == 0) || rr < 0 || cc < 0 || rr >= g.Rows || cc >= g.Cols) continue;
                                int j = rr * g.Cols + cc;
                                if (!g.Filled[j]) continue;
                                Rgba p = g.Pixels[j];
                                n++; sr += p.R; sg += p.G; sb += p.B; sa = Math.Max(sa, p.A);
                            }
                        if (n == 0) continue;
                        filled[idx] = true;
                        pixels[idx] = new Rgba((byte)(sr / n), (byte)(sg / n), (byte)(sb / n), (byte)sa);
                    }
                g.Filled = filled;
                g.Pixels = pixels;
            }
            return g;
        }

        /// <summary>
        /// Contour levels for a value range: for illuminance DIALux evo's (<see cref="StandardIsolines"/>); for another quantity its
        /// fixed levels inside the range, otherwise (no fixed levels, or none of them inside the range, or a range that goes far
        /// beyond them) round
        /// steps (1, 2, 3, 5, 10 ... units) giving three to seven lines. Levels below the quantity's
        /// <see cref="QuantityInfo.MinValue"/> are never drawn.
        /// </summary>
        public static List<double> ContourLevels(double min, double max, ResultQuantity quantity) =>
            ContourLevels(min, max, QuantityRegistry.Get(quantity));

        public static List<double> ContourLevels(double min, double max, QuantityInfo info)
        {
            var levels = new List<double>();
            if (info.MinValue.HasValue && min < info.MinValue.Value) min = info.MinValue.Value;
            if (!(max > min)) return levels;
            if (info.HasStandardIsolines) return StandardIsolines.Levels(min, max);
            if (info.FixedContourLevels != null && max <= 4 * info.FixedContourLevels.Last())
            {
                foreach (double l in info.FixedContourLevels)
                    if (l > min && l < max) levels.Add(l);
                if (levels.Count > 0) return levels;
            }
            double[] steps = { 0.5, 1, 2, 3, 5, 10, 20, 50, 100, 200, 500, 1000 };
            double step = steps[steps.Length - 1];
            foreach (double st in steps)
            {
                int n = (int)Math.Floor(max / st) - (int)Math.Ceiling(min / st) + 1;
                if (n <= 7) { step = st; break; }
            }
            for (double l = Math.Ceiling(min / step) * step; l < max - 1e-9; l += step)
                if (l > min + 1e-9) levels.Add(Math.Round(l, 6));
            return levels;
        }

        /// <summary>
        /// Contour lines of <see cref="HeatmapGrid.Values"/> at <paramref name="level"/> by marching squares over the
        /// cells whose four corner receivers exist (no line crosses a gap in the grid). Segments are joined into
        /// polylines in world coordinates (metres); closed contours repeat their first point at the end.
        /// </summary>
        public static List<List<Vec2>> Contour(HeatmapGrid grid, double level)
        {
            var segments = new List<(Vec2 A, Vec2 B)>();
            if (grid?.Values == null) return new List<List<Vec2>>();
            int cols = grid.Cols, rows = grid.Rows;
            double sp = grid.Spacing;
            Vec2 P(int c, int r) => new Vec2(grid.XMin + c * sp, grid.YMin + r * sp);
            Vec2 Lerp(int c0, int r0, double v0, int c1, int r1, double v1)
            {
                double t = Math.Abs(v1 - v0) < 1e-12 ? 0.5 : (level - v0) / (v1 - v0);
                t = t < 0 ? 0 : t > 1 ? 1 : t;
                Vec2 a = P(c0, r0), b = P(c1, r1);
                return new Vec2(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
            }

            for (int r = 0; r + 1 < rows; r++)
            {
                for (int c = 0; c + 1 < cols; c++)
                {
                    double v00 = grid.Values[r * cols + c], v10 = grid.Values[r * cols + c + 1];
                    double v11 = grid.Values[(r + 1) * cols + c + 1], v01 = grid.Values[(r + 1) * cols + c];
                    if (double.IsNaN(v00) || double.IsNaN(v10) || double.IsNaN(v11) || double.IsNaN(v01)) continue;
                    int code = (v00 >= level ? 1 : 0) | (v10 >= level ? 2 : 0) | (v11 >= level ? 4 : 0) | (v01 >= level ? 8 : 0);
                    if (code == 0 || code == 15) continue;
                    // Edge crossings: bottom (00-10), right (10-11), top (01-11), left (00-01)
                    Vec2 bottom = Lerp(c, r, v00, c + 1, r, v10);
                    Vec2 right = Lerp(c + 1, r, v10, c + 1, r + 1, v11);
                    Vec2 top = Lerp(c, r + 1, v01, c + 1, r + 1, v11);
                    Vec2 left = Lerp(c, r, v00, c, r + 1, v01);
                    bool centreHigh = (v00 + v10 + v11 + v01) * 0.25 >= level;
                    switch (code)
                    {
                        case 1: case 14: segments.Add((left, bottom)); break;
                        case 2: case 13: segments.Add((bottom, right)); break;
                        case 3: case 12: segments.Add((left, right)); break;
                        case 4: case 11: segments.Add((right, top)); break;
                        case 6: case 9: segments.Add((bottom, top)); break;
                        case 7: case 8: segments.Add((left, top)); break;
                        case 5:   // 00 and 11 high
                            if (centreHigh) { segments.Add((left, top)); segments.Add((bottom, right)); }
                            else { segments.Add((left, bottom)); segments.Add((right, top)); }
                            break;
                        case 10:  // 10 and 01 high
                            if (centreHigh) { segments.Add((left, bottom)); segments.Add((right, top)); }
                            else { segments.Add((left, top)); segments.Add((bottom, right)); }
                            break;
                    }
                }
            }
            return JoinSegments(segments, sp * 1e-6);
        }

        /// <summary>Joins segments that share end points (within <paramref name="tol"/>) into polylines.</summary>
        public static List<List<Vec2>> JoinSegments(List<(Vec2 A, Vec2 B)> segments, double tol)
        {
            double q = tol > 0 ? 1.0 / tol : 1e6;
            (long, long) Key(Vec2 p) => ((long)Math.Round(p.X * q), (long)Math.Round(p.Y * q));
            var ends = new Dictionary<(long, long), List<int>>();
            for (int i = 0; i < segments.Count; i++)
            {
                foreach (Vec2 p in new[] { segments[i].A, segments[i].B })
                {
                    var k = Key(p);
                    if (!ends.TryGetValue(k, out List<int> l)) ends[k] = l = new List<int>();
                    l.Add(i);
                }
            }
            var used = new bool[segments.Count];
            var lines = new List<List<Vec2>>();
            for (int i = 0; i < segments.Count; i++)
            {
                if (used[i]) continue;
                used[i] = true;
                var line = new LinkedList<Vec2>();
                line.AddLast(segments[i].A);
                line.AddLast(segments[i].B);
                // Grow at the end, then at the start
                for (int pass = 0; pass < 2; pass++)
                {
                    while (true)
                    {
                        Vec2 tip = pass == 0 ? line.Last.Value : line.First.Value;
                        int next = -1;
                        foreach (int j in ends[Key(tip)])
                            if (!used[j]) { next = j; break; }
                        if (next < 0) break;
                        used[next] = true;
                        Vec2 other = Key(segments[next].A).Equals(Key(tip)) ? segments[next].B : segments[next].A;
                        if (pass == 0) line.AddLast(other); else line.AddFirst(other);
                    }
                }
                lines.Add(line.ToList());
            }
            return lines;
        }

        // -------------------------------------------------------------------
        // Misc utilities
        // -------------------------------------------------------------------

        public static int ValueToBand(double value, double minVal, double maxVal, int numBands)
        {
            if (maxVal <= minVal) return 0;
            double t = Math.Max(0.0, Math.Min(1.0, (value - minVal) / (maxVal - minVal)));
            int band = (int)(t * numBands);
            return Math.Min(band, numBands - 1);
        }

        public static int Quantise(double value, double origin, double spacing)
            => (int)Math.Round((value - origin) / spacing);

        public static double EstimateGridSpacing(List<ReceiverResult> results)
        {
            if (results.Count < 2) return 1.0;

            var sorted = results
                .OrderBy(r => r.Position.X)
                .ThenBy(r => r.Position.Y)
                .ToList();

            double minDelta = double.MaxValue;
            int limit = Math.Min(sorted.Count, 500);

            for (int i = 1; i < limit; i++)
            {
                double dx = Math.Abs(sorted[i].Position.X - sorted[i - 1].Position.X);
                double dy = Math.Abs(sorted[i].Position.Y - sorted[i - 1].Position.Y);
                double d = Math.Max(dx, dy);
                if (d > 1e-4 && d < minDelta)
                    minDelta = d;
            }

            return minDelta < double.MaxValue ? minDelta : 1.0;
        }
    }
}
