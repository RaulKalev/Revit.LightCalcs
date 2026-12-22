using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LightCalcs.Domain;
using LightCalcs.IO;

namespace LightCalcs.Compute
{
    /// <summary>
    /// Runs a calculation job on a background thread with an <see cref="ICalculationEngine"/>.
    /// Provides cancellation and progress reporting.
    /// Writes results to disk via JobSerializer.
    /// </summary>
    public class JobRunner
    {
        private CancellationTokenSource _cts;
        private Task _runningTask;
        private readonly ICalculationEngine _engine;

        /// <summary>A runner for <paramref name="engine"/> (null = <see cref="DefaultEngine"/>).</summary>
        public JobRunner(ICalculationEngine engine = null)
        {
            _engine = engine ?? DefaultEngine();
        }

        /// <summary>The engine jobs run with.</summary>
        public ICalculationEngine Engine => _engine;

        public bool IsRunning => _runningTask != null && !_runningTask.IsCompleted;

        /// <summary>
        /// Fired on the thread pool when the job completes (success or failure).
        /// UI must marshal to dispatcher.
        /// </summary>
        public event Action<CalculationJobOutput> JobCompleted;

        /// <summary>
        /// Start the compute job on a background thread.
        /// </summary>
        /// <param name="input">Fully populated job input.</param>
        /// <param name="progress">Progress reporter (0.0 to 1.0).</param>
        public void Start(CalculationJobInput input, IProgress<double> progress)
        {
            if (IsRunning)
            {
                Debug.WriteLine("[LightCalcs] Job already running. Cancel first.");
                return;
            }

            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;

            _runningTask = Task.Run(() =>
            {
                var stopwatch = Stopwatch.StartNew();
                CalculationJobOutput output = null;

                try
                {
                    Debug.WriteLine($"[LightCalcs] Job {input.JobId} started. " +
                        $"Sources={input.Sources.Count}, Receivers={input.Receivers.Count}");

                    if (input.Rooms != null && input.Rooms.Count > 0)
                    {
                        IO.FileLogger.Log($"[LightCalcs] Job Input Room[0] vertices:");
                        foreach (var v in input.Rooms[0].Vertices)
                            IO.FileLogger.Log($"  ({v.X:F3}, {v.Y:F3})");
                    }

                    // Save input for debugging / reload (a failed write never fails the job)
                    try { JobSerializer.SaveInput(input); }
                    catch (Exception ex) { IO.FileLogger.Log($"Job input not saved: {ex.Message}"); }

                    output = Compute(_engine, input, token, progress);
                    stopwatch.Stop();
                    output.ComputeTimeSeconds = stopwatch.Elapsed.TotalSeconds;

                    try { JobSerializer.SaveOutput(output); }
                    catch (Exception ex) { IO.FileLogger.Log($"Job output not saved: {ex.Message}"); }

                    Debug.WriteLine($"[LightCalcs] Job {input.JobId} ({output.Engine}) ended {output.Status} in " +
                        $"{output.ComputeTimeSeconds:F2}s, {output.Results.Count} results, " +
                        $"{output.Quantities.Count} quantities.");
                }
                catch (OperationCanceledException)
                {
                    stopwatch.Stop();
                    Debug.WriteLine($"[LightCalcs] Job {input.JobId} canceled.");

                    output = EmptyOutput(input, CalculationStatus.Canceled);
                    output.Engine = _engine?.Id ?? "";
                    output.ComputeTimeSeconds = stopwatch.Elapsed.TotalSeconds;
                }
                catch (Exception ex)
                {
                    stopwatch.Stop();
                    IO.FileLogger.Log($"Job {input.JobId} failed: {ex}");

                    output = EmptyOutput(input, CalculationStatus.Failed);
                    output.Engine = _engine?.Id ?? "";
                    output.ComputeTimeSeconds = stopwatch.Elapsed.TotalSeconds;
                    output.Error = ex.Message;
                }

                JobCompleted?.Invoke(output);
            });   // no token here: a task canceled before it starts would never report completion
        }

