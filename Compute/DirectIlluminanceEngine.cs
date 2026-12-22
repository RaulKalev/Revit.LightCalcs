using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LightCalcs.Domain;
using LightCalcs.Photometry;

namespace LightCalcs.Compute
{
    /// <summary>
    /// Direct horizontal illuminance (lx) from the luminaires' photometric files: E = Σ I(C, γ) · cos θ / d², without
    /// reflected light, times the job's maintenance factor. This is what an emergency lighting calculation to EN 1838 asks for.
    /// <list type="bullet">
    /// <item><description>
    /// <b>Luminous opening.</b> A luminaire is split into small parts over its luminous opening, each with its share of
    /// the intensity. DIALux evo does the same; as one point, a 200 mm emergency luminaire reads 2 % too high directly
    /// below. The height of the opening (light from its sides) is not modelled.
    /// </description></item>
    /// <item><description>
    /// <b>Walls</b> are opaque planes on their line, from their base to their height (0 = up to the ceiling). Glazing
    /// and doors block too: their transmittance is not known, and blocking never gives too high a value. Openings don't.
    /// </description></item>
    /// <item><description>
    /// <b>Levels.</b> There are no slabs in the job, so a luminaire on another level than the point's floor is left out.
    /// </description></item>
    /// <item><description>
    /// <b>Flux.</b> The file's flux is used as it is. No maintenance factor and no emergency (battery) factor is applied.
    /// </description></item>
    /// </list>
    /// </summary>
    public sealed class DirectIlluminanceEngine : ICalculationEngine
    {
        public const string EngineId = "direct-illuminance";

        /// <summary>
        /// Largest part of a luminous opening relative to its distance. 0.01 is about 0.6°, well below the 5° steps of
        /// common photometric files, so the result no longer changes when the parts get smaller.
        /// </summary>
        const double PartToDistance = 0.01;

        /// <summary>Most parts along one side of an opening (reached only very close to a luminaire).</summary>
        const int MaxPartsPerSide = 40;

        /// <summary>A luminaire this close to a wall's face counts as mounted on it.</summary>
        const double OnWallToleranceM = 0.05;

        public string Id => EngineId;
        public bool IsAvailable => true;
        public string UnavailableReason => null;

        public CalculationJobOutput Compute(CalculationJobInput input, CancellationToken token, IProgress<double> progress)
        {
            var output = new CalculationJobOutput
            {
                JobId = input.JobId,
                ProjectKey = input.ProjectKey ?? "",
                AreaId = input.AreaId ?? "",
                AreaName = input.AreaName ?? "",
                Engine = EngineId,
                Timestamp = DateTime.UtcNow,
                SourceCount = input.Sources.Count,
                Rooms = input.Rooms,
                Quality = input.Quality
            };

            List<ComputeWall> walls = (input.Walls ?? new List<ComputeWall>()).Where(w => !w.IsOpening).ToList();
            List<Emitter> emitters = BuildEmitters(input, walls, output.Warnings, out string error);
            if (error != null)
            {
                output.Status = CalculationStatus.Failed;
                output.Error = error;
                return output;
            }
            if (walls.Any(w => w.Kind == WallKind.Glazing))
                output.Warnings.Add("glazing is calculated as opaque");

            // The grid's points, then those of each zone
            var zones = input.ZonePoints ?? new List<ZonePointSet>();
            int grid = input.Receivers.Count;
            List<ReceiverPoint> points = input.Receivers.Concat(zones.SelectMany(z => z.Points)).ToList();
            double factor = input.MaintenanceFactor ?? 1;
            var values = new double[points.Count];
            int[] leftOut = new int[emitters.Count], used = new int[emitters.Count];
            int done = 0, step = Math.Max(1, points.Count / 100);
            Parallel.For(0, points.Count, new ParallelOptions { CancellationToken = token }, i =>
            {
                double floor = FloorOf(input, points[i], i >= grid);
                double e = 0;
                for (int k = 0; k < emitters.Count; k++)
                {
                    if (emitters[k].IsOnOtherLevel(floor)) { Volatile.Write(ref leftOut[k], 1); continue; }
                    Volatile.Write(ref used[k], 1);
                    e += Illuminance(emitters[k], points[i].Position, walls);
                }
                values[i] = e * factor;
                int n = Interlocked.Increment(ref done);
                if (n % step == 0) progress?.Report((double)n / points.Count);
            });
            token.ThrowIfCancellationRequested();

            int others = leftOut.Sum();
            if (others > 0 && used.Sum() == 0)
            {
                output.Status = CalculationStatus.Failed;
                output.Error = "every luminaire is on another level than the calculation points. Select the boundary in a plan of the luminaires' level.";
                return output;
            }
            if (others > 0)
                output.Warnings.Add($"{others} luminaire{(others == 1 ? " is" : "s are")} on another level than calculation points and left out there");

            output.Status = CalculationStatus.Completed;
            output.Quantities = new List<ResultQuantity> { ResultQuantity.Illuminance };
            output.Results = input.Receivers.Select((p, i) => new ReceiverResult
            {
                ReceiverIndex = p.Index, Position = p.Position, RoomIndex = p.RoomIndex, Values = new[] { values[i] }
            }).ToList();
            output.ReceiverCount = output.Results.Count;
            int at = grid;
            foreach (ZonePointSet z in zones)
            {
                output.ZoneResults.Add(new ZoneResult { ZoneId = z.ZoneId, Values = values.Skip(at).Take(z.Points.Count).ToArray() });
                at += z.Points.Count;
            }
            progress?.Report(1.0);
            return output;
        }

