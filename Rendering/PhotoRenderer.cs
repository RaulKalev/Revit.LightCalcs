using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Visualization;

namespace LightCalcs.Rendering
{
    /// <summary>A finished photorealistic picture.</summary>
    public sealed class PhotoResult
    {
        public PhotoPicture Picture { get; internal set; }
        /// <summary>"graphics card" or "processor".</summary>
        public string Device { get; internal set; } = "";
        public double Seconds { get; internal set; }
        public List<string> Notes { get; } = new List<string>();
    }

    /// <summary>From a calculation, the model around it and a camera to a picture. The files in between are deleted.</summary>
    public static class PhotoRenderer
    {
        /// <summary>Light paths per pixel of the standard quality.</summary>
        public const int Samples = 256;

        public static async Task<PhotoResult> Render(CalculationJobInput input, SurfaceScene shown, PhotoModel model, SceneCamera camera, int width, int height, PhotoSettings settings,
            CancellationToken token, IProgress<(double Share, string Device)> progress = null)
        {
            string exe = CyclesRunner.Find() ?? throw new InvalidOperationException(NotInstalled);
            string folder = Path.Combine(Path.GetTempPath(), "LightCalcs", "picture_" + Guid.NewGuid().ToString("N").Substring(0, 12));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var result = new PhotoResult();
                string scene = await Task.Run(() => CyclesScene.Write(folder, input, model, camera, width, height, result.Notes, null, shown));
                token.ThrowIfCancellationRequested();
                string exr = Path.Combine(folder, "picture.exr");
                (string device, int missing) = await CyclesRunner.Render(exe, scene, exr, width, height, settings.Samples, token, progress, settings.Device == PhotoDevice.Processor);
                if (missing > 0) result.Notes.Add($"{missing} picture{(missing == 1 ? "" : "s")} of materials could not be read");
                result.Device = device;
                result.Picture = await Task.Run(() => PhotoPicture.ReadExr(exr));
                result.Seconds = watch.Elapsed.TotalSeconds;
                return result;
            }
            finally
            {
                try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
                catch (Exception e) { FileLogger.Log($"Temporary picture files are left in {folder}: {e.Message}"); }
            }
        }

        public static string NotInstalled =>
            "The program that makes photorealistic pictures (Cycles) is not on this computer. Copy its folder to " + Path.GetDirectoryName(System.Linq.Enumerable.Last(CyclesRunner.Places())) + ".";
    }
}
