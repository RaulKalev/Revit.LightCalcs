using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;

namespace LightCalcs.Visualization
{
    /// <summary>Triangles for a graphics card, counter-clockwise from the side they are seen from, with one row of colours over them.</summary>
    public sealed class SceneMesh
    {
        /// <summary>x, y, z of each corner, metres.</summary>
        public float[] Points { get; internal set; }
        /// <summary>Place of each corner in <see cref="Colours"/>, 0..1; with <see cref="IsValue"/> its value.</summary>
        public float[] Place { get; internal set; }
        public int[] Triangles { get; internal set; }
        /// <summary><see cref="SceneGeometry.Shades"/> colours: blue, green, red, opacity.</summary>
        public byte[] Colours { get; internal set; }
        public bool IsTransparent { get; internal set; }
        /// <summary>False colours: <see cref="Place"/> holds values (lx or cd/m²), whose place is <see cref="SceneGeometry.PlaceOf"/> at each pixel.</summary>
        public bool IsValue { get; internal set; }
        /// <summary>Lines a pixel wide: <see cref="Triangles"/> holds the two ends of each.</summary>
        public bool IsLines { get; internal set; }
        /// <summary>Seen from behind too (the model's things; a room's surface is not, nor a see-through luminaire, whose far side would show through).</summary>
        public bool IsTwoSided { get; internal set; }
        /// <summary>A thing of the model: where it lies in a calculated surface it is the one that is seen (<see cref="SceneRenderer.Nearer"/>).</summary>
        public bool IsModel { get; internal set; }
        /// <summary><see cref="SceneObject.Order"/>.</summary>
        public int Order { get; internal set; }
        /// <summary>Set for doors and windows, which are hidden with their walls (<see cref="SceneObject.IsSeenFrom"/>).</summary>
        public SceneObject Object { get; internal set; }
    }

    /// <summary>
    /// A <see cref="SurfaceScene"/> as triangles for the window's 3D view, which the graphics card draws: only the camera changes
    /// while one moves. The colours are those of <see cref="SceneRenderer"/>. The light is not a picture on the surface: each
    /// corner has a place in a row of colours, so colours change between the points as the value does.
    /// </summary>
    public static class SceneGeometry
    {
        /// <summary>Colours in a row.</summary>
        public const int Shades = 8192;

        /// <summary>A row of false colours goes from the first value to the second, evenly in the logarithm: beyond them the colour does not change.</summary>
        public const double LeastValue = 0.05, MostValue = 20000;

        /// <summary>Where a value is in a row of false colours. The graphics card's program does the same (<c>Direct3DView</c>).</summary>
        public static double PlaceOf(double value) => Math.Max(0, Math.Min(1, Math.Log(Math.Max(value, LeastValue) / LeastValue) / Math.Log(MostValue / LeastValue)));

        /// <summary>Width of the lines where surfaces meet, metres.</summary>
        const double LineM = 0.006;

        public static List<SceneMesh> Build(SurfaceScene scene, SceneStyle style)
        {
            var shader = new SceneShader(scene, style);
            var meshes = new List<SceneMesh>();
            bool colours = style.Shading == SceneShading.FalseColours;
            ScenePlane plane = style.ShownPlane;
            foreach (IGrouping<ScenePart, ScenePiece> part in (plane == null ? scene.Pieces : scene.Pieces.Concat(plane.Pieces))
                         .GroupBy(p => colours && p.Lux != null && p.Part != ScenePart.CalculationSurface ? ScenePart.Floor : p.Part))
            {
                var m = new Builder();
                bool isValue = colours && part.First().Lux != null;
                foreach (ScenePiece p in part) m.Add(p, lux => p.Lux == null ? 0.5f : (float)(isValue ? shader.ValueOf(p, lux) : shader.PlaceOf(p, lux)));
                SceneMesh made = m.Finish(isValue ? ValueRow(style.Scale, shader.IsSeamless(part.Key)) : Row(q => shader.Surface(part.Key, q)), false);
                made.IsValue = isValue;
                meshes.Add(made);
            }
            foreach (SceneMark mark in plane?.Marks ?? new List<SceneMark>())
            {
                double[] ink = SceneShader.Linear(mark.Colour);
                meshes.Add(new SceneMesh
                {
                    Points = mark.Points, Triangles = mark.Corners, Place = Enumerable.Repeat(0.5f, mark.Points.Length / 3).ToArray(), Colours = Row(q => ink), IsLines = mark.IsLines, IsTwoSided = true
                });
            }
            meshes.Add(Lines(scene));
            foreach (SceneObject o in scene.Objects.OrderBy(o => o.Transparency))
                meshes.Add(new SceneMesh
                {
                    Points = o.Points, Triangles = o.Triangles, Place = o.Light.Select(v => (float)shader.PlaceOf(o, v)).ToArray(), Object = o.Walls.Count > 0 ? o : null,
                    Colours = Row(q => shader.ObjectColour(o, q), 1 - o.Transparency), IsTransparent = o.Transparency > 0, IsTwoSided = !o.IsFaint, IsModel = true, Order = o.Order
                });
            return meshes.Where(m => m.Triangles.Length > 0).OrderBy(m => m.IsTransparent).ToList();
        }

