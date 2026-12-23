using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Report;
using LightCalcs.Visualization;

namespace LightCalcs.Harness
{
    public static class Program
    {
        const string Usage = @"LightCalcs headless harness

Builds scenes through the plugin's job building code, fills them with labelled synthetic
test fields (or runs the plugin's own calculation, in the direct_* scenarios), checks the heatmap, Revit-strip and report code
against rendering invariants, and writes PNG images plus a report.

Usage:
  dotnet run -c Release --project LightCalcs.Harness -- [options]

Options:
  --out <dir>             Output directory (default: harness-output)
  --scenario <names>      Comma-separated built-in scenarios to run (default: all)
  --spec <file.json>      Run scenario(s) from a JSON ScenarioSpec file (object or array)
  --job <input.json>      Replay a job input saved by the plugin
                          (%AppData%\RK Tools\LightCalcs\jobs\<id>_input.json)
  --modes <list>          Image quantities for --spec/--job runs (default: those of the run)
  --no-images             Skip PNG rendering
  --report                Also build each scenario's PDF report (report.pdf + one PNG per page) and a
                          combined report of all scenarios as areas (report_all.pdf)
  --report-lang <en|et>   Report language (implies --report)
  --report-quantities <l> Quantities in the report tables and CSV, e.g. TEST (implies --report)
  --cardtest <program>    Only run the window's graphics card test with cycles.exe and print its log
  --cycles <program>      Also make a picture with Cycles (cycles.exe) and check its light
  --list                  List built-in scenarios and exit
  --example-spec <file>   Write an example ScenarioSpec JSON and exit
  --help                  Show this help

Exit code: 0 = all checks passed (warnings allowed), 1 = a check failed, 2 = usage error.";

        static readonly JsonSerializerSettings Json = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,
            Converters = { new StringEnumConverter() },
            NullValueHandling = NullValueHandling.Ignore
        };

        public static int Main(string[] args)
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

            string outDir = "harness-output";
            var only = new List<string>();
            var specFiles = new List<string>();
            var jobFiles = new List<string>();
            ResultQuantity[] modes = null;
            bool images = true;
            bool report = false;
            var reportLang = LightCalcs.Report.ReportLanguage.English;

