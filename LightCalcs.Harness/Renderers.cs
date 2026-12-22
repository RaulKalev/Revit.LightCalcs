using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Report;
using LightCalcs.Visualization;

namespace LightCalcs.Harness
{
    /// <summary>World (metres, Y up) → screen (pixels, Y down), same convention as the viewer.</summary>
    public class ViewTransform
    {
        public double Zoom, PanX, PanY;

        public (double X, double Y) ToScreen(double x, double y) => (x * Zoom + PanX, -y * Zoom + PanY);

        /// <summary>Port of PlanViewerControl.FitView (64 px padding).</summary>
        public static ViewTransform Fit(IEnumerable<(double x, double y)> points,
            double left, double top, double width, double height)
        {
            var pts = points.ToList();
            var v = new ViewTransform();
            if (pts.Count == 0)
            {
                v.Zoom = 50; v.PanX = left + width / 2; v.PanY = top + height / 2;
                return v;
            }
            double xMin = pts.Min(p => p.x), xMax = pts.Max(p => p.x);
            double yMin = pts.Min(p => p.y), yMax = pts.Max(p => p.y);
            double bw = Math.Max(xMax - xMin, 0.1), bh = Math.Max(yMax - yMin, 0.1);
            const double pad = 64;
            v.Zoom = Math.Max(1, Math.Min((width - 2 * pad) / bw, (height - 2 * pad) / bh));
            double cx = (xMin + xMax) * 0.5, cy = (yMin + yMax) * 0.5;
            v.PanX = left + width * 0.5 - cx * v.Zoom;
            v.PanY = top + height * 0.5 + cy * v.Zoom;
            return v;
        }
    }

    /// <summary>
    /// Draws what the in-panel viewer (PlanViewerControl) shows, using the same
    /// HeatmapMath range / grid / gradient code and the viewer's colours and layout.
    /// </summary>
    public static class ViewerImage
    {
        static readonly Rgba BgColor     = new Rgba(0x1F, 0x1F, 0x1F);
        static readonly Rgba WallColor   = new Rgba(0xAA, 0xBB, 0xCC);
        static readonly Rgba LuminaireFill = new Rgba(0x40, 0x90, 0xFF, 200);
        static readonly Rgba LuminaireRing = new Rgba(0x80, 0xB8, 0xFF);
        static readonly Rgba DirColor    = new Rgba(0xFF, 0xFF, 0x60, 200);
        static readonly Rgba LegendBg    = new Rgba(0x18, 0x18, 0x18, 0xCC);
        static readonly Rgba TextBright  = new Rgba(0xEE, 0xEE, 0xEE);
        static readonly Rgba TextDim     = new Rgba(0xAA, 0xAA, 0xAA);
        static readonly Rgba NoticeColor = new Rgba(0xFF, 0xB0, 0x40);

        /// <summary>
        /// The legend header as the plugin viewer draws it: synthetic test data on as many lines as its notice needs
        /// ("SYNTHETIC TEST DATA" / "NOT A LIGHTING RESULT"), any other quantity on one line.
        /// </summary>
        public static string[] LegendTitleLines(QuantityInfo info) =>
            info.IsSyntheticTestData
                ? info.LegendTitle.Split(new[] { " – " }, StringSplitOptions.RemoveEmptyEntries)
                : new[] { info.LegendTitle };

        /// <summary>The notice printed across the top of every image of <paramref name="mode"/>; null for real results.</summary>
        public static string Notice(ResultQuantity mode) =>
            QuantityRegistry.Get(mode).IsSyntheticTestData ? QuantityRegistry.SyntheticTestLabel : null;

        public const int Width = 1000, Height = 720;

