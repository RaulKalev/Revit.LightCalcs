using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Report;

namespace LightCalcs.Visualization
{
    /// <summary>Lines or triangles of one colour on a calculation surface in the 3D view, seen from both sides and as bright everywhere.</summary>
    public sealed class SceneMark
    {
        /// <summary>x, y, z of each point, metres.</summary>
        public float[] Points { get; internal set; }
        /// <summary>The points of each triangle, or the two ends of each line.</summary>
        public int[] Corners { get; internal set; }
        public bool IsLines { get; internal set; }
        public Rgba Colour { get; internal set; }

        /// <summary>
        /// The triangles as the camera sees them (right, up, ahead), without what is nearer than <paramref name="near"/>. Lines become
        /// strips <paramref name="width"/> wide at a distance of 1, so they are equally wide in the whole picture.
        /// </summary>
        public IEnumerable<Vec3[]> Shapes(SceneCamera camera, double near, double width)
        {
            Vec3 f = camera.Forward, r = camera.Right, up = camera.Up, eye = camera.Eye;
            var seen = new Vec3[Points.Length / 3];
            for (int i = 0; i < seen.Length; i++)
            {
                Vec3 p = new Vec3(Points[i * 3], Points[i * 3 + 1], Points[i * 3 + 2]) - eye;
                seen[i] = new Vec3(Vec3.Dot(p, r), Vec3.Dot(p, up), Vec3.Dot(p, f));
            }
            Vec3 Cut(Vec3 a, Vec3 b) => a + (b - a) * ((near - a.Z) / (b.Z - a.Z));
            for (int i = 0; i < Corners.Length; i += IsLines ? 2 : 3)
            {
                Vec3 a = seen[Corners[i]], b = seen[Corners[i + 1]];
                if (!IsLines)
                {
                    Vec3 c = seen[Corners[i + 2]];
                    if (a.Z >= near && b.Z >= near && c.Z >= near) yield return new[] { a, b, c };
                    continue;
                }
                if (a.Z < near && b.Z < near) continue;
                if (a.Z < near) a = Cut(b, a); else if (b.Z < near) b = Cut(a, b);
                double dx = b.X / b.Z - a.X / a.Z, dy = b.Y / b.Z - a.Y / a.Z, length = Math.Sqrt(dx * dx + dy * dy);
                if (length < 1e-12) continue;
                Vec3 side = new Vec3(-dy, dx, 0) * (width / 2 / length);
                yield return new[] { a - side * a.Z, b - side * b.Z, b + side * b.Z };
                yield return new[] { a - side * a.Z, b + side * b.Z, a + side * a.Z };
            }
        }
    }

    /// <summary>
    /// The calculation surfaces in the 3D view, as DIALux evo shows them with false colours: the calculated values in steps where they
    /// were calculated, with their isolines, the lines' values and the room's name lying on them.
    /// </summary>
    public sealed class ScenePlane
    {
        /// <summary>How far a surface lies above the floor when it was calculated on the floor, and the lines above the surface, metres.</summary>
        const double AboveFloor = 0.006, AboveSurface = 0.004;
        static readonly Rgba Black = new Rgba(0, 0, 0), White = new Rgba(255, 255, 255), Blue = new Rgba(0, 0, 255);

        public List<ScenePiece> Pieces { get; } = new List<ScenePiece>();
        public List<SceneMark> Marks { get; } = new List<SceneMark>();

        /// <summary>The surfaces of a result (<paramref name="picture"/>, illuminance) in a scene of the same job; null when there are none.</summary>
        public static ScenePlane Of(SurfaceScene scene, PlanPicture picture)
        {
            var plane = new ScenePlane();
            Marker black = new Marker(), white = new Marker(), names = new Marker();
            foreach (PlanSurface s in picture.Surfaces)
            {
                double floor = s.Room >= 0 && s.Room < scene.Rooms.Count ? scene.Rooms[s.Room].FloorElevationM : s.Elevation, z = Math.Max(s.Elevation, floor + AboveFloor);
                plane.Pieces.Add(Piece(s, z));
                z += AboveSurface;
                double x0 = s.Rings.Min(r => r.Min(v => v.X)), x1 = s.Rings.Max(r => r.Max(v => v.X)), y0 = s.Rings.Min(r => r.Min(v => v.Y)), y1 = s.Rings.Max(r => r.Max(v => v.Y));
                double size = Math.Min(x1 - x0, y1 - y0), digits = Math.Max(0.06, Math.Min(0.2, size * 0.03));

                // The name in the middle, as large as the room allows
                double widest = StrokeFont.Width(s.Name), name = widest > 0 ? Math.Max(0.1, Math.Min(Math.Min(0.4, size * 0.1), (x1 - x0) * 0.5 / widest)) : 0;
                if (name > 0) names.Write(s.Name, s.NameAt, 0, name, z, name * 0.12);

                if (s.HasOutline) foreach (List<Vec2> r in s.Rings) black.Line(r, z, true);
                var taken = new List<(Vec2 At, double Radius)>();
                foreach (FigureIsoline l in Enumerable.Reverse(s.Lines))
                {
                    Marker ink = l.IsOnDark ? white : black;
                    double width = StrokeFont.Width(l.Label) * digits;
                    foreach (List<Vec2> line in l.Lines)
                    {
                        ink.Line(line, z, false);
                        foreach (LineLabel label in LineLabels.Along(line, width, digits, digits * 32, false, (p, radius) =>
                            s.Contains(p) && !taken.Any(t => Vec2.Distance(t.At, p) < t.Radius + radius)
                            && !(name > 0 && Math.Abs(p.X - s.NameAt.X) < widest * name / 2 + radius && Math.Abs(p.Y - s.NameAt.Y) < name / 2 + radius)))
                        {
                            ink.Write(l.Label, label.At, label.Angle, digits, z, 0);
                            taken.Add((label.At, width / 2));
                        }
                    }
                }
            }
            plane.Marks.AddRange(new[] { black.Finish(true, Black), white.Finish(true, White), names.Finish(false, Blue) }.Where(m => m.Corners.Length > 0));
            return plane.Pieces.Count > 0 ? plane : null;
        }

