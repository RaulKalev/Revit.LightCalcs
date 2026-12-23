using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Rendering;

namespace LightCalcs.Visualization
{
    /// <summary>
    /// Puts the model's furniture, doors, windows and luminaires into a <see cref="SurfaceScene"/>. They are only seen: they get
    /// light where they stand, but throw no shadow and change no value. The rooms' surfaces stay the calculated ones, with
    /// openings where the model has doors and windows.
    /// </summary>
    public static class SceneFurnisher
    {
        /// <summary>How far around a room something still belongs to it, metres: a window sits in the depth of its wall.</summary>
        public const double WallM = 0.65;

        /// <summary>Distance between the places in a room where the light for the furniture is calculated, metres.</summary>
        const double LightM = 0.5;

        static readonly Vec3[] Axes = { new Vec3(1, 0, 0), new Vec3(-1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, -1, 0), new Vec3(0, 0, 1), new Vec3(0, 0, -1) };

        /// <summary>The part of the model a scene needs, metres.</summary>
        public static (Vec3 Min, Vec3 Max) BoxOf(List<RoomPolygon> rooms, NormalLighting normal)
        {
            List<int> used = Enumerable.Range(0, rooms.Count).Where(i => rooms[i].Vertices.Count >= 3).ToList();
            if (used.Count == 0) throw new InvalidOperationException("The calculation has no rooms to show.");
            double[] heights = RoomLightingEngine.Heights(rooms, normal ?? new NormalLighting());
            return (new Vec3(used.Min(i => rooms[i].BoundsMin.X) - WallM, used.Min(i => rooms[i].BoundsMin.Y) - WallM, used.Min(i => rooms[i].FloorElevationM) - 0.2),
                    new Vec3(used.Max(i => rooms[i].BoundsMax.X) + WallM, used.Max(i => rooms[i].BoundsMax.Y) + WallM, used.Max(i => rooms[i].FloorElevationM + heights[i]) + 0.3));
        }

        /// <summary>Whether something between two corners can be in or at one of the rooms.</summary>
        public static Func<Vec3, Vec3, bool> Wanted(List<RoomPolygon> rooms, NormalLighting normal)
        {
            double[] heights = RoomLightingEngine.Heights(rooms, normal ?? new NormalLighting());
            var boxes = Enumerable.Range(0, rooms.Count).Where(i => rooms[i].Vertices.Count >= 3)
                .Select(i => (Lo: rooms[i].BoundsMin, Hi: rooms[i].BoundsMax, Z: rooms[i].FloorElevationM, H: heights[i])).ToList();
            return (min, max) => boxes.Any(b => max.X > b.Lo.X - WallM && min.X < b.Hi.X + WallM && max.Y > b.Lo.Y - WallM && min.Y < b.Hi.Y + WallM && max.Z > b.Z - 0.1 && min.Z < b.Z + b.H + 0.1);
        }

        /// <summary>A copy of the scene with the model in it. The scene itself stays as it is.</summary>
        public static SurfaceScene Furnish(SurfaceScene scene, PhotoModel model)
        {
            var result = new SurfaceScene
            {
                Rooms = scene.Rooms, CeilingHeights = scene.CeilingHeights, HasReflections = scene.HasReflections, MaintenanceFactor = scene.MaintenanceFactor, LightAt = scene.LightAt,
                Pieces = Luminaires(scene, model)
            };
            var building = new HashSet<PhotoMesh>(model.Meshes.Where(m => m.Role == PhotoRole.Void));
            foreach (List<PhotoMesh> element in Elements(model.Meshes.Where(m => m.Role == PhotoRole.Object && m.Kind != PhotoPartKind.Luminaire)))
                if (IsBuilding(scene, element)) building.UnionWith(element);
            var openings = new Dictionary<int, List<Face>>();
            Dictionary<PhotoMesh, int> fillings = CutOpenings(result, model, openings);
            var groups = new Dictionary<string, Group>();
            foreach (PhotoMesh mesh in model.Meshes)
            {
                List<Face> walls = null;
                if (fillings.TryGetValue(mesh, out int filled)) walls = openings[filled];
                else if (building.Contains(mesh) || mesh.Role == PhotoRole.Slab || (mesh.Role == PhotoRole.Opening && !openings.TryGetValue(mesh.Opening, out walls) && !AnyInside(scene, mesh))) continue;
                // Free-standing walls and columns: those around the room are the calculation's own surfaces
                bool inner = mesh.Role == PhotoRole.Structure || mesh.Role == PhotoRole.Wall;
                Vec3[] normals = null;
                for (int t = 0; t + 2 < mesh.Triangles.Count; t += 3)
                {
                    if (walls == null && RoomOf(scene, Middle(mesh, t), inner ? -0.06 : 0.1, inner ? -0.03 : 0.02) < 0) continue;
                    normals = normals ?? Normals(mesh);
                    GroupFor(groups, model, mesh, walls).Add(mesh, normals, t);
                }
            }
            foreach (KeyValuePair<int, List<Face>> o in openings) AddSides(o.Value, o.Key, groups);
            result.Objects = groups.Values.Select(g => g.Finish()).ToList();
            Light(result);
            return result;
        }

