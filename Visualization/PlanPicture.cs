using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Report;

namespace LightCalcs.Visualization
{
    /// <summary>The part of a surface with at least a value, filled over the lower ones.</summary>
    public sealed class PlanBand
    {
        public double Level { get; internal set; }
        public Rgba Colour { get; internal set; }
        /// <summary>Closed outlines (even-odd). They run past the surface, so it has to be clipped to <see cref="PlanSurface.Rings"/>.</summary>
        public List<List<Vec2>> Rings { get; internal set; }
    }

    /// <summary>The result of one room as drawn on a plan: colours, isolines and values of its calculation surface.</summary>
    public sealed class PlanSurface
    {
        /// <summary>The room's index in the job; -1 for points in no room.</summary>
        public int Room { get; internal set; }
        /// <summary>What was calculated: the room without the strip along its walls (even-odd).</summary>
        public List<List<Vec2>> Rings { get; internal set; }
        /// <summary>Whether <see cref="Rings"/> is an outline to be drawn; otherwise it is only the squares of the grid.</summary>
        public bool HasOutline { get; internal set; }
        /// <summary>Squares inside that have no value (even-odd); nothing is drawn there.</summary>
        public List<List<Vec2>> Gaps { get; internal set; } = new List<List<Vec2>>();
        /// <summary>Lowest and highest calculated value.</summary>
        public double Min { get; internal set; }
        public double Max { get; internal set; }
        /// <summary>The colour under all <see cref="Bands"/>.</summary>
        public Rgba Lowest { get; internal set; }
        public List<PlanBand> Bands { get; internal set; } = new List<PlanBand>();
        public List<FigureIsoline> Lines { get; internal set; } = new List<FigureIsoline>();
        public List<FigureValue> Values { get; internal set; } = new List<FigureValue>();
        /// <summary>Distance of the calculation points, metres.</summary>
        public double Spacing { get; internal set; }
        /// <summary>Height of the calculation points, metres (as the results).</summary>
        public double Elevation { get; internal set; }
        /// <summary>The room's name and where its middle goes; empty for points in no room.</summary>
        public string Name { get; internal set; } = "";
        public Vec2 NameAt { get; internal set; }

        /// <summary>The calculated values on a finer grid, carried on past the edge so colours and lines reach it.</summary>
        internal HeatmapGrid Fine;

        public bool Contains(Vec2 p) => PlanPicture.Inside(Rings, p) && !PlanPicture.Inside(Gaps, p);

        /// <summary>The value at a point of the surface as it is drawn.</summary>
        public double ValueAt(Vec2 p)
        {
            HeatmapGrid g = Fine;
            double x = Math.Max(0, Math.Min(g.Cols - 1, (p.X - g.XMin) / g.Spacing)), y = Math.Max(0, Math.Min(g.Rows - 1, (p.Y - g.YMin) / g.Spacing));
            int c = Math.Min(g.Cols - 2, (int)x), r = Math.Min(g.Rows - 2, (int)y);
            double fx = x - c, fy = y - r;
            int i = r * g.Cols + c;
            return (g.Values[i] * (1 - fx) + g.Values[i + 1] * fx) * (1 - fy) + (g.Values[i + g.Cols] * (1 - fx) + g.Values[i + g.Cols + 1] * fx) * fy;
        }
    }

    /// <summary>
    /// A result as DIALux evo draws it on a plan, for the plan viewer, the report, the 3D view and the harness: every room has a
    /// surface of its own, colours change in steps exactly where an isoline of that value is, and the isolines' values are
    /// chosen for each room. Drawn by <c>PlanPainter</c>; no Revit, WPF or SkiaSharp types.
    /// </summary>
    public sealed class PlanPicture
    {
        public ResultQuantity Quantity { get; private set; }
        public ColourBands Colours { get; private set; }
        public List<PlanSurface> Surfaces { get; } = new List<PlanSurface>();

