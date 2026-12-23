using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LightCalcs.Domain;

namespace LightCalcs.Compute
{
    /// <summary>
    /// Light reflected between the surfaces of rooms (radiosity). Floors, ceilings and wall faces are divided into flat
    /// patches that reflect diffusely; the illuminance of every patch follows from its direct light and from all patches it
    /// sees. <see cref="Gather"/> then gives the reflected light at any point and direction.
    /// <list type="bullet">
    /// <item><description>
    /// The share of a point's view that a patch fills is exact for a flat polygon (Lambert's formula), so in a closed room
    /// the shares add up to one and no light is lost or made by the division into patches.
    /// </description></item>
    /// <item><description>
    /// Rooms that see each other (a room separation line, an opening, a low screen, a missing wall) are solved together,
    /// the others one by one. Walls and screens inside them hide patches; the hidden share is found with rays.
    /// </description></item>
    /// <item><description>A room edge without a wall, and glazing, reflect nothing.</description></item>
    /// </list>
    /// </summary>
    internal sealed class RoomRadiosity
    {
        /// <summary>Smallest side of a patch, metres. Larger rooms get larger patches (<see cref="MaxPatches"/>).</summary>
        public const double PatchM = 0.25;

        /// <summary>About the most patches solved together: the time and the memory grow with its square.</summary>
        public const int MaxPatches = 3500;

        /// <summary>Points sit this far in front of a surface, so its own wall never hides them.</summary>
        const double SkinM = 0.001;

        /// <summary>A piece of a surface: one polygon, or several when the floor's outline cuts it (holes have <see cref="Signs"/> -1).</summary>
        internal sealed class Patch
        {
            public Vec3[][] Rings;
            public double[] Signs;
            public Vec3 Normal, Centre;
            /// <summary>The cell the patch was cut from: one corner and its two sides. The patch fills it unless the outline cuts it.</summary>
            public Vec3 CellAt, CellU, CellV;
            /// <summary>The wall a wall patch belongs to; null for floors and ceilings.</summary>
            public ComputeWall Wall;
            /// <summary>Points for the direct light and for the test of what hides the patch, just in front of the surface.</summary>
            public Vec3[] Samples;
            public double AreaM2, SizeM, Reflectance;
            public int Room;
            public SurfaceKind Kind;
            /// <summary>Illuminance (lx), direct and total, as new.</summary>
            public double Direct, Total;
            /// <summary>The same from each luminaire group alone; null without groups.</summary>
            public double[] DirectOf, TotalOf;
        }

        internal enum SurfaceKind { Floor, Ceiling, Wall }

        internal sealed class Group
        {
            public List<int> Rooms = new List<int>();
            public Patch[] Patches;
            /// <summary>Walls that can hide something inside the group; empty for a plain convex room.</summary>
            public List<ComputeWall> Screens = new List<ComputeWall>();
        }

        readonly List<Group> _groups = new List<Group>();
        readonly Group[] _groupOf;

        public IReadOnlyList<Group> Groups => _groups;

        /// <summary>Length of the rooms' edges without a wall and without a room behind them, metres: no light is reflected there.</summary>
        public double OpenEdgeM { get; private set; }

        /// <summary>
        /// Divides the rooms' surfaces into patches. <paramref name="walls"/> are the job's walls without openings, their
        /// ends as in <see cref="AtCorners"/>. <paramref name="height"/> is the ceiling height of a room, metres.
        /// </summary>
        public RoomRadiosity(IList<RoomPolygon> rooms, List<ComputeWall> walls, NormalLighting reflectances, Func<int, double> height, double patchM = PatchM)
        {
            _groupOf = new Group[rooms.Count];
            var faces = walls.SelectMany(w => Faces(w, rooms)).ToList();
            int[] parent = Connect(rooms, walls);
            foreach (IGrouping<int, int> g in Enumerable.Range(0, rooms.Count).Where(i => rooms[i].Vertices.Count >= 3).GroupBy(i => Root(parent, i)))
            {
                var group = new Group { Rooms = g.ToList() };
                List<Face> own = faces.Where(f => group.Rooms.Contains(f.Room)).ToList();
                double area = group.Rooms.Sum(i => 2 * rooms[i].Area) + own.Sum(f => (f.To - f.From) * FaceHeight(f, rooms, height));
                double size = Math.Max(patchM, Math.Sqrt(area / MaxPatches));
                var patches = new List<Patch>();
                foreach (int i in group.Rooms)
                {
                    RoomPolygon r = rooms[i];
                    AddHorizontal(patches, r, i, r.FloorElevationM, SurfaceKind.Floor, reflectances.FloorReflectance, size);
                    AddHorizontal(patches, r, i, r.FloorElevationM + height(i), SurfaceKind.Ceiling, reflectances.CeilingReflectance, size);
                }
                foreach (Face f in own) AddWall(patches, f, rooms[f.Room], height(f.Room), f.Wall.Kind == WallKind.Glazing ? 0 : reflectances.WallReflectance, size);
                group.Patches = patches.ToArray();
                if (group.Rooms.Count > 1 || !IsPlainConvex(rooms[group.Rooms[0]], walls))
                    group.Screens = walls.Where(w => IsNear(w, group.Rooms.Select(i => rooms[i]))).ToList();
                _groups.Add(group);
                foreach (int i in group.Rooms) _groupOf[i] = group;
            }
        }