        // ------------------------------------------------------------------ what is a thing and what is the building

        /// <summary>The meshes of each element; a mesh of an unknown one stands for itself.</summary>
        static IEnumerable<List<PhotoMesh>> Elements(IEnumerable<PhotoMesh> meshes) =>
            meshes.Where(m => m.Triangles.Count > 0).GroupBy(m => m.Element != 0 ? (object)m.Element : m).Select(g => g.ToList());

        /// <summary>How far something may stand out of a calculated surface and still be that surface, metres: plaster, a floor's covering, models a little apart.</summary>
        const double SkinM = 0.03;

        /// <summary>
        /// Whether an element is a part of the building the calculation has a surface for, whatever its category says: a linked IFC file often has
        /// its slabs, walls and rooms as generic models. Shown as things they would cover the calculated surfaces, or lie in them in patches.
        /// It is one when none of it stands in the room, and it either cannot be seen from there or is large and goes on behind the surface
        /// or along the whole of it. A switch, a grille or a board on the wall is none.
        /// </summary>
        static bool IsBuilding(SurfaceScene scene, List<PhotoMesh> element)
        {
            bool isSeen = false, isBehind = false;
            var skin = new Dictionary<int, double[]>();                 // by room: on walls, on floor and ceiling, lowest, highest
            foreach (PhotoMesh m in element)
                for (int t = 0; t + 2 < m.Triangles.Count; t += 3)
                {
                    Vec3 a = m.Points[m.Triangles[t]], b = m.Points[m.Triangles[t + 1]] - a, c = m.Points[m.Triangles[t + 2]] - a, normal = Vec3.Cross(b, c);
                    double area = normal.Length / 2;
                    bool isLevel = Math.Abs(normal.Z) > 1.4 * area;     // 45 degrees
                    // Places over the triangle, its corners too: a large one may cross a room without a corner in it
                    int n = (int)Math.Max(1, Math.Min(12, Math.Ceiling(Math.Max(b.Length, Math.Max(c.Length, (c - b).Length)) / 0.5)));
                    double each = area / ((n + 1) * (n + 2) / 2);
                    for (int i = 0; i <= n; i++)
                        for (int k = 0; i + k <= n; k++)
                        {
                            Vec3 p = a + b * ((double)i / n) + c * ((double)k / n);
                            double depth = Depth(scene, p, out int room);
                            if (depth > SkinM) return false;
                            if (depth < -0.05) isBehind = true;
                            if (depth < -0.02) continue;
                            isSeen = true;
                            if (!skin.TryGetValue(room, out double[] s)) skin[room] = s = new[] { 0, 0, double.MaxValue, double.MinValue };
                            s[isLevel ? 1 : 0] += each; s[2] = Math.Min(s[2], p.Z); s[3] = Math.Max(s[3], p.Z);
                        }
                }
            if (!isSeen) return true;
            return skin.Any(s =>
            {
                double[] v = s.Value;
                RoomPolygon r = scene.Rooms[s.Key];
                if (v[0] + v[1] < 1) return false;
                return isBehind || (v[2] < r.FloorElevationM + 0.05 && v[3] > r.FloorElevationM + scene.CeilingHeights[s.Key] - 0.05) || v[1] > 0.5 * r.Area;
            });
        }

