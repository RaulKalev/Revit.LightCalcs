using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Rendering;

namespace LightCalcs.Visualization
{
    /// <summary>What a <see cref="PicturePart"/> is painted with.</summary>
    public enum PicturePaint
    {
        /// <summary>The model's material.</summary>
        Material,
        /// <summary>The area's reflectances.</summary>
        Floor, Ceiling, Wall, Glazing,
        /// <summary>The body of a luminaire that gives light here: only the camera sees it, so it takes no light away.</summary>
        LuminaireBody,
        /// <summary>A luminaire that gives no light here: matt grey, or it would look lit.</summary>
        LuminaireOff
    }

    /// <summary>A part of a photorealistic picture.</summary>
    public sealed class PicturePart
    {
        public PhotoMesh Mesh { get; internal set; }
        public PicturePaint Paint { get; internal set; }
        /// <summary>
        /// The share of the distance by which it is drawn nearer to the camera, as in the 3D view (<see cref="SceneRenderer.Nearer"/>): what lies in
        /// one place is always seen in the same order and not in patches. Its place in the picture stays.
        /// </summary>
        public double Nearer { get; internal set; }
        /// <summary>The camera sees it from the front only: from outside one looks through the nearest walls into the rooms.</summary>
        public bool IsOneSided { get; internal set; }
        /// <summary>The camera does not see it: a door in a wall it looks through. It still keeps the light in.</summary>
        public bool IsUnseen { get; internal set; }
    }

    public static partial class SceneFurnisher
    {
        // The order of what lies in one place, from behind: the building around, the calculated surface, the model's materials on it, things
        const double AroundNearer = 1e-6, SurfaceNearer = 6e-5, LayerNearer = 2e-6, ThingNearer = 2e-4, OrderNearer = 1e-6;
        const int Layers = 60, Orders = 250;

        /// <summary>How far a wall's or a slab's face may be behind or in front of the calculated surface to give it its material, metres.</summary>
        const double BehindM = 0.15, FrontM = 0.06;

