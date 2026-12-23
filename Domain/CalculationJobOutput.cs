using System;
using System.Collections.Generic;

namespace LightCalcs.Domain
{
    /// <summary>
    /// Result for a single grid point: one value per quantity the job produced.
    /// </summary>
    public class ReceiverResult
    {
        public int ReceiverIndex { get; set; }
        public Vec3 Position { get; set; }

        /// <summary>
        /// Index into the job's rooms of the room this receiver lies in (copied from the receiver), -1 when it lies in
        /// none or the result was written before this was recorded.
        /// </summary>
        public int RoomIndex { get; set; } = -1;

        /// <summary>
        /// The point's values, indexed like <see cref="CalculationJobOutput.Quantities"/> (NaN where a value could
        /// not be calculated).
        /// </summary>
        public double[] Values { get; set; }

        /// <summary>The value at <paramref name="index"/> of <see cref="Values"/>, or NaN when there is none.</summary>
        public double ValueAt(int index) =>
            Values != null && index >= 0 && index < Values.Length ? Values[index] : double.NaN;
    }

    /// <summary>How a calculation job ended.</summary>
    public enum CalculationStatus
    {
        /// <summary>Ran to the end; <see cref="CalculationJobOutput.Results"/> holds the values.</summary>
        Completed = 0,
        /// <summary>Canceled by the user; no results.</summary>
        Canceled = 1,
        /// <summary>Failed with an error (<see cref="CalculationJobOutput.Error"/>); no results.</summary>
        Failed = 2,
        /// <summary>No calculation engine is available for the job; no results.</summary>
        EngineUnavailable = 3
    }

    /// <summary>Min / average / max of one quantity over a set of grid points.</summary>
    public class FieldSummary
    {
        public ResultQuantity Quantity { get; set; }

        /// <summary>Number of finite values summarised.</summary>
        public int Count { get; set; }

        public double Min { get; set; } = double.NaN;
        public double Avg { get; set; } = double.NaN;
        public double Max { get; set; } = double.NaN;

        /// <summary>Uniformity U0 = min / average; NaN when the average is not positive.</summary>
        public double UniformityMinToAvg() => Avg > 0 ? Min / Avg : double.NaN;

        /// <summary>Max / min ratio (EN 1838 limits it to 40:1); +∞ when the minimum is not positive, NaN without values.</summary>
        public double MaxToMinRatio() =>
            Count == 0 || double.IsNaN(Min) ? double.NaN : Min > 0 ? Max / Min : double.PositiveInfinity;

        /// <summary>Summary of the finite values in <paramref name="values"/> (NaN and infinities are skipped).</summary>
        public static FieldSummary Of(ResultQuantity quantity, IEnumerable<double> values)
        {
            var s = new FieldSummary { Quantity = quantity };
            double min = double.PositiveInfinity, max = double.NegativeInfinity, sum = 0;
            int n = 0;
            if (values != null)
            {
                foreach (double v in values)
                {
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    if (v < min) min = v;
                    if (v > max) max = v;
                    sum += v;
                    n++;
                }
            }
            s.Count = n;
            if (n > 0)
            {
                s.Min = min;
                s.Max = max;
                s.Avg = sum / n;
            }
            return s;
        }
    }

    /// <summary>
    /// Complete output of a calculation job: a scalar field per quantity over the calculation grid.
    /// Keep JobId, ProjectKey and AreaId as the first properties: IO.JobSerializer finds a file's area by looking
    /// for <c>"AreaId": "…"</c> in the first 4 KB of the indented JSON.
    /// </summary>
    public class CalculationJobOutput
    {
        /// <summary>Version of this file layout. 2 = quantities + values (1 was the fixed acoustic fields).</summary>
        public const int CurrentSchemaVersion = 2;

        public string JobId { get; set; } = "";

        /// <summary>The project (document path, else title) and area the job was run for; empty in older files.</summary>
        public string ProjectKey { get; set; } = "";
        public string AreaId { get; set; } = "";
        public string AreaName { get; set; } = "";

        public int SchemaVersion { get; set; } = CurrentSchemaVersion;

        /// <summary>Id of the engine that produced the values (<c>ICalculationEngine.Id</c>).</summary>
        public string Engine { get; set; } = "";

        public CalculationStatus Status { get; set; } = CalculationStatus.Completed;

        /// <summary>Why the job failed or could not run, or null when it completed (or was canceled).</summary>
        public string Error { get; set; }

        /// <summary>
        /// Non-fatal diagnostics of the engine (e.g. "luminaire type X has no photometric data"). A completed job with
        /// warnings is still completed; the plugin shows them in the status line and the log.
        /// </summary>
        public List<string> Warnings { get; set; } = new List<string>();

        /// <summary>
        /// UTC timestamp when the job completed.
        /// </summary>
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Duration of the computation in seconds.
        /// </summary>
        public double ComputeTimeSeconds { get; set; }

        /// <summary>
        /// Number of sources used.
        /// </summary>
        public int SourceCount { get; set; }

        /// <summary>
        /// Number of receivers computed.
        /// </summary>
        public int ReceiverCount { get; set; }