        public Group GroupOf(int room) => room >= 0 && room < _groupOf.Length ? _groupOf[room] : null;

        /// <summary>
        /// Solves every group from the patches' <see cref="Patch.Direct"/>. <paramref name="step"/> is called after each part of
        /// the work with the share done (0..1).
        /// </summary>
        public void Solve(CancellationToken token, Action<double> step)
        {
            double all = _groups.Sum(g => (double)g.Patches.Length * g.Patches.Length), before = 0;
            foreach (Group g in _groups)
            {
                Patch[] p = g.Patches;
                int n = p.Length;
                var seen = new float[n][];
                int done = 0;
                double own = (double)n * n;
                if (n > 0 && p.Any(x => x.Direct > 0))
                {
                    Parallel.For(0, n, new ParallelOptions { CancellationToken = token }, i =>
                    {
                        var row = new float[n];
                        Vec3 at = p[i].Centre + p[i].Normal * SkinM;
                        for (int j = 0; j < n; j++)
                            if (j != i && p[j].Reflectance > 0) row[j] = (float)(p[j].Reflectance * View(at, p[i].Normal, p[j], g.Screens));
                        seen[i] = row;
                        int k = Interlocked.Increment(ref done);
                        if (k % 100 == 0) step?.Invoke((before + own * k / n) / all);
                    });
                    double highest = p.Max(x => x.Reflectance);
                    double[] e = Reflect(p.Select(x => x.Direct).ToArray(), seen, highest, token);
                    for (int i = 0; i < n; i++) p[i].Total = e[i];
                    int groups = p[0].DirectOf?.Length ?? 0;
                    foreach (Patch x in p) x.TotalOf = groups > 0 ? new double[groups] : null;
                    for (int k = 0; k < groups; k++)
                    {
                        if (p.All(x => x.DirectOf[k] <= 0)) continue;
                        e = Reflect(p.Select(x => x.DirectOf[k]).ToArray(), seen, highest, token);
                        for (int i = 0; i < n; i++) p[i].TotalOf[k] = e[i];
                    }
                }
                before += own;
                step?.Invoke(before / all);
            }
        }

        /// <summary>What the patches get in the end from their direct light, when each reflects to those it sees.</summary>
        static double[] Reflect(double[] direct, float[][] seen, double highest, CancellationToken token)
        {
            int n = direct.Length;
            double[] e = direct;
            // Each round adds one more reflection. The share left shrinks at least by the highest reflectance
            for (int round = 0; round < 1000 && highest > 0; round++)
            {
                token.ThrowIfCancellationRequested();
                var next = new double[n];
                double[] now = e;
                Parallel.For(0, n, i =>
                {
                    double sum = direct[i];
                    float[] row = seen[i];
                    for (int j = 0; j < n; j++) sum += row[j] * now[j];
                    next[i] = sum;
                });
                double change = 0, max = 0;
                for (int i = 0; i < n; i++) { change = Math.Max(change, Math.Abs(next[i] - e[i])); max = Math.Max(max, next[i]); }
                e = next;
                if (change * highest / (1 - highest) < 1e-5 * max) break;
            }
            return e;
        }

        /// <summary>
        /// Reflected illuminance (lx) at a point of a room, on planes facing each of <paramref name="normals"/> (unit vectors).
        /// </summary>
        public double[] Gather(int room, Vec3 at, params Vec3[] normals) => GatherOf(room, at, null, normals);

