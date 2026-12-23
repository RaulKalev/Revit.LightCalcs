using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Report;
using Newtonsoft.Json.Linq;
using static LightCalcs.Automation.AutomationProtocol;

namespace LightCalcs.Automation
{
    /// <summary>One layout of a trial: what is calculated and how it is placed when chosen.</summary>
    public class TrialCase
    {
        public TrialLayout Layout { get; set; }
        public LayoutPlaces Places { get; set; }

        /// <summary>The area with the layout's luminaires; it is stored nowhere.</summary>
        public AnalysisArea Area { get; set; }
        public CalculationJobInput Input { get; set; }

        /// <summary>The answer's "place" for this layout.</summary>
        public JObject Place { get; set; }
    }

    /// <summary>
    /// Calculates layouts that are not in the model, one after another in the background, with the engine and the judging of a
    /// run. It keeps the results in memory only: no area, no job files, nothing in the model. Revit-free and thread-safe.
    /// </summary>
    public class AutomationTrial
    {
        private readonly object _lock = new object();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly List<TrialCase> _cases;
        private readonly JArray _done = new JArray();
        private double _progress;
        private string _state = "running";
        private DateTime? _endedUtc;

        /// <summary>The trial started last, or null.</summary>
        public static AutomationTrial Last { get; private set; }

        public string JobId { get; }
        public string ProjectKey { get; }
        public string RoomName { get; }
        public DateTime StartedUtc { get; } = DateTime.UtcNow;

        private AutomationTrial(string jobId, string projectKey, string roomName, List<TrialCase> cases)
        {
            JobId = jobId;
            ProjectKey = projectKey;
            RoomName = roomName;
            _cases = cases;
        }

        /// <summary>Starts the trial. One at a time: the caller checks <see cref="Last"/> first.</summary>
        public static AutomationTrial Start(string jobId, string projectKey, string roomName, List<TrialCase> cases, ICalculationEngine engine = null)
        {
            var trial = new AutomationTrial(jobId, projectKey, roomName, cases);
            Last = trial;
            Task.Run(() => trial.Calculate(engine ?? JobRunner.DefaultEngine()));
            return trial;
        }

        public bool IsRunning { get { lock (_lock) return _endedUtc == null; } }

        public void Cancel()
        {
            lock (_lock) if (_endedUtc == null) _state = "canceling";
            _cts.Cancel();
        }

        private void Calculate(ICalculationEngine engine)
        {
            string end = "completed";
            for (int i = 0; i < _cases.Count; i++)
            {
                JObject row;
                try
                {
                    _cts.Token.ThrowIfCancellationRequested();
                    int number = i;
                    CalculationJobOutput output = JobRunner.Compute(engine, _cases[i].Input, _cts.Token, new Report(p => _progress = (number + p) / _cases.Count));
                    if (output.Status == CalculationStatus.Canceled) throw new OperationCanceledException();
                    row = Row(_cases[i], i + 1, output, _cases.Count == 1);
                }
                catch (OperationCanceledException) { end = "canceled"; break; }
                catch (Exception ex)
                {
                    FileLogger.Log($"Trial {JobId}, layout {i + 1} failed: {ex}");
                    row = Head(_cases[i], i + 1);
                    row["error"] = ex.Message;
                }
                if (row["error"] != null) end = "failed";
                lock (_lock) _done.Add(row);
            }
            lock (_lock) { _state = end; _endedUtc = DateTime.UtcNow; }
        }

        private static JObject Head(TrialCase c, int number)
        {
            var row = new JObject { ["layout"] = number };
            if (c.Layout.Points == null)
            {
                row["columns"] = c.Layout.Columns; row["rows"] = c.Layout.Rows;
                row["columnStepM"] = Round(c.Places.ColumnStepM); row["rowStepM"] = Round(c.Places.RowStepM);
                row["columnDirectionDeg"] = Round(c.Places.DirectionDeg ?? 0, 1);
                if (c.Places.LeftOut > 0) row["outsideTheRoom"] = c.Places.LeftOut;
            }
            row["newLuminaires"] = c.Places.At.Count;
            return row;
        }

        /// <summary>The layout's values and verdict as a run would give them. Only a layout that did not fail is worth placing, or the only one.</summary>
        private static JObject Row(TrialCase c, int number, CalculationJobOutput output, bool only)
        {
            JObject row = Head(c, number);
            if (!output.IsCompleted() || output.Error != null)
            {
                row["error"] = output.Error ?? "The calculation did not complete.";
                return row;
            }
            var room = (JObject)AutomationResults.Row(c.Input, output, c.Area, true)["rooms"].First();
            foreach (string known in new[] { "room", "key", "areaM2" }) room.Remove(known);
            row.Merge(room);
            row["warnings"] = new JArray(output.Warnings ?? new List<string>());
            if (only || (string)room["verdict"] != RoomOutcome.Fail.ToString()) row["place"] = c.Place;
            return row;
        }

        /// <summary>The trial's state and, unless <paramref name="brief"/>, the layouts calculated so far.</summary>
        public JObject Row(bool brief = false)
        {
            lock (_lock)
            {
                var row = new JObject
                {
                    ["jobId"] = JobId, ["state"] = _state, ["trial"] = true, ["room"] = RoomName, ["layoutCount"] = _cases.Count, ["calculated"] = _done.Count,
                    ["startedUtc"] = StartedUtc.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture)
                };
                if (_endedUtc == null) row["progressPercent"] = Round(_progress * 100, 0);
                row[_endedUtc == null ? "elapsedSeconds" : "calculationSeconds"] = Round(((_endedUtc ?? DateTime.UtcNow) - StartedUtc).TotalSeconds, 1);
                if (!brief && _endedUtc != null) row["layouts"] = _done.DeepClone();
                return row;
            }
        }

        /// <summary>Progress straight from the engine's threads.</summary>
        private class Report : IProgress<double>
        {
            private readonly Action<double> _set;
            public Report(Action<double> set) { _set = set; }
            void IProgress<double>.Report(double value) => _set(value);
        }
    }
}