        /// <summary>How deep a point is in the room it is in or nearest to: the distance to the nearest surface, negative outside.</summary>
        static double Depth(SurfaceScene scene, Vec3 p, out int room)
        {
            double best = double.MinValue;
            room = -1;
            for (int i = 0; i < scene.Rooms.Count; i++)
            {
                RoomPolygon r = scene.Rooms[i];
                if (r.Vertices.Count < 3) continue;
                double d = Math.Min(p.Z - r.FloorElevationM, r.FloorElevationM + scene.CeilingHeights[i] - p.Z);
                Vec2 lo = r.BoundsMin, hi = r.BoundsMax;
                d = Math.Min(d, Math.Min(Math.Min(p.X - lo.X, hi.X - p.X), Math.Min(p.Y - lo.Y, hi.Y - p.Y)));
                if (d > best && d > -0.1)
                {
                    var at = new Vec2(p.X, p.Y);
                    d = Math.Min(d, r.ContainsPoint(at) ? ToEdge(r, at) : -ToEdge(r, at));
                }
                if (d > best) { best = d; room = i; }
            }
            return best;
        }

        static Vec3 Middle(PhotoMesh m, int t) => (m.Points[m.Triangles[t]] + m.Points[m.Triangles[t + 1]] + m.Points[m.Triangles[t + 2]]) / 3;

        static bool AnyInside(SurfaceScene scene, PhotoMesh mesh)
        {
            for (int t = 0; t + 2 < mesh.Triangles.Count; t += 3) if (RoomOf(scene, Middle(mesh, t), 0, 0) >= 0) return true;
            return false;
        }

        /// <summary>The room a point is in, or up to <paramref name="beyond"/> metres outside of it (negative: that far inside its outline); -1 for none.</summary>
        static int RoomOf(SurfaceScene scene, Vec3 p, double beyond, double above)
        {
            var at = new Vec2(p.X, p.Y);
            for (int i = 0; i < scene.Rooms.Count; i++)
            {
                RoomPolygon r = scene.Rooms[i];
                if (r.Vertices.Count < 3 || p.Z < r.FloorElevationM - 0.1 || p.Z > r.FloorElevationM + scene.CeilingHeights[i] + above) continue;
                Vec2 lo = r.BoundsMin, hi = r.BoundsMax;
                double d = Math.Max(0, beyond);
                if (at.X < lo.X - d || at.Y < lo.Y - d || at.X > hi.X + d || at.Y > hi.Y + d) continue;
                bool inside = r.ContainsPoint(at);
                if (inside && (beyond >= 0 || ToEdge(r, at) >= -beyond)) return i;
                if (!inside && beyond > 0 && ToEdge(r, at) <= beyond) return i;
            }
            return -1;
        }

        static double ToEdge(RoomPolygon r, Vec2 p)
        {
            double best = double.MaxValue;
            foreach (List<Vec2> ring in r.Rings())
                for (int i = 0; i < ring.Count; i++)
                {
                    Vec2 a = ring[i], d = ring[(i + 1) % ring.Count] - a;
                    double s = d.LengthSquared > 0 ? Math.Max(0, Math.Min(1, Vec2.Dot(p - a, d) / d.LengthSquared)) : 0;
                    best = Math.Min(best, Vec2.Distance(p, a + d * s));
                }
            return best;
        }

        // ------------------------------------------------------------------ luminaires

