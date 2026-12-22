using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LightCalcs.Domain;

namespace LightCalcs.Compute
{
    /// <summary>
    /// Normal lighting (EN 12464-1): horizontal illuminance with the light reflected by the room's surfaces, and UGR.
    /// <list type="bullet">
    /// <item><description>
    /// <b>Direct light</b> is that of <see cref="DirectIlluminanceEngine"/>; <see cref="RoomRadiosity"/> adds the reflected
    /// light. Both are multiplied by the job's maintenance factor.
    /// </description></item>
    /// <item><description>
    /// <b>UGR</b> at each grid point's place, at eye height, looking both ways along its longest wall and across
    /// it (four directions, as in the CIE's method): the highest counts. It is for new luminaires, without the maintenance factor, because these glare most.
    /// </description></item>
    /// <item><description>
    /// <b>Per room</b> (<see cref="RoomLight"/>): cylindrical illuminance at the same places and height as UGR, and the average
    /// and lowest illuminance of the patches of the walls and the ceiling. <b>Task areas</b> (<see cref="TaskArea"/>) and the 0.5 m around them
    /// get points of their own.
    /// </description></item>
    /// <item><description>
    /// <b>Not modelled:</b> furniture, daylight, glossy surfaces, light through glazing and doors, and the shadow and
    /// reflection of the luminaires themselves.
    /// </description></item>
    /// <item><description>
    /// <b>Zones</b> (escape routes, open areas) are left out: EN 1838 asks for direct light only.
    /// </description></item>
    /// </list>
    /// </summary>
    public sealed class RoomLightingEngine : ICalculationEngine
    {
        public const string EngineId = "room-lighting";

        /// <summary>Largest part of a luminous opening relative to its distance, for the light on patches and for UGR.</summary>
        internal const double CoarsePart = 0.1;

        readonly double _patchM;

        public RoomLightingEngine() : this(RoomRadiosity.PatchM) { }

        /// <summary>An engine with another patch size, to see how much the result depends on it.</summary>
        internal RoomLightingEngine(double patchM) { _patchM = patchM; }

        public string Id => EngineId;
        public bool IsAvailable => true;
        public string UnavailableReason => null;

        public CalculationJobOutput Compute(CalculationJobInput input, CancellationToken token, IProgress<double> progress) => Compute(input, token, progress, out _);

        /// <summary>
        /// For tests: the light (lm, as new) that falls on the surfaces directly, and what they take up in the end. In a closed
        /// room both are the luminaires' flux.
        /// </summary>
        internal CalculationJobOutput Balance(CalculationJobInput input, out double direct, out double absorbed)
        {
            CalculationJobOutput o = Compute(input, CancellationToken.None, null, out RoomRadiosity r);
            direct = r.Groups.SelectMany(g => g.Patches).Sum(p => p.AreaM2 * p.Direct);
            absorbed = r.Groups.SelectMany(g => g.Patches).Sum(p => p.AreaM2 * p.Total * (1 - p.Reflectance));
            return o;
        }

