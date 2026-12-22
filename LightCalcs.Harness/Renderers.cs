using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Report;
using LightCalcs.Report.Pdf;
using SkiaSharp;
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
    /// Draws what the plan viewer (PlanViewerControl) shows with the same painter: isolines, false colours or a value chart, and the
    /// colour scale under it.
    /// </summary>
    public static class ViewerImage
    {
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

        /// <summary>One picture for each way to show the result; returns the files.</summary>
        public static List<string> Render(CalculationJobInput input, CalculationJobOutput output, ResultQuantity mode, string title, string dir)
        {
            var files = new List<string>();
            PlanPicture picture = PlanPicture.Of(output, mode, null);
            using (var painter = new PlanPainter(picture))
            using (SKTypeface face = SkiaReportPainter.ResolveTypeface(SKFontStyle.Normal))
            using (SKTypeface bold = SkiaReportPainter.ResolveTypeface(SKFontStyle.Bold))
                foreach (var (display, name, sheet) in new[] { (PlanDisplay.Isolines, "isolines", PlanSheet.White), (PlanDisplay.FalseColours, "colours", PlanSheet.White), (PlanDisplay.ValueChart, "values", PlanSheet.White),
                             (PlanDisplay.ValueChart, "dark", PlanSheet.On(new SKColor(0x1A, 0x1A, 0x1C))), (PlanDisplay.None, "dark_empty", PlanSheet.On(new SKColor(0x1A, 0x1A, 0x1C))) })
                {
                    const int top = 40, bar = 40;
                    const float unit = 1;
                    ViewTransform fit = ViewTransform.Fit(ContentPoints(input, output), 0, top, Width, Height - top - bar);
                    var view = new PlanView(fit.Zoom, fit.PanX, fit.PanY);
                    using (var bmp = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Opaque)))
                    using (var canvas = new SKCanvas(bmp))
                    using (var ink = new SKPaint { Typeface = face, IsAntialias = true, TextSize = 13, Color = sheet.Line })
                    {
                        canvas.Clear(sheet.Paper);
                        PlanPainter.DrawWalls(canvas, view, input.Walls.Where(w => !w.IsOpening).Select(w => (w.Start, w.End, 2 * w.HalfThicknessM)), unit, sheet);
                        painter.Draw(canvas, view, display, unit, PlanPainter.MeasureNames(picture, view, unit, bold), sheet: sheet);
                        painter.OnSheet(canvas, view, display, sheet, s =>
                        {
                            PlanPainter.DrawLuminaires(canvas, view, input.Sources.Select(LuminaireArticle.OutlineOrPlace), unit, s);
                            PlanPainter.DrawNames(canvas, picture, view, unit, bold, s);
                        });
                        ColourBarPainter.Draw(canvas, new SKRect(20, Height - bar + 4, Width - 20, Height - bar + 4 + ColourBarPainter.Height), picture.Colours, false, unit, face, new SKColor(0x80, 0x80, 0x80), mode == ResultQuantity.Illuminance);
                        canvas.DrawText($"{title}: {QuantityRegistry.Get(mode).ShortName}, {name}, {output.Results.Count} points", 10, 18, ink);
                        if (Notice(mode) != null) { ink.Color = new SKColor(0xC0, 0x50, 0x00); canvas.DrawText(Notice(mode), 10, 35, ink); }
                        string path = System.IO.Path.Combine(dir, $"viewer_{mode}_{name}.png");
                        using (SKImage i = SKImage.FromBitmap(bmp))
                        using (SKData d = i.Encode(SKEncodedImageFormat.Png, 90))
                        using (var fs = System.IO.File.Create(path)) d.SaveTo(fs);
                        files.Add(path);
                    }
                }
            return files;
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
                    Rgba colour = HeatmapMath.RevitBandColor(QuantityRegistry.Get(mode), kv.Key);
                    foreach (var (x0, y0, x1, y1, _) in kv.Value)
                    {
                        var (ax, ay) = view.ToScreen(x0, y1);
                        var (bx, by) = view.ToScreen(x1, y0);
                        img.FillRect(ax, ay, bx, by, colour);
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
                img.Line(ax, ay, bx, by, ZoneDrawing.Ink(l.Outcome), l.IsCentre ? 1.5 : 3);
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
                    img.FillRect(ox, oy + i * 20, ox + 16, oy + i * 20 + 16, HeatmapMath.RevitBandColor(QuantityRegistry.Get(mode), band));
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