        /// <summary><see cref="Gather"/> that also adds each luminaire group's part to <paramref name="ofGroups"/>[group][normal] when given.</summary>
        public double[] GatherOf(int room, Vec3 at, double[][] ofGroups, Vec3[] normals)
        {
            var e = new double[normals.Length];
            Group g = GroupOf(room);
            if (g == null) return e;
            foreach (Patch p in g.Patches)
            {
                double exitance = p.Reflectance * p.Total;
                if (exitance <= 0) continue;
                double open = -1;
                for (int k = 0; k < normals.Length; k++)
                {
                    double f = Share(at, normals[k], p);
                    if (f <= 0) continue;
                    if (open < 0) open = Open(at, p, g.Screens);
                    e[k] += f * open * exitance;
                    if (ofGroups == null || p.TotalOf == null) continue;
                    for (int g2 = 0; g2 < ofGroups.Length; g2++) ofGroups[g2][k] += f * open * p.Reflectance * p.TotalOf[g2];
                }
            }
            return e;
        }

        /// <summary>
        /// Reflected cylindrical illuminance (lx) at a point of a room: the mean on vertical planes in all directions. A patch at
        /// a distance counts as a point, whose mean is I sin(gamma) / (pi d²); a near one is taken exactly in 16 directions.
        /// </summary>
        public double GatherCylindrical(int room, Vec3 at)
        {
            Group g = GroupOf(room);
            if (g == null) return 0;
            double e = 0;
            foreach (Patch p in g.Patches)
            {
                double exitance = p.Reflectance * p.Total;
                if (exitance <= 0) continue;
                Vec3 ray = at - p.Centre;
                double front = Vec3.Dot(p.Normal, ray);
                if (front <= 1e-9) continue;
                double d = ray.Length, share = 0;
                if (d > 3 * p.SizeM)
                    share = p.AreaM2 * front * Math.Sqrt(ray.X * ray.X + ray.Y * ray.Y) / (Math.PI * Math.PI * d * d * d * d);
                else
                    foreach (Vec3 n in Around) share += Share(at, n, p) / Around.Length;
                if (share > 0) e += share * Open(at, p, g.Screens) * exitance;
            }
            return e;
        }

        static readonly Vec3[] Around = Enumerable.Range(0, 16).Select(i => new Vec3(Math.Cos((i + 0.5) * Math.PI / 8), Math.Sin((i + 0.5) * Math.PI / 8), 0)).ToArray();

        // ------------------------------------------------------------------ what a point sees

        static double View(Vec3 at, Vec3 normal, Patch p, List<ComputeWall> screens)
        {
            double f = Share(at, normal, p);
            return f <= 0 ? 0 : f * Open(at, p, screens);
        }

        /// <summary>Share of a patch that no wall hides from the point: four rays, and 64 when only some of them get through.</summary>
        static double Open(Vec3 at, Patch p, List<ComputeWall> screens)
        {
            if (screens.Count == 0) return 1;
            int open = 0;
            foreach (Vec3 s in p.Samples) if (!DirectIlluminanceEngine.IsBlocked(s, at, screens)) open++;
            Vec3[] ring = p.Rings[0];
            if (open == 0 || open == p.Samples.Length || p.Samples.Length < 4 || ring.Length != 4) return (double)open / p.Samples.Length;
            const int n = 8;
            Vec3 u = ring[1] - ring[0], v = ring[3] - ring[0], start = ring[0] + p.Normal * SkinM;
            open = 0;
            for (int i = 0; i < n; i++)
                for (int k = 0; k < n; k++)
                    if (!DirectIlluminanceEngine.IsBlocked(start + u * ((i + 0.5) / n) + v * ((k + 0.5) / n), at, screens)) open++;
            return (double)open / (n * n);
        }

        /// <summary>
        /// Illuminance at a point, on a plane facing <paramref name="normal"/>, from a patch with an exitance of 1 lm/m² that
        /// nothing hides: Lambert's formula for a polygon, cut at the plane's horizon.
        /// </summary>
        internal static double Share(Vec3 at, Vec3 normal, Patch p)
        {
            if (Vec3.Dot(p.Normal, at - p.Rings[0][0]) <= 1e-9) return 0;     // behind the patch
            double sum = 0;
            for (int i = 0; i < p.Rings.Length; i++) sum += p.Signs[i] * Share(at, normal, p.Rings[i]);
            return Math.Max(0, sum);
        }