        /// <summary>The false colours as they are, by the logarithm of their value.</summary>
        static byte[] ValueRow(FalseColourScale scale, bool seamless)
        {
            var row = new byte[Shades * 4];
            for (int i = 0; i < Shades; i++)
            {
                Rgba c = scale.ColourOf(LeastValue * Math.Pow(MostValue / LeastValue, (i + 0.5) / Shades), seamless);
                row[i * 4] = c.B; row[i * 4 + 1] = c.G; row[i * 4 + 2] = c.R; row[i * 4 + 3] = 255;
            }
            return row;
        }

        static byte[] Row(Func<double, double[]> colour, double opacity = 1)
        {
            var row = new byte[Shades * 4];
            for (int i = 0; i < Shades; i++)
            {
                double[] c = colour((i + 0.5) / Shades);
                for (int k = 0; k < 3; k++) row[i * 4 + k] = SceneRenderer.ToSrgb((float)c[2 - k]);
                row[i * 4 + 3] = (byte)Math.Round(255 * opacity);
            }
            return row;
        }

        sealed class Builder
        {
            readonly List<float> _points = new List<float>(), _place = new List<float>();
            readonly List<int> _triangles = new List<int>();

            public int Corner(Vec3 p, float place)
            {
                _points.Add((float)p.X); _points.Add((float)p.Y); _points.Add((float)p.Z);
                _place.Add(place);
                return _place.Count - 1;
            }

            public void Triangle(int a, int b, int c) { _triangles.Add(a); _triangles.Add(b); _triangles.Add(c); }

            public void Add(ScenePiece p, Func<double, float> place)
            {
                bool turned = Vec3.Dot(Vec3.Cross(p.U, p.V), p.Normal) < 0;
                var corners = new Dictionary<(double, double), int>();
                foreach (Vec2[] cell in Cells(p, Divisions(p)))
                {
                    int first = -1, last = -1;
                    foreach (Vec2 q in cell)
                    {
                        var key = (Math.Round(q.X, 9), Math.Round(q.Y, 9));
                        if (!corners.TryGetValue(key, out int c)) corners[key] = c = Corner(p.At + p.U * q.X + p.V * q.Y, place(p.LuxAt(q.X, q.Y)));
                        if (first < 0) first = c;
                        else if (last < 0) last = c;
                        else { if (turned) Triangle(first, c, last); else Triangle(first, last, c); last = c; }
                    }
                }
            }

            public SceneMesh Finish(byte[] colours, bool transparent) => new SceneMesh
            {
                Points = _points.ToArray(), Place = _place.ToArray(), Triangles = _triangles.ToArray(), Colours = colours, IsTransparent = transparent
            };
        }

        /// <summary>
        /// Divides a piece into convex cells (shares of its sides, counter-clockwise), no larger than its grid of values, without what
        /// is outside its outline and its openings.
        /// </summary>
        public static List<Vec2[]> Cells(ScenePiece p) => Cells(p, p.Lux == null ? 1 : p.Steps - 1);

