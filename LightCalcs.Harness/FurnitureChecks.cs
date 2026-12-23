using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Rendering;
using LightCalcs.Visualization;

namespace LightCalcs.Harness
{
    /// <summary>
    /// The 3D view with things of a model in it: a made-up desk, chair, cupboard, door and window in the largest room. Also that the
    /// triangles for the graphics card (<see cref="SceneGeometry"/>) give the picture the processor draws.
    /// </summary>
    public static class FurnitureChecks
    {
        public static void Run(ScenarioRun run, SurfaceScene scene, SceneCamera inside, SceneCamera over, int room, string dir, bool images, CheckContext ctx, Action<string> image)
        {
            PhotoModel model = Model(scene, room, inside, out Vec3 desk);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            SurfaceScene full = SceneFurnisher.Furnish(scene, model);
            double furnish = watch.Elapsed.TotalMilliseconds;
            ctx.Assert("3D furniture: the calculated values stay as they were", full.Values().SequenceEqual(scene.Values()) && scene.Objects.Count == 0 && scene.Pieces.All(p => p.Holes == null), "");

            // As a linked IFC file has them: the slab, and the room itself as a body, both generic models
            double[] pink = PhotoMaterials.Plain(model.Materials["pink"]).Colour;
            ctx.Assert("3D furniture: slabs and rooms from an IFC file are not shown as things", full.Objects.All(o => !o.Colour.SequenceEqual(pink)), "");

            // The model has one luminaire that is not calculated, as the normal ones are while emergency lighting is
            ctx.Assert("3D furniture: a luminaire of the other lighting is faint", full.Objects.Count(o => o.IsFaint) == 1, "");

            const int w = 960, h = 600;
            ScenePlane plane = ScenePlane.Of(scene, PlanPicture.Of(run.Output, ResultQuantity.Illuminance, null));
            foreach (var (name, camera, shading) in new[] { ("inside", inside, SceneShading.Light), ("inside_colours", inside, SceneShading.FalseColours), ("over", over, SceneShading.Light), ("over_colours", over, SceneShading.FalseColours) })
            {
                var style = new SceneStyle { Shading = shading, Plane = plane, Background = new Rgba(0x54, 0x54, 0x54), Samples = 2 };
                SceneImage cpu = SceneRenderer.Render(full, camera, w, h, style);
                watch.Restart();
                List<SceneMesh> meshes = SceneGeometry.Build(full, style);
                double build = watch.Elapsed.TotalMilliseconds;
                SceneImage card = Triangles(meshes, camera, w, h, style.Background);
                if (images)
                {
                    foreach ((SceneImage picture, string file) in new[] { (cpu, $"scene_furnished_{name}.png"), (card, $"scene_furnished_{name}_card.png") })
                    {
                        SceneChecks.Save(picture, Path.Combine(dir, file));
                        image(Path.Combine(dir, file));
                    }
                }
                // Lines and edges differ by a pixel; areas must not
                int off = Enumerable.Range(0, w * h).Count(i => Enumerable.Range(0, 3).Any(k => Math.Abs(cpu.Bgra[i * 4 + k] - card.Bgra[i * 4 + k]) > 12));
                ctx.Assert($"3D furniture {name}: the graphics card's triangles give the same picture", off < 0.03 * w * h,
                    $"{(double)off / (w * h):P2} of the pixels differ; {meshes.Sum(m => m.Triangles.Length / 3)} triangles, furnished in {furnish:0} ms, made in {build:0} ms");
            }

            // The desk hides the floor under it, and a wall is open where the door is
            var above = new SceneCamera { Eye = desk + new Vec3(0, 0, 1), PitchDeg = -89.9, YawDeg = 90, FieldOfViewDeg = 40 };
            SceneHit hit = SceneRenderer.Pick(full, above, 100, 100, 50, 50);
            ctx.Assert("3D furniture: the desk stands in front of the floor", hit != null && hit.IsHidden && !SceneRenderer.Pick(scene, above, 100, 100, 50, 50).IsHidden, "");
            ctx.Assert("3D furniture: the wall is open at the door and the window", full.Pieces.Any(p => p.Holes != null), $"{full.Pieces.Count(p => p.Holes != null)} pieces cut");
        }