        CalculationJobOutput Compute(CalculationJobInput input, CancellationToken token, IProgress<double> progress, out RoomRadiosity radiosity)
        {
            radiosity = null;
            List<RoomPolygon> rooms = input.Rooms ?? new List<RoomPolygon>();
            List<ComputeWall> walls = RoomRadiosity.AtCorners((input.Walls ?? new List<ComputeWall>()).Where(w => !w.IsOpening), rooms);
            NormalLighting normal = input.Normal ?? new NormalLighting();

            // Direct light first, with every check of the luminaires and their files
            var direct = new CalculationJobInput
            {
                JobId = input.JobId, ProjectKey = input.ProjectKey, ProjectName = input.ProjectName, AreaId = input.AreaId, AreaName = input.AreaName,
                Settings = input.Settings, Sources = input.Sources, Receivers = input.Receivers, Rooms = input.Rooms, Walls = walls,
                MaintenanceFactor = input.MaintenanceFactor, Quality = input.Quality, Mode = input.Mode
            };
            CalculationJobOutput output = new DirectIlluminanceEngine().Compute(direct, token, Part(progress, 0, 0.2));
            output.Engine = EngineId;
            if (output.Status != CalculationStatus.Completed) return output;
            if (rooms.Count == 0) return Fail(output, "there is no room to reflect the light.");

            List<DirectIlluminanceEngine.Emitter> emitters = DirectIlluminanceEngine.BuildEmitters(input, walls, new List<string>(), out _);
            double[] heights = Heights(rooms, normal);
            var surfaces = radiosity = new RoomRadiosity(rooms, walls, normal, i => heights[i], _patchM);
            Warn(output.Warnings, radiosity, rooms, heights, normal, emitters);
            LightSurfaces(radiosity, rooms, walls, emitters, true, token, s => progress?.Report(0.2 + 0.5 * s));

            // ── At the points ──
            List<string> noSize = emitters.Where(m => m.ProjectedM2(m.Axis) <= 0).Select(m => m.Name).Distinct().ToList();
            bool glare = noSize.Count == 0;
            if (!glare) output.Warnings.Add("UGR is not calculated: the photometric file gives no luminous opening for " + string.Join(", ", noSize));
            double factor = input.MaintenanceFactor ?? 1;
            Vec2[] along = rooms.Select(RoomRadiosity.LongestEdge).ToArray();
            int done = 0, step = Math.Max(1, input.Receivers.Count / 50);
            Parallel.For(0, input.Receivers.Count, new ParallelOptions { CancellationToken = token }, i =>
            {
                ReceiverPoint r = input.Receivers[i];
                double e = output.Results[i].Values[0] + factor * surfaces.Gather(r.RoomIndex, r.Position, Vec3.UnitZ)[0];
                output.Results[i].Values = !glare ? new[] { e }
                    : new[] { e, r.RoomIndex < 0 || r.RoomIndex >= rooms.Count ? double.NaN : HighestUgr(surfaces, emitters, walls, r, rooms[r.RoomIndex], along[r.RoomIndex], normal.EyeHeightM) };
                int n = Interlocked.Increment(ref done);
                if (n % step == 0) progress?.Report(0.7 + 0.25 * n / input.Receivers.Count);
            });
            output.RoomLights = RoomLights(input, surfaces, emitters, walls, normal, factor, token);
            output.TaskAreas = TaskAreas(input, surfaces, emitters, walls, normal, factor, token);
            output.Quantities = glare ? new List<ResultQuantity> { ResultQuantity.Illuminance, ResultQuantity.Ugr } : new List<ResultQuantity> { ResultQuantity.Illuminance };
            progress?.Report(1);
            return output;
        }

        static List<RoomLight> RoomLights(CalculationJobInput input, RoomRadiosity surfaces, List<DirectIlluminanceEngine.Emitter> emitters, List<ComputeWall> walls,
            NormalLighting normal, double factor, CancellationToken token)
        {
            List<RoomPolygon> rooms = input.Rooms;
            var cylindrical = new double[input.Receivers.Count];
            Parallel.For(0, cylindrical.Length, new ParallelOptions { CancellationToken = token }, i =>
            {
                ReceiverPoint r = input.Receivers[i];
                if (r.RoomIndex < 0 || r.RoomIndex >= rooms.Count) return;
                var eye = new Vec3(r.Position.X, r.Position.Y, rooms[r.RoomIndex].FloorElevationM + normal.EyeHeightM);
                double e = surfaces.GatherCylindrical(r.RoomIndex, eye);
                foreach (DirectIlluminanceEngine.Emitter m in emitters)
                    if (!m.IsOnOtherLevel(rooms[r.RoomIndex])) e += Cylindrical(m, eye, walls);
                cylindrical[i] = e * factor;
            });
            var list = new List<RoomLight>();
            foreach (int room in input.Receivers.Select(r => r.RoomIndex).Where(i => i >= 0 && i < rooms.Count).Distinct().OrderBy(i => i))
            {
                List<RoomRadiosity.Patch> own = surfaces.GroupOf(room)?.Patches.Where(p => p.Room == room).ToList() ?? new List<RoomRadiosity.Patch>();
                list.Add(new RoomLight
                {
                    RoomIndex = room,
                    Cylindrical = LightLevel.Of(Enumerable.Range(0, cylindrical.Length).Where(i => input.Receivers[i].RoomIndex == room).Select(i => cylindrical[i]).ToList()),
                    Walls = OnPatches(own.Where(p => p.Kind == RoomRadiosity.SurfaceKind.Wall && p.Wall.Kind != WallKind.Glazing), factor),
                    Ceiling = OnPatches(own.Where(p => p.Kind == RoomRadiosity.SurfaceKind.Ceiling), factor)
                });
            }
            return list;
        }

        static LightLevel OnPatches(IEnumerable<RoomRadiosity.Patch> patches, double factor)
        {
            List<RoomRadiosity.Patch> p = patches.ToList();
            double area = p.Sum(x => x.AreaM2);
            return !(area > 0) ? null : new LightLevel { AverageLx = factor * p.Sum(x => x.AreaM2 * x.Total) / area, LowestLx = factor * p.Min(x => x.Total) };
        }

