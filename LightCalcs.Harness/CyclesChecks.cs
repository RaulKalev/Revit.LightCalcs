using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Rendering;
using LightCalcs.Visualization;

namespace LightCalcs.Harness
{
    /// <summary>
    /// The photorealistic picture against the calculation (option --cycles, needs the Cycles program): in a bare room the
    /// brightness of a matt surface is its illuminance x reflectance / pi, so every pixel can be checked. It covers the camera, the
    /// luminaires' places, their direction and the units at once.
    /// </summary>
    public static class CyclesChecks
    {
        /// <summary>Path of cycles.exe; null = no check.</summary>
        public static string Program;

        public static void Run(ScenarioRun run, string dir, bool images, CheckContext ctx, Action<string> image)
        {
            CalculationJobInput i = run.Input;
            var input = new CalculationJobInput
            {
                JobId = "cycles", Settings = i.Settings, Sources = i.Sources, Rooms = i.Rooms, Walls = i.Walls, Mode = CalculationMode.Normal, MaintenanceFactor = i.MaintenanceFactor,
                Normal = i.Mode == CalculationMode.Normal ? i.Normal : new NormalLighting { CeilingReflectance = 0.3, WallReflectance = 0.3, FloorReflectance = 0.3 }
            };
            SurfaceScene scene = SurfaceSceneBuilder.Build(input, CancellationToken.None);
            int room = Enumerable.Range(0, scene.Rooms.Count).OrderByDescending(k => scene.Rooms[k].Area).First();
            SceneCamera camera = SceneCamera.Inside(scene, room);
            const int w = 96, h = 60;
            string folder = Path.GetFullPath(Path.Combine(dir, "cycles")), exr = Path.Combine(folder, "picture.exr");
            string xml = CyclesScene.Write(folder, input, new PhotoModel(), camera, w, h, shown: scene);
            (string device, _) = CyclesRunner.Render(Program, xml, exr, w, h, 1024, CancellationToken.None).GetAwaiter().GetResult();
            PhotoPicture picture = PhotoPicture.ReadExr(exr);

            double mean = scene.MeanLux(ScenePart.Floor);
            var off = new List<double>();
            for (int y = 1; y < h - 1; y++)
                for (int x = 1; x < w - 1; x++)
                {
                    // Where two surfaces meet a pixel shows both
                    SceneHit[] hits = new[] { (0.0, 0.0), (1.0, 0.0), (0.0, 1.0), (1.0, 1.0), (0.5, 0.5) }.Select(d => SceneRenderer.Pick(scene, camera, w, h, x + d.Item1, y + d.Item2)).ToArray();
                    SceneHit hit = hits[4];
                    if (hits.Any(q => q == null || q.Piece.Face != hit?.Piece.Face) || double.IsNaN(hit.Lux) || hit.Piece.Reflectance <= 0) continue;
                    double lux = picture.Rgb[(y * w + x) * 3 + 1] * Math.PI / hit.Piece.Reflectance;
                    off.Add((lux - hit.Lux) / Math.Max(hit.Lux, 0.1 * mean));
                }
            double[] size = off.Select(Math.Abs).OrderBy(v => v).ToArray();
            // No average and no largest: beside a luminaire the picture's filter spreads its brightness over a pixel or two
            double middle = size[size.Length / 2], most = size[(int)(0.9 * size.Length)];
            ctx.Assert("Cycles: the picture's light is the calculation's (middle within 2 %, 90 % within 8 %)", middle < 0.02 && most < 0.08,
                $"{off.Count} pixels on the {device}: brighter by {off.OrderBy(v => v).ElementAt(off.Count / 2):+0.0 %;-0.0 %;0.0 %}, middle {middle:P1}, 90 % {most:P1}");
            Console.WriteLine("   " + ctx.Results.Last().Detail);
            if (images) Pictures(run.Input, dir, image);
        }

        /// <summary>The furnished room from inside and from outside, to be looked at beside the 3D view (scene_furnished_*.png): the same things in the same place.</summary>
        static void Pictures(CalculationJobInput input, string dir, Action<string> image)
        {
            SurfaceScene scene = SurfaceSceneBuilder.ForJob(input, CancellationToken.None);
            int room = Enumerable.Range(0, scene.Rooms.Count).OrderByDescending(k => scene.Rooms[k].Area).First();
            SceneCamera inside = SceneCamera.Inside(scene, room);
            PhotoModel model = FurnitureChecks.Model(scene, room, inside, out _);
            const int w = 640, h = 400;
            foreach (var (name, camera) in new[] { ("inside", inside), ("over", SceneCamera.Overview(scene, (double)w / h)) })
            {
                string folder = Path.GetFullPath(Path.Combine(dir, "cycles", name)), exr = Path.Combine(folder, "picture.exr"), file = Path.Combine(dir, $"photo_{name}.png");
                string xml = CyclesScene.Write(folder, input, model, camera, w, h, shown: scene);
                CyclesRunner.Render(Program, xml, exr, w, h, 64, CancellationToken.None).GetAwaiter().GetResult();
                SceneChecks.Save(new SceneImage { Width = w, Height = h, Bgra = PhotoPicture.ReadExr(exr).ToBgra(0, new byte[] { 0x54, 0x54, 0x54 }) }, file);
                image(file);
            }
        }
    }
}
