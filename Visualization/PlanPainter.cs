using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Report;
using SkiaSharp;

namespace LightCalcs.Visualization
{
    /// <summary>Where the plan is on a canvas: right = X · <see cref="Zoom"/> + <see cref="PanX"/>, down = <see cref="PanY"/> − Y · Zoom.</summary>
    public struct PlanView
    {
        public double Zoom, PanX, PanY;
        public PlanView(double zoom, double panX, double panY) { Zoom = zoom; PanX = panX; PanY = panY; }
        public SKPoint At(Vec2 p) => new SKPoint((float)(p.X * Zoom + PanX), (float)(PanY - p.Y * Zoom));
        public Vec2 World(float x, float y) => new Vec2((x - PanX) / Zoom, (PanY - y) / Zoom);
    }

    /// <summary>A place on the plan where the values of isolines are not written; its size is in canvas units.</summary>
    public struct KeepClear
    {
        public Vec2 At;
        public float HalfWidth, HalfHeight;
    }

    /// <summary>What the plan is drawn on and with, outside of the calculation surfaces. On the surfaces everything is as in DIALux evo.</summary>
    public sealed class PlanSheet
    {
        public SKColor Paper { get; private set; }
        public SKColor Line { get; private set; }
        /// <summary>Room names and values.</summary>
        public SKColor Name { get; private set; }

        public static readonly PlanSheet White = On(SKColors.White);

        /// <summary>Dark lines on light paper, light lines on dark paper.</summary>
        public static PlanSheet On(SKColor paper)
        {
            bool dark = 0.299 * paper.Red + 0.587 * paper.Green + 0.114 * paper.Blue < 128;
            return new PlanSheet { Paper = paper.WithAlpha(255), Line = dark ? new SKColor(0xD8, 0xD8, 0xDE) : SKColors.Black, Name = dark ? new SKColor(0x8C, 0xB4, 0xFF) : new SKColor(0, 0, 0xFF) };
        }

        public bool IsDark => Line != SKColors.Black;
    }

    /// <summary>
    /// Draws a <see cref="PlanPicture"/> the way DIALux evo shows a calculation surface: isolines on pale paper, false colours in
    /// steps, or a value chart. The plan viewer, the report and the harness all draw with it. <c>unit</c> is the size of a screen
    /// pixel at 100 % in canvas units.
    /// </summary>
    public sealed class PlanPainter : IDisposable
    {
        const float LabelHeight = 8f, LabelEvery = 260f;
        sealed class Drawn
        {
            public PlanSurface Surface;
            public Vec2 Origin;                                              // paths are drawn from here, so far-off coordinates stay exact
            public SKPath Outline;
            public readonly List<(SKPath Path, SKColor Colour)> Bands = new List<(SKPath, SKColor)>();
            public readonly List<(SKPath Path, bool IsOnDark)> Lines = new List<(SKPath, bool)>();
        }

        readonly List<Drawn> _drawn = new List<Drawn>();
        List<(LineLabel Label, string Text, bool IsOnDark)> _labels;
        double _labelsZoom, _labelsUnit;

        public PlanPicture Picture { get; }

        /// <summary>Whether the edge of each surface is drawn.</summary>
        public bool DrawsOutline { get; set; } = true;

        public PlanPainter(PlanPicture picture)
        {
            Picture = picture;
            foreach (PlanSurface s in picture.Surfaces)
            {
                Vec2 o = s.Rings[0][0];
                var d = new Drawn { Surface = s, Origin = o, Outline = Closed(s.Rings, o) };
                if (s.Gaps.Count > 0)
                    using (SKPath gaps = Closed(s.Gaps, o))
                    {
                        SKPath left = d.Outline.Op(gaps, SKPathOp.Difference);
                        if (left != null) { d.Outline.Dispose(); d.Outline = left; }
                    }
                foreach (PlanBand b in s.Bands) d.Bands.Add((Closed(b.Rings, o), Sk(b.Colour)));
                foreach (FigureIsoline l in s.Lines)
                {
                    var path = new SKPath();
                    foreach (List<Vec2> line in l.Lines) path.AddPoly(line.Select(p => Point(p, o)).ToArray(), false);
                    d.Lines.Add((path, l.IsOnDark));
                }
                _drawn.Add(d);
            }
        }

        static SKPoint Point(Vec2 p, Vec2 o) => new SKPoint((float)(p.X - o.X), (float)(p.Y - o.Y));
        static SKColor Sk(Rgba c) => new SKColor(c.R, c.G, c.B, c.A);

        static SKPath Closed(List<List<Vec2>> rings, Vec2 o)
        {
            var path = new SKPath { FillType = SKPathFillType.EvenOdd };
            foreach (List<Vec2> r in rings) if (r.Count >= 3) path.AddPoly(r.Select(p => Point(p, o)).ToArray(), true);
            return path;
        }