        /// <summary>The isolines of all rooms by value, for a caption.</summary>
        public List<FigureIsoline> Isolines() => Surfaces.SelectMany(s => s.Lines).GroupBy(l => l.Label).Select(g => new FigureIsoline
            { Level = g.First().Level, Label = g.Key, Lines = g.SelectMany(l => l.Lines).ToList() }).OrderBy(l => l.Level).ToList();

        /// <summary>The colours that are in the picture with where they start and end, the highest first.</summary>
        public List<LegendEntry> Legend()
        {
            var legend = new List<LegendEntry>();
            if (Surfaces.Count == 0) return legend;
            if (Colours is FalseColourScale scale) return scale.Legend(Surfaces.SelectMany(s => new[] { s.Min, s.Max }));
            int low = Colours.BandOf(Surfaces.Min(s => s.Min)), high = Colours.BandOf(Surfaces.Max(s => s.Max));
            for (int i = high; i >= low; i--)
            {
                string text = HeatmapMath.ViewerLegendLabel(Colours.From[i], i + 1 < Colours.From.Length ? Colours.From[i + 1] : 2 * Colours.From[i] - Colours.From[i - 1], Quantity);
                legend.Add(new LegendEntry { Color = Colours.Colours[i], Label = text });
            }
            return legend;
        }

        /// <summary>
        /// Makes the picture of <paramref name="quantity"/>, of all rooms or of one (<paramref name="room"/>, -1 for the points
        /// in none). <paramref name="range"/> is where the colours of a quantity without a scale of its own go from and to.
        /// </summary>
        public static PlanPicture Of(CalculationJobOutput output, ResultQuantity quantity, FalseColourScale scale, int? room = null, (double Min, double Max)? range = null)
        {
            var picture = new PlanPicture { Quantity = quantity };
            double[] values = output.ValuesOf(quantity);
            picture.Colours = ColourBands.Of(quantity, range ?? HeatmapMath.ComputeViewerRange(values, quantity), scale);
            if (!output.Has(quantity) || output.Results.Count == 0) return picture;
            double spacing = HeatmapMath.ViewerGridSpacing(output.Results);
            List<RoomPolygon> rooms = output.Rooms ?? new List<RoomPolygon>();
            foreach (IGrouping<int, int> g in Enumerable.Range(0, values.Length).GroupBy(i => RoomStatisticsCalculator.RoomOf(output.Results[i], rooms)).OrderBy(g => g.Key))
            {
                if (room.HasValue && g.Key != room.Value) continue;
                PlanSurface s = Surface(g.Key, g.Key >= 0 ? rooms[g.Key] : null, output, g.ToList(), values, spacing, quantity);
                if (s == null) continue;
                if (g.Key >= 0) { s.Name = PlanFigureBuilder.RoomDisplayName(rooms[g.Key].Name); s.NameAt = PlanFigureBuilder.LabelPoint(rooms[g.Key], output, g.Key); }
                picture.Surfaces.Add(s);
            }
            picture.Paint();
            return picture;
        }

        /// <summary>The same surfaces in the colours of another scale.</summary>
        public PlanPicture With(FalseColourScale scale)
        {
            if (!(Colours is FalseColourScale)) return this;
            var p = new PlanPicture { Quantity = Quantity, Colours = scale };
            foreach (PlanSurface s in Surfaces)
                p.Surfaces.Add(new PlanSurface { Room = s.Room, Rings = s.Rings, HasOutline = s.HasOutline, Gaps = s.Gaps, Min = s.Min, Max = s.Max, Lines = s.Lines, Values = s.Values, Spacing = s.Spacing, Fine = s.Fine,
                    Elevation = s.Elevation, Name = s.Name, NameAt = s.NameAt });
            p.Paint();
            return p;
        }

        // ------------------------------------------------------------------ one room