        static double FloorOf(CalculationJobInput input, ReceiverPoint p, bool onFloor) =>
            input.Rooms != null && p.RoomIndex >= 0 && p.RoomIndex < input.Rooms.Count
                ? input.Rooms[p.RoomIndex].FloorElevationM
                : p.Position.Z - (onFloor ? 0 : input.Settings?.ReceiverHeightM ?? 0);

        // ------------------------------------------------------------------ luminaires

        /// <summary>A luminaire ready to calculate: its distribution, its axes in the model and its luminous opening.</summary>
        sealed class Emitter
        {
            public LightDistribution Light;
            public Vec3 Centre;
            /// <summary>Directions of γ = 0, of C0 and of C90.</summary>
            public Vec3 Axis, C0, C90;
            /// <summary>Size of the luminous opening along C0 and C90, metres.</summary>
            public double AlongC0, AlongC90;
            public bool Round;
            /// <summary>Moves the light in front of a wall it is mounted on, for the shadow test only.</summary>
            public Vec3 ShadowOffset;
            public double? LevelElevationM;

            public bool IsOnOtherLevel(double floor) =>
                LevelElevationM is double z && Math.Abs(z - floor) > RunPreflight.LevelToleranceM;
        }

        static List<Emitter> BuildEmitters(CalculationJobInput input, List<ComputeWall> walls, List<string> warnings, out string error)
        {
            error = null;
            var emitters = new List<Emitter>();
            var problems = new List<string>();
            var directed = new List<string>();
            var onWalls = new List<string>();
            var notes = new List<string>();
            foreach (IGrouping<string, ComputeSource> type in input.Sources.GroupBy(s => TypeName(s) + "\n" + s.Mapping?.PhotometricFilePath))
            {
                string name = TypeName(type.First());
                LoadedPhotometry photometry = PhotometryLibrary.Load(type.First().Mapping?.PhotometricFilePath);
                if (photometry.Problem != null) { problems.Add($"{name}: {photometry.Problem}"); continue; }

                PhotometricData data = photometry.Result.Data;
                bool turns = data.Symmetry != PhotometricSymmetry.Rotational;
                if (turns && type.Any(s => PlanAngle(s) == null))
                {
                    problems.Add($"{name}: its rotation in plan is not known. Refresh the luminaires from the model.");
                    continue;
                }
                if (turns && data.Symmetry != PhotometricSymmetry.AboutBothPlanes) directed.Add(name);
                if (type.First().Mapping.Mounting == MountingType.WallMounted) onWalls.Add(name);
                notes.AddRange(data.Warnings.Select(w => $"{name}: {w}"));
                emitters.AddRange(type.Select(s => BuildEmitter(s, data, photometry.Distribution, walls)));
            }
            if (problems.Count > 0) error = "Some luminaires have no usable photometry. " + string.Join(" ", problems);

            warnings.AddRange(notes);
            if (directed.Count > 0)
                warnings.Add("check the direction of the asymmetric light of " + string.Join(", ", directed));
            if (onWalls.Count > 0)
                warnings.Add("the photometric file's downward axis points away from the wall for " + string.Join(", ", onWalls));
            return emitters;
        }

        static string TypeName(ComputeSource s) =>
            !string.IsNullOrEmpty(s.TypeName) ? s.TypeName : !string.IsNullOrEmpty(s.Mapping?.TypeKey) ? s.Mapping.TypeKey : "Luminaire";

        /// <summary>The direction of the luminaire's front in plan, degrees; null when not known.</summary>
        static double? PlanAngle(ComputeSource s) =>
            s.Mapping?.Mounting == MountingType.WallMounted ? LuminaireAim.HorizontalAngleDeg(s.FacingDirection) : s.RotationDeg;