        public static void Render(CalculationJobInput input, CalculationJobOutput output,
            ResultQuantity mode, double gridSpacing, string title, string path)
        {
            var results = output.Results;
            double[] vals = output.ValuesOf(mode);
            var (minVal, maxVal) = HeatmapMath.ComputeViewerRange(vals, mode);
            HeatmapGrid grid = HeatmapMath.BuildViewerGrid(results, vals, minVal, maxVal - minVal, gridSpacing);

            var img = new Raster(Width, Height, BgColor);
            var view = ViewTransform.Fit(ContentPoints(input, output), 0, 0, Width, Height);

            // Heatmap: bilinear sampling of the one-pixel-per-cell bitmap, like
            // SKFilterQuality.Medium does when the viewer scales it into worldRect.
            if (grid != null)
            {
                var (sx0, sy1) = view.ToScreen(grid.WorldLeft, grid.WorldBottom);
                var (sx1, sy0) = view.ToScreen(grid.WorldRight, grid.WorldTop);
                double texW = (grid.WorldRight - grid.WorldLeft) / grid.Cols;
                double texH = (grid.WorldTop - grid.WorldBottom) / grid.Rows;
                for (int py = Math.Max(0, (int)sy0); py < Math.Min(Height, (int)Math.Ceiling(sy1)); py++)
                {
                    for (int px = Math.Max(0, (int)sx0); px < Math.Min(Width, (int)Math.Ceiling(sx1)); px++)
                    {
                        double wx = (px + 0.5 - view.PanX) / view.Zoom;
                        double wy = -(py + 0.5 - view.PanY) / view.Zoom;
                        double u = (wx - grid.WorldLeft) / texW - 0.5;
                        double v = (wy - grid.WorldBottom) / texH - 0.5;
                        if (u < -0.5 || v < -0.5 || u > grid.Cols - 0.5 || v > grid.Rows - 0.5) continue;
                        img.Blend(px, py, SampleBilinear(grid, u, v));
                    }
                }
            }

            // Walls: 2 px strokes
            foreach (var w in input.Walls)
            {
                var (ax, ay) = view.ToScreen(w.Start.X, w.Start.Y);
                var (bx, by) = view.ToScreen(w.End.X, w.End.Y);
                img.Line(ax, ay, bx, by, WallColor, 2);
            }

            // Luminaires: circle + aim indicator for horizontal facing
            double radiusPx = Math.Max(0.25 * view.Zoom, 8);
            foreach (var s in input.Sources)
            {
                var (cx, cy) = view.ToScreen(s.Position.X, s.Position.Y);
                double dx = s.FacingDirection.X, dy = s.FacingDirection.Y;
                double hLen = Math.Sqrt(dx * dx + dy * dy);
                if (hLen > 0.15)
                {
                    double k = radiusPx * 2.5 / hLen;
                    img.Line(cx, cy, cx + dx * k, cy - dy * k, DirColor, 1.5);
                }
                img.FillCircle(cx, cy, radiusPx, LuminaireFill);
                img.StrokeCircle(cx, cy, radiusPx, LuminaireRing, 1.5);
            }

            DrawLegend(img, mode, minVal, maxVal);
            DrawScaleBar(img, view);

            img.Text(10, 10, title, TextBright, 2);
            img.Text(10, 30, $"VIEWER  MODE {mode}  RANGE {Fmt(minVal, mode)} TO {Fmt(maxVal, mode)}  " +
                             $"(P2-P98)  {results.Count} POINTS", TextDim);
            if (Notice(mode) != null) img.Text(10, 44, Notice(mode), NoticeColor);
            img.SavePng(path);
        }