        /// <summary>
        /// The engine new jobs run with: <see cref="LightingEngine"/>, which chooses by the job's mode. This is
        /// the only place the plugin chooses its engine (<c>MainViewModel</c> creates <c>new JobRunner()</c>), so
        /// including one is a change to this line; see <see cref="ICalculationEngine"/> for its contract.
        /// </summary>
        public static ICalculationEngine DefaultEngine() => new LightingEngine();

        /// <summary>
        /// Run the job synchronously on the calling thread with the default engine.
        /// Does not touch the disk, so the headless harness and tests can call it.
        /// </summary>
        public static CalculationJobOutput Compute(
            CalculationJobInput input, CancellationToken token, IProgress<double> progress) =>
            Compute(DefaultEngine(), input, token, progress);

        /// <summary>
        /// Run the job synchronously with <paramref name="engine"/>. An unavailable engine gives an output with
        /// <see cref="CalculationStatus.EngineUnavailable"/> and no results, never numbers. What an available engine
        /// returns is checked and normalised (<see cref="Normalise"/>), so a faulty engine cannot corrupt the display.
        /// </summary>
        public static CalculationJobOutput Compute(ICalculationEngine engine,
            CalculationJobInput input, CancellationToken token, IProgress<double> progress)
        {
            if (engine == null || !engine.IsAvailable)
            {
                CalculationJobOutput none = EmptyOutput(input, CalculationStatus.EngineUnavailable);
                none.Engine = engine?.Id ?? "";
                none.Error = engine?.UnavailableReason ?? "No calculation engine is available.";
                return none;
            }
            return Normalise(engine, input, engine.Compute(input, token, progress));
        }

        /// <summary>
        /// Checks an engine's output against the job and the contract in <see cref="ICalculationEngine"/>:
        /// <list type="bullet">
        /// <item><description>null → Failed;</description></item>
        /// <item><description>not completed (unavailable, failed, canceled) → no values, whatever the engine filled in;</description></item>
        /// <item><description>a quantity not in the registry, or listed twice → Failed;</description></item>
        /// <item><description>results not one per receiver in receiver order, or a result without one value per quantity → Failed;</description></item>
        /// <item><description>a zone result that is not for a zone of the job, or without one value per point → Failed;</description></item>
        /// <item><description>infinite values become NaN (no value); the summaries are recomputed here.</description></item>
        /// </list>
        /// Warnings are kept (a run with warnings is still completed).
        /// </summary>
        public static CalculationJobOutput Normalise(ICalculationEngine engine, CalculationJobInput input, CalculationJobOutput output)
        {
            string id = engine?.Id ?? "";
            if (output == null) return Failed(input, id, null, $"The calculation engine '{id}' returned no output.");
            if (string.IsNullOrEmpty(output.Engine)) output.Engine = id;
            if (output.Warnings == null) output.Warnings = new List<string>();
            if (output.Rooms == null) output.Rooms = input.Rooms ?? new List<RoomPolygon>();
            if (output.ZoneResults == null) output.ZoneResults = new List<ZoneResult>();
            if (output.RoomLights == null) output.RoomLights = new List<RoomLight>();
            if (output.TaskAreas == null) output.TaskAreas = new List<TaskAreaResult>();

            // An engine that says it could not run (or failed) carries no values, whatever it filled in
            if (output.Status != CalculationStatus.Completed)
            {
                output.Results = new List<ReceiverResult>();
                output.Quantities = new List<ResultQuantity>();
                output.Summaries = new List<FieldSummary>();
                output.ZoneResults = new List<ZoneResult>();
                output.RoomLights = new List<RoomLight>();
                output.TaskAreas = new List<TaskAreaResult>();
                output.ReceiverCount = 0;
                if (output.Status == CalculationStatus.Failed && string.IsNullOrEmpty(output.Error))
                    output.Error = $"The calculation engine '{output.Engine}' failed without a message.";
                return output;
            }

            string problem = Problem(input, output);
            if (problem != null) return Failed(input, output.Engine, output.Warnings, $"The calculation engine '{output.Engine}' returned unusable results: {problem}");

            foreach (ReceiverResult r in output.Results)
                for (int k = 0; k < r.Values.Length; k++)
                    if (double.IsInfinity(r.Values[k])) r.Values[k] = double.NaN;
            output.ReceiverCount = output.Results.Count;
            output.ComputeSummaries();
            output.MaintenanceFactor = input?.MaintenanceFactor;
            output.BoundaryOffsetM = input?.Settings?.BoundaryOffsetM;
            foreach (ZoneResult z in output.ZoneResults)
                z.Complete(input.Zones.First(x => x.Id == z.ZoneId), input.ZonePoints.First(x => x.ZoneId == z.ZoneId));
            return output;
        }

