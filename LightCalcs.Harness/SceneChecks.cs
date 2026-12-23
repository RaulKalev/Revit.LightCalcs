using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using SkiaSharp;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Visualization;

namespace LightCalcs.Harness
{
    /// <summary>The 3D view of the scenarios the plugin's own engine calculates: its values against the engine's, and pictures.</summary>
    public static class SceneChecks
    {
        public static void Run(ScenarioRun run, string dir, bool images, CheckContext ctx, Action<string> image)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            SurfaceScene scene = SurfaceSceneBuilder.Build(run.Input, CancellationToken.None);
            double seconds = sw.Elapsed.TotalSeconds;
            FloorIsTheEngines(run, scene, ctx, seconds);

            const int w = 960, h = 600;
            ScenePlane plane = ScenePlane.Of(scene, PlanPicture.Of(run.Output, ResultQuantity.Illuminance, null));
            SceneCamera over = SceneCamera.Overview(scene, (double)w / h), top = SceneCamera.Top(scene, (double)w / h);
            int room = Enumerable.Range(0, scene.Rooms.Count).OrderByDescending(i => scene.Rooms[i].Area).First();
            SceneCamera inside = SceneCamera.Inside(scene, room);
            var views = new List<(string Name, SceneCamera Camera, SceneShading Shading)>
            {
                ("light", over, SceneShading.Light), ("colours", over, SceneShading.FalseColours),
                ("inside", inside, SceneShading.Light), ("inside_colours", inside, SceneShading.FalseColours), ("seamless", over, SceneShading.FalseColours), ("top", top, SceneShading.FalseColours)
            };
            foreach (var (name, camera, shading) in views)
            {
                var style = new SceneStyle { Shading = shading, Plane = plane, IsSeamless = name == "seamless", Background = new Rgba(255, 0, 255) };
                SceneImage img = SceneRenderer.Render(scene, camera, w, h, style);
                double empty = Share(img, (r, g, b) => r > 250 && g < 5 && b > 250);
                bool closed = run.Input.Mode != CalculationMode.Exterior && run.Input.Walls.All(x => !x.IsOpening);   // outdoors there is sky
                if (camera == inside && closed) ctx.Assert($"3D {name}: a closed room has no gaps", empty == 0, $"{empty:P2} of the picture is empty");
                if (camera != inside)
                {
                    ctx.Assert($"3D {name}: the rooms fill the picture and nothing is cut off", empty > 0.05 && empty < 0.93 && !AtEdge(img), $"{1 - empty:P0} filled");
                }
                if (!images) continue;
                string file = Path.Combine(dir, $"scene_{name}.png");
                style.Background = new Rgba(0x54, 0x54, 0x54);
                Save(SceneRenderer.Render(scene, camera, w, h, style), file);
                image(file);
            }

            // Straight from above, the middle of a floor is found where the camera shows it
            RoomPolygon r = scene.Rooms[room];
            Vec2 at = Enumerable.Range(1, 9).SelectMany(i => Enumerable.Range(1, 9).Select(k => new Vec2(
                r.BoundsMin.X + (r.BoundsMax.X - r.BoundsMin.X) * i / 10.0, r.BoundsMin.Y + (r.BoundsMax.Y - r.BoundsMin.Y) * k / 10.0)))
                .First(p => r.ContainsPoint(p) && !run.Input.Sources.Any(s => Vec2.Distance(p, new Vec2(s.Position.X, s.Position.Y)) < 0.8));
            Vec3 d = new Vec3(at.X, at.Y, r.FloorElevationM) - top.Eye;
            double scale = 2 * Math.Tan(top.FieldOfViewDeg * Math.PI / 360) / h, far = Vec3.Dot(d, top.Forward);
            SceneHit hit = SceneRenderer.Pick(scene, top, w, h, w / 2.0 + Vec3.Dot(d, top.Right) / far / scale, h / 2.0 - Vec3.Dot(d, top.Up) / far / scale);
            ctx.Assert("3D: the point under the cursor is the one drawn there", hit != null && hit.Piece.Part == ScenePart.Floor && Vec3.Distance(hit.Point, new Vec3(at.X, at.Y, r.FloorElevationM)) < 0.01,
                hit == null ? "nothing" : hit.Point.ToString());
            PlaneIsTheResult(run, plane, ctx);

            FurnitureChecks.Run(run, scene, inside, over, room, dir, images, ctx, image);
        }