        /// <summary>
        /// What a photorealistic picture shows: the same as the 3D view, by the same rules (<see cref="Furnish"/>). The rooms' surfaces are the
        /// calculated ones, with the materials the model has there; the model's own walls and slabs would clash with them and with each other.
        /// Around the rooms, for what is seen through windows, the model is as it is.
        /// </summary>
        /// <param name="eye">Where the camera is.</param>
        /// <param name="rooms">The rooms to show; the camera may be in one of them or outside of all.</param>
        /// <param name="isOutside">The camera looks at the rooms from outside: walls are seen from the room's side only, and nothing is around.</param>
        /// <param name="bareRooms">Is given the kinds of surface ("floor", "ceiling", "walls") for which the model has nothing.</param>
        public static List<PicturePart> ForPicture(SurfaceScene scene, PhotoModel model, Vec3 eye, ICollection<int> rooms, bool isOutside, bool isOutdoors, ISet<string> bareRooms = null)
        {
            var parts = new List<PicturePart>();
            var pieces = new SurfaceScene { Rooms = scene.Rooms, CeilingHeights = scene.CeilingHeights, Pieces = Luminaires(scene, model) };
            HashSet<string> lit = Lit(scene);
            var openings = new Dictionary<int, List<Face>>();
            var things = new List<(PicturePart Part, int Order)>();
            var order = new Dictionary<string, int>();
            void AddThing(PicturePart part, string key)
            {
                if (!order.TryGetValue(key, out int n)) order[key] = n = order.Count;
                things.Add((part, n));
            }
            bool Unseen(List<Face> walls) => isOutside && walls != null && walls.All(f => Vec3.Dot(eye - f.At, f.Normal) <= 0);
            PicturePaint PaintOf(PhotoMesh m) => m.Kind != PhotoPartKind.Luminaire ? PicturePaint.Material : IsLit(lit, m) ? PicturePaint.LuminaireBody : PicturePaint.LuminaireOff;

            // Things, as in the 3D view
            var shown = new HashSet<PhotoMesh>();
            Dictionary<PhotoMesh, Shown> how = Judge(scene, model, lit);
            foreach (Thing t in Things(scene, pieces, model, how, openings))
            {
                shown.Add(t.Mesh);
                PicturePaint paint = PaintOf(t.Mesh);
                AddThing(new PicturePart { Mesh = Once(t.Part), Paint = paint, IsUnseen = Unseen(t.Walls) },
                         (paint == PicturePaint.LuminaireOff ? "off" : t.Mesh.Material) + "|" + (t.Walls == null ? "" : string.Join(",", t.Walls.Select(f => f.Id))));
            }
            foreach (KeyValuePair<int, List<Face>> o in openings)
                foreach (Face f in o.Value)
                    AddThing(new PicturePart { Mesh = Sides(f, o.Key), Paint = PicturePaint.Wall, IsUnseen = Unseen(new List<Face> { f }) }, "sides|" + f.Id);
            foreach (IGrouping<string, ScenePiece> box in pieces.Pieces.Where(p => p.Part == ScenePart.Luminaire).GroupBy(p => p.LuminaireKey))
                AddThing(new PicturePart { Mesh = MeshOf(box), Paint = lit.Contains(box.Key) ? PicturePaint.LuminaireBody : PicturePaint.LuminaireOff, IsOneSided = isOutside }, "box|" + box.Key);
            // In the 3D view's order, each a place of its own: where two lie in exactly one place no light would reach either
            int place = 0;
            foreach ((PicturePart part, _) in things.OrderBy(t => t.Order))
            {
                part.Nearer = ThingNearer + (Orders - 1 - place++ % Orders) * OrderNearer;
                parts.Add(part);
            }

            // An IFC file may have its rooms as bodies: nobody sees them, neither on the surfaces nor as a sheet where two rooms are open to each other
            foreach (List<PhotoMesh> element in Elements(model.Meshes.Where(m => m.Role == PhotoRole.Object && how.TryGetValue(m, out Shown h) && h == Shown.Not)))
                if (IsRoom(scene, element)) foreach (PhotoMesh m in element) how[m] = Shown.Twice;

            // The rooms' surfaces
            bool SeenThrough(PhotoMesh m) => model.Materials.TryGetValue(m.Material ?? "", out PhotoMaterial look) && PhotoMaterials.Plain(look).Transparency > 0.05;
            List<Coat> coats = Coats(model, how);
            foreach (IGrouping<(int, int), ScenePiece> face in pieces.Pieces.Where(p => p.Lux != null && rooms.Contains(p.Room)).GroupBy(p => (p.Room, p.Face)))
                parts.AddRange(Surface(face.ToList(), coats, SeenThrough, isOutside, bareRooms));

            if (isOutside) return parts;
            List<(Vec3 Normal, double Distance)[]> cells = Cells(scene);
            // A second model often has the same wall without its doors and windows: nothing of the building stands behind an opening
            cells.AddRange(openings.SelectMany(o => o.Value.Select(f => Behind(f, f.Cut[o.Key]))));
            int around = 0;
            foreach (PhotoMesh m in model.Meshes)
            {
                if (m.Role == PhotoRole.Void || m.Triangles.Count == 0) continue;
                // What is shown cut at the room goes on behind its wall
                if (shown.Contains(m) && !(how.TryGetValue(m, out Shown h) && h == Shown.CutToRoom)) continue;
                if (how.TryGetValue(m, out Shown twice) && twice == Shown.Twice) continue;
                PhotoMesh outside = Outside(Once(m), cells, isOutdoors);
                if (outside.Triangles.Count > 0) parts.Add(new PicturePart { Mesh = outside, Paint = PaintOf(m), Nearer = around++ % 25 * AroundNearer });
            }
            return parts;
        }

        /// <summary>Whether an element is the air of a room: most of its surface has a room close behind it and none before it.</summary>
        static bool IsRoom(SurfaceScene scene, List<PhotoMesh> element)
        {
            const double close = 0.1;
            double all = 0, room = 0;
            foreach (PhotoMesh m in element)
                for (int t = 0; t + 2 < m.Triangles.Count; t += 3)
                {
                    Vec3 a = m.Points[m.Triangles[t]], b = m.Points[m.Triangles[t + 1]], c = m.Points[m.Triangles[t + 2]], n = Vec3.Cross(b - a, c - a);
                    double area = n.Length / 2;
                    if (area < 1e-9) continue;
                    Vec3 middle = (a + b + c) * (1 / 3.0), step = n * (close / (2 * area));
                    all += area;
                    if (Depth(scene, middle - step, out _) > 0.02 && Depth(scene, middle, out _) < SkinM) room += area;
                }
            return room > 0.5 * all;
        }