        /// <summary>What is wrong with a completed output for this job, or null.</summary>
        static string Problem(CalculationJobInput input, CalculationJobOutput output)
        {
            if (output.Quantities == null) return "no quantity list.";
            foreach (ResultQuantity q in output.Quantities)
                if (!QuantityRegistry.IsRegistered(q)) return $"quantity {(int)q} is not a known result quantity.";
            if (output.Quantities.Distinct().Count() != output.Quantities.Count) return "a quantity is listed twice.";
            var receivers = input?.Receivers ?? new List<ReceiverPoint>();
            if (output.Results == null || output.Results.Count != receivers.Count)
                return $"{output.Results?.Count ?? 0} results for {receivers.Count} calculation points.";
            for (int i = 0; i < receivers.Count; i++)
            {
                ReceiverResult r = output.Results[i];
                if (r == null || r.ReceiverIndex != receivers[i].Index)
                    return $"result {i} is not for calculation point {receivers[i].Index} (results must follow the points' order).";
                if (r.Values == null || r.Values.Length != output.Quantities.Count)
                    return $"result {i} has {r.Values?.Length ?? 0} values for {output.Quantities.Count} quantities.";
            }
            // Zones are optional for an engine, but the ones it returns must be the job's, with a value at each point
            if (output.ZoneResults.Select(z => z?.ZoneId).Distinct().Count() != output.ZoneResults.Count) return "a zone is listed twice.";
            foreach (ZoneResult z in output.ZoneResults)
            {
                ZonePointSet set = input?.ZonePoints?.FirstOrDefault(s => s.ZoneId == z?.ZoneId);
                if (set == null || input.Zones?.Any(x => x.Id == z.ZoneId) != true) return "a zone result is not for a zone of the job.";
                if (z.Values == null || z.Values.Length != set.Points.Count)
                    return $"a zone has {z.Values?.Length ?? 0} values for {set.Points.Count} points.";
                if (z.ValuesWithoutStrongest != null && z.ValuesWithoutStrongest.Length != set.Points.Count)
                    return $"a zone has {z.ValuesWithoutStrongest.Length} values without the strongest luminaire for {set.Points.Count} points.";
            }
            return null;
        }

        static CalculationJobOutput Failed(CalculationJobInput input, string engineId, List<string> warnings, string error)
        {
            IO.FileLogger.Log($"Job {input?.JobId} failed: {error}");
            CalculationJobOutput f = EmptyOutput(input, CalculationStatus.Failed);
            f.Engine = engineId ?? "";
            f.Error = error;
            f.Rooms = input?.Rooms ?? new List<RoomPolygon>();
            if (warnings != null) f.Warnings = warnings;
            return f;
        }

        /// <summary>An output without results for a job that did not complete.</summary>
        static CalculationJobOutput EmptyOutput(CalculationJobInput input, CalculationStatus status) =>
            new CalculationJobOutput
            {
                JobId = input?.JobId ?? "",
                ProjectKey = input?.ProjectKey ?? "",
                AreaId = input?.AreaId ?? "",
                AreaName = input?.AreaName ?? "",
                Status = status,
                Timestamp = DateTime.UtcNow,
                Quality = input?.Quality ?? CalculationQuality.Full
            };

        /// <summary>
        /// Request cancellation of the running job.
        /// </summary>
        public void Cancel()
        {
            if (_cts != null && !_cts.IsCancellationRequested)
            {
                _cts.Cancel();
                Debug.WriteLine("[LightCalcs] Cancellation requested.");
            }
        }
    }
}
