using System;
using System.Threading;
using LightCalcs.Domain;

namespace LightCalcs.Compute
{
    /// <summary>
    /// Turns a job input into a scalar field per quantity over the calculation grid. <see cref="JobRunner"/> owns
    /// threading, cancellation plumbing, timing and saving; the plugin chooses its engine in exactly one place,
    /// <see cref="JobRunner.DefaultEngine"/> (<see cref="LightingEngine"/>: <see cref="DirectIlluminanceEngine"/> for emergency and <see cref="RoomLightingEngine"/> for normal lighting).
    /// <para>
    /// Contract for a lighting engine (see <see cref="DirectIlluminanceEngine"/>):
    /// </para>
    /// <list type="bullet">
    /// <item><description>
    /// <b>Inputs.</b> Everything comes from <see cref="CalculationJobInput"/>: <c>Receivers</c> (grid points in
    /// project coordinates, metres, at the calculation height, each with its <c>RoomIndex</c>); <c>Sources</c>
    /// (<see cref="ComputeSource"/>: position, resolved facing, horizontal <c>RotationDeg</c>, level, group, and the
    /// type's <see cref="LuminaireTypeMapping"/> with its mounting and <c>PhotometricFilePath</c>); <c>Walls</c> and
    /// <c>Rooms</c> for obstruction; <c>Settings</c> for the grid values; <c>Mode</c> (emergency / normal) and
    /// <c>Zones</c> (escape routes, open areas) for what the area is calculated for; <c>ZonePoints</c> (the zones' own
    /// points, on the floor); <c>MaintenanceFactor</c>, which every value must be multiplied by (null = 1). Photometric files are read with
    /// <c>LightCalcs.Photometry.PhotometryLibrary</c> and looked up with <c>LightDistribution</c>; a source without usable
    /// photometry must be reported, never replaced by an assumed distribution.
    /// </description></item>
    /// <item><description>
    /// <b>Revit-free and thread-safe.</b> <see cref="Compute"/> runs on a thread-pool thread, must not touch the Revit
    /// API, WPF or the disk beyond reading the referenced photometric files, and must keep no state between calls
    /// (the harness and tests call it directly, possibly in parallel).
    /// </description></item>
    /// <item><description>
    /// <b>Output.</b> Return a <see cref="CalculationJobOutput"/> with <c>Quantities</c> containing
    /// <see cref="ResultQuantity.Illuminance"/> (lx), one <c>ReceiverResult</c> per receiver in receiver order
    /// (<c>ReceiverIndex</c> = the receiver's <c>Index</c>) with one value per quantity (NaN where a point has no
    /// value), (horizontal, or on the plane that a <c>ZonePointSet.Normal</c> faces) one <c>ZoneResult</c> per entry of <c>ZonePoints</c> with its <c>ZoneId</c> and illuminance <c>Values</c>
    /// in point order, <c>ValuesWithoutStrongest</c> and <c>Luminaires</c>, which the EN 1838 verdict needs (JobRunner fills the rest of it), <c>Rooms</c> passed through, <c>Engine</c> = <see cref="Id"/> and <c>Status</c> =
    /// <see cref="CalculationStatus"/>.Completed. Non-fatal problems (e.g. "luminaire type X has no photometric data")
    /// go in <c>Warnings</c>; the job is still completed. When it cannot calculate (missing photometry, bad input),
    /// return <c>Status</c> <see cref="CalculationStatus"/>.EngineUnavailable or Failed with <c>Error</c>, or throw:
    /// JobRunner then keeps no values.
    /// </description></item>
    /// <item><description>
    /// <b>What JobRunner enforces</b> (<see cref="JobRunner.Normalise"/>): a null output, a quantity that is not in
    /// <see cref="QuantityRegistry"/> (or is listed twice), a result count or order that does not match the receivers,
    /// or a result without exactly one value per quantity makes the job Failed with a message and no values. Infinite
    /// values become NaN, <c>ReceiverCount</c> is set and <c>Summaries</c> are recomputed centrally
    /// (<c>ComputeSummaries()</c>), so an engine need not fill them. A non-completed output keeps no values.
    /// </description></item>
    /// <item><description>
    /// <b>Cancellation and progress.</b> Check <c>token</c> regularly and throw <see cref="OperationCanceledException"/>
    /// (<c>token.ThrowIfCancellationRequested()</c>) when it is canceled; report progress 0…1 through
    /// <c>progress</c> (it may be null).
    /// </description></item>
    /// </list>
    /// </summary>
    public interface ICalculationEngine
    {
        /// <summary>Stable id written to <see cref="CalculationJobOutput.Engine"/>.</summary>
        string Id { get; }

        /// <summary>False when the engine cannot run (not implemented, missing data); see <see cref="UnavailableReason"/>.</summary>
        bool IsAvailable { get; }

        /// <summary>Why <see cref="IsAvailable"/> is false; null when it is available. Shown on the Run page.</summary>
        string UnavailableReason { get; }

        /// <summary>
        /// Calculate every quantity the engine produces at every receiver: fills Quantities and each result's Values
        /// (and Warnings when needed; JobRunner checks the output and recomputes the Summaries). Throws <see cref="OperationCanceledException"/> when <paramref name="token"/> is canceled.
        /// <paramref name="progress"/> (0…1) may be null.
        /// </summary>
        CalculationJobOutput Compute(CalculationJobInput input, CancellationToken token, IProgress<double> progress);
    }
}
