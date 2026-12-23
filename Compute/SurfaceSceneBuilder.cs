using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LightCalcs.Domain;

namespace LightCalcs.Compute
{
    /// <summary>
    /// Calculates the illuminance on the rooms' surfaces for the 3D view, from a job's input. It uses the engines' own
    /// luminaires, walls and reflected light, so the floor shows what a calculation on the floor gives. The grid results of
    /// the job are not touched: the 3D view can be made for any saved job, also an older one.
    /// </summary>
    public static class SurfaceSceneBuilder
    {
        /// <summary>Distance between the points on a surface where the direct light is calculated, metres (larger in large jobs).</summary>
        const double DetailM = 0.12;

        /// <summary>About the most points times luminaires.</summary>
        const double MaxWork = 12e6;

        /// <summary>Points along a side of a cell with the edge of a shadow in it.</summary>
        const int EdgeSteps = 17;

        /// <summary>Points sit this share of a cell inside it, so that a corner of the room is not on the next wall.</summary>
        const double Inset = 0.02;

        /// <summary>Height a luminaire's body is drawn with: the files do not tell how it looks.</summary>
        const double BodyM = 0.05;

        const int KeptScenes = 6;
        static readonly List<(string Key, SurfaceScene Scene)> Kept = new List<(string, SurfaceScene)>();

        /// <summary>
        /// The scene of a saved job; the last few are kept, because the report and the viewer ask again and again. Throws
        /// <see cref="InvalidOperationException"/> with a sentence for the user when it cannot be made.
        /// </summary>
        public static SurfaceScene ForJob(CalculationJobInput input, CancellationToken token, IProgress<double> progress = null)
        {
            string key = input.JobId ?? "";
            lock (Kept)
            {
                int i = key.Length == 0 ? -1 : Kept.FindIndex(k => k.Key == key);
                if (i >= 0)
                {
                    var hit = Kept[i];
                    Kept.RemoveAt(i);
                    Kept.Add(hit);
                    return hit.Scene;
                }
            }
            SurfaceScene scene = Build(input, token, progress);
            lock (Kept)
            {
                if (key.Length > 0 && Kept.All(k => k.Key != key)) Kept.Add((key, scene));
                if (Kept.Count > KeptScenes) Kept.RemoveAt(0);
            }
            return scene;
        }