        /// <summary>The pieces with the model's own luminaires in place of the plain boxes: the luminous openings move to the front of the bodies.</summary>
        static List<ScenePiece> Luminaires(SurfaceScene scene, PhotoModel model)
        {
            ILookup<string, PhotoMesh> bodies = model.Meshes.Where(m => m.Kind == PhotoPartKind.Luminaire && m.LuminaireKey.Length > 0 && m.Triangles.Count > 0).ToLookup(m => m.LuminaireKey);
            var pieces = new List<ScenePiece>(scene.Pieces.Count);
            foreach (ScenePiece p in scene.Pieces)
            {
                bool own = p.LuminaireKey.Length > 0 && bodies.Contains(p.LuminaireKey);
                if (own && p.Part == ScenePart.Luminaire) continue;
                ScenePiece q = p.Copy();
                if (own && p.Part == ScenePart.LuminousOpening)
                {
                    double front = bodies[p.LuminaireKey].SelectMany(m => m.Triangles.Select(i => Vec3.Dot(m.Points[i] - p.At, p.Normal))).Max();
                    // On a long pendant the calculation has the light at the top: show it there
                    if (front > 0 && front <= 0.6) q.At = p.At + p.Normal * (front + 0.003);
                }
                pieces.Add(q);
            }
            return pieces;
        }

        // ------------------------------------------------------------------ doors and windows

        /// <summary>One side of a wall in a room.</summary>
        sealed class Face
        {
            public int Id;
            public Vec3 At, Normal, Along;
            public List<ScenePiece> Pieces;
            public double From, To, Bottom, Top;
            /// <summary>The openings in it: from along the wall, from up, to along, to up, depth.</summary>
            public Dictionary<int, double[]> Cut = new Dictionary<int, double[]>();
            public double AlongOf(Vec3 p) => Vec3.Dot(p - At, Along);
        }

        /// <summary>
        /// Cuts the walls open where a door or a window stands behind their face, and notes the walls of each opening in <paramref name="found"/>.
        /// Returns the opening of the elements that fill one without being a door or a window by their category (<see cref="Fill"/>).
        /// </summary>
        static Dictionary<PhotoMesh, int> CutOpenings(SurfaceScene scene, PhotoModel model, Dictionary<int, List<Face>> found)
        {
            var faces = new List<Face>();
            foreach (IGrouping<int, ScenePiece> g in scene.Pieces.Where(p => p.Part == ScenePart.Wall || p.Part == ScenePart.Glazing).GroupBy(p => p.Face))
            {
                ScenePiece first = g.First();
                var f = new Face { Id = g.Key, At = first.At, Normal = first.Normal, Along = first.U.Normalized(), Pieces = g.ToList() };
                double[] along = g.SelectMany(p => new[] { f.AlongOf(p.At), f.AlongOf(p.At + p.U) }).ToArray();
                f.From = along.Min(); f.To = along.Max();
                f.Bottom = g.Min(p => p.At.Z); f.Top = g.Max(p => p.At.Z + p.V.Z);
                faces.Add(f);
            }
            foreach (IGrouping<int, PhotoMesh> opening in model.Meshes.Where(m => m.Role == PhotoRole.Opening).GroupBy(m => m.Opening))
            {
                Vec3[] points = opening.SelectMany(m => m.Triangles.Distinct().Select(i => m.Points[i])).ToArray();
                if (points.Length == 0) continue;
                foreach (Face f in faces)
                {
                    double lo = double.MaxValue, hi = double.MinValue, bottom = double.MaxValue, top = double.MinValue, deep = 0;
                    foreach (Vec3 p in points)
                    {
                        double d = Vec3.Dot(p - f.At, f.Normal);
                        deep = Math.Min(deep, d);
                        if (d > 0.02) continue;                      // a handle, or a leaf that stands open
                        double a = f.AlongOf(p);
                        lo = Math.Min(lo, a); hi = Math.Max(hi, a); bottom = Math.Min(bottom, p.Z); top = Math.Max(top, p.Z);
                    }
                    // Deeper than a wall: it stands in another one, across this one or behind it
                    if (lo > hi || deep < -WallM || hi - lo < 0.02 || hi - lo < -deep * 0.5) continue;
                    lo = Math.Max(lo, f.From); hi = Math.Min(hi, f.To); bottom = Math.Max(bottom, f.Bottom); top = Math.Min(top, f.Top);
                    if (hi - lo < 0.01 || top - bottom < 0.01) continue;
                    Cut(f, opening.Key, lo, bottom, hi, top, -deep, found);
                }
            }
            return Fill(faces, model, found);
        }