        static Emitter BuildEmitter(ComputeSource s, PhotometricData data, LightDistribution light, List<ComputeWall> walls)
        {
            // C0 of an EULUMDAT file is the family's right-hand side: with the front towards +Y, C0 is +X and the length
            // runs along Y, as DIALux evo places it. An IES file has C0 along the length, so it is a quarter turn further.
            double right = (PlanAngle(s) ?? 90) - 90;
            double turn = s.Mapping.PhotometryTurnDeg + (data.C0Orientation == C0PlaneOrientation.AlongLength ? 90 : 0);
            Vec3 axis = s.FacingDirection.Normalized();
            Vec3 u = Horizontal(right), v = Vec3.Cross(u, axis);
            double cos = Math.Cos(turn * Math.PI / 180), sin = Math.Sin(turn * Math.PI / 180);
            var e = new Emitter
            {
                Light = light,
                Centre = s.Position,
                Axis = axis,
                C0 = u * cos + v * sin,
                C90 = v * cos - u * sin,
                Round = data.LuminousShape == LuminousShape.Circular || data.LuminousShape == LuminousShape.Elliptical,
                LevelElevationM = string.IsNullOrEmpty(s.LevelName) ? (double?)null : s.LevelElevationM
            };
            bool lengthAlongC0 = data.C0Orientation == C0PlaneOrientation.AlongLength;
            if (data.C0Orientation != C0PlaneOrientation.Unknown && data.LuminousShape != LuminousShape.Unknown)
            {
                e.AlongC0 = lengthAlongC0 ? data.LuminousLengthM : data.LuminousWidthM;
                e.AlongC90 = lengthAlongC0 ? data.LuminousWidthM : data.LuminousLengthM;
            }

            // Mounted on a wall, the insertion point may lie on or just behind the wall's line
            if (s.Mapping.Mounting == MountingType.WallMounted)
            {
                double push = 0;
                foreach (ComputeWall w in walls)
                {
                    Vec2 line = w.End - w.Start;
                    double len = line.Length;
                    if (len < 1e-9) continue;
                    var p = new Vec2(s.Position.X - w.Start.X, s.Position.Y - w.Start.Y);
                    double t = Vec2.Dot(p, line) / len;
                    if (t < 0 || t > len) continue;
                    double facing = Vec2.Cross(line, new Vec2(axis.X, axis.Y)) / len;      // how squarely it faces away
                    if (Math.Abs(facing) < 0.1) continue;
                    double inFront = Vec2.Cross(line, p) / len * Math.Sign(facing);
                    if (inFront < 0.001 && inFront > -(w.HalfThicknessM + OnWallToleranceM))
                        push = Math.Max(push, (0.001 - inFront) / Math.Abs(facing));
                }
                e.ShadowOffset = axis * push;
            }
            return e;
        }

        static Vec3 Horizontal(double deg) => new Vec3(Math.Cos(deg * Math.PI / 180), Math.Sin(deg * Math.PI / 180), 0);

        // ------------------------------------------------------------------ one luminaire, one point

        static double Illuminance(Emitter m, Vec3 point, List<ComputeWall> walls)
        {
            double distance = Vec3.Distance(m.Centre, point);
            int na = Parts(m.AlongC0, distance), nb = Parts(m.AlongC90, distance);
            double sum = 0;
            int parts = 0;
            for (int i = 0; i < na; i++)
            {
                double a = (i + 0.5) / na - 0.5;
                for (int j = 0; j < nb; j++)
                {
                    double b = (j + 0.5) / nb - 0.5;
                    if (m.Round && a * a + b * b > 0.25) continue;
                    parts++;
                    Vec3 p = m.Centre + m.C0 * (a * m.AlongC0) + m.C90 * (b * m.AlongC90);
                    double height = p.Z - point.Z;
                    if (height <= 0) continue;                              // light from below does not reach an upward surface
                    Vec3 ray = point - p;
                    double d2 = ray.LengthSquared, d = Math.Sqrt(d2);
                    double gamma = Math.Acos(Math.Max(-1, Math.Min(1, Vec3.Dot(ray, m.Axis) / d))) * 180 / Math.PI;
                    double c = Math.Atan2(Vec3.Dot(ray, m.C90), Vec3.Dot(ray, m.C0)) * 180 / Math.PI;
                    double cd = m.Light.IntensityAt(c, gamma);
                    if (cd <= 0 || IsBlocked(p + m.ShadowOffset, point, walls)) continue;
                    sum += cd * height / (d2 * d);                          // cos θ = height / d
                }
            }
            return parts == 0 ? 0 : sum / parts;
        }

        static int Parts(double size, double distance)
        {
            if (size <= 0) return 1;
            double n = Math.Ceiling(size / Math.Max(distance * PartToDistance, 1e-6));
            return (int)Math.Min(MaxPartsPerSide, Math.Max(1, n));
        }

        /// <summary>Whether a wall stands between the light and the point. Touching a wall at the point itself does not count.</summary>
        static bool IsBlocked(Vec3 light, Vec3 point, List<ComputeWall> walls)
        {
            double rx = point.X - light.X, ry = point.Y - light.Y;
            foreach (ComputeWall w in walls)
            {
                double wx = w.End.X - w.Start.X, wy = w.End.Y - w.Start.Y;
                double cross = rx * wy - ry * wx;
                if (Math.Abs(cross) < 1e-12) continue;                      // parallel, or straight down
                double sx = w.Start.X - light.X, sy = w.Start.Y - light.Y;
                double t = (sx * wy - sy * wx) / cross;                     // along the ray
                if (t <= 1e-9 || t >= 1 - 1e-6) continue;
                double s = (sx * ry - sy * rx) / cross;                     // along the wall
                if (s < 0 || s > 1) continue;
                double z = light.Z + (point.Z - light.Z) * t;
                if (z < w.BaseElevationM - 0.01) continue;
                if (w.HeightM > 0 && z > w.BaseElevationM + w.HeightM) continue;
                return true;
            }
            return false;
        }
    }
}