        static PlanSurface Surface(int index, RoomPolygon room, CalculationJobOutput output, List<int> mine, double[] values, double spacing, ResultQuantity quantity)
        {
            List<int> finite = mine.Where(i => !double.IsNaN(values[i]) && !double.IsInfinity(values[i])).ToList();
            if (finite.Count == 0) return null;
            HeatmapGrid grid = HeatmapMath.BuildViewerGrid(mine.Select(i => output.Results[i]).ToList(), mine.Select(i => values[i]).ToArray(), 0, 1, spacing);
            var s = new PlanSurface { Room = index, Min = finite.Min(i => values[i]), Max = finite.Max(i => values[i]), Spacing = spacing, Elevation = output.Results[finite[0]].Position.Z };

            var known = new bool[grid.Filled.Length];
            foreach (int i in mine)
            {
                Vec3 p = output.Results[i].Position;
                int c = HeatmapMath.Quantise(p.X, grid.XMin, spacing), r = HeatmapMath.Quantise(p.Y, grid.YMin, spacing);
                if ((uint)c < (uint)grid.Cols && (uint)r < (uint)grid.Rows) known[r * grid.Cols + c] = true;
            }
            Vec2[] points = mine.Select(i => new Vec2(output.Results[i].Position.X, output.Results[i].Position.Y)).ToArray();
            s.Rings = Outline(room, output.BoundaryOffsetM, points, spacing);
            s.HasOutline = s.Rings != null;
            if (s.Rings == null) s.Rings = Squares(grid, i => known[i]);
            if (finite.Count < mine.Count) s.Gaps = Squares(grid, i => known[i] && !grid.Filled[i]);

            // Far enough past the last points that the edge of the surface is inside
            double left = s.Rings.Min(q => q.Min(v => v.X)), right = s.Rings.Max(q => q.Max(v => v.X)), low = s.Rings.Min(q => q.Min(v => v.Y)), high = s.Rings.Max(q => q.Max(v => v.Y));
            double most = new[] { grid.XMin - left, right - grid.XMax, grid.YMin - low, high - grid.YMax, 0 }.Max();
            HeatmapGrid padded = HeatmapMath.Pad(grid, (int)Math.Ceiling(most / spacing) + 1);
            bool[] calculated = padded.Values.Select(v => !double.IsNaN(v)).ToArray();
            s.Fine = Refine(Fill(padded), calculated);

            QuantityInfo info = QuantityRegistry.Get(quantity);
            foreach (double level in HeatmapMath.ContourLevels(s.Min, s.Max, info))
            {
                List<List<Vec2>> lines = HeatmapMath.Contour(s.Fine, level).SelectMany(l => Inside(l, s)).Where(l => Length(l) > spacing * 0.1).ToList();
                if (lines.Count > 0)
                    s.Lines.Add(new FigureIsoline
                    {
                        Level = level, Lines = lines,
                        Label = info.HasStandardIsolines ? StandardIsolines.Label(level) : level.ToString(info.ContourLabelFormat, System.Globalization.CultureInfo.InvariantCulture)
                    });
            }
            foreach (int i in mine)
                s.Values.Add(new FigureValue
                {
                    Position = new Vec2(output.Results[i].Position.X, output.Results[i].Position.Y), Text = double.IsNaN(values[i]) ? "" : ValueText(values[i]),
                    Col = HeatmapMath.Quantise(output.Results[i].Position.X, grid.XMin, spacing), Row = HeatmapMath.Quantise(output.Results[i].Position.Y, grid.YMin, spacing),
                    IsMin = values[i] == s.Min, IsMax = values[i] == s.Max && s.Max > s.Min
                });
            return s;
        }

        /// <summary>A calculated value with three digits, like DIALux evo's value chart.</summary>
        public static string ValueText(double v) => FalseColourScale.ThreeDigits(v);

