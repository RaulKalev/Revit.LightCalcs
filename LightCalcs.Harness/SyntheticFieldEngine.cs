using System;
using System.Collections.Generic;
using System.Threading;
using LightCalcs.Compute;
using LightCalcs.Domain;

namespace LightCalcs.Harness
{
    /// <summary>The closed-form field a <see cref="SyntheticFieldEngine"/> writes.</summary>
    public enum SyntheticField
    {
        /// <summary>A linear gradient across the plan plus two Gaussian bumps: smooth, with distinct extremes.</summary>
        GradientWithBumps,
        /// <summary>The same value everywhere: exercises the flat-range widening of the colour range.</summary>
        Constant,
        /// <summary>The gradient with every seventh point left without a value (NaN), as an engine may leave gaps.</summary>
        GradientWithGaps
    }

    /// <summary>
    /// HARNESS ONLY: an <see cref="ICalculationEngine"/> that writes a made-up, closed-form field of
    /// <see cref="ResultQuantity.SyntheticTest"/> at every grid point, so the reusable pipeline (job building, viewer,
    /// Revit strips, legends, contours, report) can be checked without a lighting engine. The values mean nothing;
    /// every image and report made from them says so. Never compiled into the plugin.
    /// </summary>
    public sealed class SyntheticFieldEngine : ICalculationEngine
    {
        public const string EngineId = "synthetic-test";

        public const double ConstantValue = 42.0;

        readonly SyntheticField _field;

        public SyntheticFieldEngine(SyntheticField field = SyntheticField.GradientWithBumps) { _field = field; }

        public string Id => EngineId;
        public bool IsAvailable => true;
        public string UnavailableReason => null;

        /// <summary>The field's value at (x, y), relative to the plan's lower-left corner (x0, y0).</summary>
        public static double Value(SyntheticField field, double x, double y, double x0, double y0)
        {
            if (field == SyntheticField.Constant) return ConstantValue;
            double u = x - x0, v = y - y0;
            double bump1 = 30 * Math.Exp(-((u - 3) * (u - 3) + (v - 3) * (v - 3)) / 4.0);
            double bump2 = 18 * Math.Exp(-((u - 12) * (u - 12) + (v - 5) * (v - 5)) / 6.0);
            return 10 + 2.0 * u + 1.0 * v + bump1 + bump2;
        }

        public CalculationJobOutput Compute(CalculationJobInput input, CancellationToken token, IProgress<double> progress)
        {
            double x0 = double.MaxValue, y0 = double.MaxValue;
            foreach (ReceiverPoint p in input.Receivers)
            {
                x0 = Math.Min(x0, p.Position.X);
                y0 = Math.Min(y0, p.Position.Y);
            }

            var results = new List<ReceiverResult>(input.Receivers.Count);
            for (int i = 0; i < input.Receivers.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                ReceiverPoint p = input.Receivers[i];
                double v = _field == SyntheticField.GradientWithGaps && i % 7 == 3
                    ? double.NaN
                    : Value(_field, p.Position.X, p.Position.Y, x0, y0);
                results.Add(new ReceiverResult
                {
                    ReceiverIndex = p.Index,
                    Position = p.Position,
                    RoomIndex = p.RoomIndex,
                    Values = new[] { v }
                });
            }
            progress?.Report(1.0);

            var output = new CalculationJobOutput
            {
                JobId = input.JobId,
                ProjectKey = input.ProjectKey ?? "",
                AreaId = input.AreaId ?? "",
                AreaName = input.AreaName ?? "",
                Engine = EngineId,
                Status = CalculationStatus.Completed,
                Timestamp = new DateTime(2026, 1, 15, 9, 0, 0, DateTimeKind.Utc),
                SourceCount = input.Sources.Count,
                ReceiverCount = results.Count,
                Quantities = new List<ResultQuantity> { ResultQuantity.SyntheticTest },
                Results = results,
                Rooms = input.Rooms,
                Quality = input.Quality
            };
            output.ComputeSummaries();
            return output;
        }
    }
}
