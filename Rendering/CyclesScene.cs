using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Photometry;
using LightCalcs.Visualization;

namespace LightCalcs.Rendering
{
    /// <summary>
    /// Writes a room for the Cycles program: the model's surfaces, the calculation's luminaires with the light of their
    /// photometric files, and the camera. The light has the calculation's units, so a white surface's brightness in the
    /// picture is its illuminance divided by pi.
    /// </summary>
    public sealed class CyclesScene
    {
        /// <summary>What Cycles' IES node gives for one candela (measured, see docs/roadmap.md).</summary>
        const double IesNode = 0.0706650768394;

        /// <summary>How far around the camera's room the model is read, metres: what is seen through doors and windows.</summary>
        public const double AroundM = 4;

        const int Bounces = 24;

        readonly CalculationJobInput _input;
        readonly PhotoModel _model;
        readonly PhotoMaterials _materials;
        readonly string _folder;
        readonly StringBuilder _shaders = new StringBuilder(), _items = new StringBuilder();
        /// <summary>Text files to write beside the scene: name and content.</summary>
        readonly Dictionary<string, string> _files = new Dictionary<string, string>();
        /// <summary>What the model lacks and <see cref="Close"/> added.</summary>
        readonly HashSet<string> _added = new HashSet<string>();

        /// <summary>What the user should know about the picture.</summary>
        public List<string> Notes { get; } = new List<string>();

        CyclesScene(string folder, CalculationJobInput input, PhotoModel model, Func<string, string> findPicture)
        {
            _folder = Path.GetFullPath(folder);
            _input = input;
            _model = model;
            _materials = new PhotoMaterials(findPicture);
        }

        /// <summary>The room the camera stands in, else the nearest one; -1 without rooms.</summary>
        public static int RoomAt(IList<RoomPolygon> rooms, Vec3 eye)
        {
            int best = -1;
            double nearest = double.PositiveInfinity;
            for (int i = 0; i < rooms.Count; i++)
            {
                RoomPolygon r = rooms[i];
                if (r.Vertices.Count < 3) continue;
                Vec2 lo = r.BoundsMin, hi = r.BoundsMax;
                double dx = Math.Max(0, Math.Max(lo.X - eye.X, eye.X - hi.X)), dy = Math.Max(0, Math.Max(lo.Y - eye.Y, eye.Y - hi.Y));
                double dz = eye.Z < r.FloorElevationM ? r.FloorElevationM - eye.Z : Math.Max(0, eye.Z - r.FloorElevationM - 4);
                double d = dx + dy + dz + (r.ContainsPoint(new Vec2(eye.X, eye.Y)) ? 0 : 0.01);
                if (d < nearest) { nearest = d; best = i; }
            }
            return best;
        }

        /// <summary>The part of the model a picture from <paramref name="eye"/> needs: the room and those open to it, with what is around them.</summary>
        public static (Vec3 Min, Vec3 Max) BoxOf(CalculationJobInput input, Vec3 eye)
        {
            int at = RoomAt(input.Rooms, eye);
            if (at < 0) throw new InvalidOperationException("The calculation has no rooms to show.");
            double[] heights = RoomLightingEngine.Heights(input);
            List<int> rooms = OpenTo(input, at);
            return (new Vec3(rooms.Min(i => input.Rooms[i].BoundsMin.X) - AroundM, rooms.Min(i => input.Rooms[i].BoundsMin.Y) - AroundM, rooms.Min(i => input.Rooms[i].FloorElevationM) - 0.6),
                    new Vec3(rooms.Max(i => input.Rooms[i].BoundsMax.X) + AroundM, rooms.Max(i => input.Rooms[i].BoundsMax.Y) + AroundM, rooms.Max(i => input.Rooms[i].FloorElevationM + heights[i]) + 1));
        }

        /// <summary>The room and every room that open lines (room separation lines) join to it, also through each other.</summary>
        internal static List<int> OpenTo(CalculationJobInput input, int at)
        {
            var found = new List<int> { at };
            List<ComputeWall> lines = (input.Walls ?? new List<ComputeWall>()).Where(w => w.IsOpening).ToList();
            for (int n = 0; n < found.Count; n++)
                foreach (ComputeWall line in lines.Where(l => Borders(input.Rooms[found[n]], l)))
                    for (int i = 0; i < input.Rooms.Count; i++)
                        if (!found.Contains(i) && Borders(input.Rooms[i], line)) found.Add(i);
            return found;
        }