        /// <summary>The room without the strip along its walls; null when it has no outline or that cannot be drawn.</summary>
        static List<List<Vec2>> Outline(RoomPolygon room, double? strip, Vec2[] points, double spacing)
        {
            if (room == null || room.Vertices.Count < 3) return null;
            // Results from before the strip was kept: no point is nearer to a wall than it
            double zone = strip ?? points.Min(p => WorkingPlane.ToWalls(room, p));
            if (!strip.HasValue && zone > 1.5) return null;
            if (!(zone > 1e-6)) return room.Rings().Select(r => r.ToList()).ToList();
            return double.IsNaN(WorkingPlane.AreaM2(room, zone)) ? null : WorkingPlane.Rings(room, zone);
        }

        /// <summary>The squares of the grid's chosen points, a row at a time.</summary>
        static List<List<Vec2>> Squares(HeatmapGrid g, Func<int, bool> wanted)
        {
            var rings = new List<List<Vec2>>();
            double h = g.Spacing / 2;
            for (int r = 0; r < g.Rows; r++)
                for (int c = 0; c < g.Cols; c++)
                {
                    if (!wanted(r * g.Cols + c)) continue;
                    int from = c;
                    while (c + 1 < g.Cols && wanted(r * g.Cols + c + 1)) c++;
                    double x0 = g.XMin + from * g.Spacing - h, x1 = g.XMin + c * g.Spacing + h, y = g.YMin + r * g.Spacing;
                    rings.Add(new List<Vec2> { new Vec2(x0, y - h), new Vec2(x1, y - h), new Vec2(x1, y + h), new Vec2(x0, y + h) });
                }
            return rings;
        }

        /// <summary>Gives every empty point the mean of its nearest ones, step by step outwards: lines then meet the edge at a right angle.</summary>
        static HeatmapGrid Fill(HeatmapGrid g)
        {
            int cols = g.Cols, rows = g.Rows;
            double[] v = g.Values;
            var edge = new List<int>();
            var queued = new bool[v.Length];
            void Around(int i, Action<int> visit)
            {
                int c = i % cols, r = i / cols;
                if (c > 0) visit(i - 1);
                if (c + 1 < cols) visit(i + 1);
                if (r > 0) visit(i - cols);
                if (r + 1 < rows) visit(i + cols);
            }
            void Queue(int i, List<int> to) => Around(i, j => { if (double.IsNaN(v[j]) && !queued[j]) { queued[j] = true; to.Add(j); } });
            for (int i = 0; i < v.Length; i++) if (!double.IsNaN(v[i])) Queue(i, edge);
            while (edge.Count > 0)
            {
                var next = new List<int>();
                double[] found = edge.Select(i =>
                {
                    double sum = 0; int n = 0;
                    Around(i, j => { if (!double.IsNaN(v[j])) { sum += v[j]; n++; } });
                    return sum / n;
                }).ToArray();
                for (int k = 0; k < edge.Count; k++) v[edge[k]] = found[k];
                foreach (int i in edge) Queue(i, next);
                edge = next;
            }
            return g;
        }

        /// <summary>
        /// The same values with up to six points in the place of one, so that lines and colours have smooth edges. The curve goes
        /// through every calculated value and never beyond the two it runs between, so it adds no highs or lows of its own;
        /// at the last <paramref name="calculated"/> point it runs on as it came, whatever the points beyond were filled with.
        /// </summary>
        static HeatmapGrid Refine(HeatmapGrid g, bool[] calculated)
        {
            int k = (int)Math.Max(1, Math.Min(12, Math.Ceiling(g.Spacing / 0.04)));
            while (k > 1 && (long)g.Cols * k * g.Rows * k > 300000) k--;
            int cols = (g.Cols - 1) * k + 1, rows = (g.Rows - 1) * k + 1;
            var across = new double[cols * g.Rows];
            for (int r = 0; r < g.Rows; r++) { int row = r * g.Cols; Smooth(g.Values, row, 1, g.Cols, i => calculated[row + i], across, r * cols, 1, k); }
            var v = new double[cols * rows];
            for (int c = 0; c < cols; c++)
            {
                int left = c / k, right = Math.Min(g.Cols - 1, (c + k - 1) / k);
                Smooth(across, c, cols, g.Rows, r => calculated[r * g.Cols + left] && calculated[r * g.Cols + right], v, c, cols, k);
            }
            return new HeatmapGrid { Cols = cols, Rows = rows, XMin = g.XMin, YMin = g.YMin, XMax = g.XMax, YMax = g.YMax, Spacing = g.Spacing / k, Values = v };
        }