        static Vec3 Direction(Vec3 v) => v.Normalized();

        /// <summary>Pieces as triangles, facing the way they are seen from.</summary>
        static PhotoMesh MeshOf(IEnumerable<ScenePiece> pieces)
        {
            var mesh = new PhotoMesh();
            foreach (ScenePiece p in pieces)
                foreach (Vec2[] cell in SceneGeometry.Cells(p, 1)) AddCell(mesh, p, cell.Select(q => p.At + p.U * q.X + p.V * q.Y).ToList(), null);
            return mesh;
        }

        static void AddCell(PhotoMesh to, ScenePiece p, List<Vec3> corners, Func<Vec3, Vec2> uv)
        {
            Vec3 facing = Vec3.Zero;
            for (int i = 1; i + 1 < corners.Count; i++) facing += Vec3.Cross(corners[i] - corners[0], corners[i + 1] - corners[0]);
            if (Vec3.Dot(facing, p.Normal) < 0) corners.Reverse();
            int first = to.Points.Count;
            to.Points.AddRange(corners);
            to.Uv.AddRange(corners.Select(c => uv?.Invoke(c) ?? Vec2.Zero));
            for (int i = 1; i + 1 < corners.Count; i++) to.Triangles.AddRange(new[] { first, first + i, first + i + 1 });
        }

        // ------------------------------------------------------------------ the model's materials on the calculated surfaces

        /// <summary>A triangle of a wall, a slab or another part of the building, which the calculation's surface stands for.</summary>
        sealed class Coat
        {
            public PhotoMesh Mesh;
            public int Number, Triangle;
            public Vec3 Normal;
            public Vec3[] P;
        }

        static List<Coat> Coats(PhotoModel model, Dictionary<PhotoMesh, Shown> how)
        {
            var coats = new List<Coat>();
            int number = 0;
            foreach (PhotoMesh m in model.Meshes)
            {
                number++;
                if (m.Kind == PhotoPartKind.Luminaire || m.IsThing || m.Role == PhotoRole.Void || m.Role == PhotoRole.Opening) continue;
                if (how.TryGetValue(m, out Shown h) && (h == Shown.Whole || h == Shown.Twice)) continue;
                for (int t = 0; t + 2 < m.Triangles.Count; t += 3)
                {
                    Vec3[] p = { m.Points[m.Triangles[t]], m.Points[m.Triangles[t + 1]], m.Points[m.Triangles[t + 2]] };
                    Vec3 n = Vec3.Cross(p[1] - p[0], p[2] - p[0]);
                    if (n.Length > 1e-8) coats.Add(new Coat { Mesh = m, Number = number, Triangle = t, Normal = n.Normalized(), P = p });
                }
            }
            return coats;
        }