        static bool Borders(RoomPolygon room, ComputeWall line) =>
            room.Vertices.Count >= 3 && Edges(room).Any(e => { (double from, double to) = OnEdge(e.A, e.B, line, room.FloorElevationM); return (to - from) * (e.B - e.A).Length > 0.1; });

        static IEnumerable<(Vec2 A, Vec2 B)> Edges(RoomPolygon room) =>
            new[] { room.Vertices }.Concat(room.Holes).SelectMany(ring => ring.Select((p, i) => (p, ring[(i + 1) % ring.Count])));

        /// <summary>The part of the edge a-b that the line lies on, as shares of the edge's length; (0, 0) when it does not.</summary>
        static (double From, double To) OnEdge(Vec2 a, Vec2 b, ComputeWall line, double floorM)
        {
            const double near = 0.05;
            Vec2 d = b - a;
            double length = d.Length;
            if (length < 1e-6 || Math.Abs(line.BaseElevationM - floorM) > 1) return (0, 0);
            double Along(Vec2 p) => ((p.X - a.X) * d.X + (p.Y - a.Y) * d.Y) / (length * length);
            double Beside(Vec2 p) => Math.Abs((p.X - a.X) * d.Y - (p.Y - a.Y) * d.X) / length;
            if (Beside(line.Start) > near || Beside(line.End) > near) return (0, 0);
            double from = Math.Max(0, Math.Min(Along(line.Start), Along(line.End))), to = Math.Min(1, Math.Max(Along(line.Start), Along(line.End)));
            return to > from ? (from, to) : (0, 0);
        }

        /// <summary>
        /// Writes scene.xml, the light distributions and the textures into <paramref name="folder"/> and returns the scene's path.
        /// Throws <see cref="InvalidOperationException"/> with a sentence for the user when it cannot.
        /// </summary>
        public static string Write(string folder, CalculationJobInput input, PhotoModel model, SceneCamera camera, int width, int height,
            List<string> notes = null, Func<string, string> findPicture = null)
        {
            var scene = new CyclesScene(folder, input, model, findPicture);
            string xml = scene.Build(camera, width, height);
            Directory.CreateDirectory(folder);
            foreach (KeyValuePair<string, string> f in scene._files) File.WriteAllText(Path.Combine(folder, f.Key), f.Value);
            foreach (KeyValuePair<string, string> f in scene._materials.Pictures)
            {
                string to = Path.Combine(folder, f.Value);
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                File.Copy(f.Key, to, true);
            }
            string path = Path.Combine(folder, "scene.xml");
            File.WriteAllText(path, xml, new UTF8Encoding(false));
            notes?.AddRange(scene.Notes);
            return path;
        }

        static string N(double v) => PhotoMaterials.N(v);

        string Build(SceneCamera camera, int width, int height)
        {
            NormalLighting normal = _input.SurfacesForPictures();
            int at = RoomAt(_input.Rooms, camera.Eye);
            if (at < 0) throw new InvalidOperationException("The calculation has no rooms to show.");
            double[] heights = RoomLightingEngine.Heights(_input);

            _shaders.AppendLine(PhotoMaterials.Diffuse("floor", normal.FloorReflectance));
            _shaders.AppendLine(PhotoMaterials.Diffuse("wall", normal.WallReflectance));
            _shaders.AppendLine(PhotoMaterials.Diffuse("ceiling", normal.CeilingReflectance));
            AddModel();
            foreach (int i in OpenTo(_input, at)) Close(_input.Rooms[i], heights[i]);
            AddNote();
            AddLuminaires(BoxOf(_input, camera.Eye));

            string bounces = string.Join(" ", new[] { "max_bounce", "max_diffuse_bounce", "max_glossy_bounce", "max_transmission_bounce", "transparent_max_bounce" }.Select(b => $"{b}=\"{Bounces}\""));
            return "<cycles>\n" +
                   $"<integrator {bounces} sample_clamp_direct=\"0\" sample_clamp_indirect=\"0\" use_adaptive_sampling=\"false\" use_denoise=\"true\" denoiser_type=\"openimagedenoise\" denoiser_passes=\"3\" />\n" +
                   "<film filter_type=\"blackman_harris\" filter_width=\"1.5\" />\n" +
                   Camera(camera, width, height) + "\n" + _shaders + _items + "</cycles>\n";
        }