        // ------------------------------------------------------------------ a model

        internal static PhotoModel Model(SurfaceScene scene, int room, SceneCamera inside, out Vec3 desk)
        {
            var m = new PhotoModel();
            void Colour(string name, int r, int g, int b, double clear = 0) => m.Materials[name] = new PhotoMaterial { Name = name, Color = new[] { r, g, b }, Transparency = clear };
            Colour("oak", 190, 150, 100); Colour("blue", 40, 80, 150); Colour("white", 235, 235, 235); Colour("glass", 170, 200, 210, 0.8); Colour("steel", 90, 92, 96); Colour("pink", 255, 0, 200);
            RoomPolygon r = scene.Rooms[room];
            double z = r.FloorElevationM;
            Vec3 f = new Vec3(inside.Forward.X, inside.Forward.Y, 0).Normalized(), s = new Vec3(-f.Y, f.X, 0);
            Vec3 foot = new Vec3(inside.Eye.X, inside.Eye.Y, z);
            var mids = new[] { 2.2, 1.8, 1.4, 1.0, 3.0 }.SelectMany(a => new[] { 0.0, 0.4, -0.4 }.Select(b => foot + f * a + s * b)).Where(p => r.ContainsPoint(new Vec2(p.X, p.Y))).ToList();
            Vec3 at = mids.Count > 0 ? mids[0] : foot;
            desk = at + new Vec3(0, 0, 0.74);

            void Box(string material, Vec3 centre, double a, double b, double c, PhotoRole role = PhotoRole.Object, int opening = 0, Vec3? along = null)
            {
                Vec3 u = (along ?? f) * (a / 2), v = Vec3.Cross(Vec3.UnitZ, along ?? f) * (b / 2), t = new Vec3(0, 0, c / 2);
                var mesh = new PhotoMesh { Material = material, Role = role, Opening = opening };
                foreach (var (n, p, q) in new[] { (u, v, t), (-1 * u, t, v), (v, t, u), (-1 * v, u, t), (t, u, v), (-1 * t, v, u) })
                {
                    int i = mesh.Points.Count;
                    mesh.Points.AddRange(new[] { centre + n - p - q, centre + n + p - q, centre + n + p + q, centre + n - p + q });
                    mesh.Triangles.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3 });
                }
                m.Meshes.Add(mesh);
            }
            Box("oak", at + new Vec3(0, 0, 0.725), 0.7, 1.4, 0.03);
            foreach (double i in new[] { -0.32, 0.32 }) foreach (double k in new[] { -0.66, 0.66 }) Box("steel", at + f * i + s * k + new Vec3(0, 0, 0.355), 0.04, 0.04, 0.71);
            Vec3 chair = at + f * 0.75;
            Box("blue", chair + new Vec3(0, 0, 0.45), 0.45, 0.45, 0.08); Box("blue", chair + f * 0.22 + new Vec3(0, 0, 0.75), 0.05, 0.42, 0.5); Box("steel", chair + new Vec3(0, 0, 0.2), 0.06, 0.06, 0.4);
            Box("white", at + s * 0.4 + new Vec3(0, 0, 0.76), 0.2, 0.3, 0.04);

            Box("white", at + f * 0.5 + new Vec3(0, 0, scene.CeilingHeights[room] - 0.25), 0.6, 0.6, 0.1);
            m.Meshes[m.Meshes.Count - 1].Kind = PhotoPartKind.Luminaire;
            m.Meshes[m.Meshes.Count - 1].LuminaireKey = "not calculated";

            Vec2 lo = r.BoundsMin, hi = r.BoundsMax;
            foreach (var (low, high, element) in new[] { (z - 0.2, z + 0.002, 1), (z, z + scene.CeilingHeights[room], 2) })
            {
                Box("pink", new Vec3((lo.X + hi.X) / 2, (lo.Y + hi.Y) / 2, (low + high) / 2), hi.X - lo.X, hi.Y - lo.Y, high - low, along: new Vec3(1, 0, 0));
                m.Meshes[m.Meshes.Count - 1].Element = element;
            }