        static Rgba SampleBilinear(HeatmapGrid g, double u, double v)
        {
            int x0 = (int)Math.Floor(u), y0 = (int)Math.Floor(v);
            double fx = u - x0, fy = v - y0;
            double r = 0, gg = 0, b = 0, a = 0;
            void Acc(int x, int y, double w)
            {
                x = Math.Max(0, Math.Min(g.Cols - 1, x));
                y = Math.Max(0, Math.Min(g.Rows - 1, y));
                int i = y * g.Cols + x;
                if (!g.Filled[i]) return;               // transparent texel
                Rgba c = g.Pixels[i];
                double aa = c.A / 255.0 * w;             // premultiplied accumulate
                r += c.R * aa; gg += c.G * aa; b += c.B * aa; a += aa;
            }
            Acc(x0, y0, (1 - fx) * (1 - fy));
            Acc(x0 + 1, y0, fx * (1 - fy));
            Acc(x0, y0 + 1, (1 - fx) * fy);
            Acc(x0 + 1, y0 + 1, fx * fy);
            if (a <= 1e-9) return new Rgba(0, 0, 0, 0);
            return new Rgba((byte)Math.Round(r / a), (byte)Math.Round(gg / a), (byte)Math.Round(b / a),
                            (byte)Math.Round(Math.Min(1, a) * 255));
        }

        /// <summary>Port of PlanViewerControl.DrawLegend (8 swatches, max at top).</summary>
        static void DrawLegend(Raster img, ResultQuantity mode, double minVal, double maxVal)
        {
            Rgba[] colors = HeatmapMath.ViewerLegendColors();
            QuantityInfo info = QuantityRegistry.Get(mode);
            string[] title = LegendTitleLines(info);   // the raster font prints it in capitals

            const int swW = 16, swH = 18, gap = 2, pad = 8, panelW = 130;
            int ox = Width - panelW - 6 - pad, oy = 54;
            int titleH = 12 * title.Length;
            int totalH = (swH + gap) * colors.Length + pad + 2 + titleH;
            img.FillRect(ox - pad, oy - pad, ox + panelW + pad, oy + totalH, LegendBg);
            for (int li = 0; li < title.Length; li++)
                img.Text(ox, oy - 2 + 12 * li, title[li], info.IsSyntheticTestData ? NoticeColor : TextDim);

            int rowStart = oy + titleH;
            for (int i = colors.Length - 1; i >= 0; i--)
            {
                int row = colors.Length - 1 - i;
                int sy = rowStart + row * (swH + gap);
                img.FillRect(ox, sy, ox + swW, sy + swH, colors[i]);
                double lo = minVal + (maxVal - minVal) * i / colors.Length;
                double hi = minVal + (maxVal - minVal) * (i + 1) / colors.Length;
                string label = HeatmapMath.ViewerLegendLabel(lo, hi, info);
                img.Text(ox + swW + 6, sy + 5, label, TextBright);
            }
        }

        static void DrawScaleBar(Raster img, ViewTransform view)
        {
            double[] nice = { 0.5, 1, 2, 5, 10, 20, 50, 100 };
            double metres = nice.FirstOrDefault(m => m * view.Zoom >= 80);
            if (metres == 0) metres = nice.Last();
            double px = metres * view.Zoom;
            int x0 = 20, y0 = Height - 24;
            img.Line(x0, y0, x0 + px, y0, TextDim, 2);
            img.Line(x0, y0 - 5, x0, y0 + 5, TextDim, 2);
            img.Line(x0 + px, y0 - 5, x0 + px, y0 + 5, TextDim, 2);
            img.Text(x0, y0 - 16, $"{metres:0.#} M", TextDim);
        }

        internal static IEnumerable<(double x, double y)> ContentPoints(CalculationJobInput input, CalculationJobOutput output)
        {
            foreach (var w in input.Walls) { yield return (w.Start.X, w.Start.Y); yield return (w.End.X, w.End.Y); }
            foreach (var s in input.Sources) yield return (s.Position.X, s.Position.Y);
            foreach (var r in output.Results) yield return (r.Position.X, r.Position.Y);
        }

        internal static string Fmt(double v, ResultQuantity mode) =>
            v.ToString("F" + Math.Max(1, QuantityRegistry.Get(mode).Decimals));
    }