        /// <summary>Cycles' camera looks along +Z with +Y up; the matrix is written column by column. Its angle is that of the shorter side.</summary>
        static string Camera(SceneCamera c, int width, int height)
        {
            double fov = c.FieldOfViewDeg * Math.PI / 180;
            if (width < height) fov = 2 * Math.Atan(Math.Tan(fov / 2) * width / height);
            string Column(Vec3 v, int w) => $"{N(v.X)} {N(v.Y)} {N(v.Z)} {w}";
            return $"<transform matrix=\"{Column(c.Right, 0)} {Column(c.Up, 0)} {Column(c.Forward, 0)} {Column(c.Eye, 1)}\">" +
                   $"<camera width=\"{width}\" height=\"{height}\" camera_type=\"perspective\" fov=\"{N(fov)}\" /></transform>";
        }

        // ------------------------------------------------------------------ the building

        void AddModel()
        {
            var shaders = new Dictionary<(string, bool), string>();
            string ShaderOf(string material, bool body)
            {
                if (!shaders.TryGetValue((material, body), out string name))
                {
                    shaders[(material, body)] = name = "m" + shaders.Count;
                    _model.Materials.TryGetValue(material, out PhotoMaterial m);
                    _shaders.AppendLine(_materials.Of(name, m, body));
                }
                return name;
            }
            foreach (PhotoMesh mesh in _model.Meshes)
            {
                int count = mesh.Triangles.Count / 3;
                if (count == 0) continue;
                _model.Materials.TryGetValue(mesh.Material, out PhotoMaterial material);
                if (mesh.Kind != PhotoPartKind.RoomSurface || PhotoMaterials.HasOwnLook(material))
                {
                    AddMesh(ShaderOf(mesh.Material, mesh.Kind == PhotoPartKind.Luminaire), mesh, Enumerable.Range(0, count));
                    continue;
                }
                // Nobody has given it a look: the area's reflectances, by the way each triangle faces
                foreach (IGrouping<string, int> side in Enumerable.Range(0, count).GroupBy(i => { double z = mesh.NormalOf(i).Z; return z > 0.7 ? "floor" : z < -0.7 ? "ceiling" : "wall"; }))
                    AddMesh(side.Key, mesh, side);
            }
        }

        void AddMesh(string shader, PhotoMesh mesh, IEnumerable<int> triangles)
        {
            var number = new Dictionary<int, int>();
            var points = new StringBuilder();
            var verts = new StringBuilder();
            var uv = new StringBuilder();
            int count = 0;
            bool hasUv = mesh.Uv.Count == mesh.Points.Count;
            foreach (int t in triangles)
            {
                count++;
                for (int k = 0; k < 3; k++)
                {
                    int p = mesh.Triangles[t * 3 + k];
                    if (!number.TryGetValue(p, out int n))
                    {
                        number[p] = n = number.Count;
                        Vec3 v = mesh.Points[p];
                        points.Append(N(v.X)).Append(' ').Append(N(v.Y)).Append(' ').Append(N(v.Z)).Append(' ');
                    }
                    verts.Append(n).Append(' ');
                    if (hasUv) uv.Append(N(mesh.Uv[p].X)).Append(' ').Append(N(mesh.Uv[p].Y)).Append(' ');     // one per corner
                }
            }
            if (count == 0) return;
            string nverts = string.Concat(Enumerable.Repeat("3 ", count)).TrimEnd();
            _items.Append($"<state shader=\"{shader}\" interpolation=\"flat\"><mesh P=\"").Append(points.ToString().TrimEnd())
                  .Append($"\" nverts=\"{nverts}\" verts=\"").Append(verts.ToString().TrimEnd()).Append('"');
            if (hasUv) _items.Append(" UV=\"").Append(uv.ToString().TrimEnd()).Append('"');
            _items.Append(" /></state>\n");
        }

