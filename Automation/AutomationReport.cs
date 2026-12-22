using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Report;
using Newtonsoft.Json.Linq;
using static LightCalcs.Automation.AutomationProtocol;

namespace LightCalcs.Automation
{
    /// <summary>
    /// The "report" operation: which of the project's areas go into a PDF report and where it is saved. What the request does not
    /// say is as in the report dialog, whose settings stay as they are. Revit-free.
    /// </summary>
    public class AutomationReportRequest
    {
        private static readonly string[] Fields = { "operation", "areas", "mode", "path", "language", "csv", "overwrite" };

        /// <summary>Ids or names of the areas; empty = those ticked in the report dialog.</summary>
        public List<string> Areas { get; private set; }
        public CalculationMode? Mode { get; private set; }

        /// <summary>A PDF file or an existing folder; empty = the folder the dialog offers.</summary>
        public string Path { get; private set; }
        public ReportLanguage? Language { get; private set; }
        public bool Csv { get; private set; }
        public bool Overwrite { get; private set; }

        public static AutomationReportRequest Parse(JObject json)
        {
            RefuseUnknown(json, Fields);
            // Explorer's "Copy as path" puts the path in quotes
            var r = new AutomationReportRequest
            {
                Areas = Texts(json, "areas"), Mode = AutomationRunRequest.ModeOf(json), Path = Text(json, "path").Trim('"').Trim(),
                Csv = Flag(json, "csv"), Overwrite = Flag(json, "overwrite")
            };
            if (json["areas"] is JArray && r.Areas.Count == 0) throw new AutomationRefusedException("'areas' is empty. Leave it out for the areas ticked in the report dialog.");
            if (r.Mode != null && r.Areas.Count == 0) throw new AutomationRefusedException("'mode' chooses a lighting of the 'areas' given.");
            string language = Text(json, "language");
            if (language.Length > 0)
                r.Language = string.Equals(language, "Estonian", StringComparison.OrdinalIgnoreCase) ? ReportLanguage.Estonian
                    : string.Equals(language, "English", StringComparison.OrdinalIgnoreCase) ? ReportLanguage.English
                    : throw new AutomationRefusedException($"Unknown language '{language}'. Languages: English, Estonian.");
            if (r.Path.Length > 0 && (r.Path.IndexOfAny(System.IO.Path.GetInvalidPathChars()) >= 0 || !System.IO.Path.IsPathRooted(r.Path)))
                throw new AutomationRefusedException($"'{r.Path}' is no full path. Give the whole path, with its folder.");
            return r;
        }

        /// <summary>The report of the wanted areas; <paramref name="data"/> are all the project's (<see cref="ProjectReport.AreasOf"/>).</summary>
        public ReportRequest Choose(LightCalcsProject project, List<ReportAreaData> data)
        {
            ReportRequest report = ProjectReport.Request(project, data);
            if (Language != null) report.Options.Language = Language.Value;
            if (Areas.Count > 0)
            {
                var wanted = new HashSet<string>();
                foreach (AnalysisArea area in Areas.Select(a => AutomationAreas.Find(project, a)))
                {
                    var found = area.Lightings.Where(m => Mode == null || m == Mode).Select(area.KeyOf).Where(k => data.Any(d => d.AreaId == k && d.HasResults)).ToList();
                    if (found.Count == 0) throw new AutomationRefusedException($"The area '{area.Name}' has no {(Mode == null ? "" : Mode + " ")}results on this computer. Calculate it first.");
                    wanted.UnionWith(found);
                }
                report.Options.ExcludedAreaIds = data.Select(d => d.AreaId).Where(k => !wanted.Contains(k)).ToList();
                // An area asked for by name comes with its rooms when every one was unticked, as ticking it in the dialog does
                foreach (string key in wanted)
                    if (IncludedRooms(report, data.First(d => d.AreaId == key)) == 0)
                        report.Options.ExcludedRooms.RemoveAll(r => r.StartsWith(ReportOptions.RoomKey(key, ""), StringComparison.Ordinal));
            }
            if (!ReportBuilder.IncludedAreas(report).Any(a => IncludedRooms(report, a) > 0))
                throw new AutomationRefusedException(data.Any(d => d.HasResults)
                    ? "No area with results is ticked in the report dialog. Give 'areas'." : "No area has results on this computer. Calculate one first.",
                    new JObject { ["areas"] = new JArray(project.Areas.Select(AreaRow)) });
            return report;
        }

        private static List<string> RoomNames(ReportAreaData a) => RoomStatisticsCalculator.Compute(a.Input, a.Output).Select(r => r.Name).ToList();

        private static int IncludedRooms(ReportRequest report, ReportAreaData a) =>
            RoomNames(a).Count(r => report.Options.ExcludedRooms?.Contains(ReportOptions.RoomKey(a.AreaId, r)) != true);