        static ScenePiece Piece(PlanSurface s, double z)
        {
            double x0 = s.Rings.Min(r => r.Min(v => v.X)), x1 = s.Rings.Max(r => r.Max(v => v.X)), y0 = s.Rings.Min(r => r.Min(v => v.Y)), y1 = s.Rings.Max(r => r.Max(v => v.Y));
            double w = x1 - x0, h = y1 - y0;
            Vec2 Share(Vec2 v) => new Vec2((v.X - x0) / w, (v.Y - y0) / h);
            int steps = (int)Math.Max(9, Math.Min(241, Math.Ceiling(Math.Max(w, h) / Math.Max(0.04, Math.Min(s.Spacing / 2, s.Fine.Spacing))) + 1));
            var lux = new float[steps * steps];
            for (int k = 0; k < steps; k++)
                for (int i = 0; i < steps; i++) lux[k * steps + i] = (float)s.ValueAt(new Vec2(x0 + w * i / (steps - 1), y0 + h * k / (steps - 1)));
            return new ScenePiece
            {
                At = new Vec3(x0, y0, z), U = new Vec3(w, 0, 0), V = new Vec3(0, h, 0), Normal = Vec3.UnitZ, Part = ScenePart.CalculationSurface, Room = s.Room, Face = 1000000 + s.Room,
                Steps = steps, Lux = lux, AreaM2 = w * h, Rings = s.Rings.Select(r => r.Select(Share).ToArray()).ToArray(),
                Holes = s.Gaps.Count == 0 ? null : s.Gaps.Select(g => new[] { Share(g[0]).X, Share(g[0]).Y, Share(g[2]).X, Share(g[2]).Y }).ToList()
            };
        }

        sealed class Marker
        {
            readonly List<float> _points = new List<float>();
            readonly List<int> _corners = new List<int>();

            int Point(Vec2 p, double z)
            {
                _points.Add((float)p.X); _points.Add((float)p.Y); _points.Add((float)z);
                return _points.Count / 3 - 1;
            }

            public void Line(List<Vec2> line, double z, bool closed)
            {
                if (line.Count < 2) return;
                int first = Point(line[0], z), last = first;
                for (int i = 1; i < line.Count; i++) { int next = Point(line[i], z); _corners.Add(last); _corners.Add(next); last = next; }
                if (closed) { _corners.Add(last); _corners.Add(first); }
            }

            /// <summary>Writes with lines, or with strips <paramref name="stroke"/> metres wide.</summary>
            public void Write(string text, Vec2 middle, double angle, double height, double z, double stroke)
            {
                var along = new Vec2(Math.Cos(angle), Math.Sin(angle));
                var up = new Vec2(-along.Y, along.X);
                double left = StrokeFont.Width(text) / 2;
                foreach (List<Vec2> s in StrokeFont.Strokes(text))
                {
                    List<Vec2> line = s.Select(p => middle + along * ((p.X - left) * height) + up * ((p.Y - 0.5) * height)).ToList();
                    if (stroke <= 0) { Line(line, z, false); continue; }
                    for (int i = 1; i < line.Count; i++)
                    {
                        Vec2 d = (line[i] - line[i - 1]).Normalized() * (stroke / 2), side = new Vec2(-d.Y, d.X), a = line[i - 1] - d, b = line[i] + d;
                        int p = Point(a - side, z), q = Point(b - side, z), t = Point(b + side, z), v = Point(a + side, z);
                        _corners.AddRange(new[] { p, q, t, p, t, v });
                    }
                }
            }

            public SceneMark Finish(bool lines, Rgba colour) => new SceneMark { Points = _points.ToArray(), Corners = _corners.ToArray(), IsLines = lines, Colour = colour };
        }
    }
}
