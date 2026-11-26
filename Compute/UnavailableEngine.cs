using System;
using System.Collections.Generic;
using System.Threading;
using LightCalcs.Domain;

namespace LightCalcs.Compute
{
    /// <summary>
    /// The default engine while LightCalcs has no lighting calculation: it is never available, and if called anyway
    /// it returns <see cref="CalculationStatus.EngineUnavailable"/> with no results. It never produces a number.
    /// </summary>
    public sealed class UnavailableEngine : ICalculationEngine
    {
        public const string EngineId = "unavailable";

        /// <summary>The reason shown on the Run page and in the job output.</summary>
        public const string Reason = "The lighting calculation engine is not included in this version of LightCalcs.";

        public string Id => EngineId;
        public bool IsAvailable => false;
        public string UnavailableReason => Reason;

        public CalculationJobOutput Compute(CalculationJobInput input, CancellationToken token, IProgress<double> progress)
        {
            token.ThrowIfCancellationRequested();
            return new CalculationJobOutput
            {
                JobId = input?.JobId ?? "",
                ProjectKey = input?.ProjectKey ?? "",
                AreaId = input?.AreaId ?? "",
                AreaName = input?.AreaName ?? "",
                Engine = EngineId,
                Status = CalculationStatus.EngineUnavailable,
                Error = Reason,
                Timestamp = DateTime.UtcNow,
                SourceCount = input?.Sources?.Count ?? 0,
                ReceiverCount = 0,
                Quantities = new List<ResultQuantity>(),
                Results = new List<ReceiverResult>(),
                Rooms = input?.Rooms ?? new List<RoomPolygon>(),
                Quality = input?.Quality ?? CalculationQuality.Full
            };
        }
    }
}