        /// <summary>
        /// The fewest equal parts of a piece's sides between which the light changes evenly: where the points between two others are
        /// within a hundredth of the straight line, they need no triangles of their own.
        /// </summary>
        public static int Divisions(ScenePiece p)
        {
            if (p.Lux == null) return 1;
            int n = p.Steps - 1, size = p.Steps;
            double least = p.Lux.Max() * 0.002;
            for (int parts = 1; parts < n; parts++)
            {
                if (n % parts != 0) continue;
                int step = n / parts;
                bool even = true;
                for (int y = 0; y < size && even; y++)
                    for (int x = 0; x < size && even; x++)
                    {
                        int x0 = Math.Min(n - step, x / step * step), y0 = Math.Min(n - step, y / step * step);
                        double fx = (double)(x - x0) / step, fy = (double)(y - y0) / step;
                        double between = (p.Lux[y0 * size + x0] * (1 - fx) + p.Lux[y0 * size + x0 + step] * fx) * (1 - fy) +
                                         (p.Lux[(y0 + step) * size + x0] * (1 - fx) + p.Lux[(y0 + step) * size + x0 + step] * fx) * fy;
                        double value = p.Lux[y * size + x];
                        even = Math.Abs(between - value) <= Math.Max(least, value * 0.01);
                    }
                if (even) return parts;
            }
            return n;
        }

        /// <summary>A piece as parts without inner corners, n by n for its light, counter-clockwise in shares of its sides.</summary>
        internal static List<Vec2[]> Cells(ScenePiece p, int n)
        {
            var cells = new List<Vec2[]>();
            Vec2[][] rings = p.IsRound ? new[] { Enumerable.Range(0, 40).Select(i => new Vec2(0.5 + 0.5 * Math.Cos(Math.PI * i / 20), 0.5 + 0.5 * Math.Sin(Math.PI * i / 20))).ToArray() } : p.Rings;
            if (rings == null && p.Holes == null)
            {
                for (int k = 0; k < n; k++)
                    for (int i = 0; i < n; i++)
                    {
                        double s0 = (double)i / n, s1 = (i + 1.0) / n, t0 = (double)k / n, t1 = (k + 1.0) / n;
                        cells.Add(new[] { new Vec2(s0, t0), new Vec2(s1, t0), new Vec2(s1, t1), new Vec2(s0, t1) });
                    }
                return cells;
            }
            rings = rings ?? new[] { new[] { new Vec2(0, 0), new Vec2(1, 0), new Vec2(1, 1), new Vec2(0, 1) } };
            // Between two neighbouring heights no outline has a corner, so each part between two of its edges is a trapezium
            IEnumerable<double> heights = Enumerable.Range(0, n + 1).Select(i => (double)i / n).Concat(rings.SelectMany(r => r.Select(q => q.Y)));
            if (p.Holes != null) heights = heights.Concat(p.Holes.SelectMany(h => new[] { h[1], h[3] }));
            double[] t = heights.Where(y => y >= 0 && y <= 1).OrderBy(y => y).ToArray();
            for (int k = 0; k + 1 < t.Length; k++)
            {
                double lo = t[k], hi = t[k + 1], middle = (lo + hi) / 2;
                if (hi - lo < 1e-9) continue;
                var edges = new List<(double Lo, double Hi)>();
                foreach (Vec2[] r in rings)
                    for (int i = 0, j = r.Length - 1; i < r.Length; j = i++)
                    {
                        Vec2 a = r[j], b = r[i];
                        if ((a.Y > middle) == (b.Y > middle)) continue;
                        double At(double y) => Math.Max(0, Math.Min(1, a.X + (b.X - a.X) * (y - a.Y) / (b.Y - a.Y)));
                        edges.Add((At(lo), At(hi)));
                    }
                edges.Sort((a, b) => (a.Lo + a.Hi).CompareTo(b.Lo + b.Hi));
                List<double[]> holes = p.Holes?.Where(h => h[1] < middle && h[3] > middle).OrderBy(h => h[0]).ToList();
                for (int i = 0; i + 1 < edges.Count; i += 2)
                {
                    var slab = new List<Vec2> { new Vec2(edges[i].Lo, lo), new Vec2(edges[i + 1].Lo, lo), new Vec2(edges[i + 1].Hi, hi), new Vec2(edges[i].Hi, hi) };
                    double from = 0;
                    if (holes != null)
                        foreach (double[] h in holes)
                        {
                            if (h[0] > from) Columns(slab, from, h[0], n, cells);
                            from = Math.Max(from, h[2]);
                        }
                    if (from < 1) Columns(slab, from, 1, n, cells);
                }
            }
            return cells;
        }