        /// <summary>
        /// One flat calculated surface: plain in the area's reflectance, and on it what the model has there. Each place gets the foremost material
        /// only, once: a model may have the same triangle twice in one element, and two in one place keep the light from each other.
        /// </summary>
        static IEnumerable<PicturePart> Surface(List<ScenePiece> face, List<Coat> coats, Func<PhotoMesh, bool> isSeenThrough, bool isOutside, ISet<string> bareRooms)
        {
            ScenePiece first = face[0];
            Vec3 at = first.At, normal = first.Normal, a = Direction(first.U), b = Vec3.Cross(normal, a);
            PicturePaint paint = first.Part == ScenePart.Floor ? PicturePaint.Floor : first.Part == ScenePart.Ceiling ? PicturePaint.Ceiling : first.Part == ScenePart.Glazing ? PicturePaint.Glazing : PicturePaint.Wall;
            yield return new PicturePart { Mesh = MeshOf(face), Paint = paint, IsOneSided = isOutside, Nearer = SurfaceNearer };

            Vec2 Flat(Vec3 p) => new Vec2(Vec3.Dot(p - at, a), Vec3.Dot(p - at, b));
            var cells = new List<(ScenePiece Piece, List<Vec2[]> Bare, Vec2 Lo, Vec2 Hi)>();
            double whole = 0, covered = 0;
            foreach (ScenePiece p in face)
                foreach (Vec2[] cell in SceneGeometry.Cells(p, 1))
                {
                    Vec2[] q = Turned(cell.Select(c => Flat(p.At + p.U * c.X + p.V * c.Y)).ToArray());
                    whole += AreaOf(q);
                    cells.Add((p, new List<Vec2[]> { q }, new Vec2(q.Min(c => c.X), q.Min(c => c.Y)), new Vec2(q.Max(c => c.X), q.Max(c => c.Y))));
                }
            // A generic model counts only where it faces the room.
            // Which element is in front, to 2 mm; of two in one place a wall or a slab before a generic model, then the first one read
            var layers = coats.Where(c => Vec3.Dot(c.Normal, normal) is double turned && (c.Mesh.Role == PhotoRole.Object ? turned : Math.Abs(turned)) > 0.98)
                .Select(c => (Coat: c, D: c.P.Select(p => Vec3.Dot(p - at, normal)).ToArray())).Where(c => c.D.Min() > -BehindM && c.D.Max() < FrontM)
                .GroupBy(c => (Depth: (int)Math.Round(c.D.Average() / 0.002), c.Coat.Number))
                .OrderBy(g => g.Key.Depth).ThenBy(g => g.First().Coat.Mesh.Role == PhotoRole.Object ? 0 : 1).ThenByDescending(g => g.Key.Number).ToList();
            for (int i = layers.Count - 1; i >= 0; i--)
            {
                PhotoMesh from = layers[i].First().Coat.Mesh;
                // What is behind a pane stays; in the pane itself each place counts once too
                List<List<Vec2[]>> behind = isSeenThrough(from) ? cells.Select(c => c.Bare.ToList()).ToList() : null;
                var mesh = new PhotoMesh { Material = from.Material, Kind = from.Kind, Role = from.Role };
                bool hasUv = from.Uv.Count == from.Points.Count;
                foreach (Coat c in layers[i].Select(l => l.Coat))
                {
                    Vec2[] own = c.P.Select(Flat).ToArray();
                    double area = Vec2.Cross(own[1] - own[0], own[2] - own[0]);
                    if (Math.Abs(area) < 1e-9) continue;
                    Vec2 lo = new Vec2(own.Min(p => p.X), own.Min(p => p.Y)), hi = new Vec2(own.Max(p => p.X), own.Max(p => p.Y));
                    Vec2[] t = Turned(own);
                    Vec2 Uv(Vec3 p)
                    {
                        Vec2 d = Flat(p) - own[0];
                        double v = Vec2.Cross(d, own[2] - own[0]) / area, w = Vec2.Cross(own[1] - own[0], d) / area;
                        Vec2 U(int k) => from.Uv[from.Triangles[c.Triangle + k]];
                        return U(0) * (1 - v - w) + U(1) * v + U(2) * w;
                    }
                    foreach (var cell in cells)
                    {
                        if (cell.Lo.X >= hi.X || cell.Lo.Y >= hi.Y || cell.Hi.X <= lo.X || cell.Hi.Y <= lo.Y) continue;
                        for (int k = cell.Bare.Count - 1; k >= 0; k--)
                        {
                            Vec2[] bare = cell.Bare[k];
                            if (bare.All(q => q.X <= lo.X) || bare.All(q => q.X >= hi.X) || bare.All(q => q.Y <= lo.Y) || bare.All(q => q.Y >= hi.Y)) continue;
                            List<Vec2> part = Common(bare, t);
                            double size = part.Count < 3 ? 0 : AreaOf(part);
                            if (size < 1e-8) continue;
                            covered += size;
                            AddCell(mesh, cell.Piece, part.Select(q => at + a * q.X + b * q.Y).ToList(), hasUv ? Uv : (Func<Vec3, Vec2>)null);
                            if (cell.Bare.Count > MostBare) continue;
                            cell.Bare.RemoveAt(k);
                            cell.Bare.AddRange(Without(bare, t));
                        }
                    }
                }
                if (behind != null) for (int k = 0; k < cells.Count; k++) { cells[k].Bare.Clear(); cells[k].Bare.AddRange(behind[k]); }
                // With very many layers the hindmost share a place
                if (mesh.Triangles.Count > 0) yield return new PicturePart { Mesh = mesh, Paint = PicturePaint.Material, IsOneSided = isOutside, Nearer = SurfaceNearer + Math.Max(1, Layers - layers.Count + i + 1) * LayerNearer };
            }
            if (covered < 0.5 * whole) bareRooms?.Add(paint == PicturePaint.Floor ? "floor" : paint == PicturePaint.Ceiling ? "ceiling" : "walls");
        }