        static double Share(Vec3 at, Vec3 normal, Vec3[] ring)
        {
            int n = ring.Length, front = 0;
            for (int i = 0; i < n; i++) if (Vec3.Dot(ring[i] - at, normal) >= 0) front++;
            if (front == 0) return 0;

            double sum = 0;
            Vec3 first = Vec3.Zero, last = Vec3.Zero;
            bool any = false;
            void Next(Vec3 v)
            {
                if (any) sum += Edge(last, v, normal); else { first = v; any = true; }
                last = v;
            }
            for (int i = 0; i < n; i++)
            {
                Vec3 a = ring[i] - at;
                double da = Vec3.Dot(a, normal);
                if (da >= 0) Next(a);
                if (front == n) continue;
                Vec3 b = ring[(i + 1) % n] - at;
                double db = Vec3.Dot(b, normal);
                if ((da >= 0) != (db >= 0)) Next(a + (b - a) * (da / (da - db)));
            }
            sum += Edge(last, first, normal);
            return Math.Abs(sum) / (2 * Math.PI);
        }

        static double Edge(Vec3 a, Vec3 b, Vec3 normal)
        {
            Vec3 c = Vec3.Cross(a, b);
            double len = c.Length;
            return len < 1e-14 ? 0 : Math.Atan2(len, Vec3.Dot(a, b)) * Vec3.Dot(c, normal) / len;
        }

        // ------------------------------------------------------------------ floors and ceilings

        static void AddHorizontal(List<Patch> patches, RoomPolygon room, int index, double z, SurfaceKind kind, double reflectance, double size)
        {
            // Cells along the room's longest edge, so a turned room is divided like a straight one
            Vec2 u = LongestEdge(room);
            var v = new Vec2(-u.Y, u.X);
            double u0 = room.Vertices.Min(p => Vec2.Dot(p, u)), u1 = room.Vertices.Max(p => Vec2.Dot(p, u));
            double v0 = room.Vertices.Min(p => Vec2.Dot(p, v)), v1 = room.Vertices.Max(p => Vec2.Dot(p, v));
            int nu = Count(u1 - u0, size), nv = Count(v1 - v0, size);
            double du = (u1 - u0) / nu, dv = (v1 - v0) / nv;
            Vec3 normal = kind == SurfaceKind.Floor ? Vec3.UnitZ : -Vec3.UnitZ;
            List<List<Vec2>> rings = room.Rings().Where(r => r.Count >= 3).Select(r => r.Select(p => new Vec2(Vec2.Dot(p, u), Vec2.Dot(p, v))).ToList()).ToList();
            Vec2 Back(double a, double b) => u * a + v * b;
            for (int i = 0; i < nu; i++)
                for (int j = 0; j < nv; j++)
                {
                    double a = u0 + i * du, b = v0 + j * dv;
                    var pieces = new List<Vec3[]>();
                    var signs = new List<double>();
                    double area = 0, ca = 0, cb = 0;
                    for (int r = 0; r < rings.Count; r++)
                    {
                        List<Vec2> cut = Cut(rings[r], a, a + du, b, b + dv);
                        if (cut.Count < 3) continue;
                        Moments(cut, out double s, out double ma, out double mb);
                        double turn = (r == 0 ? 1 : -1) * Math.Sign(s);
                        if (Math.Abs(s) < 1e-7) continue;
                        area += turn * s; ca += turn * ma; cb += turn * mb;
                        pieces.Add(cut.Select(q => { Vec2 w = Back(q.X, q.Y); return new Vec3(w.X, w.Y, z); }).ToArray());
                        signs.Add(r == 0 ? 1 : -1);
                    }
                    if (area < 1e-6 || signs.Count == 0 || signs[0] < 0) continue;
                    Vec2 corner = Back(a, b), alongU = u * du, alongV = v * dv;
                    var inside = new List<Vec2>();
                    foreach (double fa in new[] { 0.25, 0.75 })
                        foreach (double fb in new[] { 0.25, 0.75 })
                        {
                            Vec2 q = Back(a + fa * du, b + fb * dv);
                            if (room.ContainsPoint(q)) inside.Add(q);
                        }
                    Vec2 centre = Back(ca / area, cb / area);
                    if (!room.ContainsPoint(centre))
                    {
                        if (inside.Count == 0) continue;                    // a sliver along the outline
                        centre = inside[0];
                    }
                    if (inside.Count < 4 || area < 0.99 * du * dv) { inside.Clear(); inside.Add(centre); }
                    patches.Add(new Patch
                    {
                        Rings = pieces.ToArray(), Signs = signs.ToArray(), Normal = normal, AreaM2 = area, SizeM = Math.Max(du, dv),
                        Centre = new Vec3(centre.X, centre.Y, z), Samples = inside.Select(q => new Vec3(q.X, q.Y, z) + normal * SkinM).ToArray(),
                        Reflectance = reflectance, Room = index, Kind = kind,
                        CellAt = new Vec3(corner.X, corner.Y, z), CellU = new Vec3(alongU.X, alongU.Y, 0), CellV = new Vec3(alongV.X, alongV.Y, 0)
                    });
                }
        }