        /// <summary>The quantities in every <see cref="ReceiverResult.Values"/>, in that order.</summary>
        public List<ResultQuantity> Quantities { get; set; } = new List<ResultQuantity>();

        /// <summary>Min / average / max of each quantity over all results.</summary>
        public List<FieldSummary> Summaries { get; set; } = new List<FieldSummary>();

        /// <summary>
        /// Per-receiver results.
        /// </summary>
        public List<ReceiverResult> Results { get; set; } = new List<ReceiverResult>();

        /// <summary>One result per zone that had points (escape routes, open areas); empty without zones.</summary>
        public List<ZoneResult> ZoneResults { get; set; } = new List<ZoneResult>();

        /// <summary>
        /// Cylindrical illuminance and the light on the walls and the ceiling, one entry per room with grid points; empty for
        /// emergency lighting and in results of versions that did not calculate them.
        /// </summary>
        public List<RoomLight> RoomLights { get; set; } = new List<RoomLight>();

        /// <summary>
        /// Share of the luminaires' light that goes above the horizontal as they are mounted, 0..1; outdoor lighting only, null
        /// for the others.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public double? UpwardShare { get; set; }

        /// <summary>One result per task area with points in a room; empty for emergency lighting.</summary>
        public List<TaskAreaResult> TaskAreas { get; set; } = new List<TaskAreaResult>();

        /// <summary>The light of each luminaire group alone, for the light scenes; empty without groups (<see cref="NormalLighting.LightGroups"/>).</summary>
        public List<GroupLight> GroupLights { get; set; } = new List<GroupLight>();

        /// <summary>
        /// Set on the results of a light scene (<c>Compute.SceneMixer</c>), which are never saved: the level of each luminaire by
        /// its key. Null for a calculation, where every luminaire gives all its light.
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        public Dictionary<string, double> SceneLevels { get; set; }

        /// <summary>The scene's name with <see cref="SceneLevels"/>, for captions.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public string SceneName { get; set; }

        /// <summary>The maintenance factor all values include; null = none was entered.</summary>
        public double? MaintenanceFactor { get; set; }

        /// <summary>Width of the strip along the walls that was left out of the calculation, metres; null in older results.</summary>
        public double? BoundaryOffsetM { get; set; }

        /// <summary>
        /// The room polygons used for this analysis.
        /// Passed through for visualization purposes.
        /// </summary>
        public List<RoomPolygon> Rooms { get; set; } = new List<RoomPolygon>();

        /// <summary>
        /// The exact min/max value used for colour banding in the last render.
        /// Written back by FilledRegionRenderer so the UI legend always matches
        /// what was drawn, regardless of threshold or filtering.
        /// </summary>
        public double RenderedMinVal { get; set; }
        public double RenderedMaxVal { get; set; }

        /// <summary>
        /// The <see cref="QuantityInfo.Key"/> of the quantity that last wrote RenderedMinVal/MaxVal. Prevents stale
        /// ranges from being used when the legend switches to another quantity.
        /// </summary>
        public string RenderedMode { get; set; } = "";

        /// <summary>
        /// The calculation quality level used for this run.
        /// </summary>
        public CalculationQuality Quality { get; set; } = CalculationQuality.Full;

        // ── Accessors ─────────────────────────────────────────────────────────

        public bool WasCanceled() => Status == CalculationStatus.Canceled;

        /// <summary>Whether the job ran to the end and produced values.</summary>
        public bool IsCompleted() => Status == CalculationStatus.Completed && Error == null;

        /// <summary>Index of <paramref name="q"/> in <see cref="Quantities"/> (and every result's values), or -1.</summary>
        public int IndexOf(ResultQuantity q) => Quantities == null ? -1 : Quantities.IndexOf(q);

        public bool Has(ResultQuantity q) => IndexOf(q) >= 0;

        /// <summary>The value of <paramref name="q"/> at result <paramref name="resultIndex"/>, NaN when missing.</summary>
        public double Value(int resultIndex, ResultQuantity q) => Results[resultIndex].ValueAt(IndexOf(q));

        /// <summary>One value of <paramref name="q"/> per result, in result order (NaN where missing).</summary>
        public double[] ValuesOf(ResultQuantity q)
        {
            int k = IndexOf(q);
            var results = Results ?? new List<ReceiverResult>();
            var v = new double[results.Count];
            for (int i = 0; i < v.Length; i++) v[i] = results[i].ValueAt(k);
            return v;
        }

        /// <summary>The summary of <paramref name="q"/>, or null when the job did not produce it.</summary>
        public FieldSummary SummaryOf(ResultQuantity q)
        {
            if (Summaries == null) return null;
            foreach (FieldSummary s in Summaries)
                if (s != null && s.Quantity == q) return s;
            return null;
        }

        /// <summary>Recompute <see cref="Summaries"/> from <see cref="Results"/>, one per quantity.</summary>
        public void ComputeSummaries()
        {
            Summaries = new List<FieldSummary>();
            foreach (ResultQuantity q in Quantities ?? new List<ResultQuantity>())
                Summaries.Add(FieldSummary.Of(q, ValuesOf(q)));
        }
    }
}