        static void Cut(Face f, int opening, double lo, double bottom, double hi, double top, double depth, Dictionary<int, List<Face>> found)
        {
            f.Cut[opening] = new[] { lo, bottom, hi, top, Math.Max(0.02, depth) };
            if (!found.TryGetValue(opening, out List<Face> list)) found[opening] = list = new List<Face>();
            list.Add(f);
            foreach (ScenePiece p in f.Pieces)
            {
                double u = p.U.Length, v = p.V.Z, a = Vec3.Dot(p.At - f.At, f.Along);
                double[] h = { (lo - a) / u, (bottom - p.At.Z) / v, (hi - a) / u, (top - p.At.Z) / v };
                if (h[2] <= 0 || h[0] >= 1 || h[3] <= 0 || h[1] >= 1) continue;
                // Up to the piece's very edge, or a hair of the wall would be left between two pieces
                for (int i = 0; i < 2; i++) { if (h[i] < 1e-3) h[i] = -1; if (h[i + 2] > 1 - 1e-3) h[i + 2] = 2; }
                (p.Holes = p.Holes ?? new List<double[]>()).Add(h);
            }
        }

        /// <summary>
        /// A glass wall from an IFC file comes as walls and loose parts, not as a window. Where the file has an opening in the wall
        /// (<see cref="PhotoRole.Void"/>) and other elements stand in it and fill most of it, the wall is open and they are seen in it.
        /// </summary>
        static Dictionary<PhotoMesh, int> Fill(List<Face> faces, PhotoModel model, Dictionary<int, List<Face>> found)
        {
            var taken = new Dictionary<PhotoMesh, int>();
            List<Vec3[]> voids = Elements(model.Meshes.Where(m => m.Role == PhotoRole.Void)).Select(PointsOf).ToList();
            if (voids.Count == 0) return taken;
            var loose = Elements(model.Meshes.Where(m => m.Kind != PhotoPartKind.Luminaire && (m.Role == PhotoRole.Object || m.Role == PhotoRole.Wall || m.Role == PhotoRole.Structure)))
                .Select(e => (Meshes: e, Points: PointsOf(e))).ToList();
            int number = model.Meshes.Max(m => m.Opening);
            // Of two openings in one place, as from two links, the smaller one: the wall stays where the larger one is empty
            var places = (from f in faces from v in voids let b = BoxAt(f, v) where b[5] > -0.05 && b[4] < -0.02 && b[4] >= -WallM select (Face: f, Box: b))
                .OrderBy(p => (p.Box[2] - p.Box[0]) * (p.Box[3] - p.Box[1])).ToList();
            foreach ((Face f, double[] o) in places)
            {
                const double beside = 0.05;
                double lo = Math.Max(o[0], f.From), hi = Math.Min(o[2], f.To), bottom = Math.Max(o[1], f.Bottom), top = Math.Min(o[3], f.Top);
                if (hi - lo < 0.05 || top - bottom < 0.05) continue;
                if (f.Cut.Values.Any(c => Math.Min(c[2], hi) - Math.Max(c[0], lo) > 0.01 && Math.Min(c[3], top) - Math.Max(c[1], bottom) > 0.01)) continue;     // a door is there
                var inside = loose.Select(e => (e.Meshes, Box: BoxAt(f, e.Points))).Where(e => e.Box[0] > o[0] - beside && e.Box[2] < o[2] + beside && e.Box[1] > o[1] - beside && e.Box[3] < o[3] + beside
                                                 && e.Box[3] > bottom + 0.02 && e.Box[4] >= -WallM && e.Box[4] < -0.02 && e.Box[5] < 0.15).ToList();
                // The share of the opening they cover, on a grid
                const int n = 20;
                int covered = Enumerable.Range(0, n * n).Count(i =>
                {
                    double x = lo + (hi - lo) * (i % n + 0.5) / n, z = bottom + (top - bottom) * (i / n + 0.5) / n;
                    return inside.Any(e => x >= e.Box[0] && x <= e.Box[2] && z >= e.Box[1] && z <= e.Box[3]);
                });
                if (covered < 0.6 * n * n) continue;
                // The other side of the same wall, in the next room, shows the same ones
                int[] same = inside.SelectMany(e => e.Meshes).Where(taken.ContainsKey).Select(m => taken[m]).Distinct().ToArray();
                int opening = same.Length > 0 ? same[0] : ++number;
                if (f.Cut.ContainsKey(opening)) continue;
                foreach (PhotoMesh m in inside.SelectMany(e => e.Meshes)) if (!taken.ContainsKey(m)) taken[m] = opening;
                Cut(f, opening, lo, bottom, hi, top, -inside.Min(e => e.Box[4]), found);
            }
            return taken;
        }

