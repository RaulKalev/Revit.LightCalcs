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
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Visualization;

namespace LightCalcs.Rendering
{
    /// <summary>
    /// Finds out which graphics card the computer has and whether the photorealistic picture really uses it: a small test room is
    /// rendered on the card and on the processor and the pictures are compared, then once more on the card in full size. The
    /// result is a text file that can be sent on; it names neither the user nor the computer. Nothing of it is a calculation.
    /// </summary>
    public sealed class CardTest
    {
        /// <summary>The oldest NVIDIA driver this build of Cycles takes.</summary>
        public const int OldestDriver = 580;

        /// <summary>An NVIDIA card as its own tool tells it.</summary>
        public sealed class NvidiaCard
        {
            public string Index = "", Name = "", Driver = "", MemoryMb = "", UsedMb = "", Compute = "";
            /// <summary>Highest values while the full-size picture was made; -1 = not measured.</summary>
            public int MostUsedMb = -1, MostBusy = -1;
        }

        /// <summary>One picture: how long it took, or why there is none.</summary>
        public sealed class Trial
        {
            public string Device = "", Size = "", Problem = "", Log = "";
            public double Seconds;
            public bool Ok => Problem.Length == 0;
        }

        /// <summary>What Windows and the 3D view say about the cards; given by the window.</summary>
        public List<string> WindowsCards { get; } = new List<string>();
        public string View3D { get; set; } = "";
        public string Host { get; set; } = "";

        public List<NvidiaCard> Nvidia { get; } = new List<NvidiaCard>();
        public string Program { get; set; } = "";
        public List<string> Kernels { get; } = new List<string>();
        public Trial Card { get; set; }
        public Trial Processor { get; set; }
        public Trial CardFull { get; set; }
        /// <summary>Differences between the card's and the processor's picture, shares of the mean brightness; NaN = not compared.</summary>
        public double MeanOff { get; set; } = double.NaN;
        public double PixelOff { get; set; } = double.NaN;

        /// <summary>Whether the pictures are made on the card, correctly.</summary>
        public bool IsCardUsed => Card != null && Card.Ok && (CardFull == null || CardFull.Ok) && (double.IsNaN(MeanOff) || MeanOff < 0.01 && PixelOff < 0.05);

        // ------------------------------------------------------------------ the test

        /// <summary>Runs the whole test. Only cancelling throws; anything else that goes wrong is part of the result.</summary>
        public async Task Run(string exe, CancellationToken token, Action<string> say)
        {
            say("Reading the graphics card…");
            Nvidia.AddRange(await Task.Run(() => ReadNvidia()));
            Program = exe ?? "";
            if (exe == null) return;
            try { Kernels.AddRange(Directory.GetFiles(Path.Combine(Path.GetDirectoryName(exe), "lib"), "kernel_*").Select(f => $"{Path.GetFileName(f)} ({(new FileInfo(f).Length / 1e6).ToString("0.0", CultureInfo.InvariantCulture)} MB)").OrderBy(n => n, StringComparer.Ordinal)); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }          // told as "none"

            string folder = Path.Combine(Path.GetTempPath(), "LightCalcs", "cardtest_" + Guid.NewGuid().ToString("N").Substring(0, 12));
            try
            {
                string scene = await Task.Run(() => WriteScene(folder, 480, 270));
                (Card, PhotoPicture byCard) = await Make(exe, scene, folder, 480, 270, 64, "CUDA", token, p => say($"Small test picture on the graphics card… {p}"));
                (Processor, PhotoPicture byProcessor) = await Make(exe, scene, folder, 480, 270, 64, "CPU", token, p => say($"The same picture on the processor… {p}"));
                if (byCard != null && byProcessor != null) (MeanOff, PixelOff) = Compare(byCard, byProcessor);
                if (Card.Ok)
                {
                    scene = await Task.Run(() => WriteScene(folder, 1920, 1080));
                    using (var watch = new Watcher(Nvidia))
                        (CardFull, _) = await Make(exe, scene, folder, 1920, 1080, PhotoRenderer.Samples, "CUDA", token, p => say($"Full-size picture on the graphics card… {p}"));
                }
                if (IsCardUsed) CyclesRunner.CardWorks();
            }
            finally
            {
                try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
                catch (Exception e) { FileLogger.Log($"Files of the graphics card test are left in {folder}: {e.Message}"); }
            }
        }

