using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LightCalcs.Compute;
using LightCalcs.Domain;

namespace LightCalcs.Visualization
{
    /// <summary>How the surfaces are coloured. Stored with the user's view: append-only.</summary>
    public enum SceneShading
    {
        /// <summary>As bright as the light they reflect.</summary>
        Light = 0,
        /// <summary>The colour of their illuminance.</summary>
        FalseColours = 1
    }

    public sealed class SceneStyle
    {
        public SceneShading Shading { get; set; }
        /// <summary>The false colours.</summary>
        public FalseColourScale Scale { get; set; } = FalseColourScale.Standard;
        /// <summary>The false colours run into each other instead of changing in steps.</summary>
        public bool IsSeamless { get; set; }
        /// <summary>The false colours show luminance (cd/m²) instead of illuminance: what the surfaces reflect, evenly to all sides.</summary>
        public bool IsLuminance { get; set; }
        /// <summary>The calculation surfaces, drawn with false colours of illuminance; null = none.</summary>
        public ScenePlane Plane { get; set; }

        /// <summary>The calculation surfaces when they are to be drawn; they have no reflectance and so no luminance.</summary>
        internal ScenePlane ShownPlane => Shading == SceneShading.FalseColours && !IsLuminance ? Plane : null;
        /// <summary>Makes the picture brighter (above 1) or darker; false colours do not change.</summary>
        public double Brightness { get; set; } = 1;
        public Rgba Background { get; set; } = new Rgba(255, 255, 255);
        /// <summary>Points calculated along each side of a pixel: 2 gives smooth edges, 1 is faster.</summary>
        public int Samples { get; set; } = 2;
    }

    /// <summary>A finished picture: 4 bytes per pixel (blue, green, red, 255), top row first.</summary>
    public sealed class SceneImage
    {
        public int Width { get; internal set; }
        public int Height { get; internal set; }
        public byte[] Bgra { get; internal set; }
    }

    /// <summary>What is at a point of the picture.</summary>
    public sealed class SceneHit
    {
        public ScenePiece Piece { get; internal set; }
        public Vec3 Point { get; internal set; }
        /// <summary>Illuminance there, lx; NaN on a luminaire.</summary>
        public double Lux { get; internal set; }
        /// <summary>Something of the model stands in front of it.</summary>
        public bool IsHidden { get; internal set; }
    }

    /// <summary>
    /// Draws a <see cref="SurfaceScene"/> without a graphics card, so the window, the report and the harness show the same
    /// picture. A surface is only seen from its lit side: from outside one looks through the nearest walls into the rooms.
    /// </summary>
    public static class SceneRenderer
    {
        const double Near = 0.03;

        /// <summary>A piece as the camera sees it: for a ray (x, y, 1) its distance and place on the piece follow from three products.</summary>
        sealed class Seen
        {
            public ScenePiece Piece;
            public double Nx, Ny, Nz, On, Ax, Ay, Az, Oa, Bx, By, Bz, Ob;
            public double[] X, Y;            // the outline in pixels
            public int Top, Bottom;
        }