            try
            {
                for (int i = 0; i < args.Length; i++)
                {
                    switch (args[i])
                    {
                        case "--out": outDir = args[++i]; break;
                        case "--scenario": only.AddRange(args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries)); break;
                        case "--spec": specFiles.Add(args[++i]); break;
                        case "--job": jobFiles.Add(args[++i]); break;
                        case "--modes":
                            modes = args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries)
                                .Select(m => QuantityRegistry.TryGetByKey(m, out ResultQuantity q) ? q
                                    : throw new ArgumentException($"Unknown quantity '{m}'")).ToArray();
                            break;
                        case "--cardtest":
                            var test = new LightCalcs.Rendering.CardTest { Host = "test harness" };
                            test.Run(Path.GetFullPath(args[++i]), System.Threading.CancellationToken.None, s => { }).GetAwaiter().GetResult();
                            Console.WriteLine(test.Text(DateTime.Now));
                            return test.IsCardUsed ? 0 : 1;
                        case "--cycles": CyclesChecks.Program = Path.GetFullPath(args[++i]); break;
                        case "--no-images": images = false; break;
                        case "--report": report = true; break;
                        case "--report-quantities":
                            report = true;
                            ReportChecks.TableQuantities = args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries)
                                .Select(q => q.Trim()).ToList();
                            break;
                        case "--report-lang":
                            report = true;
                            reportLang = args[++i].StartsWith("et", StringComparison.OrdinalIgnoreCase)
                                ? LightCalcs.Report.ReportLanguage.Estonian : LightCalcs.Report.ReportLanguage.English;
                            break;
                        case "--list":
                            foreach (var s in BuiltInScenarios.All())
                                Console.WriteLine($"{s.Spec.Name,-20} {s.Spec.Description}");
                            return 0;
                        case "--example-spec":
                            File.WriteAllText(args[++i], JsonConvert.SerializeObject(ExampleSpec(), Json));
                            Console.WriteLine($"Wrote {args[i]}");
                            return 0;
                        case "--help": case "-h":
                            Console.WriteLine(Usage);
                            return 0;
                        default:
                            Console.Error.WriteLine($"Unknown argument '{args[i]}'.\n\n{Usage}");
                            return 2;
                    }
                }
            }
            catch (Exception ex) when (ex is IndexOutOfRangeException || ex is ArgumentException ||
                                       ex is IOException || ex is FormatException || ex is JsonException ||
                                       ex is InvalidOperationException)
            {
                Console.Error.WriteLine($"Bad arguments: {ex.Message}\n\n{Usage}");
                return 2;
            }

            Directory.CreateDirectory(outDir);
            FileLogger.LogPath = Path.Combine(outDir, "compute.log");
            FileLogger.Clear();

            var scenarios = new List<Scenario>();
            bool custom = specFiles.Count > 0 || jobFiles.Count > 0;
            if (!custom || only.Count > 0)
            {
                var all = BuiltInScenarios.All();
                var unknown = only.Where(n => all.All(s => s.Spec.Name != n)).ToList();
                if (unknown.Count > 0)
                {
                    Console.Error.WriteLine($"Unknown scenario(s): {string.Join(", ", unknown)}. Use --list.");
                    return 2;
                }
                scenarios.AddRange(only.Count == 0 ? all : all.Where(s => only.Contains(s.Spec.Name)));
            }
            foreach (string f in specFiles)
                scenarios.AddRange(LoadSpecs(f).Select(s => new Scenario { Spec = s, ViewerModes = modes, RevitModes = modes }));

            _report = report;
            _reportLang = reportLang;
            var reports = new List<ScenarioReport>();
            foreach (var sc in scenarios)
                reports.Add(RunScenario(sc, null, outDir, images));
            foreach (string f in jobFiles)
                reports.Add(RunJobFile(f, modes, outDir, images));

            if (report) WriteCombinedReport(reports, outDir);
            WriteReports(reports, outDir);

            int fails = reports.Sum(r => r.Checks.Count(c => c.Status == "FAIL"));
            int warns = reports.Sum(r => r.Checks.Count(c => c.Status == "WARN"));
            int passes = reports.Sum(r => r.Checks.Count(c => c.Status == "PASS"));
            Console.WriteLine();
            Console.WriteLine($"{passes} passed, {warns} warnings, {fails} failed. Report: {Path.Combine(outDir, "report.md")}");
            return fails > 0 ? 1 : 0;
        }

        // ------------------------------------------------------------------
        // Running
        // ------------------------------------------------------------------

        class ScenarioReport
        {
            public string Name { get; set; }
            public string Description { get; set; }
            public int Receivers { get; set; }
            public int Sources { get; set; }
            public int Walls { get; set; }
            public string Engine { get; set; }
            public double ComputeSeconds { get; set; }
            public double[] ValueRange { get; set; }
            public List<CheckResult> Checks { get; set; } = new List<CheckResult>();
            public List<string> Images { get; set; } = new List<string>();
            public string Error { get; set; }
            [JsonIgnore] public List<LightCalcs.Report.RoomStatistics> Rooms { get; set; }
            [JsonIgnore] public ScenarioRun Run { get; set; }
        }

        static bool _report;
        static LightCalcs.Report.ReportLanguage _reportLang;

        /// <summary>All synthetic scenarios as the areas of one project report (a multi-area report).</summary>
        static void WriteCombinedReport(List<ScenarioReport> reports, string outDir)
        {
            var areas = reports.Where(r => r.Run != null && r.Run.Output.Results.Count > 0 && !r.Run.Spec.RealEngine).Select(r => ReportChecks.Area(r.Run)).ToList();
            if (areas.Count == 0) return;
            var req = ReportChecks.Request(areas, _reportLang);
            req.Options.IncludeValueCharts = false;
            req.Options.IncludeLuminaireInstances = false;
            var built = LightCalcs.Report.ReportBuilder.Build(req);
            string pdf = Path.Combine(outDir, "report_all.pdf");
            int pages = LightCalcs.Report.Pdf.PdfReportWriter.Write(built.Document, pdf);
            File.WriteAllText(Path.Combine(outDir, "report_all_summary.csv"),
                LightCalcs.Report.ReportBuilder.SummaryCsv(built.Areas, new LightCalcs.Report.ReportText(_reportLang), CultureInfo.InvariantCulture, req.Options));
            Console.WriteLine($"Combined report: {pdf} ({pages} pages, {areas.Count} areas)");
        }

        static ScenarioReport RunScenario(Scenario sc, ScenarioRun preRun, string outDir, bool images)
        {
            var ctx = new CheckContext();
            var report = new ScenarioReport { Name = sc.Spec.Name, Description = sc.Spec.Description };
            Console.WriteLine($"== {sc.Spec.Name}");

            try
            {
                ScenarioRun run = preRun;
                if (run == null && sc.HasScene)
                {
                    var sw = Stopwatch.StartNew();
                    run = ScenarioRun.Execute(sc.Spec);
                    report.ComputeSeconds = sw.Elapsed.TotalSeconds;
                }

                if (run != null)
                {
                    report.Run = run;
                    Summarise(run, report);
                    report.Rooms = LightCalcs.Report.RoomStatisticsCalculator.Compute(run.Input, run.Output);
                    ReportChecks.RoomIndices(run.Input, run.Output, ctx);
                    VisualChecks.Run(run.Input, run.Output, ctx);
                }
                sc.Checks?.Invoke(run, ctx);

                if (run != null && run.Output.Results.Count > 0)
                {
                    string dir = Path.Combine(outDir, sc.Spec.Name);
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, "input.json"), JsonConvert.SerializeObject(run.Input, Json));
                    File.WriteAllText(Path.Combine(dir, "output.json"), JsonConvert.SerializeObject(run.Output, Json));

                    if (images)
                    {
                        foreach (var mode in sc.ViewerModes ?? run.Output.Quantities.ToArray())
                            report.Images.AddRange(ViewerImage.Render(run.Input, run.Output, mode, sc.Spec.Name, dir).Select(f => Rel(outDir, f)));
                        List<FigureZone> zones = PlanFigureBuilder.Zones(run.Input.Zones, En1838.Assess(run.Output));
                        foreach (var mode in sc.RevitModes ?? run.Output.Quantities.ToArray())
                        {
                            string file = Path.Combine(dir, $"revit_{mode}.png");
                            RevitImage.Render(run.Input, run.Output, mode, null, sc.Spec.Name, file, zones, _reportLang);
                            report.Images.Add(Rel(outDir, file));
                        }
                        if (zones.Count > 0)
                        {
                            string file = Path.Combine(dir, "revit_zones.png");
                            VisualChecks.Zones(zones, RevitImage.Render(run.Input, run.Output, null, null, sc.Spec.Name, file, zones, _reportLang), ctx);
                            report.Images.Add(Rel(outDir, file));
                        }
                    }
                    if (sc.Spec.RealEngine) SceneChecks.Run(run, dir, images, ctx, f => report.Images.Add(Rel(outDir, f)));
                    if (sc.Spec.RealEngine && CyclesChecks.Program != null) CyclesChecks.Run(run, dir, images, ctx, f => report.Images.Add(Rel(outDir, f)));
                    if (_report)
                    {
                        ReportChecks.WriteReport(run, dir, _reportLang, ctx, report.Images, outDir);
                        ReportChecks.WriteRoomReport(run, dir, _reportLang, ctx, report.Images, outDir);
                    }
                }
            }
            catch (Exception ex)
            {
                report.Error = ex.ToString();
                ctx.Assert("scenario ran without exceptions", false, ex.GetType().Name + ": " + ex.Message);
            }

            report.Checks = ctx.Results;
            foreach (var c in ctx.Results)
                Console.WriteLine($"   [{c.Status}] {c.Name}" + (c.Passed ? "" : $" — {c.Detail}"));
            return report;
        }

        /// <summary>
        /// Replays a job input the plugin saved: by the plugin's own engine when the job's photometric files are
        /// on this machine, otherwise the same grid and walls filled with the synthetic gradient.
        /// </summary>
        static ScenarioReport RunJobFile(string path, ResultQuantity[] modes, string outDir, bool images)
        {
            var input = JsonConvert.DeserializeObject<CalculationJobInput>(File.ReadAllText(path));
            var output = LightCalcs.Compute.JobRunner.Compute(input, System.Threading.CancellationToken.None, null);
            bool real = output.IsCompleted();
            if (!real)
            {
                Console.WriteLine($"   not calculated ({output.Error}); filled with a synthetic field instead");
                output = LightCalcs.Compute.JobRunner.Compute(new SyntheticFieldEngine(), input, System.Threading.CancellationToken.None, null);
            }
            double spacing = HeatmapMath.EstimateGridSpacing(output.Results);
            var spec = new ScenarioSpec
            {
                Name = "job_" + Path.GetFileNameWithoutExtension(path),
                Description = $"Replay of plugin job input {Path.GetFileName(path)}, {(real ? "calculated again" : "with a synthetic field")} " +
                              $"(grid spacing estimated as {spacing:0.###} m).",
                RealEngine = real,
                GridSpacingM = spacing,
                Quality = input.Quality
            };
            var run = new ScenarioRun { Spec = spec, Input = input, Output = output };
            return RunScenario(new Scenario { Spec = spec, ViewerModes = modes, RevitModes = modes }, run, outDir, images);
        }

        static void Summarise(ScenarioRun run, ScenarioReport report)
        {
            var res = run.Output.Results;
            report.Receivers = res.Count;
            report.Sources = run.Input.Sources.Count;
            report.Walls = run.Input.Walls.Count;
            report.Engine = run.Output.Engine;
            FieldSummary s = run.Output.Quantities.Count > 0 ? run.Output.SummaryOf(run.Output.Quantities[0]) : null;
            if (s != null && s.Count > 0) report.ValueRange = new[] { s.Min, s.Max };
        }

        static List<ScenarioSpec> LoadSpecs(string path)
        {
            string text = File.ReadAllText(path).TrimStart();
            return text.StartsWith("[")
                ? JsonConvert.DeserializeObject<List<ScenarioSpec>>(text, Json)
                : new List<ScenarioSpec> { JsonConvert.DeserializeObject<ScenarioSpec>(text, Json) };
        }

        static ScenarioSpec ExampleSpec()
        {
            var s = new ScenarioSpec
            {
                Name = "my_classroom",
                Description = "9×7 m classroom, two ceiling elements, a glazed wall to the corridor.",
                Walls = ScenarioSpec.RectangleWalls(0, 0, 9, 7),
                Luminaires =
                {
                    new LuminaireSpec { X = 3, Y = 3.5, HeightM = 2.8, Mapping = ScenarioSpec.Ceiling() },
                    new LuminaireSpec { X = 6, Y = 3.5, HeightM = 2.8, Mapping = ScenarioSpec.Ceiling() },
                }
            };
            s.Walls[2].WallType = "glazing";
            return s;
        }

        // ------------------------------------------------------------------
        // Reports
        // ------------------------------------------------------------------

        static void WriteReports(List<ScenarioReport> reports, string outDir)
        {
            File.WriteAllText(Path.Combine(outDir, "summary.json"), JsonConvert.SerializeObject(reports, Json));

            var md = new StringBuilder();
            md.AppendLine("# LightCalcs harness report");
            md.AppendLine();
            md.AppendLine("Values from the engine 'synthetic-test' are " + QuantityRegistry.SyntheticTestLabel + ": closed-form test fields " +
                          "from the harness-only SyntheticFieldEngine, used to check the pipeline. The direct_* scenarios hold the plugin's " +
                          "own calculation, in lx, from computed test photometry.");
            md.AppendLine();
            md.AppendLine("| Scenario | Points | Engine | Value range | Pass | Warn | Fail |");
            md.AppendLine("|---|---:|---|---|---:|---:|---:|");
            foreach (var r in reports)
            {
                md.AppendLine($"| [{r.Name}](#{r.Name.Replace('_', '-')}) | {r.Receivers} | {r.Engine} | {Range(r.ValueRange, "F1")} | " +
                              $"{r.Checks.Count(c => c.Status == "PASS")} | " +
                              $"{r.Checks.Count(c => c.Status == "WARN")} | {r.Checks.Count(c => c.Status == "FAIL")} |");
            }

            foreach (var r in reports)
            {
                md.AppendLine();
                md.AppendLine($"## {r.Name}");
                md.AppendLine();
                if (!string.IsNullOrEmpty(r.Description)) { md.AppendLine(r.Description); md.AppendLine(); }
                if (r.Receivers > 0)
                {
                    md.AppendLine($"{r.Sources} source(s), {r.Walls} wall segment(s), {r.Receivers} grid points, " +
                                  $"engine '{r.Engine}', {r.ComputeSeconds:F2} s.");
                    md.AppendLine();
                }
                if (r.Rooms != null && r.Rooms.Count > 0)
                {
                    md.AppendLine("| Room | Area m² | Volume m³ | Points | Elements | Mean (min – max) |");
                    md.AppendLine("|---|---:|---:|---:|---:|---|");
                    foreach (var room in r.Rooms)
                    {
                        var t = room[r.Run.Output.Quantities[0]];
                        string v = t == null || t.Count == 0 ? "–" : $"{t.Mean:F1} ({t.Min:F1} – {t.Max:F1})";
                        md.AppendLine($"| {Esc(room.Name)} | {room.AreaM2:F1} | {room.VolumeM3:F0} | {room.ReceiverCount} | {room.LuminaireCount} | {v} |");
                    }
                    md.AppendLine();
                }
                md.AppendLine("| Status | Check | Detail |");
                md.AppendLine("|---|---|---|");
                foreach (var c in r.Checks)
                    md.AppendLine($"| {(c.Status == "PASS" ? "✅" : c.Status == "WARN" ? "⚠️" : "❌")} {c.Status} | " +
                                  $"{Esc(c.Name)} | {Esc(c.Detail)} |");
                if (r.Images.Count > 0)
                {
                    md.AppendLine();
                    foreach (var img in r.Images)
                        md.AppendLine($"![{img}]({img.Replace('\\', '/')})");
                }
                if (r.Error != null)
                {
                    md.AppendLine();
                    md.AppendLine("```");
                    md.AppendLine(r.Error);
                    md.AppendLine("```");
                }
            }
            File.WriteAllText(Path.Combine(outDir, "report.md"), md.ToString());
        }

        static string Range(double[] r, string fmt) => r == null ? "-" : $"{r[0].ToString(fmt)} – {r[1].ToString(fmt)}";

        static string Esc(string s) => (s ?? "").Replace("|", "\\|").Replace("\n", " ");

        static string Rel(string root, string path) => Path.GetRelativePath(root, path);
    }
}