        static async Task<(Trial, PhotoPicture)> Make(string exe, string scene, string folder, int w, int h, int samples, string device, CancellationToken token, Action<string> say)
        {
            var trial = new Trial { Device = device, Size = $"{w} x {h}, {samples} samples" };
            string exr = Path.Combine(folder, "picture.exr");
            say("");
            var watch = Stopwatch.StartNew();
            PhotoPicture picture = null;
            try
            {
                if (File.Exists(exr)) File.Delete(exr);
                CyclesRunner.Outcome o = await CyclesRunner.Run(exe, CyclesRunner.Arguments(scene, exr, w, h, samples, device), exr, token, p => say($"{p * 100:0} %"));
                token.ThrowIfCancellationRequested();
                trial.Seconds = watch.Elapsed.TotalSeconds;
                trial.Problem = o.Problem;
                trial.Log = o.Log;
                if (o.MissingPictures > 0) trial.Problem = "a material's picture could not be read";
                if (trial.Ok) picture = await Task.Run(() => PhotoPicture.ReadExr(exr));
                if (picture != null && !(picture.MeanLuminance() > 0)) { trial.Problem = "the picture is black"; picture = null; }
            }
            catch (Exception e) when (!(e is OperationCanceledException)) { trial.Problem = e.Message; }
            return (trial, picture);
        }

        /// <summary>How far two pictures are apart: their means, and the pixels on average, as shares of the mean.</summary>
        internal static (double Mean, double Pixels) Compare(PhotoPicture a, PhotoPicture b)
        {
            // The lamps are held at 5 times the mean: a small difference at their edges says nothing
            double top = 5 * b.MeanLuminance(), sumA = 0, sumB = 0, off = 0;
            double V(float v) => float.IsNaN(v) ? double.PositiveInfinity : Math.Min(v, top);
            if (a.Rgb.Length != b.Rgb.Length) return (double.PositiveInfinity, double.PositiveInfinity);
            for (int i = 0; i < a.Rgb.Length; i++) { double x = V(a.Rgb[i]), y = V(b.Rgb[i]); sumA += x; sumB += y; off += Math.Abs(x - y); }
            return (Math.Abs(sumA - sumB) / sumB, off / sumB);
        }

        // ------------------------------------------------------------------ the test room

        /// <summary>
        /// A room of 6 x 4 m with what a real picture uses: light files, a textured, a metal and a glass box. Its light is made up
        /// (an even cosine) and used for nothing else.
        /// </summary>
        internal static string WriteScene(string folder, int width, int height)
        {
            Directory.CreateDirectory(folder);
            string ies = Path.Combine(folder, "test_light.ies"), picture = Path.Combine(folder, "test_picture.bmp");
            int[] down = Enumerable.Range(0, 19).Select(i => i * 5).ToArray();
            File.WriteAllText(ies, $"IESNA:LM-63-2002\n[TEST] LightCalcs graphics card test, not a product\nTILT=NONE\n1 -1 1 {down.Length} 1 1 2 0.6 0.6 0\n1 1 0\n{string.Join(" ", down)}\n0\n" +
                                   string.Join(" ", down.Select(g => (1000 * Math.Max(0, Math.Cos(g * Math.PI / 180))).ToString("0.###", CultureInfo.InvariantCulture))) + "\n");
            File.WriteAllBytes(picture, Checks(64));

            Vec2[] c = { new Vec2(0, 0), new Vec2(6, 0), new Vec2(6, 4), new Vec2(0, 4) };
            var input = new CalculationJobInput
            {
                JobId = "cardtest", Mode = CalculationMode.Normal, MaintenanceFactor = 1, Normal = new NormalLighting(), Settings = new AnalysisSettings(),
                Rooms = { new RoomPolygon { Vertices = c.ToList(), CeilingHeightM = 3, Name = "Test" } },
                Walls = c.Select((p, i) => JobInputBuilder.ToComputeWall(new WallSegment2D { Start = p, End = c[(i + 1) % c.Length], ThicknessM = 0.2 })).ToList()
            };
            foreach (double x in new[] { 1.5, 4.5 })
                input.Sources.Add(JobInputBuilder.BuildSource(new LuminaireInstance { ElementId = (int)(x * 10), Position = new Vec3(x, 2, 2.9), FacingDirection = new Vec3(0, 1, 0) },
                    new LuminaireTypeMapping { PhotometricFilePath = ies }, "Test"));
            var model = new PhotoModel();
            model.Materials["checks"] = new PhotoMaterial
            {
                Schema = "PrismOpaqueSchema",
                Properties = { ["surface_roughness"] = 0.4, ["opaque_f0"] = 0.04, ["opaque_albedo>unifiedbitmap_Bitmap"] = picture, ["opaque_albedo>texture_RealWorldScaleX"] = 0.5, ["opaque_albedo>texture_RealWorldScaleY"] = 0.5 }
            };
            model.Materials["metal"] = new PhotoMaterial { Schema = "PrismMetalSchema", Properties = { ["metal_f0"] = new[] { 0.9, 0.8, 0.6, 1 }, ["surface_roughness"] = 0.2 } };
            model.Materials["glass"] = new PhotoMaterial { Schema = "PrismTransparentSchema", Properties = { ["transparent_color"] = new[] { 0.9, 1, 0.95, 1 } } };
            model.Meshes.Add(Box("checks", new Vec3(2.6, 1, 0), new Vec3(4, 2.6, 0.75)));
            model.Meshes.Add(Box("metal", new Vec3(4.6, 0.6, 0), new Vec3(5.1, 1.1, 1.2)));
            model.Meshes.Add(Box("glass", new Vec3(3, 1.5, 0.76), new Vec3(3.3, 1.8, 1.2)));
            return CyclesScene.Write(folder, input, model, SceneCamera.Standing(new Vec3(0.4, 3.4, 1.6), -25), width, height, null, s => s);
        }

