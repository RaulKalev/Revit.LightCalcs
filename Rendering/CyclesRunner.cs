using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LightCalcs.IO;

namespace LightCalcs.Rendering
{
    /// <summary>
    /// Runs the Cycles program in the background: on an NVIDIA card when it can, else on the processor. It is a process of its
    /// own, so whatever happens to it, Revit goes on.
    /// </summary>
    public static class CyclesRunner
    {
        /// <summary>Set once a picture failed on the card, so the next ones do not try it again.</summary>
        static bool _cardFailed;

        /// <summary>The card made a picture after all (<see cref="CardTest"/>), so the next ones try it again.</summary>
        internal static void CardWorks() => _cardFailed = false;

        /// <summary>Where the program is looked for: beside the plugin, then in the user's LightCalcs folder.</summary>
        public static IEnumerable<string> Places()
        {
            string plugin = typeof(CyclesRunner).Assembly.Location;           // empty when a loader reads the DLL from memory
            if (!string.IsNullOrEmpty(plugin)) yield return Path.Combine(Path.GetDirectoryName(plugin), "cycles", "cycles.exe");
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RK Tools", "LightCalcs", "cycles", "cycles.exe");
        }

        /// <summary>The program's path; null when it is not installed.</summary>
        public static string Find() => Places().FirstOrDefault(File.Exists);

        /// <summary>What one run printed that matters.</summary>
        public sealed class Outcome
        {
            public bool Ok;
            public string Problem = "";
            /// <summary>Pictures of materials that could not be read.</summary>
            public int MissingPictures;
            /// <summary>Everything the program printed.</summary>
            public string Log = "";
        }

        /// <summary>
        /// Renders <paramref name="scene"/> to <paramref name="exr"/> and returns the device's name for the user and what went wrong
        /// with textures. Throws <see cref="InvalidOperationException"/> with a sentence for the user.
        /// </summary>
        public static async Task<(string Device, int MissingPictures)> Render(string exe, string scene, string exr, int width, int height, int samples,
            CancellationToken token, IProgress<(double Share, string Device)> progress = null, bool onlyProcessor = false)
        {
            var problems = new List<string>();
            foreach ((string device, string name) in new[] { ("CUDA", "graphics card"), ("CPU", "processor") })
            {
                if (device == "CUDA" && (_cardFailed || onlyProcessor)) continue;
                if (File.Exists(exr)) File.Delete(exr);
                Outcome o = await Run(exe, Arguments(scene, exr, width, height, samples, device), exr, token, p => progress?.Report((p, name)));
                token.ThrowIfCancellationRequested();
                if (o.Ok) return (name, o.MissingPictures);
                FileLogger.Log($"Cycles on {device}: {o.Problem}");
                problems.Add(o.Problem);
                // A picture too large for the card says nothing about the next, smaller one
                if (device == "CUDA" && !IsOutOfMemory(o.Problem)) _cardFailed = true;
            }
            throw new InvalidOperationException("Cycles could not make the picture: " + problems.Last());
        }

        internal static bool IsOutOfMemory(string problem) => problem.IndexOf("out of", StringComparison.OrdinalIgnoreCase) >= 0 && problem.IndexOf("memory", StringComparison.OrdinalIgnoreCase) >= 0;

        internal static string Arguments(string scene, string exr, int width, int height, int samples, string device) => string.Format(CultureInfo.InvariantCulture,
            "--background --device {0} --samples {1} --log-level info --width {2} --height {3} --output \"{4}\" \"{5}\"", device, samples, width, height, exr, scene);

        internal static Task<Outcome> Run(string exe, string arguments, string exr, CancellationToken token, Action<double> progress) => Task.Run(() =>
        {
            var log = new StringBuilder();
            using (var process = new Process
            {
                StartInfo = new ProcessStartInfo(exe, arguments)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(exr)
                }
            })
            {
                process.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (log) log.AppendLine(e.Data); };
                try { process.Start(); }
                catch (Exception e) { return new Outcome { Problem = "the program did not start: " + e.Message }; }
                process.BeginErrorReadLine();
                try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }      // it may be over already
                using (token.Register(() => { try { process.Kill(); } catch { } }))
                {
                    // A progress update begins with a carriage return and has no line feed: read by characters
                    var line = new StringBuilder();
                    var buffer = new char[1024];
                    int n;
                    while ((n = process.StandardOutput.Read(buffer, 0, buffer.Length)) > 0)
                        for (int i = 0; i < n; i++)
                        {
                            if (buffer[i] != '\r' && buffer[i] != '\n') { line.Append(buffer[i]); continue; }
                            Take(line, log, progress);
                        }
                    Take(line, log, progress);
                    process.WaitForExit();
                }
                bool written = File.Exists(exr) && new FileInfo(exr).Length > 0;
                lock (log) return Judge(process.ExitCode, written, log.ToString());
            }
        });

        static void Take(StringBuilder line, StringBuilder log, Action<double> progress)
        {
            string text = line.ToString();
            line.Clear();
            if (text.Trim().Length == 0) return;
            if (ProgressOf(text) is double p) progress?.Invoke(p);
            lock (log) log.AppendLine(text);
        }

        /// <summary>Share done, 0..1, from one line of output; null when it tells none.</summary>
        internal static double? ProgressOf(string line)
        {
            Match m = Regex.Match(line, @"Progress\s+(\d+(?:\.\d+)?)\s");
            return m.Success ? Math.Min(1, double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / 100) : (double?)null;
        }

        /// <summary>The program ends with 0 also when a light file is missing or the picture was not written, so its words count too.</summary>
        internal static Outcome Judge(int exitCode, bool written, string log)
        {
            string[] lines = log.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).ToArray();
            var o = new Outcome { Log = log, MissingPictures = lines.Count(l => l.Contains("Image file") && l.Contains("does not exist")) };
            string bad = lines.FirstOrDefault(l => l.Contains("ERROR") || l.StartsWith("Unknown") || l.Contains("Failed to create image file"));
            if (bad != null) o.Problem = bad;
            else if (exitCode != 0) o.Problem = $"it stopped with code {exitCode}. {lines.LastOrDefault()}";
            else if (!written) o.Problem = "it wrote no picture.";
            o.Ok = o.Problem.Length == 0;
            return o;
        }
    }
}