        /// <summary>Calculates the scene.</summary>
        public static SurfaceScene Build(CalculationJobInput input, CancellationToken token, IProgress<double> progress = null)
        {
            List<RoomPolygon> rooms = input.Rooms ?? new List<RoomPolygon>();
            if (rooms.All(r => r.Vertices.Count < 3)) throw new InvalidOperationException("The calculation has no rooms to show.");
            bool reflected = input.Mode == CalculationMode.Normal;
            NormalLighting normal = input.SurfacesForPictures();
            bool outdoors = input.Mode == CalculationMode.Exterior;
            List<ComputeWall> walls = RoomRadiosity.AtCorners((input.Walls ?? new List<ComputeWall>()).Where(w => !w.IsOpening), rooms);
            List<DirectIlluminanceEngine.Emitter> emitters = DirectIlluminanceEngine.BuildEmitters(outdoors ? ExteriorLightingEngine.WithoutLevels(input) : input, walls, new List<string>(), out string error);
            if (error != null) throw new InvalidOperationException(error);

            double[] heights = RoomLightingEngine.Heights(input);
            var radiosity = new RoomRadiosity(rooms, walls, normal, i => heights[i]);
            // Without reflections the patches only carry the geometry
            if (reflected) RoomLightingEngine.LightSurfaces(radiosity, rooms, walls, emitters, true, token, s => progress?.Report(0.6 * s));

            var scene = new SurfaceScene { Rooms = rooms, CeilingHeights = heights, HasReflections = reflected, MaintenanceFactor = input.MaintenanceFactor };
            RoomRadiosity.Patch[] patches = radiosity.Groups.SelectMany(g => g.Patches).Where(p => !outdoors || p.Kind != RoomRadiosity.SurfaceKind.Ceiling).ToArray();
            double detail = DetailM, area = patches.Sum(p => p.CellU.Length * p.CellV.Length);
            double work = area / (detail * detail) * Math.Max(1, emitters.Count);
            if (work > MaxWork) detail *= Math.Sqrt(work / MaxWork);

            var pieces = new ScenePiece[patches.Length];
            var faces = new Dictionary<(int, RoomRadiosity.SurfaceKind, ComputeWall, bool), int>();
            // Neighbouring cells share the points on their common edge
            var points = new Dictionary<(long, long, long, long, int), int>();
            var where = new List<(Vec3 At, Vec3 Normal, int Room)>();
            var indices = new int[patches.Length][];
            for (int i = 0; i < patches.Length; i++)
            {
                RoomRadiosity.Patch p = patches[i];
                Vec3 side = p.Normal;
                var key = (p.Room, p.Kind, p.Wall, p.Wall != null && Vec3.Dot(side, new Vec3(1, 0.001, 0)) > 0);
                if (!faces.TryGetValue(key, out int face)) faces[key] = face = faces.Count + 1;
                int steps = Math.Max(2, Math.Min(9, (int)Math.Ceiling(Math.Max(p.CellU.Length, p.CellV.Length) / detail - 1e-6) + 1));
                var piece = pieces[i] = new ScenePiece
                {
                    At = p.CellAt, U = p.CellU, V = p.CellV, Normal = p.Normal, Room = p.Room, Face = face, Reflectance = p.Reflectance, AreaM2 = p.AreaM2, Steps = steps,
                    Part = p.Kind == RoomRadiosity.SurfaceKind.Floor ? ScenePart.Floor : p.Kind == RoomRadiosity.SurfaceKind.Ceiling ? ScenePart.Ceiling
                        : p.Wall.Kind == WallKind.Glazing ? ScenePart.Glazing : ScenePart.Wall
                };
                if (p.Kind != RoomRadiosity.SurfaceKind.Wall && (p.Rings.Length > 1 || p.AreaM2 < 0.999 * p.CellU.Length * p.CellV.Length))
                    piece.Rings = p.Rings.Select(r => r.Select(q => Share(q - p.CellAt, p.CellU, p.CellV)).ToArray()).ToArray();
                indices[i] = Place(piece, points, where);
            }
            scene.Pieces.AddRange(pieces);

            // Direct light at every point; the reflected light changes slowly, so the cells' corners are enough for it
            var direct = new List<double>();
            var indirect = new List<double>();
            var seen = new List<long>();                    // which luminaires light the point, as a hash
            void Light(double from, double to)
            {
                int first = direct.Count, count = where.Count - first, done = 0, step = Math.Max(1, count / 40);
                var corner = new bool[where.Count];
                if (reflected)
                    for (int i = 0; i < pieces.Length; i++)
                    {
                        int n = pieces[i].Steps;
                        foreach (int k in new[] { 0, n - 1, n * (n - 1), n * n - 1 }) if (indices[i][k] >= 0) corner[indices[i][k]] = true;
                    }
                double[] d = new double[count], r = new double[count];
                var lit = new long[count];
                Parallel.For(0, count, new ParallelOptions { CancellationToken = token }, i =>
                {
                    var (at, facing, room) = where[first + i];
                    double e = 0;
                    for (int k = 0; k < emitters.Count; k++)
                    {
                        if (emitters[k].IsOnOtherLevel(rooms[room])) continue;
                        double one = DirectIlluminanceEngine.Illuminance(emitters[k], at, facing, walls, RoomLightingEngine.CoarsePart);
                        if (one > 0) lit[i] ^= unchecked((k + 1) * 0x1E3779B97F4A7C15L);
                        e += one;
                    }
                    d[i] = e;
                    if (corner[first + i]) r[i] = radiosity.Gather(room, at, facing)[0];
                    int n = Interlocked.Increment(ref done);
                    if (n % step == 0) progress?.Report(from + (to - from) * n / count);
                });
                direct.AddRange(d);
                seen.AddRange(lit);
                indirect.AddRange(r);
            }
            double start = reflected ? 0.6 : 0;
            Light(start, start + 0.8 * (1 - start));

            // The edges of shadows need more points
            double highest = direct.Count > 0 ? direct.Max() : 0;
            int[] edges = Enumerable.Range(0, pieces.Length).Where(i => HasShadowEdge(pieces[i].Steps, indices[i], direct, seen, highest)).ToArray();
            if ((double)edges.Length * EdgeSteps * EdgeSteps * Math.Max(1, emitters.Count) <= MaxWork)
            {
                foreach (int i in edges)
                {
                    pieces[i].Steps = EdgeSteps;
                    indices[i] = Place(pieces[i], points, where);
                }
                Light(start + 0.8 * (1 - start), 1);
            }

            double factor = input.MaintenanceFactor ?? 1;
            for (int i = 0; i < pieces.Length; i++) pieces[i].Lux = Values(pieces[i].Steps, indices[i], direct, reflected ? indirect : null, factor);
            foreach (DirectIlluminanceEngine.Emitter m in emitters) AddLuminaire(scene, m, rooms, heights);
            scene.LightAt = (room, at, facing) =>
            {
                double[] e = reflected ? radiosity.Gather(room, at, facing) : new double[facing.Length];
                foreach (DirectIlluminanceEngine.Emitter m in emitters)
                    if (!m.IsOnOtherLevel(rooms[room]))
                        for (int i = 0; i < facing.Length; i++) e[i] += DirectIlluminanceEngine.Illuminance(m, at, facing[i], walls, RoomLightingEngine.CoarsePart);
                for (int i = 0; i < e.Length; i++) e[i] *= factor;
                return e;
            };
            return scene;
        }