        static int Place(SKCanvas c, PlanView v, Vec2 origin)
        {
            int saved = c.Save();
            c.Translate((float)(origin.X * v.Zoom + v.PanX), (float)(v.PanY - origin.Y * v.Zoom));
            c.Scale((float)v.Zoom, -(float)v.Zoom);
            return saved;
        }

        /// <summary>Draws the surfaces, their isolines and values. <paramref name="keepClear"/>: room names and other text on the plan. Without <paramref name="lines"/> no isolines. While <paramref name="isMoving"/> the values keep their places on the lines.</summary>
        public void Draw(SKCanvas canvas, PlanView view, PlanDisplay display, float unit, IEnumerable<KeepClear> keepClear = null, bool lines = true, bool isMoving = false, PlanSheet sheet = null)
        {
            sheet = sheet ?? PlanSheet.White;
            bool colours = display == PlanDisplay.FalseColours;
            using (var fill = new SKPaint { IsAntialias = true })
            using (var line = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = (float)(unit / view.Zoom), StrokeJoin = SKStrokeJoin.Round })
                foreach (Drawn d in _drawn)
                {
                    int saved = Place(canvas, view, d.Origin);
                    if (display != PlanDisplay.None)
                    {
                        fill.Color = Sk(colours ? d.Surface.Lowest : FalseColourScale.Paper);
                        canvas.DrawPath(d.Outline, fill);
                        if (colours && d.Bands.Count > 0)
                        {
                            canvas.Save();
                            canvas.ClipPath(d.Outline, SKClipOperation.Intersect, true);
                            foreach (var b in d.Bands) { fill.Color = b.Colour; canvas.DrawPath(b.Path, fill); }
                            canvas.Restore();
                        }
                        if (lines) foreach (var l in d.Lines) { line.Color = colours && l.IsOnDark ? SKColors.White : SKColors.Black; canvas.DrawPath(l.Path, line); }
                    }
                    if (d.Surface.HasOutline && DrawsOutline) { line.Color = display == PlanDisplay.None ? sheet.Line : SKColors.Black; canvas.DrawPath(d.Outline, line); }
                    canvas.RestoreToCount(saved);
                }
            if (display == PlanDisplay.None) return;
            if (display == PlanDisplay.ValueChart) OnSheet(canvas, view, display, sheet, s => DrawValues(canvas, view, unit, s));
            if (lines) DrawLabels(canvas, view, colours, unit, keepClear, isMoving);
        }

        /// <summary>Draws what lies partly on the surfaces and partly beside them: on a dark sheet once for each, so that it shows on both.</summary>
        public void OnSheet(SKCanvas canvas, PlanView view, PlanDisplay display, PlanSheet sheet, Action<PlanSheet> draw)
        {
            if (!sheet.IsDark || display == PlanDisplay.None) { draw(sheet); return; }
            using (var surfaces = new SKPath())
            {
                foreach (Drawn d in _drawn)
                {
                    // Down the canvas is minus Y
                    var place = new SKMatrix((float)view.Zoom, 0, (float)(d.Origin.X * view.Zoom + view.PanX), 0, -(float)view.Zoom, (float)(view.PanY - d.Origin.Y * view.Zoom), 0, 0, 1);
                    surfaces.AddPath(d.Outline, ref place);
                }
                surfaces.FillType = SKPathFillType.EvenOdd;
                foreach (bool on in new[] { true, false })
                {
                    int saved = canvas.Save();
                    canvas.ClipPath(surfaces, on ? SKClipOperation.Intersect : SKClipOperation.Difference, true);
                    draw(on ? PlanSheet.White : sheet);
                    canvas.RestoreToCount(saved);
                }
            }
        }

        // ------------------------------------------------------------------ values on the lines

        void DrawLabels(SKCanvas canvas, PlanView view, bool colours, float unit, IEnumerable<KeepClear> keepClear, bool isMoving)
        {
            // Where they go depends on the zoom only, so moving the plan does not make them jump
            if (_labels == null || !isMoving && (_labelsZoom != view.Zoom || _labelsUnit != unit))
            {
                _labels = PlaceLabels(view.Zoom, unit, keepClear);
                _labelsZoom = view.Zoom;
                _labelsUnit = unit;
            }
            using (var dark = new SKPath())
            using (var light = new SKPath())
            {
                SKRect seen = canvas.LocalClipBounds;
                seen.Inflate(40 * unit, 40 * unit);
                foreach (var l in _labels)
                {
                    SKPoint at = view.At(l.Label.At);
                    if (seen.Contains(at)) Write(colours && l.IsOnDark ? light : dark, l.Text, at, LabelHeight * unit, -l.Label.Angle, true);
                }
                using (var ink = Pen(unit, SKColors.Black)) canvas.DrawPath(dark, ink);
                using (var ink = Pen(unit, SKColors.White)) canvas.DrawPath(light, ink);
            }
        }