        /// <summary>
        /// Adds a plain floor, ceiling or wall where the model has none: a room bounded by lines has no walls, and an architect's
        /// model often has no ceilings. Without them the light would leave the room.
        /// </summary>
        void Close(RoomPolygon room, double height)
        {
            double z0 = room.FloorElevationM, middle = z0 + height * 0.5;
            List<Vec2> inside = InnerPoints(room);
            bool Missing(Vec3 direction, double far) => inside.Count > 0 && inside.Count(p => double.IsInfinity(_model.Hit(new Vec3(p.X, p.Y, middle), direction, far))) * 2 > inside.Count;
            if (Missing(-Vec3.UnitZ, height * 0.5 + 0.5)) { AddSlab(room, z0, "floor", true); _added.Add("floor"); }
            if (_input.Mode == CalculationMode.Exterior) return;       // open to the sky and around
            if (Missing(Vec3.UnitZ, height * 0.5 + 1)) { AddSlab(room, z0 + height, "ceiling", false); _added.Add("ceiling"); }

            foreach ((Vec2 A, Vec2 B) edge in Edges(room))
                foreach ((Vec2 a, Vec2 b) in Closed(edge.A, edge.B, z0))
                {
                    Vec2 d = b - a;
                    if (d.Length < 0.05) continue;
                    var out1 = new Vec2(d.Y / d.Length, -d.X / d.Length);
                    if (room.ContainsPoint((a + b) * 0.5 + out1 * 0.02)) out1 = out1 * -1;
                    // Low and high: a door or a window leaves only one of them open
                    int tries = Math.Max(3, Math.Min(12, (int)(d.Length / 0.8))), open = 0;
                    for (int k = 0; k < tries; k++)
                    {
                        Vec2 p = a + d * ((k + 0.5) / tries) - out1 * 0.15;
                        var direction = new Vec3(out1.X, out1.Y, 0);
                        if (new[] { 0.12, 0.92 }.All(h => double.IsInfinity(_model.Hit(new Vec3(p.X, p.Y, z0 + h * height), direction, 0.75)))) open++;
                    }
                    if (open * 2 <= tries) continue;
                    AddPolygon("wall", new[] { new Vec3(a.X, a.Y, z0), new Vec3(b.X, b.Y, z0), new Vec3(b.X, b.Y, z0 + height), new Vec3(a.X, a.Y, z0 + height) });
                    _added.Add("walls");
                }
        }

        /// <summary>The edge without the parts that are open to the next room.</summary>
        IEnumerable<(Vec2, Vec2)> Closed(Vec2 a, Vec2 b, double floorM)
        {
            double at = 0;
            foreach ((double from, double to) in (_input.Walls ?? new List<ComputeWall>()).Where(w => w.IsOpening).Select(w => OnEdge(a, b, w, floorM)).Where(o => o.To > o.From).OrderBy(o => o.From))
            {
                if (from > at) yield return (a + (b - a) * at, a + (b - a) * from);
                at = Math.Max(at, to);
            }
            if (at < 1) yield return (a + (b - a) * at, b);
        }

        void AddNote()
        {
            string[] added = new[] { "floor", "ceiling", "walls" }.Where(_added.Contains).ToArray();
            if (added.Length > 0) Notes.Add($"the model has no {string.Join(" or ", added)} here, so plain ones with the area's reflectances were added");
        }

        static List<Vec2> InnerPoints(RoomPolygon room)
        {
            var points = new List<Vec2>();
            Vec2 lo = room.BoundsMin, hi = room.BoundsMax;
            const int n = 7;
            for (int i = 0; i < n; i++)
                for (int k = 0; k < n; k++)
                {
                    var p = new Vec2(lo.X + (i + 0.47) / n * (hi.X - lo.X), lo.Y + (k + 0.53) / n * (hi.Y - lo.Y));
                    if (room.ContainsPoint(p)) points.Add(p);
                }
            return points;
        }

        void AddSlab(RoomPolygon room, double z, string shader, bool up)
        {
            IEnumerable<Vec2> outline = room.Vertices;
            double area = 0;
            for (int i = 0; i < room.Vertices.Count; i++) { Vec2 a = room.Vertices[i], b = room.Vertices[(i + 1) % room.Vertices.Count]; area += a.X * b.Y - b.X * a.Y; }
            if (area > 0 != up) outline = outline.Reverse();
            // Cut into triangles here: Cycles cuts a polygon from its first corner, which is wrong for an L-shaped room
            foreach (Vec2[] t in PolygonCutter.Triangles(outline.ToList())) AddPolygon(shader, t.Select(p => new Vec3(p.X, p.Y, z)).ToArray());
        }

        void AddPolygon(string shader, Vec3[] p) =>
            _items.Append($"<state shader=\"{shader}\" interpolation=\"flat\"><mesh P=\"{string.Join(" ", p.Select(v => $"{N(v.X)} {N(v.Y)} {N(v.Z)}"))}\" nverts=\"{p.Length}\" verts=\"{string.Join(" ", Enumerable.Range(0, p.Length))}\" /></state>\n");

        // ------------------------------------------------------------------ the light

