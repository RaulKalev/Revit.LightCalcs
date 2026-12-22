using System;
using System.Globalization;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.IO;
using Newtonsoft.Json.Linq;
using static LightCalcs.Automation.AutomationProtocol;

namespace LightCalcs.Automation
{
    /// <summary>
    /// One calculation started through the automation API. It runs on in the background after the answer; its end is noted
    /// here and saved in the area, so the window shows the results as its own. Revit-free and thread-safe.
    /// </summary>
    public class AutomationJob
    {
        private readonly object _lock = new object();
        private readonly JobRunner _runner;
        private readonly Func<bool> _windowOpen;
        private readonly string _fingerprint;
        private readonly DateTime _startedUtc = DateTime.UtcNow;
        private double _progress;
        private bool _canceled;

        /// <summary>The job started last, or null.</summary>
        public static AutomationJob Last { get; private set; }

        public CalculationJobInput Input { get; }

        /// <summary>The area as it was calculated, with the calculated lighting shown.</summary>
        public AnalysisArea Area { get; }

        /// <summary>How the job ended; null while it runs.</summary>
        public CalculationJobOutput Output { get; private set; }

        /// <summary>Whether the results are in the area; false while the window is open, because it would write its own copy over them.</summary>
        public bool IsSaved { get; private set; }

        /// <summary>Why the results will not be in the area; null when they are or can still be.</summary>
        public string NotSavedReason { get; private set; }

        public bool IsRunning => Output == null;
        public bool HasResults => Output != null && Output.IsCompleted() && Output.Error == null;

        private AutomationJob(CalculationJobInput input, AnalysisArea area, Func<bool> windowOpen, ICalculationEngine engine)
        {
            Input = input;
            Area = area.DeepCopy();
            _fingerprint = AreaFingerprint.Compute(Area);
            _windowOpen = windowOpen;
            _runner = new JobRunner(engine);
            _runner.JobCompleted += Ended;
        }

        /// <summary>Starts the job of an area that is already saved. One at a time: the caller checks <see cref="Last"/> first.</summary>
        public static AutomationJob Start(CalculationJobInput input, AnalysisArea area, Func<bool> windowOpen, ICalculationEngine engine = null)
        {
            var job = new AutomationJob(input, area, windowOpen, engine);
            Last = job;
            job._runner.Start(input, new Report(p => job._progress = p));
            return job;
        }

        public void Cancel()
        {
            _canceled = true;
            _runner.Cancel();
        }

        private void Ended(CalculationJobOutput output)
        {
            lock (_lock)
            {
                Output = output;
                foreach (string w in output.Warnings ?? Enumerable.Empty<string>()) FileLogger.Log($"Job {output.JobId} warning: {w}");
            }
            TrySave();
        }

        /// <summary>Writes the finished job to its area, unless that is done, cannot be or the window is open. Safe to repeat.</summary>
        public void TrySave()
        {
            lock (_lock)
            {
                if (!HasResults || IsSaved || NotSavedReason != null || _windowOpen()) return;
                try
                {
                    LightCalcsProject project = ProjectStore.Load(Input.ProjectKey);
                    AnalysisArea area = project?.Find(Input.AreaId);
                    if (area == null) { NotSavedReason = "The area was deleted meanwhile."; return; }
                    if (!area.Lightings.Contains(Input.Mode)) { NotSavedReason = "The area no longer has this lighting."; return; }
                    if (area.In(Input.Mode).LastRunUtc > Output.Timestamp) { NotSavedReason = "The area was calculated again meanwhile."; return; }
                    area.RecordRun(Input.Mode, Output, _fingerprint);
                    ProjectStore.Save(project);
                    IsSaved = true;
                }
                catch (Exception ex) { FileLogger.Log($"Job {Input.JobId} not saved in its area: {ex}"); }
            }
        }

        public string State => Output == null ? (_canceled ? "canceling" : "running") : StateOf(Output);

        public static string StateOf(CalculationJobOutput output) =>
            output.Status == CalculationStatus.Canceled ? "canceled" : output.IsCompleted() && output.Error == null ? "completed" : "failed";

        public JObject Row()
        {
            lock (_lock)
            {
                var row = new JObject
                {
                    ["jobId"] = Input.JobId, ["state"] = State, ["areaId"] = Input.AreaId, ["areaName"] = Input.AreaName, ["mode"] = Input.Mode.ToString(),
                    ["luminaires"] = Input.Sources.Count, ["points"] = Input.Receivers.Count,
                    ["startedUtc"] = _startedUtc.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture)
                };
                if (Output == null)
                {
                    row["progressPercent"] = Round(_progress * 100, 0);
                    row["elapsedSeconds"] = Round((DateTime.UtcNow - _startedUtc).TotalSeconds, 0);
                    return row;
                }
                AddEnd(row, Output);
                if (HasResults)
                {
                    row["savedInArea"] = IsSaved;
                    if (!IsSaved) row["notSavedReason"] = NotSavedReason ?? "The LightCalcs window is open. Close it and ask for the job again to save them in the area.";
                }
                return row;
            }
        }

        /// <summary>A job known only from its files: one of an earlier Revit session, of a build loaded before, or the window's.</summary>
        public static JObject FileRow(CalculationJobOutput output)
        {
            var row = new JObject { ["jobId"] = output.JobId, ["state"] = StateOf(output), ["areaId"] = output.AreaId, ["areaName"] = output.AreaName };
            AddEnd(row, output);
            return row;
        }

        private static void AddEnd(JObject row, CalculationJobOutput output)
        {
            row["calculationSeconds"] = Round(output.ComputeTimeSeconds, 1);
            row["warnings"] = new JArray(output.Warnings ?? Enumerable.Empty<string>());
            if (!string.IsNullOrEmpty(output.Error)) row["error"] = output.Error;
        }

        /// <summary>Progress straight from the engine's threads; <see cref="Progress{T}"/> would queue it on Revit's.</summary>
        private class Report : IProgress<double>
        {
            private readonly Action<double> _set;
            public Report(Action<double> set) { _set = set; }
            void IProgress<double>.Report(double value) => _set(value);
        }
    }
}