        static SKPaint Pen(float unit, SKColor colour) => new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = unit, Color = colour, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };

        List<(LineLabel, string, bool)> PlaceLabels(double zoom, float unit, IEnumerable<KeepClear> keepClear)
        {
            var labels = new List<(LineLabel, string, bool)>();
            var taken = new List<(Vec2 At, double Radius)>();
            List<KeepClear> clear = keepClear?.ToList() ?? new List<KeepClear>();
            double height = LabelHeight * unit / zoom;
            foreach (Drawn d in _drawn)
                // The highest first: their lines are the shortest and have the fewest places
                foreach (FigureIsoline l in Enumerable.Reverse(d.Surface.Lines))
                {
                    double width = StrokeFont.Width(l.Label) * height;
                    foreach (List<Vec2> line in l.Lines)
                        foreach (LineLabel label in LineLabels.Along(line, width, height, LabelEvery * unit / zoom, false, (p, radius) =>
                            d.Surface.Contains(p) && !taken.Any(t => Vec2.Distance(t.At, p) < t.Radius + radius)
                            && !clear.Any(k => Math.Abs(k.At.X - p.X) < k.HalfWidth / zoom + radius && Math.Abs(k.At.Y - p.Y) < k.HalfHeight / zoom + height)))
                        {
                            labels.Add((label, l.Label, l.IsOnDark));
                            taken.Add((label.At, width / 2 + height * 0.3));
                        }
                }
            return labels;
        }

        /// <summary>Adds a number to a path: its middle at <paramref name="at"/>, or its left end with <paramref name="centred"/> off.</summary>
        static void Write(SKPath path, string text, SKPoint at, float height, double angle, bool centred)
        {
            double cos = Math.Cos(angle) * height, sin = Math.Sin(angle) * height, left = centred ? StrokeFont.Width(text) / 2 : 0;
            foreach (List<Vec2> stroke in StrokeFont.Strokes(text))
                path.AddPoly(stroke.Select(p =>
                {
                    double x = p.X - left, y = 0.5 - p.Y;
                    return new SKPoint((float)(at.X + x * cos - y * sin), (float)(at.Y + x * sin + y * cos));
                }).ToArray(), false);
        }

        // ------------------------------------------------------------------ value chart

        /// <summary>Every how many calculation points a value is written, so that they do not run into each other.</summary>
        public static int ValueStep(double cell)  => Math.Max(1, (int)Math.Ceiling(41 / Math.Max(cell, 0.01) - 1e-3));

        void DrawValues(SKCanvas canvas, PlanView view, float unit, PlanSheet sheet)
        {
            float height = LabelHeight * unit;
            SKRect seen = canvas.LocalClipBounds;
            using (var marks = new SKPath())
            using (var ink = Pen(unit, sheet.Name))
            {
                foreach (Drawn d in _drawn)
                {
                    List<FigureValue> values = d.Surface.Values;
                    if (values.Count == 0) continue;
                    int step = ValueStep(d.Surface.Spacing * view.Zoom / unit), c0 = values.Min(v => v.Col), r0 = values.Min(v => v.Row);
                    SKRect Box(FigureValue v)
                    {
                        SKPoint at = view.At(v.Position);
                        return new SKRect(at.X - 3 * unit, at.Y - height * 0.5f - 3 * unit, at.X + 4 * unit + (float)StrokeFont.Width(v.Text) * height + 3 * unit, at.Y + height * 0.5f + 3 * unit);
                    }
                    // The first of the lowest and the first of the highest are always written, with a ring round them
                    List<FigureValue> marked = new[] { values.FirstOrDefault(v => v.IsMin), values.FirstOrDefault(v => v.IsMax) }.Where(v => v != null).ToList();
                    List<SKRect> rings = marked.Select(Box).ToList();
                    foreach (FigureValue v in values)
                    {
                        if (v.Text.Length == 0) continue;
                        bool ring = marked.Contains(v);
                        if (!ring && ((v.Col - c0) % step != 0 || (v.Row - r0) % step != 0)) continue;
                        SKRect box = Box(v);
                        if (!box.IntersectsWith(seen) || (!ring && rings.Any(r => r.IntersectsWith(box)))) continue;
                        SKPoint at = view.At(v.Position);
                        marks.MoveTo(at.X - 2.5f * unit, at.Y); marks.LineTo(at.X + 2.5f * unit, at.Y);
                        marks.MoveTo(at.X, at.Y - 2.5f * unit); marks.LineTo(at.X, at.Y + 2.5f * unit);
                        Write(marks, v.Text, new SKPoint(at.X + 4 * unit, at.Y - height * 0.25f), height, 0, false);
                        if (ring) { box.Offset(0, -height * 0.25f); marks.AddRoundRect(box, box.Height / 2, box.Height / 2); }
                    }
                }
                canvas.DrawPath(marks, ink);
            }
        }

        // ------------------------------------------------------------------ the plan round the surfaces

        /// <summary>
        /// Walls as two thin lines with the paper between them, one line where the thickness is not known. Joins are clean
        /// because all are drawn as lines first, then all as paper inside.
        /// </summary>
        public static void DrawWalls(SKCanvas canvas, PlanView view, IEnumerable<(Vec2 A, Vec2 B, double Thickness)> walls, float unit, PlanSheet sheet = null)
        {
            sheet = sheet ?? PlanSheet.White;
            var list = walls.ToList();
            using (var p = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Square })
            {
                float Width((Vec2 A, Vec2 B, double Thickness) w) => (float)(w.Thickness * view.Zoom);
                p.Color = sheet.Line;
                foreach (var w in list)
                {
                    bool thick = Width(w) > 3 * unit;
                    p.StrokeCap = thick ? SKStrokeCap.Square : SKStrokeCap.Round;
                    p.StrokeWidth = thick ? Width(w) + unit : 1.4f * unit;
                    canvas.DrawLine(view.At(w.A), view.At(w.B), p);
                }
                p.Color = sheet.Paper;
                p.StrokeCap = SKStrokeCap.Square;
                foreach (var w in list)
                {
                    if (Width(w) <= 3 * unit) continue;
                    p.StrokeWidth = Width(w) - unit;
                    canvas.DrawLine(view.At(w.A), view.At(w.B), p);
                }
            }
        }

        /// <summary>The room names, as large as there is place for (blue, as in DIALux evo); returns where they are.</summary>
        public static List<KeepClear> MeasureNames(PlanPicture picture, PlanView view, float unit, SKTypeface bold) => Names(null, picture, view, unit, bold, PlanSheet.White);

        public static void DrawNames(SKCanvas canvas, PlanPicture picture, PlanView view, float unit, SKTypeface bold, PlanSheet sheet = null) => Names(canvas, picture, view, unit, bold, sheet ?? PlanSheet.White);

        static List<KeepClear> Names(SKCanvas canvas, PlanPicture picture, PlanView view, float unit, SKTypeface bold, PlanSheet sheet)
        {
            var places = new List<KeepClear>();
            using (var text = new SKPaint { IsAntialias = true, Typeface = bold, Color = sheet.Name, TextSize = 18 * unit, TextAlign = SKTextAlign.Center })
                foreach (PlanSurface s in picture.Surfaces)
                {
                    if (s.Name.Length == 0) continue;
                    double room = s.Rings.Max(r => r.Max(v => v.X)) - s.Rings.Min(r => r.Min(v => v.X));
                    text.TextSize = 18 * unit;
                    float wide = text.MeasureText(s.Name), most = (float)(room * view.Zoom * 0.8);
                    if (wide > most) { text.TextSize *= most / wide; wide = most; }
                    if (text.TextSize < 7 * unit) continue;
                    places.Add(new KeepClear { At = s.NameAt, HalfWidth = wide / 2 + 2 * unit, HalfHeight = text.TextSize * 0.45f });
                    SKPoint at = view.At(s.NameAt);
                    canvas?.DrawText(s.Name, at.X, at.Y + text.TextSize * 0.36f, text);
                }
            return places;
        }

        /// <summary>Luminaires as their outlines to scale, thin and black; one that would be too small to see gets a small square.</summary>
        public static void DrawLuminaires(SKCanvas canvas, PlanView view, IEnumerable<List<Vec2>> outlines, float unit, PlanSheet sheet = null)
        {
            using (var line = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = unit, Color = (sheet ?? PlanSheet.White).Line, StrokeJoin = SKStrokeJoin.Miter })
                foreach (List<Vec2> o in outlines)
                {
                    SKPoint[] p = o.Select(view.At).ToArray();
                    if (p.Length == 0) continue;
                    float w = p.Max(q => q.X) - p.Min(q => q.X), h = p.Max(q => q.Y) - p.Min(q => q.Y);
                    if (p.Length < 3 || Math.Max(w, h) < 5 * unit)
                    {
                        float x = p.Average(q => q.X), y = p.Average(q => q.Y), half = 2.5f * unit;
                        canvas.DrawRect(new SKRect(x - half, y - half, x + half, y + half), line);
                        continue;
                    }
                    using (var path = new SKPath()) { path.AddPoly(p, true); canvas.DrawPath(path, line); }
                }
        }

        public void Dispose()
        {
            foreach (Drawn d in _drawn)
            {
                d.Outline.Dispose();
                foreach (var b in d.Bands) b.Path.Dispose();
                foreach (var l in d.Lines) l.Path.Dispose();
            }
            _drawn.Clear();
        }
    }
}
