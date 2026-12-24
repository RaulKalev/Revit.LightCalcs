using System.Collections.Generic;

namespace LightCalcs.Domain
{
    /// <summary>A luminaire that lights a zone, with what the glare rule needs.</summary>
    public class ZoneLuminaire
    {
        public int ElementId { get; set; }
        public string TypeName { get; set; } = "";
        public Vec3 Position { get; set; }

        /// <summary>Height of the light above the zone's floor, metres.</summary>
        public double HeightM { get; set; }

        /// <summary>
        /// Highest intensity between 60° and 90° from the vertical in any direction in plan, cd. Without the maintenance
        /// factor: a new luminaire glares most. For a stair, the highest in any direction at all (EN 1838, 5.1.3).
        /// </summary>
        public double MaxIntensityCd { get; set; }
    }

    /// <summary>
    /// The calculated illuminance of one zone. An engine fills <see cref="ZoneId"/>, <see cref="Values"/>,
    /// <see cref="ValuesWithoutStrongest"/> and <see cref="Luminaires"/>; <c>JobRunner.Normalise</c> fills the rest from the job.
    /// </summary>
    public class ZoneResult
    {
        public string ZoneId { get; set; } = "";

        /// <summary>Illuminance (lx) on the floor, on the working surface of a high-risk task area or on the vertical surface of equipment, at the points of the zone's <see cref="ZonePointSet"/>, in its order.</summary>
        public double[] Values { get; set; } = new double[0];

        /// <summary>
        /// What is left at each point (lx) when the luminaire that gives it the most light fails; null in results of an older version.
        /// </summary>
        public double[] ValuesWithoutStrongest { get; set; }

        /// <summary>The luminaires that light any point of the zone; null in results of an older version.</summary>
        public List<ZoneLuminaire> Luminaires { get; set; }

        /// <summary>Below this a point counts as dark, lx: it is the smallest value the plugin shows.</summary>
        public const double DarkLx = 0.01;

        /// <summary>Lowest of <see cref="ValuesWithoutStrongest"/>; NaN without them.</summary>
        public double MinWithoutStrongest { get; set; } = double.NaN;

        /// <summary>The points of an escape route that are dark when their strongest luminaire fails. Empty for areas.</summary>
        public List<Vec2> DarkWithoutStrongest { get; set; } = new List<Vec2>();

        public string Name { get; set; } = "";
        public ZoneKind Kind { get; set; }

        /// <summary>Width of an escape route, metres; 0 for areas.</summary>
        public double WidthM { get; set; }

        /// <summary>Height of equipment, a calculation surface or a high-risk task area's working surface above the floor, metres; 0 for the others.</summary>
        public double HeightM { get; set; }

        /// <summary>What the task of a high-risk area needs in normal lighting, lx; null when it was not entered, and for the others.</summary>
        public double? TaskLx { get; set; }

        /// <summary>
        /// For a place or equipment: the nearest luminaire that lights it and how far it is in plan, metres. Null and NaN
        /// when nothing lights it.
        /// </summary>
        public ZoneLuminaire Nearest { get; set; }
        public double NearestM { get; set; } = double.NaN;

        /// <summary>Whether it is one point: a place or equipment.</summary>
        public static bool IsPoint(ZoneKind kind) => kind == ZoneKind.Place || kind == ZoneKind.Equipment;

        /// <summary>Whether EN 1838 has a rule for it as an area: everything but the points and calculation surfaces.</summary>
        public static bool IsJudgedArea(ZoneKind kind) => !IsPoint(kind) && kind != ZoneKind.General;

        /// <summary>Whether it is judged as an escape route: a route or a stair on one.</summary>
        public static bool IsRoute(ZoneKind kind) => kind == ZoneKind.EscapeRoute || kind == ZoneKind.Stairs;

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
            !IsRoute(Kind) || double.IsNaN(CentreLineMin) || double.IsNaN(CentreLineMax) ? Summary.MaxToMinRatio()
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
            HeightM = zone.Kind == ZoneKind.Equipment ? zone.HeightM : zone.Kind == ZoneKind.HighRiskTaskArea || zone.Kind == ZoneKind.General ? zone.TaskHeightM ?? 0 : 0;
            TaskLx = zone.Kind == ZoneKind.HighRiskTaskArea ? zone.TaskLx : null;
            OutsideCount = set.OutsideCount;
            Nearest = null;
            NearestM = double.NaN;
            if (IsPoint(Kind) && Luminaires != null && set.Points.Count == 1)
                foreach (ZoneLuminaire l in Luminaires)
                {
                    double d = Vec2.Distance(new Vec2(l.Position.X, l.Position.Y), new Vec2(set.Points[0].Position.X, set.Points[0].Position.Y));
                    if (Nearest == null || d < NearestM) { Nearest = l; NearestM = d; }
                }
            for (int i = 0; i < Values.Length; i++) if (double.IsInfinity(Values[i])) Values[i] = double.NaN;
            Summary = FieldSummary.Of(ResultQuantity.Illuminance, Values);
            MissingCount = Values.Length - Summary.Count;
            for (int i = 0; i < Values.Length; i++) if (Values[i] == Summary.Min) { MinAt = set.Points[i].Position; break; }
            var line = new List<double>();
            foreach (int i in set.CentreLine) line.Add(Values[i]);
            FieldSummary centre = FieldSummary.Of(ResultQuantity.Illuminance, line);
            CentreLineMin = centre.Min;
            CentreLineMax = centre.Max;

            DarkWithoutStrongest = new List<Vec2>();
            if (ValuesWithoutStrongest == null) return;
            MinWithoutStrongest = FieldSummary.Of(ResultQuantity.Illuminance, ValuesWithoutStrongest).Min;
            for (int i = 0; IsRoute(zone.Kind) && i < Values.Length; i++)
                if (ValuesWithoutStrongest[i] < DarkLx) DarkWithoutStrongest.Add(new Vec2(set.Points[i].Position.X, set.Points[i].Position.Y));
        }
    }
}
