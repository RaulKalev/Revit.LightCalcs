using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LightCalcs.Domain;

namespace LightCalcs.Compute
{
    /// <summary>
    /// Lighting of an outdoor area (EN 12464-2): horizontal illuminance on the ground, the glare rating RG and the share of the
    /// light that goes upwards.
    /// <list type="bullet">
    /// <item><description>
    /// <b>Direct light</b> is that of <see cref="DirectIlluminanceEngine"/>, times the job's maintenance factor. Every luminaire
    /// counts at every point, whatever level it is on in the model. Light that facades and the ground reflect is not counted,
    /// so the real values are a little higher.
    /// </description></item>
    /// <item><description>
    /// <b>RG</b> at each grid point's place, at eye height, looking 2° below the horizontal in eight directions, the first along
    /// the area's longest side: the highest counts. It is for new luminaires, without the maintenance factor. The veiling light
    /// of the surroundings comes from the area's average illuminance and the ground's reflectance.
    /// </description></item>
    /// <item><description>
    /// <b>Task areas</b> and the 2 m around them get points of their own.
    /// </description></item>
    /// <item><description>
    /// <b>Not modelled:</b> slopes of the ground, trees and vehicles, reflected light, and light on neighbouring properties.
    /// </description></item>
    /// </list>
    /// </summary>
    public sealed class ExteriorLightingEngine : ICalculationEngine
    {
        public const string EngineId = "exterior-lighting";

        /// <summary>Viewing directions at each point, evenly around it.</summary>
        internal const int Views = 8;

        public string Id => EngineId;
        public bool IsAvailable => true;
        public string UnavailableReason => null;

        public CalculationJobOutput Compute(CalculationJobInput input, CancellationToken token, IProgress<double> progress)
        {
            ExteriorLighting exterior = input.Exterior ?? new ExteriorLighting();
            List<RoomPolygon> grounds = input.Rooms ?? new List<RoomPolygon>();
            List<ComputeWall> walls = (input.Walls ?? new List<ComputeWall>()).Where(w => !w.IsOpening).ToList();

            // There are no storeys outdoors: a luminaire on a facade belongs to an upper level and still lights the ground
            CalculationJobInput direct = WithoutLevels(input);
            direct.ZonePoints = new List<ZonePointSet>();
            CalculationJobOutput output = new DirectIlluminanceEngine().Compute(direct, token, RoomLightingEngine.Part(progress, 0, 0.6));
            output.Engine = EngineId;
            if (output.Status != CalculationStatus.Completed) return output;

            List<DirectIlluminanceEngine.Emitter> emitters = DirectIlluminanceEngine.BuildEmitters(direct, walls, new List<string>(), out _);
            double factor = input.MaintenanceFactor ?? 1;

            // The surroundings' veiling light, as new, one value for each area
            var veil = new Dictionary<int, double>();
            foreach (var area in output.Results.GroupBy(r => r.RoomIndex))
                veil[area.Key] = OutdoorGlareRating.Environment(area.Average(r => r.Values[0]) / factor, exterior.GroundReflectance);
            Vec2[] along = grounds.Select(RoomRadiosity.LongestEdge).ToArray();
            int done = 0, step = Math.Max(1, input.Receivers.Count / 50);
            Parallel.For(0, input.Receivers.Count, new ParallelOptions { CancellationToken = token }, i =>
            {
                ReceiverPoint r = input.Receivers[i];
                bool known = r.RoomIndex >= 0 && r.RoomIndex < grounds.Count;
                double floor = known ? grounds[r.RoomIndex].FloorElevationM : r.Position.Z - (input.Settings?.ReceiverHeightM ?? 0);
                var eye = new Vec3(r.Position.X, r.Position.Y, floor + exterior.EyeHeightM);
                output.Results[i].Values = new[] { output.Results[i].Values[0], HighestGlare(emitters, walls, eye, known ? along[r.RoomIndex] : new Vec2(1, 0), veil[r.RoomIndex]) };
                int n = Interlocked.Increment(ref done);
                if (n % step == 0) progress?.Report(0.6 + 0.35 * n / input.Receivers.Count);
            });
            output.Quantities = new List<ResultQuantity> { ResultQuantity.Illuminance, ResultQuantity.OutdoorGlare };
            output.TaskAreas = TaskAreas(input, exterior, emitters, walls, factor, token);
            output.UpwardShare = UpwardShare(emitters);
            progress?.Report(1);
            return output;
        }