            // A door in the longest wall, a window in the next
            int opening = 0;
            foreach (var wall in scene.Pieces.Where(p => p.Part == ScenePart.Wall && p.Room == room).GroupBy(p => p.Face).OrderByDescending(g => g.Sum(p => p.AreaM2)).Take(2))
            {
                ScenePiece first = wall.First();
                Vec3 along = first.U.Normalized(), n = first.Normal;
                double[] x = wall.SelectMany(p => new[] { Vec3.Dot(p.At, along), Vec3.Dot(p.At + p.U, along) }).ToArray();
                Vec3 middle = first.At + along * ((x.Min() + x.Max()) / 2 - Vec3.Dot(first.At, along)) - n * 0.08;
                opening++;
                if (opening == 1)
                {
                    middle = new Vec3(middle.X, middle.Y, z);
                    Box("oak", middle + new Vec3(0, 0, 1.02), 0.86, 0.04, 2.0, PhotoRole.Opening, opening, along);
                    Box("white", middle + new Vec3(0, 0, 2.05), 0.98, 0.12, 0.06, PhotoRole.Opening, opening, along);
                    foreach (double k in new[] { -0.46, 0.46 }) Box("white", middle + along * k + new Vec3(0, 0, 1.01), 0.06, 0.12, 2.02, PhotoRole.Opening, opening, along);
                    continue;
                }
                middle = new Vec3(middle.X, middle.Y, z + 1.5);
                Box("glass", middle, 1.5, 0.02, 1.1, PhotoRole.Opening, opening, along);
                foreach (double k in new[] { -0.77, 0.77 }) Box("white", middle + along * k, 0.06, 0.08, 1.2, PhotoRole.Opening, opening, along);
                foreach (double k in new[] { -0.58, 0.58 }) Box("white", middle + new Vec3(0, 0, k), 1.6, 0.08, 0.06, PhotoRole.Opening, opening, along);
            }
            return m;
        }

        // ------------------------------------------------------------------ a plain graphics card

        /// <summary>Draws the triangles as a graphics card does: one sided ones only from the front, transparent ones last, the colour from the row.</summary>
        static SceneImage Triangles(List<SceneMesh> meshes, SceneCamera camera, int width, int height, Rgba back)
        {
            const int k = 2;
            int w = width * k, h = height * k;
            var depth = Enumerable.Repeat(double.MaxValue, w * h).ToArray();
            var colour = Enumerable.Range(0, w * h * 3).Select(i => (double)(i % 3 == 0 ? back.B : i % 3 == 1 ? back.G : back.R)).ToArray();
            double scale = 2 * Math.Tan(camera.FieldOfViewDeg * Math.PI / 360) / h;
            const double near = 0.03;
            foreach (SceneMesh drawn in meshes)
            {
                SceneMesh m = drawn.IsLines ? Strips(drawn, camera, near, k * scale) : drawn;
                if (m.Object != null && !m.Object.IsSeenFrom(camera.Eye)) continue;
                for (int t = 0; t < m.Triangles.Length; t += 3)
                {
                    (Vec3 P, double Q)[] c = Enumerable.Range(0, 3).Select(i => m.Triangles[t + i]).Select(i =>
                    {
                        Vec3 d = new Vec3(m.Points[i * 3], m.Points[i * 3 + 1], m.Points[i * 3 + 2]) - camera.Eye;
                        return (new Vec3(Vec3.Dot(d, camera.Right), Vec3.Dot(d, camera.Up), Vec3.Dot(d, camera.Forward)), (double)m.Place[i]);
                    }).ToArray();
                    var poly = new List<(Vec3 P, double Q)>();
                    for (int i = 0; i < 3; i++)
                    {
                        var (a, b) = (c[i], c[(i + 1) % 3]);
                        if (a.P.Z >= near) poly.Add(a);
                        if ((a.P.Z >= near) != (b.P.Z >= near)) { double q = (near - a.P.Z) / (b.P.Z - a.P.Z); poly.Add((a.P + (b.P - a.P) * q, a.Q + (b.Q - a.Q) * q)); }
                    }
                    for (int i = 1; i + 1 < poly.Count; i++)
                    {
                        var v = new[] { poly[0], poly[i], poly[i + 1] };
                        double[] x = v.Select(p => p.P.X / p.P.Z / scale + w / 2.0).ToArray(), y = v.Select(p => h / 2.0 - p.P.Y / p.P.Z / scale).ToArray(), z = v.Select(p => 1 / p.P.Z).ToArray();
                        double area = (x[1] - x[0]) * (y[2] - y[0]) - (x[2] - x[0]) * (y[1] - y[0]);
                        if (Math.Abs(area) < 1e-12 || (area > 0 && !m.IsTwoSided)) continue;       // y points down, so the front is negative
                        for (int py = Math.Max(0, (int)Math.Ceiling(y.Min() - 0.5)); py <= Math.Min(h - 1, Math.Floor(y.Max() - 0.5)); py++)
                            for (int px = Math.Max(0, (int)Math.Ceiling(x.Min() - 0.5)); px <= Math.Min(w - 1, Math.Floor(x.Max() - 0.5)); px++)
                            {
                                double X = px + 0.5, Y = py + 0.5;
                                double b = ((X - x[0]) * (y[2] - y[0]) - (x[2] - x[0]) * (Y - y[0])) / area, g = ((x[1] - x[0]) * (Y - y[0]) - (X - x[0]) * (y[1] - y[0])) / area, a = 1 - b - g;
                                if (a < 0 || b < 0 || g < 0) continue;
                                double far = 1 / (a * z[0] + b * z[1] + g * z[2]);
                                if (m.IsModel) far *= 1 - SceneRenderer.Nearer(m.Order, area < 0);
                                int at = py * w + px;
                                if (far >= depth[at]) continue;
                                double q = far * (a * z[0] * v[0].Q + b * z[1] * v[1].Q + g * z[2] * v[2].Q);
                                if (m.IsValue) q = SceneGeometry.PlaceOf(q);
                                int s = 4 * Math.Max(0, Math.Min(SceneGeometry.Shades - 1, (int)(q * SceneGeometry.Shades)));
                                double o = m.Colours[s + 3] / 255.0;
                                for (int i3 = 0; i3 < 3; i3++) colour[at * 3 + i3] = colour[at * 3 + i3] * (1 - o) + m.Colours[s + i3] * o;
                                depth[at] = far;
                            }
                    }
                }
            }
            // A line is as wide as a pixel wherever it is
            SceneMesh Strips(SceneMesh lines, SceneCamera from, double nearest, double lineWidth)
            {
                var points = new List<float>();
                foreach (Vec3[] t in new SceneMark { Points = lines.Points, Corners = lines.Triangles, IsLines = true }.Shapes(from, nearest, lineWidth))
                    foreach (Vec3 p in t)
                    {
                        Vec3 at = from.Eye + from.Right * p.X + from.Up * p.Y + from.Forward * p.Z;
                        points.Add((float)at.X); points.Add((float)at.Y); points.Add((float)at.Z);
                    }
                int n = points.Count / 3;
                return new SceneMesh { Points = points.ToArray(), Triangles = Enumerable.Range(0, n).ToArray(), Place = Enumerable.Repeat(0.5f, n).ToArray(), Colours = lines.Colours, IsTwoSided = true };
            }
            var bytes = new byte[width * height * 4];
            for (int i = 0; i < width * height; i++)
            {
                for (int c = 0; c < 3; c++)
                {
                    double sum = 0;
                    for (int j = 0; j < k * k; j++) sum += colour[((i / width * k + j / k) * w + i % width * k + j % k) * 3 + c];
                    bytes[i * 4 + c] = (byte)Math.Round(sum / (k * k));
                }
                bytes[i * 4 + 3] = 255;
            }
            return new SceneImage { Width = width, Height = height, Bgra = bytes };
        }
    }
}