        void AddLuminaires((Vec3 Min, Vec3 Max) box)
        {
            List<ComputeWall> walls = RoomRadiosity.AtCorners((_input.Walls ?? new List<ComputeWall>()).Where(w => !w.IsOpening), _input.Rooms);
            List<DirectIlluminanceEngine.Emitter> emitters = DirectIlluminanceEngine.BuildEmitters(_input, walls, new List<string>(), out string error);
            if (error != null) throw new InvalidOperationException(error);
            var files = new Dictionary<LightDistribution, string>();
            var shaders = new Dictionary<(string, long), string>();
            int used = 0;
            foreach (DirectIlluminanceEngine.Emitter m in emitters)
            {
                Vec3 c = m.Centre;
                if (c.X < box.Min.X || c.Y < box.Min.Y || c.Z < box.Min.Z || c.X > box.Max.X || c.Y > box.Max.Y || c.Z > box.Max.Z) continue;
                used++;
                if (!files.TryGetValue(m.Light, out string ies))
                {
                    files[m.Light] = ies = $"light{files.Count}.ies";
                    _files[ies] = Ies(m.Light);
                }
                bool round = m.Round || m.AlongC0 <= 0;
                double a = m.AlongC0 > 0 ? m.AlongC0 : 0.1, b = m.AlongC90 > 0 ? m.AlongC90 : 0.1;
                List<Vec2> outline = Outline(a, b, round, out double area);
                double scale = m.Dimming * (_input.MaintenanceFactor ?? 1) / (IesNode * area);
                var key = (ies, (long)Math.Round(scale * 1e4));
                if (!shaders.TryGetValue(key, out string shader))
                {
                    shaders[key] = shader = "light" + shaders.Count;
                    _shaders.AppendLine(LightShader(shader, System.Security.SecurityElement.Escape(Path.Combine(_folder, ies).Replace('\\', '/')), scale));
                }
                Vec3 at = InFront(m);
                // The emitter's own axes: C0, C90 and against the light, so the light goes towards its -Z
                Vec3 z = -m.Axis;
                string Column(Vec3 v, int w) => $"{N(v.X)} {N(v.Y)} {N(v.Z)} {w}";
                _items.Append($"<transform matrix=\"{Column(m.C0, 0)} {Column(m.C90, 0)} {Column(z, 0)} {Column(at, 1)}\"><state shader=\"{shader}\"><mesh P=\"{string.Join(" ", outline.Select(p => $"{N(p.X)} {N(p.Y)} 0"))}\" ")
                      .Append($"nverts=\"{outline.Count}\" verts=\"{string.Join(" ", Enumerable.Range(0, outline.Count))}\" /></state></transform>\n");
            }
            if (used == 0) throw new InvalidOperationException("The calculation has no luminaires in this room.");
        }

        /// <summary>
        /// Where the light leaves the luminaire: below its body and below a ceiling that hides it. The calculation takes the light from
        /// the insertion point and knows neither.
        /// </summary>
        Vec3 InFront(DirectIlluminanceEngine.Emitter m)
        {
            Vec3 from = m.Centre + m.ShadowOffset;
            double push = 0;
            if (m.Source.LuminaireKey.Length > 0)
                foreach (PhotoMesh body in _model.Meshes.Where(b => b.Kind == PhotoPartKind.Luminaire && b.LuminaireKey == m.Source.LuminaireKey))
                    foreach (int i in body.Triangles) push = Math.Max(push, Vec3.Dot(body.Points[i] - from, m.Axis));
            if (push > 0.6) push = 0;                       // a mast or a long pendant: the file's place is better than its foot
            push += 0.002;
            for (int i = 0; i < 6 && push < 1; i++)
            {
                double hit = _model.Hit(from + m.Axis * push, m.Axis, 0.3);
                if (double.IsInfinity(hit)) break;
                push += hit + 0.002;
            }
            return from + m.Axis * push;
        }

        static List<Vec2> Outline(double a, double b, bool round, out double area)
        {
            // Clockwise from +Z, so that the front faces the light's direction
            if (!round) { area = a * b; return new List<Vec2> { new Vec2(-a / 2, -b / 2), new Vec2(-a / 2, b / 2), new Vec2(a / 2, b / 2), new Vec2(a / 2, -b / 2) }; }
            const int n = 48;
            area = n / 2.0 * (a / 2) * (b / 2) * Math.Sin(2 * Math.PI / n);
            return Enumerable.Range(0, n).Select(i => new Vec2(a / 2 * Math.Cos(-2 * Math.PI * i / n), b / 2 * Math.Sin(-2 * Math.PI * i / n))).ToList();
        }