    /// <summary>
    /// Draws what FilledRegionRenderer puts into the Revit plan view: one solid
    /// rectangle per merged strip, coloured by band, plus the panel legend.
    /// </summary>
    public static class RevitImage
    {
        static readonly Rgba Paper = new Rgba(0xFF, 0xFF, 0xFF);
        static readonly Rgba Ink   = new Rgba(0x20, 0x20, 0x20);
        static readonly Rgba Dim   = new Rgba(0x60, 0x60, 0x60);
        static readonly Rgba Alert = new Rgba(0xC0, 0x30, 0x00);

        public const int Width = 1000, Height = 720;

        /// <summary>Fills what is inside an odd number of <paramref name="loops"/>, pixel by pixel.</summary>
        static void FillLoops(Raster img, ViewTransform view, List<List<Vec2>> loops, Rgba c)
        {
            var s = loops.Select(l => l.Select(v => view.ToScreen(v.X, v.Y)).ToList()).ToList();
            int x0 = (int)s.Min(l => l.Min(p => p.X)), x1 = (int)s.Max(l => l.Max(p => p.X)), y0 = (int)s.Min(l => l.Min(p => p.Y)), y1 = (int)s.Max(l => l.Max(p => p.Y));
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    bool inside = false;
                    foreach (var l in s)
                        for (int i = 0, j = l.Count - 1; i < l.Count; j = i++)
                            if (l[i].Y > y + 0.5 != l[j].Y > y + 0.5 && x + 0.5 < l[i].X + (y + 0.5 - l[i].Y) / (l[j].Y - l[i].Y) * (l[j].X - l[i].X)) inside = !inside;
                    if (inside) img.FillRect(x, y, x + 1, y + 1, c);
                }
        }