        /// <summary>Whether the direct light jumps between two neighbouring points of a piece, or a luminaire that counts lights only one of them.</summary>
        static bool HasShadowEdge(int n, int[] at, List<double> direct, List<long> seen, double highest)
        {
            bool Jump(int a, int b)
            {
                if (a < 0 || b < 0) return false;
                double x = direct[a], y = direct[b], d = Math.Abs(x - y);
                return seen[a] != seen[b] ? d > 0.002 * highest : d > 0.01 * highest && d > 0.25 * Math.Max(x, y);
            }
            for (int k = 0; k < n; k++)
                for (int i = 0; i < n; i++)
                    if ((i + 1 < n && Jump(at[k * n + i], at[k * n + i + 1])) || (k + 1 < n && Jump(at[k * n + i], at[(k + 1) * n + i]))) return true;
            return false;
        }

        static Vec2 Share(Vec3 d, Vec3 u, Vec3 v) => new Vec2(Vec3.Dot(d, u) / u.LengthSquared, Vec3.Dot(d, v) / v.LengthSquared);

        /// <summary>The points of a piece; -1 where the cell is outside the surface.</summary>
        static int[] Place(ScenePiece p, Dictionary<(long, long, long, long, int), int> points, List<(Vec3 At, Vec3 Normal, int Room)> where)
        {
            int n = p.Steps;
            var result = new int[n * n];
            long R(double v) => (long)Math.Round(v * 1000);
            for (int k = 0; k < n; k++)
                for (int i = 0; i < n; i++)
                {
                    double s = (double)i / (n - 1), t = (double)k / (n - 1);
                    double si = Math.Max(Inset, Math.Min(1 - Inset, s)), ti = Math.Max(Inset, Math.Min(1 - Inset, t));
                    if (p.Rings != null && !p.Contains(si, ti)) { result[k * n + i] = -1; continue; }
                    Vec3 exact = p.At + p.U * s + p.V * t;
                    var key = (R(exact.X), R(exact.Y), R(exact.Z), R(p.Normal.X) * 10000 + R(p.Normal.Y), p.Room);
                    if (!points.TryGetValue(key, out int index))
                    {
                        points[key] = index = where.Count;
                        where.Add((p.At + p.U * si + p.V * ti + p.Normal * 0.001, p.Normal, p.Room));
                    }
                    result[k * n + i] = index;
                }
            return result;
        }

        static float[] Values(int n, int[] at, List<double> direct, List<double> indirect, double factor)
        {
            var values = new double[n * n];
            double Corner(int k) => at[k] >= 0 ? indirect[at[k]] : double.NaN;
            double a = 0, b = 0, c = 0, d = 0;
            if (indirect != null)
            {
                double[] q = { Corner(0), Corner(n - 1), Corner(n * (n - 1)), Corner(n * n - 1) };
                double[] known = q.Where(v => !double.IsNaN(v)).ToArray();
                double mean = known.Length > 0 ? known.Average() : 0;
                for (int k = 0; k < 4; k++) if (double.IsNaN(q[k])) q[k] = mean;
                a = q[0]; b = q[1]; c = q[2]; d = q[3];
            }
            for (int k = 0; k < n; k++)
                for (int i = 0; i < n; i++)
                {
                    double s = (double)i / (n - 1), t = (double)k / (n - 1);
                    int p = at[k * n + i];
                    values[k * n + i] = p < 0 ? double.NaN : factor * (direct[p] + (a * (1 - s) + b * s) * (1 - t) + (c * (1 - s) + d * s) * t);
                }
            // Beyond the outline the nearest value inside goes on, so the edge does not fade
            var result = new float[n * n];
            for (int k = 0; k < n; k++)
                for (int i = 0; i < n; i++)
                {
                    double v = values[k * n + i], nearest = double.PositiveInfinity;
                    if (double.IsNaN(v))
                    {
                        v = 0;
                        for (int y = 0; y < n; y++)
                            for (int x = 0; x < n; x++)
                            {
                                double far = (x - i) * (x - i) + (y - k) * (y - k);
                                if (far < nearest && !double.IsNaN(values[y * n + x])) { nearest = far; v = values[y * n + x]; }
                            }
                    }
                    result[k * n + i] = (float)v;
                }
            return result;
        }