        struct V { public double X, Y, Z; public V(double x, double y, double z) { X = x; Y = y; Z = z; } }
        static V Cross(V a, V b) => new V(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        static double Dot(V a, V b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static SceneImage Render(SurfaceScene scene, SceneCamera camera, int width, int height, SceneStyle style)
        {
            int k = Math.Max(1, Math.Min(4, style.Samples)), w = Math.Max(1, width) * k, h = Math.Max(1, height) * k;
            double scale = 2 * Math.Tan(camera.FieldOfViewDeg * Math.PI / 360) / h;       // a pixel at distance 1
            ScenePlane plane = style.ShownPlane;
            List<Seen> seen = Project(plane == null ? scene.Pieces : scene.Pieces.Concat(plane.Pieces), camera, w, h, scale);

            const int band = 16;
            int bands = (h + band - 1) / band;
            var inBand = new List<Seen>[bands];
            for (int b = 0; b < bands; b++) inBand[b] = new List<Seen>();
            foreach (Seen s in seen)
                for (int b = s.Top / band; b <= s.Bottom / band; b++) inBand[b].Add(s);

            var colours = new SceneShader(scene, style);
            List<Thing>[] things = Things(scene, plane, camera, colours, w, h, scale, band, bands, k);
            var pixels = new float[w * h * 3];
            var face = new int[w * h];
            Parallel.For(0, bands, b =>
            {
                int first = b * band, rows = Math.Min(h, first + band) - first;
                var depth = new double[w * rows];
                var hit = new Seen[w * rows];
                var place = new float[w * rows * 2];
                for (int i = 0; i < depth.Length; i++) depth[i] = double.MaxValue;
                foreach (Seen s in inBand[b])
                    for (int y = Math.Max(first, s.Top); y <= Math.Min(first + rows - 1, s.Bottom); y++)
                    {
                        if (!Span(s, y + 0.5, w, out int x0, out int x1)) continue;
                        double dy = (h * 0.5 - y - 0.5) * scale;
                        for (int x = x0; x <= x1; x++)
                        {
                            double dx = (x + 0.5 - w * 0.5) * scale;
                            double far = s.On / (dx * s.Nx + dy * s.Ny + s.Nz);
                            int at = (y - first) * w + x;
                            if (!(far > Near) || far >= depth[at]) continue;
                            double u = far * (dx * s.Ax + dy * s.Ay + s.Az) - s.Oa, v = far * (dx * s.Bx + dy * s.By + s.Bz) - s.Ob;
                            if (!s.Piece.Contains(u, v)) continue;
                            depth[at] = far;
                            hit[at] = s;
                            place[at * 2] = (float)u; place[at * 2 + 1] = (float)v;
                        }
                    }
                for (int i = 0; i < hit.Length; i++)
                {
                    int at = first * w + i;
                    if (hit[i] == null) { colours.Background(pixels, at * 3); continue; }
                    face[at] = hit[i].Piece.Face;
                    colours.Of(hit[i].Piece, place[i * 2], place[i * 2 + 1], pixels, at * 3);
                }
                Draw(things[b], first, rows, w, colours, depth, pixels, face);
            });
            return Finish(pixels, face, w, h, k);
        }

        // ------------------------------------------------------------------ the model's things

        /// <summary>Instead of the number of a surface, where the model's things are: no lines are drawn around them.</summary>
        const int Model = int.MinValue;

        /// <summary>
        /// The share of the distance by which the model's things are drawn nearer: up to 1.2 mm at 10 m. What lies in exactly one place would else
        /// show in patches, because rounding would decide at each pixel. A thing comes before the calculated surface it lies in (a flush grille,
        /// a mat), the side of it that faces the eye before one that faces away (a panel without thickness), and the first thing before the next.
        /// </summary>
        public static double Nearer(int order, bool isFront) => (isFront ? 1.2e-4 : 0.6e-4) - order % NearerSteps * 1e-6;
        public const int NearerSteps = 50;

        /// <summary>A triangle in the picture: 1 / distance, and the light divided by it, are straight across the pixels.</summary>
        sealed class Thing
        {
            public SceneObject Object;
            public double[] Ink;             // for a mark on a calculation surface, which has no object
            public double[] X, Y, Near, Light;
        }

        static List<Thing>[] Things(SurfaceScene scene, ScenePlane plane, SceneCamera camera, SceneShader colours, int w, int h, double scale, int band, int bands, int lineWidth)
        {
            var result = new List<Thing>[bands];
            for (int b = 0; b < bands; b++) result[b] = new List<Thing>();
            Vec3 f = camera.Forward, r = camera.Right, up = camera.Up, eye = camera.Eye;
            foreach (SceneObject o in scene.Objects.Where(o => o.IsSeenFrom(eye)).OrderBy(o => o.Transparency))
            {
                int n = o.Points.Length / 3;
                var at = new V[n];
                var light = new double[n];
                for (int i = 0; i < n; i++)
                {
                    Vec3 p = new Vec3(o.Points[i * 3], o.Points[i * 3 + 1], o.Points[i * 3 + 2]) - eye;
                    at[i] = new V(Vec3.Dot(p, r), Vec3.Dot(p, up), Vec3.Dot(p, f));
                    light[i] = colours.PlaceOf(o, o.Light[i]);
                }
                var corner = new List<(V At, double Light)>();
                for (int t = 0; t + 2 < o.Triangles.Length; t += 3)
                {
                    corner.Clear();
                    for (int k = 0; k < 3; k++)
                    {
                        int i = o.Triangles[t + k], j = o.Triangles[t + (k + 1) % 3];
                        V a = at[i], c = at[j];
                        if (a.Z >= Near) corner.Add((a, light[i]));
                        if ((a.Z >= Near) == (c.Z >= Near)) continue;
                        double q = (Near - a.Z) / (c.Z - a.Z);
                        corner.Add((new V(a.X + (c.X - a.X) * q, a.Y + (c.Y - a.Y) * q, Near), light[i] + (light[j] - light[i]) * q));
                    }
                    for (int k = 1; k + 1 < corner.Count; k++)
                    {
                        var c = new[] { corner[0], corner[k], corner[k + 1] };
                        var thing = new Thing
                        {
                            Object = o, X = c.Select(q => w * 0.5 + q.At.X / q.At.Z / scale).ToArray(), Y = c.Select(q => h * 0.5 - q.At.Y / q.At.Z / scale).ToArray(),
                            Near = c.Select(q => 1 / q.At.Z).ToArray(), Light = c.Select(q => q.Light / q.At.Z).ToArray()
                        };
                        Put(thing);
                    }
                }
            }
            void Put(Thing thing)
            {
                double top = thing.Y.Min(), bottom = thing.Y.Max();
                if (bottom < 0 || top >= h || thing.X.Max() < 0 || thing.X.Min() >= w) return;
                for (int b = (int)Math.Max(0, top) / band; b <= Math.Min(h - 1, bottom) / band; b++) result[b].Add(thing);
            }
            if (plane == null) return result;
            foreach (SceneMark m in plane.Marks)
            {
                double[] ink = SceneShader.Linear(m.Colour);
                foreach (Vec3[] t in m.Shapes(camera, Near, lineWidth * scale))
                    Put(new Thing
                    {
                        Ink = ink, X = t.Select(q => w * 0.5 + q.X / q.Z / scale).ToArray(), Y = t.Select(q => h * 0.5 - q.Y / q.Z / scale).ToArray(),
                        Near = t.Select(q => 1 / q.Z).ToArray(), Light = new double[3]
                    });
            }
            return result;
        }

        static void Draw(List<Thing> things, int first, int rows, int w, SceneShader colours, double[] depth, float[] pixels, int[] face)
        {
            foreach (Thing t in things)
            {
                double[] x = t.X, y = t.Y;
                double area = (x[1] - x[0]) * (y[2] - y[0]) - (x[2] - x[0]) * (y[1] - y[0]);
                if (Math.Abs(area) < 1e-9 || (area > 0 && t.Object?.IsFaint == true)) continue;       // its far side would show through
                int y0 = (int)Math.Max(first, Math.Ceiling(y.Min() - 0.5)), y1 = (int)Math.Min(first + rows - 1, Math.Floor(y.Max() - 0.5));
                int x0 = (int)Math.Max(0, Math.Ceiling(x.Min() - 0.5)), x1 = (int)Math.Min(w - 1, Math.Floor(x.Max() - 0.5));
                double clear = t.Object?.Transparency ?? 0, nearer = t.Object == null ? 0 : Nearer(t.Object.Order, area < 0);     // y points down
                for (int j = y0; j <= y1; j++)
                    for (int i = x0; i <= x1; i++)
                    {
                        double px = i + 0.5, py = j + 0.5;
                        double b = ((px - x[0]) * (y[2] - y[0]) - (x[2] - x[0]) * (py - y[0])) / area, c = ((x[1] - x[0]) * (py - y[0]) - (px - x[0]) * (y[1] - y[0])) / area, a = 1 - b - c;
                        if (a < -1e-9 || b < -1e-9 || c < -1e-9) continue;
                        double far = 1 / (a * t.Near[0] + b * t.Near[1] + c * t.Near[2]);
                        int at = (j - first) * w + i, to = j * w + i;
                        double shown = far * (1 - nearer);
                        if (shown >= depth[at]) continue;
                        double[] colour = t.Ink ?? colours.ObjectColour(t.Object, far * (a * t.Light[0] + b * t.Light[1] + c * t.Light[2]));
                        for (int k = 0; k < 3; k++) pixels[to * 3 + k] = clear > 0 ? Mix(pixels[to * 3 + k], colour[k], clear) : (float)colour[k];
                        depth[at] = shown;               // also glass, as on a graphics card: a pane has two faces and is drawn once
                        if (clear > 0) continue;
                        face[to] = Model;
                    }
            }
        }

        /// <summary>Mixes what is behind glass with the glass as a graphics card does: the shown colours, not the light.</summary>
        static float Mix(float behind, double glass, double clear) => (float)Math.Pow(Math.Pow(Math.Max(0, behind), 1 / 2.2) * clear + Math.Pow(Math.Max(0, glass), 1 / 2.2) * (1 - clear), 2.2);

        /// <summary>Distance along a pixel's ray to the nearest thing of the model (1 = one metre ahead of the camera); infinity for none.</summary>
        static double ToThing(SurfaceScene scene, Vec3 eye, Vec3 ray)
        {
            double nearest = double.PositiveInfinity;
            const int chunk = 64 * 3;
            foreach (SceneObject o in scene.Objects)
            {
                if (!o.IsSeenFrom(eye) || o.Transparency > 0.3) continue;
                float[] box = o.Boxes(chunk), p = o.Points;
                for (int c = 0; c * 6 < box.Length; c++)
                {
                    double from = 0, to = nearest;
                    for (int k = 0; k < 3 && from <= to; k++)
                    {
                        double e = k == 0 ? eye.X : k == 1 ? eye.Y : eye.Z, d = k == 0 ? ray.X : k == 1 ? ray.Y : ray.Z, lo = box[c * 6 + k] - e, hi = box[c * 6 + k + 3] - e;
                        if (Math.Abs(d) < 1e-12) { if (lo > 0 || hi < 0) to = -1; continue; }
                        from = Math.Max(from, Math.Min(lo / d, hi / d)); to = Math.Min(to, Math.Max(lo / d, hi / d));
                    }
                    if (from > to) continue;
                    for (int t = c * chunk; t < Math.Min(o.Triangles.Length, (c + 1) * chunk); t += 3)
                    {
                        Vec3 P(int i) => new Vec3(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]);
                        Vec3 a = P(o.Triangles[t]), e1 = P(o.Triangles[t + 1]) - a, e2 = P(o.Triangles[t + 2]) - a, q = Vec3.Cross(ray, e2);
                        double det = Vec3.Dot(e1, q);
                        if (Math.Abs(det) < 1e-14) continue;
                        Vec3 s = eye - a, v = Vec3.Cross(s, e1);
                        double b = Vec3.Dot(s, q) / det, g = Vec3.Dot(ray, v) / det, far = Vec3.Dot(e2, v) / det;
                        if (b >= 0 && g >= 0 && b + g <= 1 && far > Near && far < nearest) nearest = far;
                    }
                }
            }
            return nearest;
        }

        /// <summary>What is at a pixel of the picture; null for nothing. In front of it may be furniture: then <see cref="SceneHit.IsHidden"/>.</summary>
        public static SceneHit Pick(SurfaceScene scene, SceneCamera camera, int width, int height, double x, double y, ScenePlane plane = null)
        {
            Vec3 ray = camera.Ray(x, y, width, height);
            SceneHit best = null;
            double nearest = double.MaxValue;
            foreach (ScenePiece p in plane == null ? scene.Pieces : scene.Pieces.Concat(plane.Pieces))
            {
                double facing = Vec3.Dot(ray, p.Normal);
                if (facing >= 0) continue;
                double far = Vec3.Dot(p.At - camera.Eye, p.Normal) / facing;
                if (!(far > Near) || far >= nearest) continue;
                Vec3 at = camera.Eye + ray * far, d = at - p.At;
                double s = Vec3.Dot(d, p.U) / p.U.LengthSquared, t = Vec3.Dot(d, p.V) / p.V.LengthSquared;
                if (!p.Contains(s, t)) continue;
                nearest = far;
                best = new SceneHit { Piece = p, Point = at, Lux = p.LuxAt(s, t) };
            }
            if (best != null) best.IsHidden = ToThing(scene, camera.Eye, ray) * (1 - Nearer(0, true)) < nearest;
            return best;
        }

        /// <summary>The seen point at a pixel, on a surface or on a thing in front of it; null for nothing.</summary>
        public static Vec3? PointAt(SurfaceScene scene, SceneCamera camera, int width, int height, double x, double y)
        {
            SceneHit hit = Pick(scene, camera, width, height, x, y);
            if (hit != null && !hit.IsHidden) return hit.Point;
            Vec3 ray = camera.Ray(x, y, width, height);
            double far = ToThing(scene, camera.Eye, ray);
            return double.IsInfinity(far) ? (Vec3?)null : camera.Eye + ray * far;
        }

        static List<Seen> Project(IEnumerable<ScenePiece> pieces, SceneCamera camera, int w, int h, double scale)
        {
            Vec3 f = camera.Forward, r = camera.Right, up = camera.Up, eye = camera.Eye;
            V See(Vec3 v) => new V(Vec3.Dot(v, r), Vec3.Dot(v, up), Vec3.Dot(v, f));
            var list = new List<Seen>();
            var outline = new List<V>();
            foreach (ScenePiece p in pieces)
            {
                if (Vec3.Dot(p.Normal, eye - p.At) <= 0) continue;
                V o = See(p.At - eye), u = See(p.U), v = See(p.V), n = Cross(u, v);
                V a = Cross(v, n), b = Cross(n, u);
                double ua = Dot(u, a), vb = Dot(v, b);
                if (Math.Abs(ua) < 1e-15 || Math.Abs(vb) < 1e-15) continue;

                outline.Clear();
                var ring = new[] { o, new V(o.X + u.X, o.Y + u.Y, o.Z + u.Z), new V(o.X + u.X + v.X, o.Y + u.Y + v.Y, o.Z + u.Z + v.Z), new V(o.X + v.X, o.Y + v.Y, o.Z + v.Z) };
                for (int i = 0; i < 4; i++)
                {
                    V c = ring[i], d = ring[(i + 1) % 4];
                    if (c.Z >= Near) outline.Add(c);
                    if ((c.Z >= Near) != (d.Z >= Near))
                    {
                        double q = (Near - c.Z) / (d.Z - c.Z);
                        outline.Add(new V(c.X + (d.X - c.X) * q, c.Y + (d.Y - c.Y) * q, Near));
                    }
                }
                if (outline.Count < 3) continue;
                double[] px = outline.Select(c => w * 0.5 + c.X / c.Z / scale).ToArray(), py = outline.Select(c => h * 0.5 - c.Y / c.Z / scale).ToArray();
                double top = py.Min(), bottom = py.Max();
                if (bottom < 0 || top > h || px.Max() < 0 || px.Min() > w) continue;
                list.Add(new Seen
                {
                    Piece = p, X = px, Y = py, Top = (int)Math.Max(0, Math.Floor(top)), Bottom = (int)Math.Min(h - 1, Math.Floor(bottom)),
                    Nx = n.X, Ny = n.Y, Nz = n.Z, On = Dot(o, n),
                    Ax = a.X / ua, Ay = a.Y / ua, Az = a.Z / ua, Oa = Dot(o, a) / ua,
                    Bx = b.X / vb, By = b.Y / vb, Bz = b.Z / vb, Ob = Dot(o, b) / vb
                });
            }
            return list;
        }

        /// <summary>The pixels of a row a convex outline may cover, one more on each side; <see cref="ScenePiece.Contains"/> decides.</summary>
        static bool Span(Seen s, double y, int w, out int x0, out int x1)
        {
            double lo = double.MaxValue, hi = double.MinValue;
            int n = s.X.Length;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                double a = s.Y[i], b = s.Y[j];
                // The row is a pixel high, so that thin pieces are not missed at their tips
                double from = Math.Max(Math.Min(a, b), y - 0.5), to = Math.Min(Math.Max(a, b), y + 0.5);
                if (from > to) continue;
                double xa = Math.Abs(b - a) < 1e-12 ? s.X[i] : s.X[i] + (s.X[j] - s.X[i]) * (from - a) / (b - a);
                double xb = Math.Abs(b - a) < 1e-12 ? s.X[j] : s.X[i] + (s.X[j] - s.X[i]) * (to - a) / (b - a);
                lo = Math.Min(lo, Math.Min(xa, xb)); hi = Math.Max(hi, Math.Max(xa, xb));
            }
            x0 = (int)Math.Max(0, Math.Min(w, Math.Floor(lo) - 1));
            x1 = (int)Math.Min(w - 1, Math.Max(-1, Math.Floor(hi) + 1));
            return lo <= hi && x0 <= x1;
        }