        /// <summary>Mean direct illuminance on vertical planes all around a point: I sin(gamma) / (pi d²) of each part of the opening.</summary>
        static double Cylindrical(DirectIlluminanceEngine.Emitter m, Vec3 at, List<ComputeWall> walls)
        {
            double e = 0;
            foreach (Vec3 part in m.Parts(Vec3.Distance(m.Centre, at), CoarsePart, out double share))
            {
                Vec3 ray = at - part;
                double d = ray.Length;
                if (d < 1e-6) continue;
                double cd = DirectIlluminanceEngine.IntensityTowards(m, ray * (1 / d));
                if (cd <= 0 || DirectIlluminanceEngine.IsBlocked(part + m.ShadowOffset, at, walls)) continue;
                e += share * cd * Math.Sqrt(ray.X * ray.X + ray.Y * ray.Y) / (Math.PI * d * d * d);
            }
            return e;
        }

        static List<TaskAreaResult> TaskAreas(CalculationJobInput input, RoomRadiosity surfaces, List<DirectIlluminanceEngine.Emitter> emitters, List<ComputeWall> walls,
            NormalLighting normal, double factor, CancellationToken token)
        {
            var list = new List<TaskAreaResult>();
            foreach (TaskArea area in normal.TaskAreas ?? new List<TaskArea>())
            {
                TaskAreaPoints points = TaskAreaGeometry.Points(area, normal.TaskAreas, input.Rooms);
                if (points.Task.Count == 0) continue;
                RoomPolygon room = input.Rooms[points.RoomIndex];
                double height = area.HeightM ?? input.Settings?.ReceiverHeightM ?? 0;
                Vec2[] plan = points.Task.Concat(points.Surrounding).ToArray();
                var lux = new double[plan.Length];
                Parallel.For(0, plan.Length, new ParallelOptions { CancellationToken = token }, i =>
                {
                    var at = new Vec3(plan[i].X, plan[i].Y, room.FloorElevationM + height);
                    double e = surfaces.Gather(points.RoomIndex, at, Vec3.UnitZ)[0];
                    foreach (DirectIlluminanceEngine.Emitter m in emitters)
                        if (!m.IsOnOtherLevel(room)) e += DirectIlluminanceEngine.Illuminance(m, at, Vec3.UnitZ, walls);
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

        /// <summary>The light on every patch: direct, and with <paramref name="reflected"/> all that the surfaces reflect.</summary>
        internal static void LightSurfaces(RoomRadiosity radiosity, List<RoomPolygon> rooms, List<ComputeWall> walls,
            List<DirectIlluminanceEngine.Emitter> emitters, bool reflected, CancellationToken token, Action<double> step)
        {
            RoomRadiosity.Patch[] patches = radiosity.Groups.SelectMany(g => g.Patches).ToArray();
            Parallel.For(0, patches.Length, new ParallelOptions { CancellationToken = token }, i =>
            {
                RoomRadiosity.Patch p = patches[i];
                double e = 0;
                foreach (DirectIlluminanceEngine.Emitter m in emitters)
                    if (!m.IsOnOtherLevel(rooms[p.Room])) e += OnPatch(m, p, walls);
                p.Direct = e;
            });
            step?.Invoke(0.2);
            if (reflected) radiosity.Solve(token, s => step?.Invoke(0.2 + 0.8 * s));
        }

        static CalculationJobOutput Fail(CalculationJobOutput output, string error)
        {
            output.Status = CalculationStatus.Failed;
            output.Error = error;
            return output;
        }

        static IProgress<double> Part(IProgress<double> progress, double from, double to) =>
            progress == null ? null : new Scaled { Inner = progress, From = from, To = to };

        sealed class Scaled : IProgress<double>
        {
            public IProgress<double> Inner;
            public double From, To;
            public void Report(double value) => Inner.Report(From + (To - From) * value);
        }

        /// <summary>Ceiling height of each room, metres: as entered, else its highest ceiling luminaire, else that of the other rooms.</summary>
        internal static double[] Heights(List<RoomPolygon> rooms, NormalLighting normal)
        {
            double others = rooms.Max(r => r.CeilingHeightM);
            if (!(others > 0.5)) others = RoomPolygon.DefaultCeilingHeightM;
            return rooms.Select(r => normal.CeilingHeightM ?? (r.CeilingHeightM > 0.5 ? r.CeilingHeightM : others)).ToArray();
        }

        static void Warn(List<string> warnings, RoomRadiosity radiosity, List<RoomPolygon> rooms, double[] heights, NormalLighting normal, List<DirectIlluminanceEngine.Emitter> emitters)
        {
            if (radiosity.OpenEdgeM > 0.5)
                warnings.Add(FormattableString.Invariant($"{radiosity.OpenEdgeM:0.#} m of the room outline has no wall, and no light is reflected there"));
            if (normal.CeilingHeightM == null && rooms.All(r => !(r.CeilingHeightM > 0.5)))
                warnings.Add(FormattableString.Invariant($"the ceiling height is not known; {RoomPolygon.DefaultCeilingHeightM:0.0} m is used"));
            int above = emitters.Count(m => Enumerable.Range(0, rooms.Count).Any(i =>
                rooms[i].ContainsLuminairePosition(m.Centre) && !m.IsOnOtherLevel(rooms[i]) && m.Centre.Z > rooms[i].FloorElevationM + heights[i] + 0.02));
            if (above > 0)
                warnings.Add($"{above} luminaire{(above == 1 ? " is" : "s are")} above the ceiling height, which hides nothing; check the height");
        }

        // ------------------------------------------------------------------ direct light on a patch

        /// <summary>Mean direct illuminance on a patch: the closer the luminaire, the more points.</summary>
        static double OnPatch(DirectIlluminanceEngine.Emitter m, RoomRadiosity.Patch p, List<ComputeWall> walls)
        {
            Vec3[] ring = p.Rings[0];
            double near = Math.Max(0.02, Vec3.Distance(m.Centre, p.Centre) - 0.7 * p.SizeM);
            int n = (int)Math.Min(12, Math.Max(2, Math.Ceiling(p.SizeM / (0.25 * near))));
            double e = 0;
            if (p.Samples.Length < 4 || ring.Length != 4)
            {
                foreach (Vec3 at in p.Samples) e += DirectIlluminanceEngine.Illuminance(m, at, p.Normal, walls, CoarsePart);
                return e / p.Samples.Length;
            }
            // Corners start anywhere, but opposite ones are always two apart
            Vec3 u = ring[1] - ring[0], v = ring[3] - ring[0], skin = p.Normal * 0.001;
            for (int i = 0; i < n; i++)
                for (int k = 0; k < n; k++)
                    e += DirectIlluminanceEngine.Illuminance(m, ring[0] + u * ((i + 0.5) / n) + v * ((k + 0.5) / n) + skin, p.Normal, walls, CoarsePart);
            return e / (n * n);
        }

        // ------------------------------------------------------------------ glare

        static double HighestUgr(RoomRadiosity radiosity, List<DirectIlluminanceEngine.Emitter> emitters, List<ComputeWall> walls,
            ReceiverPoint r, RoomPolygon room, Vec2 along, double eyeHeight)
        {
            var eye = new Vec3(r.Position.X, r.Position.Y, room.FloorElevationM + eyeHeight);
            Vec3 a = new Vec3(along.X, along.Y, 0), b = new Vec3(-along.Y, along.X, 0);
            Vec3[] views = { a, b, -a, -b };
            var sum = new double[views.Length];
            foreach (DirectIlluminanceEngine.Emitter m in emitters)
            {
                if (m.IsOnOtherLevel(room)) continue;
                foreach (Vec3 part in m.Parts(Vec3.Distance(m.Centre, eye), CoarsePart, out double share))
                {
                    Vec3 ray = eye - part;
                    double d = ray.Length;
                    if (d < 1e-6) continue;
                    Vec3 direction = ray * (1 / d);
                    double cd = DirectIlluminanceEngine.IntensityTowards(m, direction);
                    if (cd <= 0 || DirectIlluminanceEngine.IsBlocked(part + m.ShadowOffset, eye, walls)) continue;
                    // Each part has its share of the intensity and of the area, so its share of L² ω too
                    for (int k = 0; k < views.Length; k++)
                        sum[k] += share * GlareRating.Source(cd, m.ProjectedM2(direction), -ray, views[k]);
                }
            }
            double[] indirect = radiosity.Gather(r.RoomIndex, eye, views);
            double highest = GlareRating.Lowest;
            for (int k = 0; k < views.Length; k++)
            {
                double ugr = GlareRating.Ugr(sum[k], indirect[k] / Math.PI);
                if (double.IsNaN(ugr)) return double.NaN;                   // nothing reflects: UGR has no value
                highest = Math.Max(highest, ugr);
            }
            return highest;
        }
    }

    /// <summary>
    /// The plugin's engine: <see cref="DirectIlluminanceEngine"/> for emergency lighting, <see cref="RoomLightingEngine"/> for
    /// normal lighting (<see cref="CalculationJobInput.Mode"/>). The output names the one that ran.
    /// </summary>
    public sealed class LightingEngine : ICalculationEngine
    {
        public string Id => "lighting";
        public bool IsAvailable => true;
        public string UnavailableReason => null;

        public CalculationJobOutput Compute(CalculationJobInput input, CancellationToken token, IProgress<double> progress) =>
            (input.Mode == CalculationMode.Normal ? new RoomLightingEngine() : (ICalculationEngine)new DirectIlluminanceEngine()).Compute(input, token, progress);
    }
}