        static PhotoMesh Box(string material, Vec3 lo, Vec3 hi)
        {
            var m = new PhotoMesh { Material = material };
            void Side(Vec3 at, Vec3 u, Vec3 v)
            {
                int n = m.Points.Count;
                m.Points.AddRange(new[] { at, at + u, at + u + v, at + v });
                m.Uv.AddRange(new[] { new Vec2(0, 0), new Vec2(u.Length / 0.3048, 0), new Vec2(u.Length / 0.3048, v.Length / 0.3048), new Vec2(0, v.Length / 0.3048) });
                m.Triangles.AddRange(new[] { n, n + 1, n + 2, n, n + 2, n + 3 });
            }
            Vec3 d = hi - lo, x = new Vec3(d.X, 0, 0), y = new Vec3(0, d.Y, 0), z = new Vec3(0, 0, d.Z);
            Side(lo, y, x); Side(lo + z, x, y);
            Side(lo, x, z); Side(lo + y, z, x);
            Side(lo, z, y); Side(lo + x, y, z);
            return m;
        }

        /// <summary>A picture of coloured squares, BMP with 24 bits.</summary>
        static byte[] Checks(int size)
        {
            var file = new MemoryStream();
            using (var w = new BinaryWriter(file))
            {
                w.Write((byte)'B'); w.Write((byte)'M'); w.Write(54 + size * size * 3); w.Write(0); w.Write(54);
                w.Write(40); w.Write(size); w.Write(size); w.Write((short)1); w.Write((short)24); w.Write(0); w.Write(size * size * 3); w.Write(2835); w.Write(2835); w.Write(0); w.Write(0);
                for (int y = 0; y < size; y++)                   // a row of 64 x 3 bytes needs no filling up to four
                    for (int x = 0; x < size; x++)
                        w.Write((x / 16 + y / 16) % 2 == 0 ? new byte[] { 40, 90, 180 } : new byte[] { 190, 210, 220 });
            }
            return file.ToArray();
        }

        // ------------------------------------------------------------------ NVIDIA's own tool

        static string NvidiaTool() => new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe")
        }.FirstOrDefault(File.Exists);

        static ProcessStartInfo Ask(string tool, string arguments) => new ProcessStartInfo(tool, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };

        static List<NvidiaCard> ReadNvidia()
        {
            string tool = NvidiaTool();
            if (tool == null) return new List<NvidiaCard>();
            foreach (string more in new[] { ",compute_cap", "" })             // an old driver does not know the last one
                try
                {
                    using (Process p = Process.Start(Ask(tool, $"--query-gpu=index,name,driver_version,memory.total,memory.used{more} --format=csv,noheader,nounits")))
                    {
                        Task<string> text = p.StandardOutput.ReadToEndAsync();
                        if (!p.WaitForExit(20000)) { p.Kill(); continue; }
                        List<NvidiaCard> cards = CardsOf(text.Result);
                        if (p.ExitCode == 0 && cards.Count > 0) return cards;
                    }
                }
                catch (Exception e) { FileLogger.Log($"nvidia-smi: {e.Message}"); }
            return new List<NvidiaCard>();
        }