        /// <summary>Cuts the part of a trapezium between two places along U at the columns of the grid of values.</summary>
        static void Columns(List<Vec2> slab, double from, double to, int n, List<Vec2[]> cells)
        {
            for (int i = Math.Max(0, (int)(from * n)); i < n && (double)i / n < to; i++)
            {
                List<Vec2> cell = Cut(Cut(slab, Math.Max(from, (double)i / n), true), Math.Min(to, (i + 1.0) / n), false);
                double area = 0;
                for (int k = 0; k < cell.Count; k++) area += Vec2.Cross(cell[k], cell[(k + 1) % cell.Count]);
                if (cell.Count >= 3 && area > 1e-12) cells.Add(cell.ToArray());
            }
        }

        static List<Vec2> Cut(List<Vec2> p, double x, bool above)
        {
            var q = new List<Vec2>();
            for (int i = 0; i < p.Count; i++)
            {
                Vec2 a = p[i], b = p[(i + 1) % p.Count];
                bool ia = above ? a.X >= x : a.X <= x, ib = above ? b.X >= x : b.X <= x;
                if (ia) q.Add(a);
                if (ia != ib) q.Add(new Vec2(x, a.Y + (b.Y - a.Y) * (x - a.X) / (b.X - a.X)));
            }
            return q;
        }

        /// <summary>Thin dark lines in the corners of the rooms, on the surfaces that meet there.</summary>
        static SceneMesh Lines(SurfaceScene scene)
        {
            var m = new Builder();
            void Strip(Vec3 a, Vec3 b, Vec3 across, Vec3 facing)
            {
                Vec3 up = facing * 0.0015, w = across * LineM;
                if (Vec3.Dot(Vec3.Cross(b - a, across), facing) < 0) { Vec3 c = a; a = b; b = c; }
                int i = m.Corner(a + up, 0.5f), j = m.Corner(b + up, 0.5f), k = m.Corner(b + up + w, 0.5f), l = m.Corner(a + up + w, 0.5f);
                m.Triangle(i, j, k); m.Triangle(i, k, l);
            }
            var walls = scene.Pieces.Where(p => p.Part == ScenePart.Wall || p.Part == ScenePart.Glazing).ToLookup(p => p.Room);
            for (int r = 0; r < scene.Rooms.Count; r++)
            {
                RoomPolygon room = scene.Rooms[r];
                double z0 = room.FloorElevationM, z1 = z0 + (r < scene.CeilingHeights.Length ? scene.CeilingHeights[r] : 0);
                foreach (List<Vec2> ring in room.Rings())
                    for (int i = 0; i < ring.Count; i++)
                    {
                        Vec2 a = ring[i], b = ring[(i + 1) % ring.Count], d = b - a;
                        if (d.Length < 0.02) continue;
                        d = d.Normalized();
                        var inside = new Vec2(-d.Y, d.X);
                        if (!room.ContainsPoint((a + b) * 0.5 + inside * 0.01)) inside = inside * -1;
                        // Only where there is a wall: the edge may be open to the next room
                        foreach (var g in walls[r].Where(p => Math.Abs(Vec3.Dot(p.Normal, new Vec3(inside.X, inside.Y, 0)) - 1) < 1e-3 &&
                                     Math.Abs(Vec2.Dot(new Vec2(p.At.X, p.At.Y) - a, inside)) < 0.02).GroupBy(p => p.Face))
                        {
                            double[] at = g.SelectMany(p => new[] { p.At, p.At + p.U }).Select(p => Vec2.Dot(new Vec2(p.X, p.Y) - a, d)).ToArray();
                            double from = Math.Max(0, at.Min()), to = Math.Min(Vec2.Distance(a, b), at.Max()), top = Math.Min(z1, g.Max(p => p.At.Z + p.V.Z));
                            if (to - from < 0.01) continue;
                            Vec3 P(double s, double z) => new Vec3(a.X + d.X * s, a.Y + d.Y * s, z);
                            Vec3 inner = new Vec3(inside.X, inside.Y, 0), along = new Vec3(d.X, d.Y, 0);
                            Strip(P(from, z0), P(to, z0), Vec3.UnitZ, inner);
                            Strip(P(from, z0), P(to, z0), inner, Vec3.UnitZ);
                            if (top > z1 - 0.02) { Strip(P(from, z1), P(to, z1), -Vec3.UnitZ, inner); Strip(P(from, z1), P(to, z1), inner, -Vec3.UnitZ); }
                            Strip(P(from, z0), P(from, top), along, inner);
                            Strip(P(to, z0), P(to, top), -along, inner);
                        }
                    }
            }
            return m.Finish(Row(q => new double[] { 0, 0, 0 }, 0.4), true);
        }
    }
}