        /// <summary>Unit vector along the longest edge of a room's outline.</summary>
        internal static Vec2 LongestEdge(RoomPolygon room)
        {
            Vec2 best = new Vec2(1, 0);
            double longest = 1e-9;
            for (int i = 0; i < room.Vertices.Count; i++)
            {
                Vec2 d = room.Vertices[(i + 1) % room.Vertices.Count] - room.Vertices[i];
                if (d.Length > longest + 1e-9) { longest = d.Length; best = d * (1 / longest); }
            }
            return best;
        }

        static int Count(double length, double size) => Math.Max(1, (int)Math.Ceiling(length / size - 1e-6));

        /// <summary>The part of a polygon inside a rectangle (Sutherland-Hodgman; doubled edges of a concave polygon cancel out).</summary>
        static List<Vec2> Cut(List<Vec2> ring, double x0, double x1, double y0, double y1)
        {
            List<Vec2> p = ring;
            foreach ((bool x, double at, double side) in new[] { (true, x0, 1.0), (true, x1, -1.0), (false, y0, 1.0), (false, y1, -1.0) })
            {
                var next = new List<Vec2>();
                for (int i = 0; i < p.Count; i++)
                {
                    Vec2 a = p[i], b = p[(i + 1) % p.Count];
                    double da = side * ((x ? a.X : a.Y) - at), db = side * ((x ? b.X : b.Y) - at);
                    if (da >= 0) next.Add(a);
                    if ((da >= 0) != (db >= 0)) next.Add(a + (b - a) * (da / (da - db)));
                }
                p = next;
                if (p.Count == 0) break;
            }
            return p;
        }

        static void Moments(List<Vec2> ring, out double area, out double x, out double y)
        {
            area = x = y = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                Vec2 a = ring[i], b = ring[(i + 1) % ring.Count];
                double c = Vec2.Cross(a, b);
                area += c / 2; x += (a.X + b.X) * c / 6; y += (a.Y + b.Y) * c / 6;
            }
        }

        // ------------------------------------------------------------------ walls

        /// <summary>A stretch of one side of a wall that faces a room, metres along the wall from its start.</summary>
        sealed class Face
        {
            public ComputeWall Wall;
            public Vec2 Normal;
            public double From, To;
            public int Room;
        }

        /// <summary>
        /// The parts of both sides of a wall that face a room. The room's outline may run along the wall's line or along its
        /// face, so both are tried in front of the line.
        /// </summary>
        static IEnumerable<Face> Faces(ComputeWall w, IList<RoomPolygon> rooms)
        {
            Vec2 d = w.End - w.Start;
            double len = d.Length;
            if (len < 1e-6) yield break;
            Vec2 u = d * (1 / len);
            foreach (double side in new[] { 1.0, -1.0 })
            {
                var n = new Vec2(-u.Y * side, u.X * side);
                double[] offsets = { 0.005, w.HalfThicknessM + 0.02 };
                // Where the outlines cross either line; between two crossings the answer does not change
                var cuts = new List<double> { 0, len };
                foreach (double off in offsets)
                    foreach (List<Vec2> ring in rooms.SelectMany(r => r.Rings()))
                        for (int i = 0; i < ring.Count; i++)
                        {
                            Vec2 a = ring[i] - w.Start - n * off, b = ring[(i + 1) % ring.Count] - w.Start - n * off;
                            double ya = Vec2.Cross(u, a), yb = Vec2.Cross(u, b);
                            if ((ya > 0) == (yb > 0)) continue;
                            double s = Vec2.Dot(a + (b - a) * (ya / (ya - yb)), u);
                            if (s > 0 && s < len) cuts.Add(s);
                        }
                cuts.Sort();
                Face open = null;
                for (int i = 1; i < cuts.Count; i++)
                {
                    if (cuts[i] - cuts[i - 1] < 1e-6) continue;
                    Vec2 mid = w.Start + u * ((cuts[i] + cuts[i - 1]) / 2);
                    int room = -1;
                    foreach (double off in offsets)
                        for (int r = 0; r < rooms.Count && room < 0; r++)
                            if (rooms[r].ContainsPoint(mid + n * off) && IsAtFloor(w, rooms[r])) room = r;
                    if (open != null && open.Room == room) { open.To = cuts[i]; continue; }
                    if (open != null) yield return open;
                    open = room < 0 ? null : new Face { Wall = w, Normal = n, From = cuts[i - 1], To = cuts[i], Room = room };
                }
                if (open != null) yield return open;
            }
        }