        static Vec3[] PointsOf(List<PhotoMesh> element) => element.SelectMany(m => m.Triangles.Distinct().Select(i => m.Points[i])).ToArray();

        /// <summary>The box around points as a wall sees them: from along, from up, to along, to up, how far behind the face, how far in front of it.</summary>
        static double[] BoxAt(Face f, Vec3[] points)
        {
            var b = new[] { double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MaxValue, double.MinValue };
            foreach (Vec3 p in points)
            {
                double a = f.AlongOf(p), d = Vec3.Dot(p - f.At, f.Normal);
                b[0] = Math.Min(b[0], a); b[1] = Math.Min(b[1], p.Z); b[2] = Math.Max(b[2], a); b[3] = Math.Max(b[3], p.Z);
                b[4] = Math.Min(b[4], d); b[5] = Math.Max(b[5], d);
            }
            return b;
        }

        /// <summary>The sides of an opening, from the wall's face to the back of the frame: without them one would look past the frame out of the building.</summary>
        static void AddSides(List<Face> walls, int opening, Dictionary<string, Group> groups)
        {
            foreach (Face f in walls)
            {
                double[] c = f.Cut[opening];
                Vec3 P(double a, double z, double d) { Vec3 q = f.At + f.Along * a - f.Normal * d; return new Vec3(q.X, q.Y, z); }
                Vec2[] ring = { new Vec2(c[0], c[1]), new Vec2(c[2], c[1]), new Vec2(c[2], c[3]), new Vec2(c[0], c[3]) };
                var mesh = new PhotoMesh { Kind = PhotoPartKind.RoomSurface };
                Vec3 middle = P((c[0] + c[2]) / 2, (c[1] + c[3]) / 2, c[4] / 2);
                for (int i = 0; i < 4; i++)
                {
                    Vec2 p = ring[i], q = ring[(i + 1) % 4];
                    Vec3[] v = { P(p.X, p.Y, 0), P(q.X, q.Y, 0), P(q.X, q.Y, c[4]), P(p.X, p.Y, c[4]) };
                    if (Vec3.Dot(Vec3.Cross(v[1] - v[0], v[2] - v[0]), middle - v[0]) < 0) Array.Reverse(v);
                    int n = mesh.Points.Count;
                    mesh.Points.AddRange(v);
                    mesh.Triangles.AddRange(new[] { n, n + 1, n + 2, n, n + 2, n + 3 });
                }
                Group g = GroupFor(groups, null, mesh, new List<Face> { f });
                Vec3[] normals = Normals(mesh);
                for (int t = 0; t < mesh.Triangles.Count; t += 3) g.Add(mesh, normals, t);
            }
        }

        // ------------------------------------------------------------------ triangles

        sealed class Group
        {
            readonly SceneObject _object;
            readonly List<float> _points = new List<float>(), _normals = new List<float>();
            readonly List<int> _triangles = new List<int>();
            readonly Dictionary<(PhotoMesh, int), int> _number = new Dictionary<(PhotoMesh, int), int>();

            public Group(SceneObject o) => _object = o;

            public void Add(PhotoMesh mesh, Vec3[] normals, int t)
            {
                for (int k = 0; k < 3; k++)
                {
                    int i = mesh.Triangles[t + k];
                    if (!_number.TryGetValue((mesh, i), out int n))
                    {
                        _number[(mesh, i)] = n = _number.Count;
                        Vec3 p = mesh.Points[i], q = normals[i];
                        _points.Add((float)p.X); _points.Add((float)p.Y); _points.Add((float)p.Z);
                        _normals.Add((float)q.X); _normals.Add((float)q.Y); _normals.Add((float)q.Z);
                    }
                    _triangles.Add(n);
                }
            }

