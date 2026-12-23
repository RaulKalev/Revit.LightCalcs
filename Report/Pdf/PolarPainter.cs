using System;
using System.Globalization;
using System.Linq;
using SkiaSharp;

namespace LightCalcs.Report.Pdf
{
    /// <summary>Colours of a polar curve: the report's are fixed, the window's follow its theme.</summary>
    public class PolarColours
    {
        public SKColor Grid { get; set; }
        public SKColor Text { get; set; }
        /// <summary>Background, drawn around the labels.</summary>
        public SKColor Behind { get; set; }
        public SKColor Legend { get; set; }
        public SKColor C0 { get; set; }
        public SKColor C90 { get; set; }
    }

    /// <summary>Draws a luminaire's polar curve in the report and in the luminaire library.</summary>
    public static class PolarPainter
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Whether the curve has light above the horizontal; then the whole circle is drawn, otherwise the lower half.</summary>
        public static bool ShinesUp(PolarFigure f) => f.Curves.Any(k => k.Points.Any(p => Math.Abs(p.AngleDeg) > 92 && p.Value > f.RingStep * f.Rings * 0.005));

        /// <summary>Height of the curve's box for its width: a full circle, or half of one when no light goes up.</summary>
        public static float BoxHeight(PolarFigure f, float width) => ShinesUp(f) ? width : width / 2 + 14;

        /// <summary>Space the legend takes under the box.</summary>
        public const float LegendHeight = 14;

        /// <summary>A polar curve: rings with their values, a ray every 30°, straight down at the bottom. The upper half is drawn when light goes up.</summary>
        public static void Paint(SKCanvas c, PolarFigure f, SKRect box, PolarColours colours, SKTypeface font)
        {
            double top = f.RingStep * f.Rings;
            bool up = ShinesUp(f);
            float r = up ? box.Width / 2 - 8 : Math.Min(box.Width / 2 - 6, box.Height - 18);
            var o = new SKPoint(box.MidX, up ? box.MidY : box.Top + 10);
            SKPoint At(double deg, double value)
            {
                double a = deg * Math.PI / 180, d = value / top * r;
                return new SKPoint(o.X + (float)(Math.Sin(a) * d), o.Y + (float)(Math.Cos(a) * d));
            }
            c.Save();
            c.ClipRect(new SKRect(box.Left - 4, box.Top - 4, box.Right + 4, box.Bottom + 4));
            using (var grid = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 0.5f, Color = colours.Grid, IsAntialias = true })
            {
                for (int i = 1; i <= f.Rings; i++)
                {
                    float d = r * i / f.Rings;
                    c.DrawArc(SKRect.Create(o.X - d, o.Y - d, 2 * d, 2 * d), 0, up ? 360 : 180, false, grid);
                }
                for (int g = up ? -150 : -90; g <= (up ? 180 : 90); g += 30) c.DrawLine(o, At(g, top), grid);
            }
            float text = box.Width > 180 ? 6.6f : 5.6f;
            using (SKPaint p = Text(font, text, colours.Text))
            using (SKPaint halo = Text(font, text, colours.Behind))
            {
                halo.Style = SKPaintStyle.Stroke;
                halo.StrokeWidth = 2f;
                void Label(string s, float x, float y) { c.DrawText(s, x - p.MeasureText(s) / 2, y, halo); c.DrawText(s, x - p.MeasureText(s) / 2, y, p); }
                foreach (int g in new[] { 30, 60, 90 })
                    foreach (int sign in new[] { -1, 1 })
                    {
                        SKPoint at = At(g * sign, top * 0.97);
                        Label(g + "°", at.X, at.Y + (g == 90 ? -2 : 2));
                    }
                using (var line = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = box.Width > 180 ? 1.6f : 1.2f, IsAntialias = true })
                    foreach (PolarCurve k in f.Curves)
                        using (var path = new SKPath())
                        {
                            line.Color = k.Dashed ? colours.C90 : colours.C0;
                            line.PathEffect = k.Dashed ? SKPathEffect.CreateDash(new[] { 4f, 2.5f }, 0) : null;
                            for (int i = 0; i < k.Points.Count; i++)
                                if (i == 0) path.MoveTo(At(k.Points[i].AngleDeg, k.Points[i].Value)); else path.LineTo(At(k.Points[i].AngleDeg, k.Points[i].Value));
                            c.DrawPath(path, line);
                        }
                int every = f.Rings > 4 && box.Width < 180 ? 2 : 1;
                for (int i = every; i <= f.Rings; i += every)
                    Label((f.RingStep * i).ToString("0.##", Inv), o.X, o.Y + r * i / f.Rings + (i == f.Rings ? 0 : 2));
            }
            c.Restore();
            // Which curve is which, under the figure
            using (SKPaint p = Text(font, 7f, colours.Legend))
            using (var line = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 1.4f, IsAntialias = true })
            {
                // A narrow figure gets smaller letters, so that the unit does not run into the last curve
                float words = f.Curves.Sum(k => p.MeasureText(k.Label)) + p.MeasureText(f.Unit), space = box.Width - 22 * f.Curves.Count;
                if (words > space && space > 0) p.TextSize *= space / words;
                float x = box.Left, y = box.Bottom + 10;
                foreach (PolarCurve k in f.Curves)
                {
                    line.Color = k.Dashed ? colours.C90 : colours.C0;
                    line.PathEffect = k.Dashed ? SKPathEffect.CreateDash(new[] { 4f, 2.5f }, 0) : null;
                    c.DrawLine(x, y - 2.5f, x + 11, y - 2.5f, line);
                    c.DrawText(k.Label, x + 14, y, p);
                    x += 14 + p.MeasureText(k.Label) + 8;
                }
                c.DrawText(f.Unit, box.Right - p.MeasureText(f.Unit), y, p);
            }
        }

        static SKPaint Text(SKTypeface tf, float size, SKColor color) =>
            new SKPaint { Typeface = tf, TextSize = size, Color = color, IsAntialias = true, SubpixelText = true };
    }
}