        /// <summary>A row of values with k steps between two of them: cubic, monotone between neighbours (Fritsch and Butland).</summary>
        static void Smooth(double[] from, int start, int step, int count, Func<int, bool> isCalculated, double[] to, int toStart, int toStep, int k)
        {
            double At(int i) => from[start + i * step];
            double Slope(int i)
            {
                if (i == 0 || i == count - 1) return 0;
                double a = At(i) - At(i - 1), b = At(i + 1) - At(i);
                bool before = isCalculated(i - 1), after = isCalculated(i + 1);
                if (isCalculated(i) && before != after) return before ? a : b;
                return a * b > 0 ? 2 * a * b / (a + b) : 0;
            }
            for (int i = 0; i < count; i++)
            {
                to[toStart + i * k * toStep] = At(i);
                if (i == count - 1) break;
                double p = At(i), q = At(i + 1), m = Slope(i), n = Slope(i + 1);
                for (int j = 1; j < k; j++)
                {
                    double t = (double)j / k, u = 1 - t;
                    to[toStart + (i * k + j) * toStep] = u * u * (1 + 2 * t) * p + t * u * u * m + t * t * (3 - 2 * t) * q - t * t * u * n;
                }
            }
        }

        // ------------------------------------------------------------------ colours

        void Paint()
        {
            foreach (PlanSurface s in Surfaces)
            {
                s.Lowest = Colours.ColourOf(s.Min);
                HeatmapGrid f = s.Fine;
                // Nothing beyond the last row, so every outline closes
                var closed = new HeatmapGrid { Cols = f.Cols, Rows = f.Rows, XMin = f.XMin, YMin = f.YMin, XMax = f.XMax, YMax = f.YMax, Spacing = f.Spacing, Values = (double[])f.Values.Clone() };
                for (int c = 0; c < f.Cols; c++) closed.Values[c] = closed.Values[(f.Rows - 1) * f.Cols + c] = -1e30;
                for (int r = 0; r < f.Rows; r++) closed.Values[r * f.Cols] = closed.Values[r * f.Cols + f.Cols - 1] = -1e30;
                for (int i = Colours.BandOf(s.Min) + 1; i <= Colours.BandOf(s.Max); i++)
                    s.Bands.Add(new PlanBand { Level = Colours.From[i], Colour = Colours.Colours[i], Rings = HeatmapMath.Contour(closed, Colours.From[i]) });
                // Black lines cannot be read on the darkest colours
                foreach (FigureIsoline l in s.Lines) l.IsOnDark = ColourBands.IsDark(Colours.ColourOf(l.Level));
            }
        }

        // ------------------------------------------------------------------ inside and outside

        internal static bool Inside(List<List<Vec2>> rings, Vec2 p)
        {
            bool inside = false;
            foreach (List<Vec2> r in rings)
                for (int i = 0, j = r.Count - 1; i < r.Count; j = i++)
                    if ((r[i].Y > p.Y) != (r[j].Y > p.Y) && p.X < (r[j].X - r[i].X) * (p.Y - r[i].Y) / (r[j].Y - r[i].Y) + r[i].X) inside = !inside;
            return inside;
        }