        /// <summary>
        /// The file to write. A file named in the request is written over only when it says so; a name chosen here is always free.
        /// </summary>
        public string FileFor(LightCalcsProject project, ReportLanguage language)
        {
            bool named = Path.Length > 0 && !Directory.Exists(Path);
            string file = named ? Path : System.IO.Path.Combine(Path.Length > 0 ? Path : ProjectReport.Folder(project), ProjectReport.FileName(project, language));
            if (named)
            {
                if (!string.Equals(System.IO.Path.GetExtension(file), ".pdf", StringComparison.OrdinalIgnoreCase))
                    throw new AutomationRefusedException($"'{file}' is neither a .pdf file nor an existing folder.");
                string folder = System.IO.Path.GetDirectoryName(file);
                if (!Directory.Exists(folder)) throw new AutomationRefusedException($"There is no folder '{folder}'.");
            }
            string taken = Taken(file);
            if (taken == null || Overwrite) return file;
            if (named) throw new AutomationRefusedException($"'{taken}' already exists. Ask the user; give 'overwrite' to replace it, or another name.");
            string stem = file.Substring(0, file.Length - 4);
            for (int i = 2; ; i++)
                if (Taken($"{stem} ({i}).pdf") == null) return $"{stem} ({i}).pdf";
        }

        private string Taken(string pdf)
        {
            var (rooms, values) = ProjectReport.CsvFiles(pdf);
            return (Csv ? new[] { pdf, rooms, values } : new[] { pdf }).FirstOrDefault(File.Exists);
        }

        /// <summary>What goes into the report and what does not, and the settings it takes from the dialog.</summary>
        public JObject Contents(ReportRequest report)
        {
            var included = ReportBuilder.IncludedAreas(report);
            JObject Row(ReportAreaData a)
            {
                var row = new JObject { ["name"] = a.AreaName, ["mode"] = a.Mode.ToString(), ["results"] = (a.HasResults ? a.Status : AreaResultStatus.NotCalculated).ToString() };
                if (!a.HasResults) return row;
                var hidden = RoomNames(a).Where(r => report.Options.ExcludedRooms?.Contains(ReportOptions.RoomKey(a.AreaId, r)) == true).Select(PlanFigureBuilder.RoomDisplayName).ToList();
                if (included.Contains(a) && hidden.Count > 0) row["roomsLeftOut"] = new JArray(hidden);
                return row;
            }
            ProjectInfo p = report.Project;
            var blank = new (string Name, string Value)[]
            {
                ("projectName", p.ProjectName), ("projectNumber", p.ProjectNumber), ("client", p.Client), ("company", p.Company), ("author", p.Author), ("address", p.Address)
            };
            return new JObject
            {
                ["areas"] = new JArray(included.Select(Row)),
                ["areasLeftOut"] = new JArray(report.Areas.Except(included).Select(Row)),
                ["language"] = report.Options.Language.ToString(),
                ["layout"] = report.Options.Layout.ToString(),
                ["emptyProjectFields"] = new JArray(blank.Where(b => string.IsNullOrWhiteSpace(b.Value)).Select(b => b.Name))
            };
        }
    }

    /// <summary>
    /// A report being written in the background, followed like a calculation. The writer is handed in, because this class is
    /// Revit- and Skia-free. Thread-safe.
    /// </summary>
    public class AutomationReport
    {
        private readonly object _lock = new object();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private string _state = "running", _error;
        private int _pages;
        private DateTime? _endedUtc;

        /// <summary>The report started last, or null.</summary>
        public static AutomationReport Last { get; private set; }

        public string JobId { get; }
        public string ProjectKey { get; }
        public string FilePath { get; }
        public bool Csv { get; }
        public DateTime StartedUtc { get; } = DateTime.UtcNow;

        private AutomationReport(string jobId, string projectKey, string path, bool csv)
        {
            JobId = jobId;
            ProjectKey = projectKey;
            FilePath = path;
            Csv = csv;
        }

        /// <summary>Starts writing; <paramref name="write"/> returns the page count. One at a time: the caller checks <see cref="Last"/> first.</summary>
        public static AutomationReport Start(string jobId, string projectKey, string path, bool csv, Func<CancellationToken, int> write)
        {
            var report = new AutomationReport(jobId, projectKey, path, csv);
            Last = report;
            Task.Run(() => report.Write(write));
            return report;
        }

        public bool IsRunning { get { lock (_lock) return _endedUtc == null; } }

        public void Cancel()
        {
            lock (_lock) if (_endedUtc == null) _state = "canceling";
            _cts.Cancel();
        }

        private void Write(Func<CancellationToken, int> write)
        {
            string end = "completed", error = null;
            int pages = 0;
            try { pages = write(_cts.Token); }
            catch (OperationCanceledException) { end = "canceled"; }
            catch (Exception ex)
            {
                FileLogger.Log($"Report {JobId} failed: {ex}");
                end = "failed";
                error = ex is UnauthorizedAccessException ? "That folder cannot be written to. Choose another one."
                    : ex is IOException ? "Could not write the file. Is it open in another program? " + ex.Message : ex.Message;
            }
            lock (_lock) { _state = end; _error = error; _pages = pages; _endedUtc = DateTime.UtcNow; }
        }

        public JObject Row()
        {
            lock (_lock)
            {
                var row = new JObject
                {
                    ["jobId"] = JobId, ["state"] = _state, ["report"] = true, ["path"] = FilePath,
                    ["startedUtc"] = StartedUtc.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                    ["elapsedSeconds"] = Round(((_endedUtc ?? DateTime.UtcNow) - StartedUtc).TotalSeconds, 1)
                };
                if (_error != null) row["error"] = _error;
                if (_state != "completed") return row;
                row["pages"] = _pages;
                if (Csv) row["csvFiles"] = new JArray(ProjectReport.CsvFiles(FilePath).Rooms, ProjectReport.CsvFiles(FilePath).Values);
                return row;
            }
        }
    }
}
