using System.Collections.Generic;

namespace LightCalcs.Domain
{
    /// <summary>
    /// The calculated illuminance of one zone. An engine fills <see cref="ZoneId"/> and <see cref="Values"/>;
    /// <c>JobRunner.Normalise</c> fills the rest from the job.
    /// </summary>
    public class ZoneResult
    {
        public string ZoneId { get; set; } = "";

        /// <summary>Illuminance (lx) at the points of the zone's <see cref="ZonePointSet"/>, in its order.</summary>
        public double[] Values { get; set; } = new double[0];

        public string Name { get; set; } = "";
        public ZoneKind Kind { get; set; }

        /// <summary>Width of an escape route, metres; 0 for areas.</summary>
        public double WidthM { get; set; }

        /// <summary>Lowest, average and highest value over the evaluated part.</summary>
        public FieldSummary Summary { get; set; } = new FieldSummary();

        /// <summary>Lowest and highest value on an escape route's centre line, lx; NaN for areas.</summary>
        public double CentreLineMin { get; set; } = double.NaN;
        public double CentreLineMax { get; set; } = double.NaN;

        /// <summary>
        /// Highest : lowest value, along the centre line of an escape route and over the whole evaluated part of an area.
        /// A route without centre line values (a result of an older version, or a line under a column) falls back to
        /// its evaluated part, where the ratio is never smaller.
        /// </summary>
        public double MaxToMinRatio() =>
            Kind != ZoneKind.EscapeRoute || double.IsNaN(CentreLineMin) || double.IsNaN(CentreLineMax) ? Summary.MaxToMinRatio()
                : CentreLineMin > 0 ? CentreLineMax / CentreLineMin : double.PositiveInfinity;

        /// <summary>Where the lowest value is.</summary>
        public Vec3 MinAt { get; set; }

        /// <summary>Points without a value, and points outside the area's boundary.</summary>
        public int MissingCount { get; set; }
        public int OutsideCount { get; set; }

        /// <summary>Fills everything but the values from the zone and its points.</summary>
        public void Complete(CalculationZone zone, ZonePointSet set)
        {
            Name = zone.Name;
            Kind = zone.Kind;
            WidthM = zone.Kind == ZoneKind.EscapeRoute ? zone.WidthM : 0;
            OutsideCount = set.OutsideCount;
            for (int i = 0; i < Values.Length; i++) if (double.IsInfinity(Values[i])) Values[i] = double.NaN;
            Summary = FieldSummary.Of(ResultQuantity.Illuminance, Values);
            MissingCount = Values.Length - Summary.Count;
            for (int i = 0; i < Values.Length; i++) if (Values[i] == Summary.Min) { MinAt = set.Points[i].Position; break; }
            var line = new List<double>();
            foreach (int i in set.CentreLine) line.Add(Values[i]);
            FieldSummary centre = FieldSummary.Of(ResultQuantity.Illuminance, line);
            CentreLineMin = centre.Min;
            CentreLineMax = centre.Max;
        }
    }
}
