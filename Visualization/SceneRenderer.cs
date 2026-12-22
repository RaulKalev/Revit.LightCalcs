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
        /// <summary>The illuminance the colours run from and to, lx (<see cref="SceneRenderer.Range"/>).</summary>
        public double MinLux { get; set; }
        public double MaxLux { get; set; }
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
    }

    /// <summary>
    /// Draws a <see cref="SurfaceScene"/> without a graphics card, so the window, the report and the harness show the same
    /// picture. A surface is only seen from its lit side: from outside one looks through the nearest walls into the rooms.
    /// </summary>
    public static class SceneRenderer
    {
        const double Near = 0.03;

        /// <summary>The colour range of a scene, as in the plan (<see cref="HeatmapMath.ComputeViewerRange(double[], ResultQuantity)"/>).</summary>
        public static (double Min, double Max) Range(SurfaceScene scene) => HeatmapMath.ComputeViewerRange(scene.Values(), ResultQuantity.Illuminance);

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
            List<Seen> seen = Project(scene, camera, w, h, scale);

            const int band = 16;
            int bands = (h + band - 1) / band;
            var inBand = new List<Seen>[bands];
            for (int b = 0; b < bands; b++) inBand[b] = new List<Seen>();
            foreach (Seen s in seen)
                for (int b = s.Top / band; b <= s.Bottom / band; b++) inBand[b].Add(s);

            var colours = new Shader(scene, style);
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
            });
            return Finish(pixels, face, w, h, k);
        }

        /// <summary>What is at a pixel of the picture; null for nothing.</summary>
        public static SceneHit Pick(SurfaceScene scene, SceneCamera camera, int width, int height, double x, double y)
        {
            double scale = 2 * Math.Tan(camera.FieldOfViewDeg * Math.PI / 360) / Math.Max(1, height);
            Vec3 ray = camera.Forward + camera.Right * ((x - width * 0.5) * scale) + camera.Up * ((height * 0.5 - y) * scale);
            SceneHit best = null;
            double nearest = double.MaxValue;
            foreach (ScenePiece p in scene.Pieces)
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
            return best;
        }

        static List<Seen> Project(SurfaceScene scene, SceneCamera camera, int w, int h, double scale)
        {
            Vec3 f = camera.Forward, r = camera.Right, up = camera.Up, eye = camera.Eye;
            V See(Vec3 v) => new V(Vec3.Dot(v, r), Vec3.Dot(v, up), Vec3.Dot(v, f));
            var list = new List<Seen>();
            var outline = new List<V>();
            foreach (ScenePiece p in scene.Pieces)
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

        // ------------------------------------------------------------------ colours

        /// <summary>Colours as linear light, 0..1.</summary>
        sealed class Shader
        {
            readonly SceneStyle _style;
            readonly double _exposure;
            readonly float[] _background;
            readonly float[][] _gradient;

            // How the surfaces are tinted. Only a look: the calculation knows one reflectance and no colour
            static readonly double[] FloorTint = { 1.00, 0.90, 0.78 }, WallTint = { 1.00, 0.985, 0.955 }, CeilingTint = { 1, 1, 1 }, GlassTint = { 0.10, 0.16, 0.20 },
                BodyTint = { 0.42, 0.43, 0.45 }, LitTint = { 1.0, 0.985, 0.94 };

            public Shader(SurfaceScene scene, SceneStyle style)
            {
                _style = style;
                _background = new[] { Linear(style.Background.R), Linear(style.Background.G), Linear(style.Background.B) };
                double light = 0, area = 0;
                foreach (ScenePiece p in scene.Pieces.Where(p => p.Lux != null && p.Part != ScenePart.Glazing && p.Part != ScenePart.Ceiling))
                {
                    light += p.Reflectance * p.MeanLux * p.AreaM2; area += p.AreaM2;
                }
                _exposure = light > 0 ? 0.62 * style.Brightness * area / light : 0;
                _gradient = Enumerable.Range(0, 1025).Select(i => HeatmapMath.SampleGradient(i / 1024.0)).Select(c => new[] { Linear(c.R), Linear(c.G), Linear(c.B) }).ToArray();
            }

            public void Background(float[] to, int at) { to[at] = _background[0]; to[at + 1] = _background[1]; to[at + 2] = _background[2]; }

            public void Of(ScenePiece p, double s, double t, float[] to, int at)
            {
                if (p.Lux == null)
                {
                    double[] tint = p.Part == ScenePart.LuminousOpening ? LitTint : BodyTint;
                    for (int i = 0; i < 3; i++) to[at + i] = (float)tint[i];
                    return;
                }
                double lux = p.LuxAt(s, t);
                if (_style.Shading == SceneShading.FalseColours)
                {
                    double share = _style.MaxLux > _style.MinLux ? (lux - _style.MinLux) / (_style.MaxLux - _style.MinLux) : 0;
                    float[] c = _gradient[(int)(1024 * Math.Max(0, Math.Min(1, share)))];
                    to[at] = c[0]; to[at + 1] = c[1]; to[at + 2] = c[2];
                    return;
                }
                if (p.Part == ScenePart.Glazing) { for (int i = 0; i < 3; i++) to[at + i] = (float)GlassTint[i]; return; }
                double[] colour = p.Part == ScenePart.Floor ? FloorTint : p.Part == ScenePart.Ceiling ? CeilingTint : WallTint;
                double x = _exposure * p.Reflectance * lux;
                // Bright spots run into white softly, as on film
                for (int i = 0; i < 3; i++) to[at + i] = (float)(1 - Math.Exp(-x * colour[i]));
            }

            static float Linear(byte v) { double c = v / 255.0; return (float)(c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4)); }
        }

        static readonly byte[] Srgb = Enumerable.Range(0, 4097).Select(i =>
        {
            double c = i / 4096.0;
            return (byte)Math.Round(255 * (c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055));
        }).ToArray();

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
                            bool edge = (sx + 1 < w && face[at + 1] != f) || (sy + 1 < h && face[at + w] != f);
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