        /// <summary>The parts of a line on the surface, ending at its edge.</summary>
        static IEnumerable<List<Vec2>> Inside(List<Vec2> line, PlanSurface s)
        {
            bool[] on = line.Select(s.Contains).ToArray();
            if (on.All(x => x)) return new[] { line };
            Vec2 Edge(Vec2 a, Vec2 b)                                      // from a on it to b off it
            {
                for (int k = 0; k < 14; k++) { Vec2 m = (a + b) * 0.5; if (s.Contains(m)) a = m; else b = m; }
                return a;
            }
            var parts = new List<List<Vec2>>();
            List<Vec2> part = null;
            for (int i = 0; i < line.Count; i++)
            {
                if (on[i])
                {
                    if (part == null) { part = new List<Vec2>(); if (i > 0) part.Add(Edge(line[i], line[i - 1])); }
                    part.Add(line[i]);
                }
                else if (part != null) { part.Add(Edge(line[i - 1], line[i])); parts.Add(part); part = null; }
            }
            if (part != null) parts.Add(part);
            // A closed line that starts on the surface is cut at its first point: join its two ends
            if (parts.Count > 1 && on[0] && on[line.Count - 1] && Vec2.Distance(line[0], line[line.Count - 1]) < 1e-6)
            {
                List<Vec2> last = parts[parts.Count - 1];
                last.AddRange(parts[0].Skip(1));
                parts.RemoveAt(0);
            }
            return parts;
        }

        internal static double Length(List<Vec2> line)
        {
            double sum = 0;
            for (int i = 1; i < line.Count; i++) sum += Vec2.Distance(line[i - 1], line[i]);
            return sum;
        }
    }

    /// <summary>The value written on an isoline: where its middle is and which way it runs.</summary>
    public struct LineLabel
    {
        public Vec2 At;
        /// <summary>Radians, never upside down.</summary>
        public double Angle;
    }

    /// <summary>Places the values along isolines, the same on paper, on the screen and on a surface in the 3D view.</summary>
    public static class LineLabels
    {
        /// <summary>
        /// Labels <paramref name="width"/> x <paramref name="height"/> beside a line, about <paramref name="every"/> apart. All lengths
        /// in the line's own unit. <paramref name="isFree"/> takes the middle and the radius of a label and says whether it may go there.
        /// </summary>
        public static List<LineLabel> Along(List<Vec2> line, double width, double height, double every, bool upIsDown, Func<Vec2, double, bool> isFree)
        {
            var labels = new List<LineLabel>();
            double total = PlanPicture.Length(line);
            if (line.Count < 2 || total < width * 1.3) return labels;
            int n = (int)Math.Max(1, Math.Round(total / every));
            var at = new double[line.Count];
            for (int i = 1; i < line.Count; i++) at[i] = at[i - 1] + Vec2.Distance(line[i - 1], line[i]);
            Vec2 On(double d)
            {
                int i = Array.BinarySearch(at, d);
                if (i < 0) i = ~i;
                i = Math.Max(1, Math.Min(line.Count - 1, i));
                double step = at[i] - at[i - 1];
                return step > 0 ? line[i - 1] + (line[i] - line[i - 1]) * Math.Max(0, Math.Min(1, (d - at[i - 1]) / step)) : line[i];
            }
            for (int k = 0; k < n; k++)
                foreach (double shift in new[] { 0, 0.12, -0.12, 0.25, -0.25, 0.38, -0.38 })
                {
                    double d = (k + 0.5 + shift) * total / n;
                    if (d < width * 0.6 || d > total - width * 0.6) continue;
                    Vec2 a = On(d - width / 2), b = On(d + width / 2), u = b - a;
                    if (u.Length < width * 0.8) continue;                       // the line turns too sharply here
                    if (u.X < 0 || (Math.Abs(u.X) < 1e-9 && u.Y < 0)) u = u * -1;
                    u = u.Normalized();
                    // Above the line, so it does not run through the digits
                    Vec2 up = new Vec2(-u.Y, u.X) * (upIsDown ? -1 : 1), p = (a + b) * 0.25 + On(d) * 0.5 + up * (height * 0.75);
                    if (!isFree(p, width / 2)) continue;
                    labels.Add(new LineLabel { At = p, Angle = Math.Atan2(u.Y, u.X) });
                    break;
                }
            return labels;
        }
    }
}