        /// <summary>
        /// Radiance = intensity / (area x cos), on both sides, so light that goes up is there too. Cycles' IES node has C0 at -Y and
        /// counts clockwise; LightCalcs has it at +X, counter-clockwise: the node gets (-y, -x, z).
        /// </summary>
        static string LightShader(string name, string ies, double scale)
        {
            string M(string n, string type, string v = "") => $"<math name=\"{n}\" math_type=\"{type}\" {v}/>\n";
            string C(string from, string to) => $"<connect from=\"{from}\" to=\"{to}\" />\n";
            return PhotoMaterials.Shader(name,
                "<geometry name=\"geo\" />\n<vector_transform name=\"own\" transform_type=\"vector\" convert_from=\"world\" convert_to=\"object\" />\n" +
                $"<ies_light name=\"ies\" filename=\"{ies}\" strength=\"1\" />\n<separate_xyz name=\"sep\" />\n<combine_xyz name=\"turn\" />\n" +
                M("nx", "multiply", "value2=\"-1\" ") + M("ny", "multiply", "value2=\"-1\" ") + M("abs", "absolute") + M("max", "maximum", "value2=\"0.001\" ") + M("div", "divide") +
                M("scale", "multiply", $"value2=\"{scale.ToString("G9", CultureInfo.InvariantCulture)}\" ") + "<emission name=\"e\" color=\"1 1 1\" />\n" +
                C("geo incoming", "own vector") + C("own vector", "sep vector") + C("sep y", "nx value1") + C("sep x", "ny value1") + C("nx value", "turn x") + C("ny value", "turn y") +
                C("sep z", "turn z") + C("turn vector", "ies vector") + C("sep z", "abs value1") + C("abs value", "max value1") + C("ies fac", "div value1") + C("max value", "div value2") +
                C("div value", "scale value1") + C("scale value", "e strength") + "<connect from=\"e emission\" to=\"output surface\" />", " emission_sampling_method=\"front_back\"");
        }

        /// <summary>The light distribution as an IES file (type C), which is what Cycles reads: every 5 degrees around, every degree down.</summary>
        internal static string Ies(LightDistribution light)
        {
            int[] gammas = Enumerable.Range(0, 181).ToArray(), planes = Enumerable.Range(0, 73).Select(i => i * 5).ToArray();
            var text = new StringBuilder("IESNA:LM-63-2002\n[TEST] LightCalcs\nTILT=NONE\n");
            text.Append($"1 -1 1 {gammas.Length} {planes.Length} 1 2 0.1 0.1 0\n1 1 0\n{string.Join(" ", gammas)}\n{string.Join(" ", planes)}\n");
            foreach (int c in planes) text.Append(string.Join(" ", gammas.Select(g => light.IntensityAt(c % 360, g).ToString("0.######", CultureInfo.InvariantCulture)))).Append('\n');
            return text.ToString();
        }
    }

    /// <summary>Cuts a simple polygon into triangles (ear clipping), keeping its direction.</summary>
    static class PolygonCutter
    {
        public static List<Vec2[]> Triangles(List<Vec2> polygon)
        {
            var result = new List<Vec2[]>();
            var p = new List<Vec2>(polygon);
            double area = 0;
            for (int i = 0; i < p.Count; i++) { Vec2 a = p[i], b = p[(i + 1) % p.Count]; area += a.X * b.Y - b.X * a.Y; }
            double sign = area >= 0 ? 1 : -1;
            double Turn(Vec2 a, Vec2 b, Vec2 c) => sign * ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X));
            while (p.Count > 3)
            {
                int ear = -1;
                for (int i = 0; i < p.Count && ear < 0; i++)
                {
                    Vec2 a = p[(i + p.Count - 1) % p.Count], b = p[i], c = p[(i + 1) % p.Count];
                    double turn = Turn(a, b, c);
                    if (Math.Abs(turn) < 1e-9) { p.RemoveAt(i); ear = -2; break; }       // on a straight line
                    if (turn < 0) continue;
                    bool empty = p.All(q => q.Equals(a) || q.Equals(b) || q.Equals(c) || !(Turn(a, b, q) >= 0 && Turn(b, c, q) >= 0 && Turn(c, a, q) >= 0));
                    if (empty) ear = i;
                }
                if (ear == -2) continue;
                if (ear < 0) ear = 1;                                                     // crosses itself: take any
                result.Add(new[] { p[(ear + p.Count - 1) % p.Count], p[ear], p[(ear + 1) % p.Count] });
                p.RemoveAt(ear);
            }
            if (p.Count == 3) result.Add(p.ToArray());
            return result;
        }
    }
}