        static bool IsAtFloor(ComputeWall w, RoomPolygon r) => Math.Abs(w.BaseElevationM - r.FloorElevationM) < RunPreflight.LevelToleranceM;

        static double FaceHeight(Face f, IList<RoomPolygon> rooms, Func<int, double> height) =>
            f.Wall.HeightM > 0 ? Math.Min(f.Wall.HeightM, height(f.Room)) : height(f.Room);

        static void AddWall(List<Patch> patches, Face f, RoomPolygon room, double ceiling, double reflectance, double size)
        {
            double h = f.Wall.HeightM > 0 ? Math.Min(f.Wall.HeightM, ceiling) : ceiling;
            double len = f.To - f.From;
            if (len < 1e-3 || h <= 0) return;
            int nu = Count(len, size), nz = Count(h, size);
            double du = len / nu, dz = h / nz, z0 = room.FloorElevationM;
            Vec2 u = (f.Wall.End - f.Wall.Start) * (1 / (f.Wall.End - f.Wall.Start).Length);
            var normal = new Vec3(f.Normal.X, f.Normal.Y, 0);
            Vec3 At(double s, double z) { Vec2 p = f.Wall.Start + u * (f.From + s); return new Vec3(p.X, p.Y, z0 + z); }
            for (int i = 0; i < nu; i++)
                for (int k = 0; k < nz; k++)
                {
                    double s = i * du, z = k * dz;
                    patches.Add(new Patch
                    {
                        Rings = new[] { new[] { At(s, z), At(s + du, z), At(s + du, z + dz), At(s, z + dz) } }, Signs = new[] { 1.0 },
                        Normal = normal, Centre = At(s + du / 2, z + dz / 2), AreaM2 = du * dz, SizeM = Math.Max(du, dz),
                        Samples = new[] { (0.25, 0.25), (0.75, 0.25), (0.25, 0.75), (0.75, 0.75) }
                            .Select(q => At(s + q.Item1 * du, z + q.Item2 * dz) + normal * SkinM).ToArray(),
                        Reflectance = reflectance, Room = f.Room, Kind = SurfaceKind.Wall, Wall = f.Wall,
                        CellAt = At(s, z), CellU = At(s + du, z) - At(s, z), CellV = new Vec3(0, 0, dz)
                    });
                }
        }

        /// <summary>
        /// The walls with the ends that were lengthened to bridge gaps (<see cref="JobInputBuilder.WallEndExtensionM"/>) cut
        /// back to a room's corner: at an inner corner the extra length would stand in the room.
        /// </summary>
        public static List<ComputeWall> AtCorners(IEnumerable<ComputeWall> walls, IList<RoomPolygon> rooms)
        {
            const double tolerance = 0.02;
            List<Vec2> corners = rooms.SelectMany(r => r.Rings()).SelectMany(r => r).ToList();
            Vec2 End(Vec2 end, Vec2 other)
            {
                Vec2 d = end - other;
                if (d.Length <= 2 * JobInputBuilder.WallEndExtensionM) return end;
                Vec2 at = end - d * (JobInputBuilder.WallEndExtensionM / d.Length);
                foreach (Vec2 c in corners) if (Vec2.Distance(c, at) < tolerance) return at;
                return end;
            }
            return walls.Select(w => new ComputeWall
            {
                Start = End(w.Start, w.End), End = End(w.End, w.Start), Kind = w.Kind, HalfThicknessM = w.HalfThicknessM,
                HeightM = w.HeightM, BaseElevationM = w.BaseElevationM, IsObstacle = w.IsObstacle
            }).ToList();
        }