            public SceneObject Finish()
            {
                _object.Points = _points.ToArray(); _object.Triangles = _triangles.ToArray();
                _object.Light = _normals.ToArray();                  // the directions, until the light is known
                return _object;
            }
        }

        static Group GroupFor(Dictionary<string, Group> groups, PhotoModel model, PhotoMesh mesh, List<Face> walls)
        {
            PhotoMaterial material = null;
            model?.Materials.TryGetValue(mesh.Material, out material);
            bool plain = mesh.Kind == PhotoPartKind.RoomSurface && !PhotoMaterials.HasOwnLook(material);
            string key = (plain ? "" : mesh.Material) + "|" + (walls == null ? "" : string.Join(",", walls.Select(f => f.Id)));
            if (groups.TryGetValue(key, out Group g)) return g;
            (double[] colour, double transparency) = plain ? (new[] { 0.5, 0.5, 0.5 }, 0.0) : PhotoMaterials.Plain(material);
            return groups[key] = new Group(new SceneObject
            {
                Colour = colour, Transparency = transparency, Walls = walls == null ? new List<(Vec3, Vec3)>() : walls.Select(f => (f.At, f.Normal)).ToList()
            });
        }

        /// <summary>The direction each point of a mesh faces: the mean of its triangles, which share points only on one smooth surface.</summary>
        static Vec3[] Normals(PhotoMesh m)
        {
            var n = new Vec3[m.Points.Count];
            for (int t = 0; t + 2 < m.Triangles.Count; t += 3)
            {
                int a = m.Triangles[t], b = m.Triangles[t + 1], c = m.Triangles[t + 2];
                Vec3 d = Vec3.Cross(m.Points[b] - m.Points[a], m.Points[c] - m.Points[a]);
                n[a] += d; n[b] += d; n[c] += d;
            }
            for (int i = 0; i < n.Length; i++) n[i] = n[i].Normalized();
            return n;
        }

        // ------------------------------------------------------------------ light

        /// <summary>
        /// The light on the furniture: calculated on six sides at places through each room and joined for each corner by where it is
        /// and how it faces. Smooth, and cheap for any amount of furniture.
        /// </summary>
        static void Light(SurfaceScene scene)
        {
            var grids = new Dictionary<int, Grid>();
            var places = new List<(SceneObject Object, int Corner, Grid Grid)>();
            int fallback = scene.Rooms.FindIndex(r => r.Vertices.Count >= 3);
            foreach (SceneObject o in scene.Objects)
            {
                int room = -1;
                for (int i = 0; i < o.Points.Length / 3; i++)
                {
                    var at = new Vec3(o.Points[i * 3], o.Points[i * 3 + 1], o.Points[i * 3 + 2]);
                    int own = RoomOf(scene, at, 0.02, 0.05);
                    if (own < 0) own = RoomOf(scene, at, WallM, 0.3);
                    if (own < 0) own = room >= 0 ? room : fallback;
                    room = own;
                    if (!grids.TryGetValue(room, out Grid g)) grids[room] = g = new Grid(scene, room);
                    g.Need(at);
                    places.Add((o, i, g));
                }
            }
            foreach (Grid g in grids.Values) g.Calculate(scene);
            foreach (SceneObject o in scene.Objects) { o.Normals = o.Light; o.Light = new float[o.Normals.Length / 3]; }
            Parallel.ForEach(places, p =>
            {
                float[] q = p.Object.Points, n = p.Object.Normals;
                int i = p.Corner * 3;
                p.Object.Light[p.Corner] = (float)p.Grid.At(new Vec3(q[i], q[i + 1], q[i + 2]), new Vec3(n[i], n[i + 1], n[i + 2]));
            });
            double mean = scene.MeanLux(ScenePart.Wall);
            if (double.IsNaN(mean)) mean = scene.MeanLux(ScenePart.Floor);
            foreach (SceneObject o in scene.Objects)
            {
                o.Normals = null;
                for (int i = 0; i < o.Light.Length; i++) if (float.IsNaN(o.Light[i])) o.Light[i] = double.IsNaN(mean) ? 0 : (float)mean;
            }
        }