        internal static List<NvidiaCard> CardsOf(string text) => text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(',').Select(v => v.Trim()).ToArray())
            .Where(v => v.Length >= 5).Select(v => new NvidiaCard { Index = v[0], Name = v[1], Driver = v[2], MemoryMb = v[3], UsedMb = v[4], Compute = v.Length > 5 ? v[5] : "" }).ToList();

        /// <summary>Notes the highest memory use and load of the cards, twice a second, until it is disposed.</summary>
        sealed class Watcher : IDisposable
        {
            readonly Process _process;

            public Watcher(List<NvidiaCard> cards)
            {
                string tool = cards.Count > 0 ? NvidiaTool() : null;
                if (tool == null) return;
                try
                {
                    _process = new Process { StartInfo = Ask(tool, "--query-gpu=index,memory.used,utilization.gpu --format=csv,noheader,nounits -lms 500") };
                    _process.OutputDataReceived += (s, e) => { if (e.Data != null) Note(cards, e.Data); };
                    _process.Start();
                    _process.BeginOutputReadLine();
                }
                catch (Exception e) { FileLogger.Log($"nvidia-smi: {e.Message}"); }
            }

            public void Dispose()
            {
                if (_process == null) return;
                try { if (!_process.HasExited) _process.Kill(); } catch { }                  // it never started, or is over already
                _process.Dispose();
            }
        }

        internal static void Note(List<NvidiaCard> cards, string line)
        {
            string[] v = line.Split(',').Select(x => x.Trim()).ToArray();
            NvidiaCard card = v.Length < 3 ? null : cards.FirstOrDefault(c => c.Index == v[0]);
            if (card == null) return;
            if (int.TryParse(v[1], out int used)) card.MostUsedMb = Math.Max(card.MostUsedMb, used);
            if (int.TryParse(v[2], out int busy)) card.MostBusy = Math.Max(card.MostBusy, busy);
        }

        // ------------------------------------------------------------------ the result

        /// <summary>The kernel file Cycles takes for a card: its own, else the nearest older one of the same generation; null = none.</summary>
        internal static string KernelFor(string compute, IEnumerable<string> files)
        {
            Match c = Regex.Match(compute ?? "", @"^(\d+)\.(\d)$");
            if (!c.Success) return null;
            int major = int.Parse(c.Groups[1].Value), minor = int.Parse(c.Groups[2].Value);
            return files.Select(f => (File: f, M: Regex.Match(f, @"kernel_sm_(\d+)(\d)\."))).Where(f => f.M.Success && int.Parse(f.M.Groups[1].Value) == major && int.Parse(f.M.Groups[2].Value) <= minor)
                .OrderByDescending(f => int.Parse(f.M.Groups[2].Value)).Select(f => f.File.Split(' ')[0]).FirstOrDefault();
        }

        /// <summary>The result in a sentence or two, with what to do.</summary>
        public string Verdict()
        {
            if (Program.Length == 0) return "The pictures cannot be made: the Cycles program is not on this computer.";
            string name = Nvidia.Count > 0 ? Nvidia[0].Name : "graphics card";
            if (IsCardUsed)
                return CardFull == null ? $"The {name} is used." : $"The {name} is used and works correctly: a test picture took {CardFull.Seconds.ToString("0", CultureInfo.InvariantCulture)} s.";
            string instead = Processor != null && Processor.Ok ? " Pictures are made on the processor instead, more slowly." : " The processor could not make the picture either.";
            if (Card != null && Card.Ok && CardFull != null && !CardFull.Ok) return $"The {name} made a small picture but not a full-size one: {Because(CardFull)}" + instead;
            if (Card != null && Card.Ok) return $"The {name} makes a picture that differs from the processor's. Do not trust its pictures, and send this log on.";
            if (Nvidia.Count == 0 && !WindowsCards.Any(c => c.IndexOf("nvidia", StringComparison.OrdinalIgnoreCase) >= 0)) return "No NVIDIA graphics card was found, and only those can be used." + instead;
            return $"The {name} is not used: {Because(Card)}" + instead;
        }

        string Because(Trial t)
        {
            string log = t == null ? "" : t.Log + t.Problem;
            bool Says(string words) => log.IndexOf(words, StringComparison.OrdinalIgnoreCase) >= 0;
            if (Says("driver outdated") || Nvidia.Count > 0 && int.TryParse(Nvidia[0].Driver.Split('.')[0], out int driver) && driver < OldestDriver)
                return $"its driver is too old. Install NVIDIA driver {OldestDriver} or newer.";
            if (Says("binary kernel for this graphics card")) return Kernels.Count == 0 ? "the kernel files are missing from the Cycles folder. Copy the whole folder again." : "Cycles has no kernel file for this kind of card.";
            if (Says("out of GPU memory") || Says("out of memory")) return "its memory ran out. Close other programs and try again.";
            return (t == null ? "it was not tried" : t.Problem).TrimEnd('.') + ".";
        }

        /// <summary>The whole log, the result first.</summary>
        public string Text(DateTime at)
        {
            string N(double v, string f) => v.ToString(f, CultureInfo.InvariantCulture);
            var t = new StringBuilder();
            void Head(string h) => t.AppendLine().AppendLine("== " + h);
            t.AppendLine("LightCalcs graphics card test").AppendLine(at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).AppendLine().AppendLine("RESULT: " + Verdict());
            Head("Computer");
            if (Host.Length > 0) t.AppendLine(Host);
            t.AppendLine($"{Environment.OSVersion}, {Environment.ProcessorCount} processor threads");
            Head("Graphics cards, from Windows");
            t.AppendLine(WindowsCards.Count == 0 ? "not read" : string.Join(Environment.NewLine, WindowsCards));
            Head("Graphics cards, from NVIDIA's tool");
            if (Nvidia.Count == 0) t.AppendLine("none, or the tool is missing");
            foreach (NvidiaCard c in Nvidia)
            {
                t.AppendLine($"{c.Index}: {c.Name}, driver {c.Driver}, {c.MemoryMb} MB ({c.UsedMb} MB in use before the test), compute capability {(c.Compute.Length > 0 ? c.Compute : "not told")}");
                if (c.Compute.Length > 0) t.AppendLine($"   kernel file for it: {KernelFor(c.Compute, Kernels) ?? "NONE"}");
                if (c.MostUsedMb >= 0) t.AppendLine($"   during the full-size picture: up to {c.MostUsedMb} MB in use, up to {c.MostBusy} % busy");
            }
            Head("3D view");
            t.AppendLine(View3D.Length > 0 ? View3D : "not tried");
            Head("Photorealistic picture (Cycles)");
            t.AppendLine("Program: " + (Program.Length > 0 ? Program : "not found, looked in " + string.Join(" and ", CyclesRunner.Places())));
            if (Program.Length > 0) t.AppendLine("Kernel files: " + (Kernels.Count > 0 ? string.Join(", ", Kernels) : "none"));
            foreach (Trial r in new[] { Card, Processor, CardFull }.Where(r => r != null))
                t.AppendLine($"{(r.Device == "CPU" ? "Processor" : "Graphics card")}, {r.Size}: {(r.Ok ? N(r.Seconds, "0.0") + " s" : "FAILED after " + N(r.Seconds, "0.0") + " s: " + r.Problem)}");
            if (!double.IsNaN(MeanOff)) t.AppendLine($"The card's picture against the processor's: mean brightness off by {N(MeanOff * 100, "0.000")} %, pixels by {N(PixelOff * 100, "0.00")} % on average");
            foreach (Trial r in new[] { Card, CardFull, Processor }.Where(r => r != null))
            {
                Head($"What Cycles printed ({r.Device}, {r.Size})");
                string[] lines = r.Log.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd()).Where(l => l.Length > 0 && CyclesRunner.ProgressOf(l) == null).ToArray();
                foreach (string l in lines.Take(80)) t.AppendLine(l);
                if (lines.Length > 80) t.AppendLine($"… {lines.Length - 80} more lines");
            }
            return Nameless(t.ToString(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName, Environment.MachineName);
        }

        /// <summary>Without the user's folder and the names of the user and the computer: the log is made to be sent on.</summary>
        internal static string Nameless(string text, string home, string user, string computer)
        {
            string Without(string s, string what, string put) => string.IsNullOrEmpty(what) ? s : Regex.Replace(s, Regex.Escape(what), put.Replace("$", "$$"), RegexOptions.IgnoreCase);
            text = Without(Without(text, home, "%USERPROFILE%"), home?.Replace('\\', '/'), "%USERPROFILE%");
            foreach ((string name, string put) in new[] { (user, "(user)"), (computer, "(computer)") })
                if (!string.IsNullOrEmpty(name) && name.Length > 2) text = Regex.Replace(text, @"(?<!\w)" + Regex.Escape(name) + @"(?!\w)", put, RegexOptions.IgnoreCase);
            return text;
        }
    }
}
