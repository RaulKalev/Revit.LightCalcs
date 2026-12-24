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
    /// Direct illuminance (lx), horizontal or on the vertical surface of equipment, from the luminaires' photometric files: E = Σ I(C, γ) · cos θ / d², without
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
    /// <b>Levels.</b> There are no slabs in the job, so a luminaire on another level than the point's floor is left out, unless it hangs over the stair the point is on.
    /// </description></item>
    /// <item><description>
    /// <b>Stairs</b> among the zones keep the light off everything under them (<see cref="StairShade"/>).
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
            var rest = new double[points.Count];                            // without the point's strongest luminaire
            int[] zoneOf = Enumerable.Repeat(-1, grid).Concat(zones.SelectMany((z, i) => Enumerable.Repeat(i, z.Points.Count))).ToArray();
            // Equipment hangs on a wall: its point may lie on or just behind the wall's line
            Vec3?[] normals = zoneOf.Select(z => z < 0 ? null : zones[z].Normal).ToArray();
            Vec3[] at = points.Select((p, i) => normals[i] is Vec3 n ? p.Position + n * BehindWall(p.Position, n, walls) : p.Position).ToArray();
            var lights = zones.Select(z => new int[emitters.Count]).ToList();
            // Stairs keep the light off what is under them, and luminaires over a stair light it from the level it leads to
            List<StairTread>[] stairs = zones.Select(z => input.Zones?.FirstOrDefault(x => x.Id == z.ZoneId && x.Kind == ZoneKind.Stairs)?.Treads).ToArray();
            List<StairShade> shades = stairs.Any(s => s != null) ? StairShade.Of(stairs.Where(s => s != null).SelectMany(s => s)) : null;
            bool[][] over = stairs.Select(s => s == null ? null : emitters.Select(m => m.LightsStairs(s)).ToArray()).ToArray();
            // Nobody walks on the floor inside a stair: there the floor's points are on the step above them
            int[] stairAt = Enumerable.Repeat(-1, points.Count).ToArray();
            for (int i = 0; shades != null && i < points.Count; i++)
            {
                if (zoneOf[i] >= 0 && !IsOnFloor(input.Zones?.FirstOrDefault(x => x.Id == zones[zoneOf[i]].ZoneId))) continue;
                double floor = FloorOf(input, points[i], i >= grid);
                for (int s = 0; s < stairs.Length; s++)
                    if (stairs[s] != null && StairGeometry.StepOver(stairs[s], new Vec2(at[i].X, at[i].Y), floor) is double z && z > at[i].Z)
                    {
                        at[i] = new Vec3(at[i].X, at[i].Y, z);
                        stairAt[i] = s;
                    }
            }
            int[] leftOut = new int[emitters.Count], used = new int[emitters.Count];
            int done = 0, step = Math.Max(1, points.Count / 100);
            Parallel.For(0, points.Count, new ParallelOptions { CancellationToken = token }, i =>
            {
                RoomPolygon room = RoomOf(input, points[i]) ?? new RoomPolygon { FloorElevationM = FloorOf(input, points[i], i >= grid) };
                double e = 0, strongest = 0, others = 0;
                for (int k = 0; k < emitters.Count; k++)
                {
                    if (emitters[k].IsOnOtherLevel(room) && !(zoneOf[i] >= 0 && over[zoneOf[i]]?[k] == true) && !(stairAt[i] >= 0 && over[stairAt[i]][k])) { Volatile.Write(ref leftOut[k], 1); continue; }
                    Volatile.Write(ref used[k], 1);
                    double one = Illuminance(emitters[k], at[i], normals[i] ?? Vec3.UnitZ, walls, PartToDistance, shades);
                    e += one;
                    others += Math.Min(one, strongest);                     // summed apart, so nothing is left of a single luminaire
                    strongest = Math.Max(strongest, one);
                    if (one > 0 && zoneOf[i] >= 0) Volatile.Write(ref lights[zoneOf[i]][k], 1);
                }
                values[i] = e * factor;
                rest[i] = others * factor;
                int n = Interlocked.Increment(ref done);
                if (n % step == 0) progress?.Report((double)n / points.Count);
            });
            token.ThrowIfCancellationRequested();

            int elsewhere = leftOut.Sum();
            if (elsewhere > 0 && used.Sum() == 0)
            {
                output.Status = CalculationStatus.Failed;
                output.Error = "every luminaire is on another level than the calculation points. Refresh the boundary, or select it in a plan of the luminaires' level.";
                return output;
            }
            if (elsewhere > 0)
                output.Warnings.Add($"{elsewhere} luminaire{(elsewhere == 1 ? " is" : "s are")} on another level than calculation points and left out there");

            output.Status = CalculationStatus.Completed;
            output.Quantities = new List<ResultQuantity> { ResultQuantity.Illuminance };
            output.Results = input.Receivers.Select((p, i) => new ReceiverResult
            {
                ReceiverIndex = p.Index, Position = p.Position, RoomIndex = p.RoomIndex, Values = new[] { values[i] }
            }).ToList();
            output.ReceiverCount = output.Results.Count;
            int first = grid;
            var glare = new Dictionary<(Emitter, bool), double>();
            for (int zone = 0; zone < zones.Count; zone++)
            {
                ZonePointSet z = zones[zone];
                var result = new ZoneResult
                {
                    ZoneId = z.ZoneId,
                    Values = values.Skip(first).Take(z.Points.Count).ToArray(),
                    ValuesWithoutStrongest = rest.Skip(first).Take(z.Points.Count).ToArray(),
                    Luminaires = new List<ZoneLuminaire>()
                };
                for (int k = 0; k < emitters.Count; k++)
                {
                    if (lights[zone][k] == 0) continue;
                    token.ThrowIfCancellationRequested();
                    Emitter m = emitters[k];
                    bool steps = stairs[zone] != null;
                    if (!glare.TryGetValue((m, steps), out double cd)) glare[(m, steps)] = cd = steps ? GlareIntensity(m, 0, 180) : GlareIntensity(m);
                    result.Luminaires.Add(new ZoneLuminaire
                    {
                        ElementId = m.Source.ElementId, TypeName = TypeName(m.Source), Position = m.Centre, MaxIntensityCd = cd,
                        HeightM = m.Centre.Z - (steps ? StairGeometry.ElevationUnder(stairs[zone], new Vec2(m.Centre.X, m.Centre.Y)) : z.Points.Max(p => FloorOf(input, p, true)))
                    });
                }
                output.ZoneResults.Add(result);
                first += z.Points.Count;
            }
            progress?.Report(1.0);
            return output;
        }

        static bool IsOnFloor(CalculationZone zone) => zone?.Kind == ZoneKind.EscapeRoute || zone?.Kind == ZoneKind.OpenArea;

        static double FloorOf(CalculationJobInput input, ReceiverPoint p, bool onFloor) =>
            RoomOf(input, p)?.FloorElevationM ?? p.Position.Z - (onFloor ? 0 : input.Settings?.ReceiverHeightM ?? 0);

        static RoomPolygon RoomOf(CalculationJobInput input, ReceiverPoint p) =>
            input.Rooms != null && p.RoomIndex >= 0 && p.RoomIndex < input.Rooms.Count ? input.Rooms[p.RoomIndex] : null;

        // ------------------------------------------------------------------ luminaires

        /// <summary>A luminaire ready to calculate: its distribution, its axes in the model and its luminous opening.</summary>
        internal sealed class Emitter
        {
            public ComputeSource Source;
            public LightDistribution Light;
            public Vec3 Centre;
            /// <summary>
            /// The middles of equal light parts that are apart, each with the same share of the light and an opening of its own;
            /// null when the light is in one place, <see cref="Centre"/>.
            /// </summary>
            public Vec3[] Places;
            /// <summary>Directions of γ = 0, of C0 and of C90.</summary>
            public Vec3 Axis, C0, C90;
            /// <summary>Size of the luminous opening along C0 and C90, metres.</summary>
            public double AlongC0, AlongC90;
            /// <summary>Height of the luminous opening (light from its sides), metres. Only UGR uses it.</summary>
            public double HeightM;
            public bool Round;
            /// <summary>How many openings of this size the luminaire has (<see cref="PhotometricData.EqualParts"/>).</summary>
            public int Openings = 1;
            /// <summary>Moves the light in front of a wall it is mounted on, for the shadow test only.</summary>
            public Vec3 ShadowOffset;
            public double? LevelElevationM;
            /// <summary>Share of the light it gives (<see cref="ComputeSource.Level"/>).</summary>
            public double Dimming = 1;

            public int PlaceCount => Places?.Length ?? 1;
            public Vec3 Place(int k) => Places == null ? Centre : Places[k];

            public bool IsOnOtherLevel(RoomPolygon room) => LevelElevationM is double z && !room.IsOfLevel(z);

            /// <summary>Whether it lights a stair of another level (<see cref="StairGeometry.IsLitFrom"/>).</summary>
            public bool LightsStairs(ICollection<StairTread> treads) => LevelElevationM is double z && StairGeometry.IsLitFrom(treads, Centre, z);

            public string Name => TypeName(Source);

            /// <summary>Luminous area of all openings seen from <paramref name="direction"/> (unit vector, away from the luminaire), m²; 0 when the file gives none.</summary>
            public double ProjectedM2(Vec3 direction)
            {
                double c = Math.Abs(Vec3.Dot(direction, Axis)), a = Math.Abs(Vec3.Dot(direction, C0)), b = Math.Abs(Vec3.Dot(direction, C90));
                double opening = AlongC0 * AlongC90 * (Round ? Math.PI / 4 : 1);
                // Seen from the side, an ellipse is as wide as its shadow and a rectangle as its corners
                double width = Round ? Math.Sqrt(AlongC0 * b * AlongC0 * b + AlongC90 * a * AlongC90 * a) : AlongC0 * b + AlongC90 * a;
                return (opening * c + HeightM * width) * Openings;
            }

            /// <summary>Centres of the parts of the luminous opening for a distance, and the share of the light of each.</summary>
            public List<Vec3> Parts(double distance, double partToDistance, out double share)
            {
                int na = DirectIlluminanceEngine.Parts(AlongC0, distance, partToDistance), nb = DirectIlluminanceEngine.Parts(AlongC90, distance, partToDistance);
                var parts = new List<Vec3>();
                for (int k = 0; k < PlaceCount; k++)
                    for (int i = 0; i < na; i++)
                        for (int j = 0; j < nb; j++)
                        {
                            double a = (i + 0.5) / na - 0.5, b = (j + 0.5) / nb - 0.5;
                            if (!Round || a * a + b * b <= 0.25) parts.Add(Place(k) + C0 * (a * AlongC0) + C90 * (b * AlongC90));
                        }
                share = 1.0 / Math.Max(1, parts.Count);
                return parts;
            }
        }

        internal static List<Emitter> BuildEmitters(CalculationJobInput input, List<ComputeWall> walls, List<string> warnings, out string error)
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
                // Turned up from straight down, even an even light has a direction
                if ((turns || type.First().Mapping.TiltDeg > 0) && type.Any(s => PlanAngle(s) == null))
                {
                    problems.Add($"{name}: its rotation in plan is not known. Refresh the luminaires from the model.");
                    continue;
                }
                if (turns && data.Symmetry != PhotometricSymmetry.AboutBothPlanes) directed.Add(name);
                if (type.First().Mapping.Mounting == MountingType.WallMounted && type.First().Mapping.TiltDeg == null) onWalls.Add(name);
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
            s.Mapping?.Mounting == MountingType.WallMounted && s.Mapping.TiltDeg == null ? LuminaireAim.HorizontalAngleDeg(s.FacingDirection) : s.RotationDeg;

        internal static Emitter BuildEmitter(ComputeSource s, PhotometricData data, LightDistribution light, List<ComputeWall> walls)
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
                Source = s,
                Light = light,
                Centre = s.Position,
                Dimming = s.Level,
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
                e.HeightM = data.LuminousHeightM;
            }
            Place(e, s, data);

            // Mounted on a wall, the insertion point may lie on or just behind the wall's line
            if (s.Mapping.Mounting == MountingType.WallMounted)
            {
                Vec3 front = s.Mapping.TiltDeg == null ? axis : Horizontal(PlanAngle(s) ?? 0);
                // Turned, the opening reaches back past its middle, and light from that part must not start behind the wall
                double back = s.Mapping.TiltDeg == null ? 0 : (Math.Abs(Vec3.Dot(e.C0, front)) * e.AlongC0 + Math.Abs(Vec3.Dot(e.C90, front)) * e.AlongC90) / 2;
                e.ShadowOffset = front * BehindWall(s.Position, front, walls, back);
            }
            return e;
        }

        /// <summary>Puts the light on the family's luminous surfaces, and equal light parts beside each other.</summary>
        static void Place(Emitter e, ComputeSource s, PhotometricData data)
        {
            e.Openings = data.EqualParts;
            // Only a luminaire that hangs level: on a wall or tilted, the parts' places in plan say nothing
            if (s.Mapping.Mounting != MountingType.Ceiling || e.Axis.Z > -0.999) return;
            Vec2? housing = null;
            if (data.HousingWidthM > 0 && Math.Max(data.HousingLengthM, data.HousingWidthM) >= LightDirection.LongFrom * Math.Min(data.HousingLengthM, data.HousingWidthM))
            {
                bool lengthwise = data.HousingLengthM > data.HousingWidthM;
                Vec3 along = lengthwise == (data.C0Orientation == C0PlaneOrientation.AlongLength) ? e.C0 : e.C90;
                housing = new Vec2(along.X, along.Y) * Math.Max(data.HousingLengthM, data.HousingWidthM);
            }
            List<Vec2> places = LuminousFaces.Places(s.LuminousFaces, data.EqualParts, housing);
            Vec3 At(Vec2 p) => s.Position + new Vec3(p.X, p.Y, 0);
            e.Centre = At(new Vec2(places.Average(p => p.X), places.Average(p => p.Y)));
            if (places.Count > 1) e.Places = places.Select(At).ToArray();
        }

        /// <summary>
        /// How far something mounted on a wall and facing <paramref name="axis"/> has to move to be in front of its line, metres,
        /// when it reaches <paramref name="back"/> metres behind its position.
        /// </summary>
        static double BehindWall(Vec3 position, Vec3 axis, List<ComputeWall> walls, double back = 0)
        {
            double push = 0;
            foreach (ComputeWall w in walls)
            {
                Vec2 line = w.End - w.Start;
                double len = line.Length;
                if (len < 1e-9) continue;
                var p = new Vec2(position.X - w.Start.X, position.Y - w.Start.Y);
                double t = Vec2.Dot(p, line) / len;
                if (t < 0 || t > len) continue;
                double facing = Vec2.Cross(line, new Vec2(axis.X, axis.Y)) / len;          // how squarely it faces away
                if (Math.Abs(facing) < 0.1) continue;
                double inFront = Vec2.Cross(line, p) / len * Math.Sign(facing);
                double reach = back * Math.Abs(facing);
                if (inFront < 0.001 + reach && inFront > -(w.HalfThicknessM + OnWallToleranceM))
                    push = Math.Max(push, (0.001 + reach - inFront) / Math.Abs(facing));
            }
            return push;
        }

        static Vec3 Horizontal(double deg) => new Vec3(Math.Cos(deg * Math.PI / 180), Math.Sin(deg * Math.PI / 180), 0);

        // ------------------------------------------------------------------ one luminaire, one point

        /// <summary>Illuminance at a point of a surface that faces <paramref name="normal"/> (unit vector), lx.</summary>
        internal static double Illuminance(Emitter m, Vec3 point, Vec3 normal, List<ComputeWall> walls, double partToDistance = PartToDistance, List<StairShade> stairs = null)
        {
            if (m.Places == null) return FromPlace(m, m.Centre, point, normal, walls, partToDistance, stairs);
            double all = 0;
            foreach (Vec3 place in m.Places) all += FromPlace(m, place, point, normal, walls, partToDistance, stairs);
            return all / m.Places.Length;
        }

        /// <summary>The illuminance as if all of the luminaire's light came from the opening at <paramref name="place"/>.</summary>
        static double FromPlace(Emitter m, Vec3 place, Vec3 point, Vec3 normal, List<ComputeWall> walls, double partToDistance, List<StairShade> stairs)
        {
            double distance = Vec3.Distance(place, point);
            int na = Parts(m.AlongC0, distance, partToDistance), nb = Parts(m.AlongC90, distance, partToDistance);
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
                    Vec3 p = place + m.C0 * (a * m.AlongC0) + m.C90 * (b * m.AlongC90);
                    Vec3 ray = point - p;
                    double height = -Vec3.Dot(ray, normal);                 // above the surface
                    if (height <= 0) continue;                              // light from behind does not reach it
                    double d2 = ray.LengthSquared, d = Math.Sqrt(d2);
                    double cd = IntensityTowards(m, ray * (1 / d));
                    if (cd <= 0 || IsBlocked(p + m.ShadowOffset, point, walls) || StairShade.IsBlocked(p + m.ShadowOffset, point, stairs)) continue;
                    sum += cd * height / (d2 * d);                          // cos θ = height / d
                }
            }
            return parts == 0 ? 0 : sum / parts;
        }

        /// <summary>
        /// Highest intensity between two angles from the vertical, all directions in plan, cd (EN 1838, table 3: 60° to 90° on the level, every angle on a stair). The angles
        /// are those of the room, so a luminaire on a wall is turned first. Aimed straight down it is exact; otherwise the
        /// directions are tried every 0.5°.
        /// </summary>
        static double GlareIntensity(Emitter m, double from = 60, double to = 90)
        {
            const double step = 0.5;
            if (m.Axis.Z < -1 + 1e-9) return m.Light.MaxIntensity(from, to) * m.Dimming;
            double max = 0;
            for (double t = from; t <= to; t += step)
            {
                double sin = Math.Sin(t * Math.PI / 180), cos = Math.Cos(t * Math.PI / 180);
                for (double a = 0; a < 360; a += step)
                {
                    Vec3 h = Horizontal(a);
                    max = Math.Max(max, IntensityTowards(m, new Vec3(h.X * sin, h.Y * sin, -cos)));
                }
            }
            return max;
        }

        /// <summary>Intensity in a direction of the model (unit vector), cd.</summary>
        internal static double IntensityTowards(Emitter m, Vec3 direction)
        {
            double gamma = Math.Acos(Math.Max(-1, Math.Min(1, Vec3.Dot(direction, m.Axis)))) * 180 / Math.PI;
            double c = Math.Atan2(Vec3.Dot(direction, m.C90), Vec3.Dot(direction, m.C0)) * 180 / Math.PI;
            return m.Light.IntensityAt(c, gamma) * m.Dimming;
        }

        static int Parts(double size, double distance, double partToDistance)
        {
            if (size <= 0) return 1;
            double n = Math.Ceiling(size / Math.Max(distance * partToDistance, 1e-6));
            return (int)Math.Min(MaxPartsPerSide, Math.Max(1, n));
        }

        /// <summary>Whether a wall stands between the light and the point. Touching a wall at the point itself does not count.</summary>
        internal static bool IsBlocked(Vec3 light, Vec3 point, List<ComputeWall> walls)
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
