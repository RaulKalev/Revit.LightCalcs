using System;
using System.Globalization;
using SkiaSharp;

namespace LightCalcs.Visualization
{
    /// <summary>
    /// The colour scale as DIALux evo has it along the bottom of a view: a band for each colour with the value it starts at, and
    /// two handles that move the values 1 and 3000 lx to other colours. Drawn in the window, on saved pictures and by the harness.
    /// </summary>
    public static class ColourBarPainter
    {
        /// <summary>Heights at 100 %: the handles above the bands, and the bands.</summary>
        public const float HandleHeight = 13f, BandHeight = 18f, Height = HandleHeight - 5f + BandHeight;

        /// <summary>The colour at a place along the bar (0..1), as an index that may lie beyond the ends.</summary>
        public static int BandAt(ColourBands scale, double share) => (int)Math.Floor(share * scale.Colours.Length);

        static float Middle(SKRect bar, int band, int count) => bar.Left + bar.Width * (band + 0.5f) / count;

        /// <summary>Whether a point is on the low (-1) or high (1) handle; 0 for neither.</summary>
        public static int HandleAt(SKRect box, FalseColourScale scale, SKPoint p, float unit)
        {
            int n = scale.Colours.Length;
            float low = Math.Abs(p.X - Middle(box, scale.Low, n)), high = Math.Abs(p.X - Middle(box, scale.High, n));
            if (p.Y < box.Top || p.Y > box.Bottom || Math.Min(low, high) > 9 * unit) return 0;
            return low <= high ? -1 : 1;
        }

        /// <summary>Draws the scale over the width of <paramref name="box"/>; <paramref name="face"/> is the typeface of the values.</summary>
        public static void Draw(SKCanvas canvas, SKRect box, ColourBands scale, bool isSeamless, float unit, SKTypeface face, SKColor handle, bool hasHandles)
        {
            int n = scale.Colours.Length;
            var bar = new SKRect(box.Left, box.Bottom - BandHeight * unit, box.Right, box.Bottom);
            SKColor Sk(Rgba c) => new SKColor(c.R, c.G, c.B);
            using (var paint = new SKPaint())
            {
                if (isSeamless)
                {
                    var colours = new SKColor[n];
                    var at = new float[n];
                    for (int i = 0; i < n; i++) { colours[i] = Sk(scale.Colours[i]); at[i] = (i + 0.5f) / n; }
                    using (paint.Shader = SKShader.CreateLinearGradient(new SKPoint(bar.Left, 0), new SKPoint(bar.Right, 0), colours, at, SKShaderTileMode.Clamp)) canvas.DrawRect(bar, paint);
                    paint.Shader = null;
                }
                else
                    for (int i = 0; i < n; i++)
                    {
                        // Whole pixels, so no gap shows between two bands
                        float x0 = (float)Math.Round(bar.Left + bar.Width * i / n), x1 = (float)Math.Round(bar.Left + bar.Width * (i + 1) / n);
                        paint.Color = Sk(scale.Colours[i]);
                        canvas.DrawRect(new SKRect(x0, bar.Top, x1, bar.Bottom), paint);
                    }
            }
            using (var text = new SKPaint { IsAntialias = true, Typeface = face, TextSize = 10.5f * unit })
            {
                string Label(int i) => scale is FalseColourScale ? FalseColourScale.Label(scale.From[i]) : scale.From[i].ToString("0.0", CultureInfo.InvariantCulture);
                float widest = 0;
                for (int i = 0; i < n; i++) widest = Math.Max(widest, text.MeasureText(Label(i)));
                int step = (int)Math.Max(1, Math.Ceiling((widest + 6 * unit) * n / Math.Max(1, bar.Width)));
                for (int i = 0; i < n; i += step)
                {
                    float x = isSeamless ? Middle(bar, i, n) - text.MeasureText(Label(i)) / 2 : bar.Left + bar.Width * i / n + 3 * unit;
                    text.Color = ColourBands.IsDark(scale.Colours[i]) ? new SKColor(0xC8, 0xC8, 0xC8) : new SKColor(0x18, 0x18, 0x18);
                    canvas.DrawText(Label(i), x, bar.MidY + 3.8f * unit, text);
                }
            }
            if (!hasHandles || !(scale is FalseColourScale s)) return;
            using (var fill = new SKPaint { Color = handle, IsAntialias = true })
            using (var edge = new SKPaint { Color = new SKColor(0x20, 0x20, 0x20), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = unit })
                foreach (int band in new[] { s.Low, s.High })
                    using (var path = new SKPath())
                    {
                        float x = Middle(bar, band, n), half = 4.5f * unit, top = box.Top + 0.5f * unit;
                        path.MoveTo(x - half, top); path.LineTo(x + half, top); path.LineTo(x + half, top + 7.5f * unit);
                        path.LineTo(x, top + 12f * unit); path.LineTo(x - half, top + 7.5f * unit); path.Close();
                        canvas.DrawPath(path, fill);
                        canvas.DrawPath(path, edge);
                    }
        }
    }
}