        /// <summary>The job with luminaires that light every level.</summary>
        internal static CalculationJobInput WithoutLevels(CalculationJobInput input)
        {
            CalculationJobInput copy = input.Copy();
            copy.Sources = input.Sources.Select(s => { ComputeSource c = s.Copy(); c.LevelName = ""; return c; }).ToList();
            return copy;
        }

        /// <summary>The highest RG of the viewing directions at an eye.</summary>
        internal static double HighestGlare(List<DirectIlluminanceEngine.Emitter> emitters, List<ComputeWall> walls, Vec3 eye, Vec2 along, double environment)
        {
            Vec3[] views = Enumerable.Range(0, Views).Select(k => OutdoorGlareRating.View(along, k * 360.0 / Views)).ToArray();
            var veil = new double[Views];
            foreach (DirectIlluminanceEngine.Emitter m in emitters)
                foreach (Vec3 part in m.Parts(Vec3.Distance(m.Centre, eye), RoomLightingEngine.CoarsePart, out double share))
                {
                    Vec3 ray = eye - part;
                    double d2 = ray.LengthSquared, d = Math.Sqrt(d2);
                    if (d < 1e-6) continue;
                    double cd = DirectIlluminanceEngine.IntensityTowards(m, ray * (1 / d));
                    if (cd <= 0 || DirectIlluminanceEngine.IsBlocked(part + m.ShadowOffset, eye, walls)) continue;
                    for (int k = 0; k < Views; k++) veil[k] += OutdoorGlareRating.Veiling(share * cd / d2, Vec3.Dot(ray, views[k]) / -d);
                }
            if (environment <= 0 && veil.Any(v => v > 0)) return double.NaN;     // in the dark RG has no value
            return veil.Max(v => OutdoorGlareRating.Rg(v, environment));
        }

        static List<TaskAreaResult> TaskAreas(CalculationJobInput input, ExteriorLighting exterior, List<DirectIlluminanceEngine.Emitter> emitters,
            List<ComputeWall> walls, double factor, CancellationToken token)
        {
            var list = new List<TaskAreaResult>();
            List<StairShade> shades = RoomLightingEngine.Shades(exterior.TaskAreas);
            foreach (TaskArea area in exterior.TaskAreas)
            {
                TaskAreaPoints points = TaskAreaGeometry.Points(area, exterior.TaskAreas, input.Rooms, ExteriorLighting.SurroundingM, ExteriorLighting.TaskSpacingM);
                if (points.Task.Count == 0) continue;
                bool stairs = area.Kind == TaskAreaKind.Stairs;
                double height = stairs ? 0 : area.HeightM ?? input.Settings?.ReceiverHeightM ?? 0, z = input.Rooms[points.RoomIndex].FloorElevationM + height;
                Vec2[] plan = points.Task.Concat(points.Surrounding).ToArray();
                var lux = new double[plan.Length];
                Parallel.For(0, plan.Length, new ParallelOptions { CancellationToken = token }, i =>
                {
                    double e = 0;
                    foreach (DirectIlluminanceEngine.Emitter m in emitters) e += stairs
                        ? DirectIlluminanceEngine.Illuminance(m, new Vec3(plan[i].X, plan[i].Y, points.Elevations[i]), Vec3.UnitZ, walls, stairs: shades)
                        : DirectIlluminanceEngine.Illuminance(m, new Vec3(plan[i].X, plan[i].Y, z), Vec3.UnitZ, walls);
                    lux[i] = e * factor;
                });
                double[] task = lux.Take(points.Task.Count).ToArray();
                list.Add(new TaskAreaResult
                {
                    TaskAreaId = area.Id, RoomIndex = points.RoomIndex, HeightM = height, PointCount = task.Length, SurroundingPointCount = points.Surrounding.Count,
                    Task = LightLevel.Of(task), Surrounding = LightLevel.Of(lux.Skip(task.Length).ToArray()), LowestAt = plan[Array.IndexOf(task, task.Min())]
                });
            }
            return list;
        }