        sealed class Grid
        {
            readonly int _room, _nx, _ny, _nz;
            readonly Vec3 _at, _step;
            readonly bool[] _needed, _inside;
            readonly double[][] _light;

            public Grid(SurfaceScene scene, int room)
            {
                _room = room;
                RoomPolygon r = scene.Rooms[room];
                double w = r.BoundsMax.X - r.BoundsMin.X, d = r.BoundsMax.Y - r.BoundsMin.Y, h = scene.CeilingHeights[room], step = Math.Max(LightM, Math.Pow(w * d * h / 4000, 1 / 3.0));
                const double edge = 0.08;
                _nx = Math.Max(2, (int)Math.Ceiling(w / step) + 1); _ny = Math.Max(2, (int)Math.Ceiling(d / step) + 1); _nz = Math.Max(2, (int)Math.Ceiling(h / step) + 1);
                _at = new Vec3(r.BoundsMin.X + edge, r.BoundsMin.Y + edge, r.FloorElevationM + edge);
                _step = new Vec3((w - 2 * edge) / (_nx - 1), (d - 2 * edge) / (_ny - 1), (h - 2 * edge) / (_nz - 1));
                _needed = new bool[_nx * _ny * _nz]; _light = new double[_needed.Length][];
                _inside = new bool[_nx * _ny];
                for (int i = 0; i < _inside.Length; i++)
                {
                    var p = new Vec2(_at.X + i % _nx * _step.X, _at.Y + i / _nx * _step.Y);
                    _inside[i] = r.ContainsPoint(p) && ToEdge(r, p) > 0.03;
                }
            }

            void Cell(Vec3 p, out int x, out int y, out int z, out double fx, out double fy, out double fz)
            {
                void One(double v, int n, out int i, out double f) { v = Math.Max(0, Math.Min(n - 1, v)); i = Math.Min(n - 2, (int)v); f = v - i; }
                One(_step.X > 0 ? (p.X - _at.X) / _step.X : 0, _nx, out x, out fx);
                One(_step.Y > 0 ? (p.Y - _at.Y) / _step.Y : 0, _ny, out y, out fy);
                One(_step.Z > 0 ? (p.Z - _at.Z) / _step.Z : 0, _nz, out z, out fz);
            }

            public void Need(Vec3 p)
            {
                Cell(p, out int x, out int y, out int z, out _, out _, out _);
                for (int k = 0; k < 8; k++) _needed[((z + (k >> 2)) * _ny + y + ((k >> 1) & 1)) * _nx + x + (k & 1)] = true;
            }

            public void Calculate(SurfaceScene scene)
            {
                if (scene.LightAt == null) return;
                Parallel.For(0, _needed.Length, i =>
                {
                    int flat = i % (_nx * _ny), z = i / (_nx * _ny);
                    if (_needed[i] && _inside[flat]) _light[i] = scene.LightAt(_room, new Vec3(_at.X + flat % _nx * _step.X, _at.Y + flat / _nx * _step.Y, _at.Z + z * _step.Z), Axes);
                });
            }

            public double At(Vec3 p, Vec3 n)
            {
                Cell(p, out int x, out int y, out int z, out double fx, out double fy, out double fz);
                double sum = 0, weight = 0;
                for (int k = 0; k < 8; k++)
                {
                    double[] e = _light[((z + (k >> 2)) * _ny + y + ((k >> 1) & 1)) * _nx + x + (k & 1)];
                    if (e == null) continue;                       // outside of the room
                    double w = 1e-6 + ((k & 1) == 1 ? fx : 1 - fx) * ((k & 2) == 2 ? fy : 1 - fy) * ((k & 4) == 4 ? fz : 1 - fz);
                    sum += w * (n.X * n.X * e[n.X > 0 ? 0 : 1] + n.Y * n.Y * e[n.Y > 0 ? 2 : 3] + n.Z * n.Z * e[n.Z > 0 ? 4 : 5]);
                    weight += w;
                }
                return weight > 0 ? sum / weight : double.NaN;
            }
        }
    }
}