        static double AreaOf(IList<Vec2> p) => Enumerable.Range(0, p.Count).Sum(i => Vec2.Cross(p[i], p[(i + 1) % p.Count])) / 2;
        static Vec2[] Turned(Vec2[] p) => AreaOf(p) < 0 ? Enumerable.Reverse(p).ToArray() : p;

        /// <summary>In how many bare parts a cell is kept at most: a perforated sheet has thousands, and none of them lies on another.</summary>
        const int MostBare = 400;

        /// <summary>What of a convex outline is not in another, as convex parts; both counter-clockwise. Splinters under 1 mm² are left out.</summary>
        static IEnumerable<Vec2[]> Without(Vec2[] p, Vec2[] other)
        {
            List<Vec2> inside = p.ToList();
            for (int k = 0; k < other.Length && inside.Count >= 3; k++)
            {
                Vec2 a = other[k], b = other[(k + 1) % other.Length];
                if ((b - a).LengthSquared < 1e-16) continue;
                List<Vec2> beyond = Side(inside, b, a);
                if (beyond.Count >= 3 && AreaOf(beyond) > 1e-6) yield return beyond.ToArray();
                inside = Side(inside, a, b);
            }
        }

        /// <summary>The mesh without triangles it has twice in one place, whichever way they face: neither would get light. The mesh itself when it has none.</summary>
        internal static PhotoMesh Once(PhotoMesh mesh)
        {
            (long, long, long) Key(Vec3 p) => ((long)Math.Round(p.X * 1e5), (long)Math.Round(p.Y * 1e5), (long)Math.Round(p.Z * 1e5));
            var place = new Dictionary<(long, long, long), int>();
            int[] at = mesh.Points.Select(p => { var key = Key(p); if (!place.TryGetValue(key, out int n)) place[key] = n = place.Count; return n; }).ToArray();
            var known = new HashSet<(int, int, int)>();
            var kept = new List<int>(mesh.Triangles.Count);
            for (int t = 0; t + 2 < mesh.Triangles.Count; t += 3)
            {
                int a = at[mesh.Triangles[t]], b = at[mesh.Triangles[t + 1]], c = at[mesh.Triangles[t + 2]];
                int least = Math.Min(a, Math.Min(b, c)), most = Math.Max(a, Math.Max(b, c));
                if (a != b && b != c && a != c && known.Add((least, a + b + c - least - most, most))) kept.AddRange(new[] { mesh.Triangles[t], mesh.Triangles[t + 1], mesh.Triangles[t + 2] });
            }
            if (kept.Count == mesh.Triangles.Count) return mesh;
            var result = new PhotoMesh { Material = mesh.Material, Kind = mesh.Kind, Role = mesh.Role, Element = mesh.Element, LuminaireKey = mesh.LuminaireKey, Opening = mesh.Opening, IsThing = mesh.IsThing };
            result.Points.AddRange(mesh.Points);
            result.Uv.AddRange(mesh.Uv);
            result.Triangles.AddRange(kept);
            return result;
        }

        /// <summary>What two convex outlines have in common, both counter-clockwise.</summary>
        static List<Vec2> Common(Vec2[] p, Vec2[] with)
        {
            List<Vec2> part = p.ToList();
            for (int k = 0; k < with.Length && part.Count >= 3; k++) part = Side(part, with[k], with[(k + 1) % with.Length]);
            return part;
        }

        /// <summary>The part of a convex outline to the left of the line from <paramref name="a"/> to <paramref name="b"/>.</summary>
        static List<Vec2> Side(List<Vec2> p, Vec2 a, Vec2 b)
        {
            Vec2 d = b - a;
            if (d.LengthSquared < 1e-16) return p;
            var cut = new List<Vec2>();
            for (int i = 0; i < p.Count; i++)
            {
                Vec2 q = p[i], r = p[(i + 1) % p.Count];
                double dq = Vec2.Cross(d, q - a), dr = Vec2.Cross(d, r - a);
                if (dq >= 0) cut.Add(q);
                if ((dq >= 0) != (dr >= 0)) cut.Add(q + (r - q) * (dq / (dq - dr)));
            }
            return cut;
        }