        /// <summary>With <paramref name="zones"/> on top; without a heatmap when <paramref name="mode"/> is null ("Draw zones only").</summary>
        public static ZoneDrawingPlan Render(CalculationJobInput input, CalculationJobOutput output,
            ResultQuantity? shown, double? minValueThreshold, string title, string path, List<FigureZone> zones, ReportLanguage language)
        {
            ResultQuantity mode = shown ?? output.Quantities[0];
            // The legend lives in the plugin panel, not in the Revit view, so keep it off the plot.
            const int legendW = 230;
            var img = new Raster(Width, Height, Paper);
            var view = ViewTransform.Fit(ViewerImage.ContentPoints(input, output), 0, 0, Width - legendW, Height);
            FilledRegionPlan plan = shown == null ? null : HeatmapMath.PlanFilledRegions(output, mode, minValueThreshold);

            int regions = 0;
            if (plan != null)
            {
                foreach (var kv in plan.Strips)
                {
                    var (_, r, g, b) = HeatmapMath.RevitBandColors[kv.Key];
                    foreach (var (x0, y0, x1, y1, _) in kv.Value)
                    {
                        var (ax, ay) = view.ToScreen(x0, y1);
                        var (bx, by) = view.ToScreen(x1, y0);
                        img.FillRect(ax, ay, bx, by, new Rgba(r, g, b));
                        regions++;
                    }
                }
            }

            foreach (var w in input.Walls)
            {
                var (ax, ay) = view.ToScreen(w.Start.X, w.Start.Y);
                var (bx, by) = view.ToScreen(w.End.X, w.End.Y);
                img.Line(ax, ay, bx, by, Ink, 2);
            }
            foreach (var s in input.Sources)
            {
                var (cx, cy) = view.ToScreen(s.Position.X, s.Position.Y);
                img.StrokeCircle(cx, cy, 6, Ink, 2);
                img.Line(cx - 4, cy, cx + 4, cy, Ink, 1);
                img.Line(cx, cy - 4, cx, cy + 4, Ink, 1);
            }

            // The zones, at the scale where the plan's labels are as wide as this image's letters
            double scale = (Raster.GlyphW + 1) / (view.Zoom * ZoneDrawing.CharWidth * ZoneDrawing.TextMm / 1000);
            ZoneDrawingPlan zonePlan = ZoneDrawing.Plan(zones, scale, new ReportText(language), input.Sources.Select(s => new Vec2(s.Position.X, s.Position.Y)), null, plan != null);
            foreach (List<List<Vec2>> h in zonePlan.Halos) FillLoops(img, view, h, Paper);
            foreach (ZoneLine l in zonePlan.Lines)
            {
                var (ax, ay) = view.ToScreen(l.A.X, l.A.Y);
                var (bx, by) = view.ToScreen(l.B.X, l.B.Y);
                double len = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay)), step = l.IsCentre ? 12 : len;
                for (double d = 0; d < len; d += step)
                {
                    double a = d / len, b = Math.Min(1, (d + (l.IsCentre ? 8 : len)) / len);
                    img.Line(ax + (bx - ax) * a, ay + (by - ay) * a, ax + (bx - ax) * b, ay + (by - ay) * b, ZoneDrawing.Ink(l.Outcome), l.IsCentre ? 1.5 : 3);
                }
            }
            foreach (ZoneRing r in zonePlan.Rings)
            {
                var (cx, cy) = view.ToScreen(r.Center.X, r.Center.Y);
                img.StrokeCircle(cx, cy, r.Radius * view.Zoom, ZoneDrawing.Ink(r.Outcome), 3);
            }
            foreach (ZoneFill f in zonePlan.Fills)
                foreach (List<Vec2> q in f.Squares)
                {
                    var (ax, ay) = view.ToScreen(q[0].X, q[2].Y);
                    var (bx, by) = view.ToScreen(q[2].X, q[0].Y);
                    img.FillRect(ax, ay, bx, by, ZoneDrawing.Ink(f.Outcome));
                }
            foreach (ZoneLabel l in zonePlan.Labels)
            {
                var (ax, ay) = view.ToScreen(l.Left, l.Bottom + l.Height);
                var (bx, by) = view.ToScreen(l.Left + l.Width, l.Bottom);
                img.FillRect(ax, ay, bx, by, Paper);
                img.Text(ax + 1, (ay + by - Raster.GlyphH) / 2, l.Text, ZoneDrawing.Ink(l.Outcome));
            }

            if (plan != null)
            {
                // The plugin panel's legend for this quantity (FilledRegionRenderer.GetLegendBands), under its title
                var legend = HeatmapMath.GetLegendBands(plan.MinVal, plan.MaxVal, QuantityRegistry.Get(mode));
                string[] header = ViewerImage.LegendTitleLines(QuantityRegistry.Get(mode));
                int ox = Width - legendW + 20, oy = 60 + 12 * header.Length;
                img.FillRect(ox - 8, 52, Width - 6, oy + legend.Count * 20 + 4, new Rgba(0xF4, 0xF4, 0xF4));
                for (int li = 0; li < header.Length; li++)
                    img.Text(ox, 58 + 12 * li, header[li], QuantityRegistry.Get(mode).IsSyntheticTestData ? Alert : Ink);
                for (int i = 0; i < legend.Count; i++)
                {
                    var (band, hex, label) = legend[i];
                    var (_, r, g, b) = HeatmapMath.RevitBandColors[band];
                    img.FillRect(ox, oy + i * 20, ox + 16, oy + i * 20 + 16, new Rgba(r, g, b));
                    img.Text(ox + 22, oy + i * 20 + 5, label, Ink);
                }
            }

            img.Text(10, 10, title, Ink, 2);
            img.Text(10, 30, shown == null ? $"REVIT ZONES ONLY  {zones.Count} ZONES" : plan == null
                ? $"REVIT FILLED REGIONS  MODE {mode}  NOTHING TO DRAW"
                : $"REVIT FILLED REGIONS  MODE {mode}  RANGE {ViewerImage.Fmt(plan.MinVal, mode)} TO " +
                  $"{ViewerImage.Fmt(plan.MaxVal, mode)} (MIN-MAX)  {regions} REGIONS", Dim);
            if (ViewerImage.Notice(mode) != null) img.Text(10, 44, ViewerImage.Notice(mode), Alert);
            img.SavePng(path);
            return zonePlan;
        }
    }
}