        /// <summary>
        /// Share of the luminaires' light above the horizontal as they are mounted (RUL of EN 12464-2), from their light
        /// distributions; null without light. Luminaires of one type at the same tilt are worked out once.
        /// </summary>
        internal static double? UpwardShare(List<DirectIlluminanceEngine.Emitter> emitters)
        {
            double up = 0, all = 0;
            foreach (var same in emitters.GroupBy(m => (m.Light, Math.Round(m.Axis.Z, 6), Math.Round(m.C0.Z, 6), Math.Round(m.C90.Z, 6), m.Dimming)))
            {
                (double above, double total) = Flux(same.First());
                up += above * same.Count();
                all += total * same.Count();
            }
            return all > 0 ? up / all : (double?)null;
        }

        /// <summary>
        /// The light (lm) above the horizontal and in all directions, in steps of 1° about the luminaire's axis. A step that the
        /// horizontal cuts counts by how much of it is above.
        /// </summary>
        static (double Up, double All) Flux(DirectIlluminanceEngine.Emitter m)
        {
            const int steps = 180;
            const double rad = Math.PI / 180;
            double up = 0, all = 0;
            for (int g = 0; g < steps; g++)
            {
                double gamma = g + 0.5, ring = Math.Cos(g * rad) - Math.Cos((g + 1) * rad), sin = Math.Sin(gamma * rad), cos = Math.Cos(gamma * rad);
                for (int c = 0; c < 2 * steps; c++)
                {
                    double angle = c + 0.5, lm = m.Light.IntensityAt(angle, gamma) * m.Dimming * ring * rad;
                    if (lm <= 0) continue;
                    all += lm;
                    double z = m.Axis.Z * cos + (m.C0.Z * Math.Cos(angle * rad) + m.C90.Z * Math.Sin(angle * rad)) * sin;
                    double degrees = Math.Asin(Math.Max(-1, Math.Min(1, z))) / rad;
                    up += lm * Math.Max(0, Math.Min(1, degrees + 0.5));
                }
            }
            return (up, all);
        }
    }

    /// <summary>
    /// Glare rating of outdoor lighting (CIE 112, EN 12464-2): RG = 27 + 24 log10(Lvl / Lve^0.9), from the veiling luminance of the
    /// luminaires and that of the surroundings.
    /// </summary>
    internal static class OutdoorGlareRating
    {
        /// <summary>At 10 glare is not noticed, and a lower number means nothing: it is given as 10.</summary>
        public const double Lowest = 10;

        /// <summary>How far the observer looks below the horizontal, degrees.</summary>
        public const double DownDeg = 2;

        /// <summary>
        /// The formula of the veiling luminance holds from this angle between the line of sight and the light on. A light closer
        /// to the line of sight counts as if it were this far, instead of infinitely bright.
        /// </summary>
        public const double LeastAngleDeg = 1.5;

        /// <summary>The line of sight (unit vector) turned <paramref name="deg"/> counter-clockwise from <paramref name="along"/>.</summary>
        public static Vec3 View(Vec2 along, double deg)
        {
            double a = Math.Atan2(along.Y, along.X) + deg * Math.PI / 180, down = DownDeg * Math.PI / 180;
            return new Vec3(Math.Cos(a) * Math.Cos(down), Math.Sin(a) * Math.Cos(down), -Math.Sin(down));
        }

        /// <summary>Veiling luminance (cd/m²) of a light: the illuminance it gives at the eye when faced (lx) and the cosine of its angle to the line of sight.</summary>
        public static double Veiling(double facedLx, double cos)
        {
            if (cos <= 0) return 0;                                         // beside or behind the observer
            double angle = Math.Max(LeastAngleDeg, Math.Acos(Math.Min(1, cos)) * 180 / Math.PI);
            return 10 * facedLx * cos / (angle * angle);
        }

        /// <summary>Equivalent veiling luminance of the surroundings, cd/m².</summary>
        public static double Environment(double averageLx, double reflectance) => 0.035 * reflectance * averageLx / Math.PI;

        public static double Rg(double veil, double environment) =>
            veil <= 0 ? Lowest : environment <= 0 ? double.NaN : Math.Max(Lowest, 27 + 24 * Math.Log10(veil / Math.Pow(environment, 0.9)));
    }
}