        // ------------------------------------------------------------------ around the rooms

        /// <summary>
        /// The part of a mesh that is in none of the rooms: a slab goes on under the next room, a wall has another side. Outdoors only what lies
        /// level is cut, the ground: a building at the edge of the area stays.
        /// </summary>
        static PhotoMesh Outside(PhotoMesh mesh, List<(Vec3 Normal, double Distance)[]> cells, bool isOutdoors)
        {
            bool hasUv = mesh.Uv.Count == mesh.Points.Count;
            var result = new PhotoMesh { Material = mesh.Material, Kind = mesh.Kind, Role = mesh.Role, Element = mesh.Element, LuminaireKey = mesh.LuminaireKey };
            for (int t = 0; t + 2 < mesh.Triangles.Count; t += 3)
            {
                var whole = Enumerable.Range(t, 3).Select(i => mesh.Triangles[i]).Select(i => (P: mesh.Points[i], Uv: hasUv ? mesh.Uv[i] : Vec2.Zero)).ToList();
                var left = new List<List<(Vec3 P, Vec2 Uv)>> { whole };
                if (!isOutdoors || Math.Abs(mesh.NormalOf(t / 3).Z) > 0.7)
                    foreach (var cell in cells)
                    {
                        if (cell.Any(s => whole.All(q => Vec3.Dot(q.P, s.Normal) - s.Distance <= 1e-6))) continue;
                        var next = new List<List<(Vec3 P, Vec2 Uv)>>();
                        foreach (var polygon in left)
                        {
                            var inside = polygon;
                            foreach (var (n, d) in cell)
                            {
                                var beyond = Half(inside, -n, -d);
                                if (beyond.Count >= 3) next.Add(beyond);
                                inside = Half(inside, n, d);
                                if (inside.Count < 3) break;
                            }
                        }
                        left = next;
                    }
                foreach (var polygon in left)
                {
                    int first = result.Points.Count;
                    result.Points.AddRange(polygon.Select(q => q.P));
                    result.Uv.AddRange(polygon.Select(q => q.Uv));
                    for (int i = 1; i + 1 < polygon.Count; i++) result.Triangles.AddRange(new[] { first, first + i, first + i + 1 });
                }
            }
            return result;
        }

        /// <summary>The place of an opening from the wall's face through the wall, as the planes around it.</summary>
        static (Vec3 Normal, double Distance)[] Behind(Face f, double[] cut)
        {
            double along = Vec3.Dot(f.At, f.Along), front = Vec3.Dot(f.At, f.Normal);
            return new[]
            {
                (f.Along, along + cut[0]), (-f.Along, -along - cut[2]), (Vec3.UnitZ, cut[1]), (-Vec3.UnitZ, -cut[3]),
                (-f.Normal, -front - 0.01), (f.Normal, front - Math.Max(ThroughM, cut[4]))
            };
        }

        /// <summary>How thick a wall is taken to be at its openings at least, metres.</summary>
        const double ThroughM = 0.6;

        /// <summary>The part of a polygon on the side of a plane its normal shows to; empty when it only touches it.</summary>
        static List<(Vec3 P, Vec2 Uv)> Half(List<(Vec3 P, Vec2 Uv)> p, Vec3 n, double d)
        {
            var cut = new List<(Vec3 P, Vec2 Uv)>();
            if (p.All(q => Vec3.Dot(q.P, n) - d <= 1e-6)) return cut;
            for (int i = 0; i < p.Count; i++)
            {
                var (a, b) = (p[i], p[(i + 1) % p.Count]);
                double da = Vec3.Dot(a.P, n) - d, db = Vec3.Dot(b.P, n) - d;
                if (da >= 0) cut.Add(a);
                if ((da >= 0) != (db >= 0)) { double q = da / (da - db); cut.Add((a.P + (b.P - a.P) * q, a.Uv + (b.Uv - a.Uv) * q)); }
            }
            return cut;
        }
    }
}