        // ------------------------------------------------------------------ luminaires

        static void AddLuminaire(SurfaceScene scene, DirectIlluminanceEngine.Emitter m, List<RoomPolygon> rooms, double[] heights)
        {
            for (int k = 0; k < m.PlaceCount; k++) AddLuminaire(scene, m, m.Place(k), rooms, heights);
        }

        /// <summary>A luminaire, or one of its light parts, as a flat box behind its luminous opening, in the opening's size (0.1 m when the file gives none).</summary>
        static void AddLuminaire(SurfaceScene scene, DirectIlluminanceEngine.Emitter m, Vec3 centre, List<RoomPolygon> rooms, double[] heights)
        {
            int room = -1;
            for (int i = 0; i < rooms.Count && room < 0; i++)
                if (!m.IsOnOtherLevel(rooms[i]) && (rooms[i].ContainsLuminairePosition(m.Centre) ||
                    rooms[i].ContainsLuminairePosition(m.Centre + m.Axis * 0.15))) room = i;
            bool round = m.Round || m.AlongC0 <= 0;
            double a = m.AlongC0 > 0 ? m.AlongC0 : 0.1, b = m.AlongC90 > 0 ? m.AlongC90 : 0.1, h = Math.Max(BodyM, m.HeightM);
            // In front of the surface it is mounted on, or the ceiling would hide it
            Vec3 front = centre + m.ShadowOffset + m.Axis * 0.004, back = front - m.Axis * h;
            if (room >= 0 && m.Axis.Z < -0.9)
            {
                double ceiling = rooms[room].FloorElevationM + heights[room];
                if (m.Centre.Z > ceiling - 0.004 && m.Centre.Z < ceiling + 0.3) { front = new Vec3(front.X, front.Y, ceiling - 0.004); back = front - m.Axis * h; }
            }
            int face = -1 - 3 * (scene.Pieces.Count + 1);
            void Add(Vec3 middleOf, Vec3 u, Vec3 v, Vec3 normal, ScenePart part, bool ellipse, int id) => scene.Pieces.Add(new ScenePiece
            {
                At = middleOf - u * 0.5 - v * 0.5, U = u, V = v, Normal = normal, Part = part, Room = room, Face = id, LuminaireKey = m.Source.LuminaireKey, IsRound = ellipse, AreaM2 = u.Length * v.Length
            });
            Add(front, m.C0 * a, m.C90 * b, m.Axis, m.Dimming > 0 ? ScenePart.LuminousOpening : ScenePart.Luminaire, round, face);
            Add(back, m.C0 * a, m.C90 * b, -m.Axis, ScenePart.Luminaire, round, face - 1);
            Vec3 middle = (front + back) * 0.5, deep = m.Axis * h;
            if (round)
            {
                const int n = 20;
                Vec3 Rim(double w) => m.C0 * (a / 2 * Math.Cos(w)) + m.C90 * (b / 2 * Math.Sin(w));
                for (int i = 0; i < n; i++)
                {
                    Vec3 p = Rim(2 * Math.PI * i / n), q = Rim(2 * Math.PI * (i + 1) / n), mid = (p + q) * 0.5;
                    Vec3 out1 = Vec3.Cross(q - p, m.Axis).Normalized();
                    Add(middle + mid, q - p, deep, Vec3.Dot(out1, mid) < 0 ? -out1 : out1, ScenePart.Luminaire, false, face - 2);
                }
                return;
            }
            foreach (double side in new[] { 1.0, -1.0 })
            {
                Add(middle + m.C0 * (side * a / 2), m.C90 * b, deep, m.C0 * side, ScenePart.Luminaire, false, face - 2);
                Add(middle + m.C90 * (side * b / 2), m.C0 * a, deep, m.C90 * side, ScenePart.Luminaire, false, face - 2);
            }
        }
    }
}