        // ------------------------------------------------------------------ which rooms see each other

        static int Root(int[] parent, int i) { while (parent[i] != i) i = parent[i]; return i; }

        /// <summary>
        /// Joins rooms with a common edge that no full-height wall covers. Points every 0.1 m along each edge look for the room
        /// just behind it. Adds up the edges that have neither (<see cref="OpenEdgeM"/>).
        /// </summary>
        int[] Connect(IList<RoomPolygon> rooms, List<ComputeWall> walls)
        {
            const double behind = 0.03, step = 0.1;
            int[] parent = Enumerable.Range(0, rooms.Count).ToArray();
            for (int i = 0; i < rooms.Count; i++)
            {
                RoomPolygon room = rooms[i];
                foreach (List<Vec2> ring in room.Rings())
                    for (int k = 0; k < ring.Count; k++)
                    {
                        Vec2 a = ring[k], d = ring[(k + 1) % ring.Count] - a;
                        double len = d.Length;
                        if (len < 1e-6) continue;
                        var n = new Vec2(-d.Y / len, d.X / len);
                        int count = Count(len, step);
                        for (int s = 0; s < count; s++)
                        {
                            Vec2 p = a + d * ((s + 0.5) / count);
                            Vec2 front = p + n * behind, back = p - n * behind;
                            if (!room.ContainsPoint(front)) { Vec2 t = front; front = back; back = t; }
                            // A wall may be drawn on its centre line, half its thickness from the room's edge
                            List<ComputeWall> at = walls.Where(w => IsAtFloor(w, room) && DistanceTo(w, p) <= w.HalfThicknessM + 0.02).ToList();
                            if (at.Any(w => w.HeightM <= 0)) continue;
                            int other = -1;
                            for (int r = 0; r < rooms.Count && other < 0; r++)
                                if (r != i && Math.Abs(rooms[r].FloorElevationM - room.FloorElevationM) < RunPreflight.LevelToleranceM && rooms[r].ContainsPoint(back)) other = r;
                            if (other >= 0) parent[Root(parent, other)] = Root(parent, i);
                            else if (at.Count == 0) OpenEdgeM += len / count;
                        }
                    }
            }
            return parent;
        }

        static double DistanceTo(ComputeWall w, Vec2 p)
        {
            Vec2 d = w.End - w.Start;
            double t = d.LengthSquared < 1e-12 ? 0 : Math.Max(0, Math.Min(1, Vec2.Dot(p - w.Start, d) / d.LengthSquared));
            return Vec2.Distance(p, w.Start + d * t);
        }

        /// <summary>A room whose surfaces all see each other: convex, without a hole and without a wall standing in it.</summary>
        static bool IsPlainConvex(RoomPolygon room, List<ComputeWall> walls)
        {
            if (room.Holes != null && room.Holes.Count > 0) return false;
            List<Vec2> v = room.Vertices;
            double turn = Math.Sign(room.SignedArea);
            for (int i = 0; i < v.Count; i++)
                if (turn * Vec2.Cross(v[(i + 1) % v.Count] - v[i], v[(i + 2) % v.Count] - v[(i + 1) % v.Count]) < -1e-6) return false;
            foreach (ComputeWall w in walls)
            {
                int n = Count((w.End - w.Start).Length, 0.1);
                for (int i = 0; i <= n; i++)
                {
                    Vec2 p = w.Start + (w.End - w.Start) * ((double)i / n);
                    if (!room.ContainsPoint(p)) continue;
                    for (int k = 0; ; k++)
                    {
                        if (k == v.Count) return false;                     // in the room and away from every edge
                        Vec2 a = v[k], b = v[(k + 1) % v.Count];
                        if (DistanceTo(new ComputeWall { Start = a, End = b }, p) < 0.005) break;
                    }
                }
            }
            return true;
        }

        static bool IsNear(ComputeWall w, IEnumerable<RoomPolygon> rooms)
        {
            const double margin = 0.1;
            return rooms.Any(r => Math.Max(w.Start.X, w.End.X) > r.BoundsMin.X - margin && Math.Min(w.Start.X, w.End.X) < r.BoundsMax.X + margin &&
                                  Math.Max(w.Start.Y, w.End.Y) > r.BoundsMin.Y - margin && Math.Min(w.Start.Y, w.End.Y) < r.BoundsMax.Y + margin);
        }
    }
}
