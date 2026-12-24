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
    /// get points of their own; a stair among them is calculated on its treads, with its own shade on the direct light but not on the reflected.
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
            List<GroupLight> groups = GroupsOf(normal, emitters, out int[] groupOf);
            LightSurfaces(radiosity, rooms, walls, emitters, true, token, s => progress?.Report(0.2 + 0.5 * s), groupOf, groups.Count);

            // ── At the points ──
            List<string> noSize = emitters.Where(m => m.ProjectedM2(m.Axis) <= 0).Select(m => m.Name).Distinct().ToList();
            bool glare = noSize.Count == 0;
            if (!glare) output.Warnings.Add("UGR is not calculated: the photometric file gives no luminous opening for " + string.Join(", ", noSize));
            double factor = input.MaintenanceFactor ?? 1;
            Vec2[] along = rooms.Select(RoomRadiosity.LongestEdge).ToArray();
            foreach (GroupLight g in groups)
            {
                g.Lux = new float[input.Receivers.Count];
                if (glare) { g.Glare = new float[input.Receivers.Count * GroupLight.Views]; g.Veil = new float[input.Receivers.Count * GroupLight.Views]; }
            }
            int done = 0, step = Math.Max(1, input.Receivers.Count / 50);
            Parallel.For(0, input.Receivers.Count, new ParallelOptions { CancellationToken = token }, i =>
            {
                ReceiverPoint r = input.Receivers[i];
                double[][] of = Numbers(groups.Count, 1);
                double e = output.Results[i].Values[0] + factor * surfaces.GatherOf(r.RoomIndex, r.Position, of, new[] { Vec3.UnitZ })[0];
                if (of != null)
                {
                    RoomPolygon own = r.RoomIndex >= 0 && r.RoomIndex < rooms.Count ? rooms[r.RoomIndex] : null;
                    for (int m = 0; m < emitters.Count; m++)
                        if (own == null || !emitters[m].IsOnOtherLevel(own)) of[groupOf[m]][0] += DirectIlluminanceEngine.Illuminance(emitters[m], r.Position, Vec3.UnitZ, walls);
                    for (int g = 0; g < of.Length; g++) groups[g].Lux[i] = (float)(of[g][0] * factor);
                }
                output.Results[i].Values = !glare ? new[] { e }
                    : new[] { e, r.RoomIndex < 0 || r.RoomIndex >= rooms.Count ? double.NaN : HighestUgr(surfaces, emitters, walls, r, rooms[r.RoomIndex], along[r.RoomIndex], normal.EyeHeightM, i, groups, groupOf) };
                int n = Interlocked.Increment(ref done);
                if (n % step == 0) progress?.Report(0.7 + 0.25 * n / input.Receivers.Count);
            });
            output.RoomLights = RoomLights(input, surfaces, emitters, walls, normal, factor, token);
            output.TaskAreas = TaskAreas(input, surfaces, emitters, walls, normal, heights, factor, token, groups, groupOf);
            foreach (TaskAreaResult stairs in output.TaskAreas.Where(t => t.LeftOutCount > 0))
                output.Warnings.Add($"part of {normal.TaskAreas.First(a => a.Id == stairs.TaskAreaId).Name} is above the room's ceiling and was not calculated; enter the ceiling height of the stairwell");
            output.GroupLights = groups;
            output.Quantities = glare ? new List<ResultQuantity> { ResultQuantity.Illuminance, ResultQuantity.Ugr } : new List<ResultQuantity> { ResultQuantity.Illuminance };
            progress?.Report(1);
            return output;
        }

        /// <summary>
        /// One entry for each luminaire group with luminaires in the job, the rest included, and each luminaire's entry. Empty
        /// without groups: then nothing is calculated for them.
        /// </summary>
        static List<GroupLight> GroupsOf(NormalLighting normal, List<DirectIlluminanceEngine.Emitter> emitters, out int[] groupOf)
        {
            var list = new List<GroupLight>();
            groupOf = new int[emitters.Count];
            Dictionary<string, string> ids = LightScenes.GroupOf(normal);
            if (ids.Count == 0) return list;
            for (int i = 0; i < emitters.Count; i++)
            {
                string key = emitters[i].Source.LuminaireKey ?? "";
                if (!ids.TryGetValue(key, out string id)) id = LightScenes.RestId;
                int at = list.FindIndex(g => g.GroupId == id);
                if (at < 0) { at = list.Count; list.Add(new GroupLight { GroupId = id }); }
                list[at].Luminaires.Add(key);
                groupOf[i] = at;
            }
            return list;
        }

        /// <summary>A row of zeros for each group; null without groups.</summary>
        static double[][] Numbers(int groups, int each) => groups == 0 ? null : Enumerable.Range(0, groups).Select(i => new double[each]).ToArray();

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
            NormalLighting normal, double[] ceilings, double factor, CancellationToken token, List<GroupLight> groups, int[] groupOf)
        {
            var list = new List<TaskAreaResult>();
            List<StairShade> shades = Shades(normal.TaskAreas);
            Dictionary<string, (int Room, List<int> Points)> behind = Backgrounds(input, normal, out Dictionary<int, List<Vec2>> floors);
            Dictionary<(int Room, int Point), double[]> floorLight = FloorLight(input, surfaces, emitters, walls, factor, token, behind, floors, groups.Count, groupOf);
            foreach (TaskArea area in normal.TaskAreas ?? new List<TaskArea>())
            {
                TaskAreaPoints points = TaskAreaGeometry.Points(area, normal.TaskAreas, input.Rooms);
                if (points.Task.Count == 0) continue;
                RoomPolygon room = input.Rooms[points.RoomIndex];
                int leftOut = points.KeepBelow(room.FloorElevationM + ceilings[points.RoomIndex]);
                if (points.Task.Count == 0) continue;
                bool stairs = area.Kind == TaskAreaKind.Stairs;
                double height = stairs ? 0 : area.HeightM ?? input.Settings?.ReceiverHeightM ?? 0;
                bool[] over = emitters.Select(m => stairs && m.LightsStairs(area.Treads)).ToArray();
                Vec2[] plan = points.Task.Concat(points.Surrounding).ToArray();
                var lux = new double[plan.Length];
                List<int> back = !area.IsTask ? null : behind.TryGetValue(area.Id, out var found) && found.Room == points.RoomIndex ? found.Points : new List<int>();
                List<double[]> backLight = (back ?? new List<int>()).Select(i => floorLight[(points.RoomIndex, i)]).ToList();
                foreach (GroupLight g in groups) g.TaskAreas.Add(new GroupTaskLight { Lux = new float[plan.Length + backLight.Count] });
                int index = list.Count;
                Parallel.For(0, plan.Length, new ParallelOptions { CancellationToken = token }, i =>
                {
                    var at = new Vec3(plan[i].X, plan[i].Y, points.Elevations?[i] ?? room.FloorElevationM + height);
                    double[][] of = Numbers(groups.Count, 1);
                    double e = surfaces.GatherOf(points.RoomIndex, at, of, new[] { Vec3.UnitZ })[0];
                    for (int m = 0; m < emitters.Count; m++)
                    {
                        if (emitters[m].IsOnOtherLevel(room) && !over[m]) continue;
                        double one = stairs ? DirectIlluminanceEngine.Illuminance(emitters[m], at, Vec3.UnitZ, walls, stairs: shades) : DirectIlluminanceEngine.Illuminance(emitters[m], at, Vec3.UnitZ, walls);
                        e += one;
                        if (of != null) of[groupOf[m]][0] += one;
                    }
                    lux[i] = e * factor;
                    for (int g = 0; g < groups.Count; g++) groups[g].TaskAreas[index].Lux[i] = (float)(of[g][0] * factor);
                });
                for (int g = 0; g < groups.Count; g++)
                    for (int i = 0; i < backLight.Count; i++) groups[g].TaskAreas[index].Lux[plan.Length + i] = (float)backLight[i][1 + g];
                double[] task = lux.Take(points.Task.Count).ToArray();
                list.Add(new TaskAreaResult
                {
                    TaskAreaId = area.Id, RoomIndex = points.RoomIndex, HeightM = height, PointCount = task.Length, SurroundingPointCount = points.Surrounding.Count, LeftOutCount = leftOut,
                    Task = LightLevel.Of(task), Surrounding = LightLevel.Of(lux.Skip(task.Length).ToArray()), LowestAt = plan[Array.IndexOf(task, task.Min())],
                    BackgroundPointCount = back?.Count, Background = LightLevel.Of(backLight.Select(e => e[0]).ToList()),
                    Points = groups.Count > 0 ? plan.Concat((back ?? new List<int>()).Select(i => floors[points.RoomIndex][i])).ToList() : null
                });
            }
            return list;
        }

        /// <summary>The background area of each task area as points of its room's floor, and those points; the background areas of one room overlap and share them.</summary>
        static Dictionary<string, (int Room, List<int> Points)> Backgrounds(CalculationJobInput input, NormalLighting normal, out Dictionary<int, List<Vec2>> floors)
        {
            floors = new Dictionary<int, List<Vec2>>();
            var of = new Dictionary<string, (int Room, List<int> Points)>();
            foreach (TaskArea area in (normal.TaskAreas ?? new List<TaskArea>()).Where(a => a.IsTask))
            {
                int room = TaskAreaGeometry.Points(area, normal.TaskAreas, input.Rooms).RoomIndex;
                if (room < 0) continue;
                if (!floors.TryGetValue(room, out List<Vec2> floor)) floors[room] = floor = TaskAreaGeometry.FloorPoints(input.Rooms[room]);
                of[area.Id] = (room, TaskAreaGeometry.Background(area, normal.TaskAreas, floor));
            }
            return of;
        }

        /// <summary>The light on the floor at every point some background area uses: all of it, then that of each luminaire group.</summary>
        static Dictionary<(int Room, int Point), double[]> FloorLight(CalculationJobInput input, RoomRadiosity surfaces, List<DirectIlluminanceEngine.Emitter> emitters,
            List<ComputeWall> walls, double factor, CancellationToken token, Dictionary<string, (int Room, List<int> Points)> behind, Dictionary<int, List<Vec2>> floors, int groups, int[] groupOf)
        {
            List<(int Room, int Point)> used = behind.Values.SelectMany(b => b.Points.Select(i => (b.Room, i))).Distinct().ToList();
            var light = new double[used.Count][];
            Parallel.For(0, used.Count, new ParallelOptions { CancellationToken = token }, k =>
            {
                RoomPolygon room = input.Rooms[used[k].Room];
                Vec2 p = floors[used[k].Room][used[k].Point];
                var at = new Vec3(p.X, p.Y, room.FloorElevationM);
                double[][] of = Numbers(groups, 1);
                double e = surfaces.GatherOf(used[k].Room, at, of, new[] { Vec3.UnitZ })[0];
                for (int m = 0; m < emitters.Count; m++)
                {
                    if (emitters[m].IsOnOtherLevel(room)) continue;
                    double one = DirectIlluminanceEngine.Illuminance(emitters[m], at, Vec3.UnitZ, walls);
                    e += one;
                    if (of != null) of[groupOf[m]][0] += one;
                }
                light[k] = new[] { e * factor }.Concat((of ?? new double[0][]).Select(g => g[0] * factor)).ToArray();
            });
            return Enumerable.Range(0, used.Count).ToDictionary(k => used[k], k => light[k]);
        }

        /// <summary>What the stairs among the task areas keep in the shade; null without stairs. It counts on the stairs themselves only, not on the floor under them.</summary>
        internal static List<StairShade> Shades(List<TaskArea> areas)
        {
            List<StairTread> treads = (areas ?? new List<TaskArea>()).Where(a => a.Kind == TaskAreaKind.Stairs && a.Treads != null).SelectMany(a => a.Treads).ToList();
            return treads.Count == 0 ? null : StairShade.Of(treads);
        }

        /// <summary>The light on every patch: direct, and with <paramref name="reflected"/> all that the surfaces reflect.</summary>
        internal static void LightSurfaces(RoomRadiosity radiosity, List<RoomPolygon> rooms, List<ComputeWall> walls,
            List<DirectIlluminanceEngine.Emitter> emitters, bool reflected, CancellationToken token, Action<double> step, int[] groupOf = null, int groups = 0)
        {
            RoomRadiosity.Patch[] patches = radiosity.Groups.SelectMany(g => g.Patches).ToArray();
            Parallel.For(0, patches.Length, new ParallelOptions { CancellationToken = token }, i =>
            {
                RoomRadiosity.Patch p = patches[i];
                double e = 0;
                p.DirectOf = groups > 0 ? new double[groups] : null;
                for (int m = 0; m < emitters.Count; m++)
                {
                    if (emitters[m].IsOnOtherLevel(rooms[p.Room])) continue;
                    double one = OnPatch(emitters[m], p, walls);
                    e += one;
                    if (groups > 0) p.DirectOf[groupOf[m]] += one;
                }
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

        internal static IProgress<double> Part(IProgress<double> progress, double from, double to) =>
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

        /// <summary>
        /// The heights of the spaces a picture shows, metres. Outdoors there is no ceiling: a space reaches 0.5 m above the highest
        /// luminaire and wall.
        /// </summary>
        internal static double[] Heights(CalculationJobInput input)
        {
            if (input.Mode != CalculationMode.Exterior) return Heights(input.Rooms, input.Normal ?? new NormalLighting());
            var tops = (input.Walls ?? new List<ComputeWall>()).Where(w => !w.IsOpening && w.HeightM > 0).Select(w => w.HeightM).ToList();
            return input.Rooms.Select(r => Math.Max(RoomPolygon.DefaultCeilingHeightM,
                0.5 + tops.Concat(input.Sources.Select(s => s.Position.Z - r.FloorElevationM)).DefaultIfEmpty(0).Max())).ToArray();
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
            double near = Math.Max(0.02, Enumerable.Range(0, m.PlaceCount).Min(k => Vec3.Distance(m.Place(k), p.Centre)) - 0.7 * p.SizeM);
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
            ReceiverPoint r, RoomPolygon room, Vec2 along, double eyeHeight, int index, List<GroupLight> groups, int[] groupOf)
        {
            var eye = new Vec3(r.Position.X, r.Position.Y, room.FloorElevationM + eyeHeight);
            Vec3 a = new Vec3(along.X, along.Y, 0), b = new Vec3(-along.Y, along.X, 0);
            Vec3[] views = { a, b, -a, -b };                                // GroupLight.Views of them
            var sum = new double[views.Length];
            double[][] sumOf = Numbers(groups.Count, views.Length), veilOf = Numbers(groups.Count, views.Length);
            for (int i = 0; i < emitters.Count; i++)
            {
                DirectIlluminanceEngine.Emitter m = emitters[i];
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
                    {
                        double one = share * GlareRating.Source(cd, m.ProjectedM2(direction), -ray, views[k]);
                        sum[k] += one;
                        if (sumOf != null) sumOf[groupOf[i]][k] += one;
                    }
                }
            }
            double[] indirect = radiosity.GatherOf(r.RoomIndex, eye, veilOf, views);
            for (int g = 0; g < groups.Count; g++)
                for (int k = 0; k < views.Length; k++)
                {
                    groups[g].Glare[index * views.Length + k] = (float)sumOf[g][k];
                    groups[g].Veil[index * views.Length + k] = (float)veilOf[g][k];
                }
            return Highest(sum, indirect);
        }

        /// <summary>The highest UGR of the viewing directions, from Σ L² ω / p² and the reflected vertical illuminance of each.</summary>
        internal static double Highest(double[] sum, double[] indirect)
        {
            double highest = GlareRating.Lowest;
            for (int k = 0; k < sum.Length; k++)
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
    /// normal lighting and <see cref="ExteriorLightingEngine"/> for outdoor areas (<see cref="CalculationJobInput.Mode"/>). The output names the one that ran.
    /// </summary>
    public sealed class LightingEngine : ICalculationEngine
    {
        public string Id => "lighting";
        public bool IsAvailable => true;
        public string UnavailableReason => null;

        /// <summary>The lighting a stored result is of, by the engine that made it.</summary>
        public static CalculationMode ModeOf(CalculationJobOutput output) =>
            output.Engine == RoomLightingEngine.EngineId ? CalculationMode.Normal
                : output.Engine == ExteriorLightingEngine.EngineId ? CalculationMode.Exterior : CalculationMode.Emergency;

        public CalculationJobOutput Compute(CalculationJobInput input, CancellationToken token, IProgress<double> progress) =>
            (input.Mode == CalculationMode.Normal ? new RoomLightingEngine()
                : input.Mode == CalculationMode.Exterior ? new ExteriorLightingEngine() : (ICalculationEngine)new DirectIlluminanceEngine()).Compute(input, token, progress);
    }
}