        /// <summary>The calculation surface in the 3D view has the calculated values at the calculated points.</summary>
        static void PlaneIsTheResult(ScenarioRun run, ScenePlane plane, CheckContext ctx)
        {
            int k = run.Output.IndexOf(ResultQuantity.Illuminance), all = 0;
            double worst = 0;
            foreach (ReceiverResult r in run.Output.Results)
            {
                ScenePiece p = plane.Pieces.FirstOrDefault(q => q.Contains((r.Position.X - q.At.X) / q.U.X, (r.Position.Y - q.At.Y) / q.V.Y));
                if (p == null || double.IsNaN(r.ValueAt(k))) continue;
                all++;
                worst = Math.Max(worst, Math.Abs(p.LuxAt((r.Position.X - p.At.X) / p.U.X, (r.Position.Y - p.At.Y) / p.V.Y) - r.ValueAt(k)) / Math.Max(1e-9, run.Output.SummaryOf(ResultQuantity.Illuminance).Max));
            }
            ctx.Assert("3D: the calculation surface shows the calculated values", all > 0 && worst < 0.04, $"{all} points, largest difference {worst:P2} of the highest value");
        }

        /// <summary>The engine itself, run on floor points that are no points of the scene, gives what the scene shows there.</summary>
        static void FloorIsTheEngines(ScenarioRun run, SurfaceScene scene, CheckContext ctx, double seconds)
        {
            CalculationJobInput i = run.Input;
            var points = new List<ReceiverPoint>();
            for (int r = 0; r < i.Rooms.Count; r++)
            {
                RoomPolygon p = i.Rooms[r];
                for (double x = p.BoundsMin.X + 0.317; x < p.BoundsMax.X; x += 0.731)
                    for (double y = p.BoundsMin.Y + 0.289; y < p.BoundsMax.Y; y += 0.677)
                        if (p.ContainsPoint(new Vec2(x, y))) points.Add(new ReceiverPoint { Index = points.Count, RoomIndex = r, Position = new Vec3(x, y, p.FloorElevationM) });
            }
            var settings = i.Settings.Clone();
            settings.ReceiverHeightM = 0;
            var floor = new CalculationJobInput
            {
                JobId = "floor", Settings = settings, Sources = i.Sources, Rooms = i.Rooms, Walls = i.Walls, Receivers = points, Mode = i.Mode, Normal = i.Normal, Exterior = i.Exterior, MaintenanceFactor = i.MaintenanceFactor
            };
            CalculationJobOutput output = new LightingEngine().Compute(floor, CancellationToken.None, null);
            double highest = output.Results.Max(r => r.Values[0]);
            // At the edge of a shadow the value jumps between two points: judged by how many agree
            double[] off = output.Results.Select(r =>
            {
                ScenePiece p = scene.Pieces.First(q => q.Part == ScenePart.Floor && q.Room == r.RoomIndex &&
                    q.Contains(Vec3.Dot(r.Position - q.At, q.U) / q.U.LengthSquared, Vec3.Dot(r.Position - q.At, q.V) / q.V.LengthSquared));
                double v = p.LuxAt(Vec3.Dot(r.Position - p.At, p.U) / p.U.LengthSquared, Vec3.Dot(r.Position - p.At, p.V) / p.V.LengthSquared);
                return Math.Abs(v - r.Values[0]) / Math.Max(r.Values[0], 0.02 * highest);
            }).OrderBy(v => v).ToArray();
            double most = off[(int)(0.9 * (off.Length - 1))];
            ctx.Assert("3D: the floor shows the engine's illuminance (90 % of the points within 2 %)", most < 0.02,
                $"{off.Length} points: middle {off[off.Length / 2]:P2}, 90 % {most:P2}, largest {off.Last():P1}; scene made in {seconds:0.0} s, {scene.Pieces.Count} pieces");
        }

        static double Share(SceneImage img, Func<byte, byte, byte, bool> test)
        {
            int n = 0, all = img.Width * img.Height;
            for (int i = 0; i < all; i++) if (test(img.Bgra[i * 4 + 2], img.Bgra[i * 4 + 1], img.Bgra[i * 4])) n++;
            return (double)n / all;
        }

        static bool AtEdge(SceneImage img)
        {
            bool Filled(int x, int y) { int i = (y * img.Width + x) * 4; return !(img.Bgra[i] > 250 && img.Bgra[i + 1] < 5); }
            return Enumerable.Range(0, img.Width).Any(x => Filled(x, 0) || Filled(x, img.Height - 1)) || Enumerable.Range(0, img.Height).Any(y => Filled(0, y) || Filled(img.Width - 1, y));
        }

        internal static void Save(SceneImage img, string path)
        {
            using (var bmp = new SKBitmap(new SKImageInfo(img.Width, img.Height, SKColorType.Bgra8888, SKAlphaType.Opaque)))
            {
                Marshal.Copy(img.Bgra, 0, bmp.GetPixels(), img.Bgra.Length);
                using (SKImage i = SKImage.FromBitmap(bmp))
                using (SKData d = i.Encode(SKEncodedImageFormat.Png, 90))
                using (var fs = File.Create(path)) d.SaveTo(fs);
            }
        }
    }
}