        static readonly byte[] Srgb = Enumerable.Range(0, 4097).Select(i =>
        {
            double c = i / 4096.0;
            return (byte)Math.Round(255 * (c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055));
        }).ToArray();

        internal static byte ToSrgb(float v) => Srgb[(int)Math.Max(0, Math.Min(4096, v * 4096))];

        /// <summary>Draws a thin line where two surfaces meet and joins the samples of each pixel.</summary>
        static SceneImage Finish(float[] px, int[] face, int w, int h, int k)
        {
            const float line = 0.45f;
            int width = w / k, height = h / k;
            var bytes = new byte[width * height * 4];
            Parallel.For(0, height, y =>
            {
                for (int x = 0; x < width; x++)
                {
                    float r = 0, g = 0, b = 0;
                    for (int j = 0; j < k; j++)
                        for (int i = 0; i < k; i++)
                        {
                            int sx = x * k + i, sy = y * k + j, at = sy * w + sx, f = face[at];
                            bool edge = f != Model && ((sx + 1 < w && face[at + 1] != f && face[at + 1] != Model) || (sy + 1 < h && face[at + w] != f && face[at + w] != Model));
                            float m = edge ? line : 1f;
                            r += px[at * 3] * m; g += px[at * 3 + 1] * m; b += px[at * 3 + 2] * m;
                        }
                    int to = (y * width + x) * 4;
                    float n = 4096f / (k * k);
                    bytes[to] = Srgb[(int)Math.Min(4096, b * n)];
                    bytes[to + 1] = Srgb[(int)Math.Min(4096, g * n)];
                    bytes[to + 2] = Srgb[(int)Math.Min(4096, r * n)];
                    bytes[to + 3] = 255;
                }
            });
            return new SceneImage { Width = width, Height = height, Bgra = bytes };
        }
    }
}
