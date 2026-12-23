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
    /// Writes a room for the Cycles program: what the 3D view shows (<see cref="SceneFurnisher.ForPicture"/>), the calculation's
    /// luminaires with the light of their photometric files, and the camera. The light has the calculation's units, so a white surface's brightness in the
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
        readonly SurfaceScene _scene;
        /// <summary>Where the camera is; <see cref="_origin"/> is near it, because Cycles has fewer digits than a large project's coordinates need.</summary>
        readonly Vec3 _eye, _origin;
        /// <summary>The camera is in none of the rooms: it looks through the nearest walls into them, as the 3D view does.</summary>
        readonly bool _isOutside;
        readonly PhotoMaterials _materials;
        readonly string _folder;
        readonly StringBuilder _shaders = new StringBuilder(), _items = new StringBuilder();
        /// <summary>Text files to write beside the scene: name and content.</summary>
        readonly Dictionary<string, string> _files = new Dictionary<string, string>();
        /// <summary>The shaders already written, by what they show.</summary>
        readonly Dictionary<(string, PhotoSeen), string> _shaderOf = new Dictionary<(string, PhotoSeen), string>();
        /// <summary>What light meets, but for the bodies of the lit luminaires.</summary>
        readonly PhotoModel _solid = new PhotoModel();

        /// <summary>What the user should know about the picture.</summary>
        public List<string> Notes { get; } = new List<string>();

        CyclesScene(string folder, CalculationJobInput input, PhotoModel model, SurfaceScene scene, Vec3 eye, Func<string, string> findPicture)
        {
            _folder = Path.GetFullPath(folder);
            _input = input;
            _model = model;
            _materials = new PhotoMaterials(findPicture);
            _scene = scene ?? SurfaceSceneBuilder.Build(input, System.Threading.CancellationToken.None);
            _eye = eye;
            _origin = new Vec3(10 * Math.Round(eye.X / 10), 10 * Math.Round(eye.Y / 10), 10 * Math.Round(eye.Z / 10));
            _isOutside = IsOutside(input, eye);
        }

        /// <summary>Whether a place is in none of the rooms.</summary>
        public static bool IsOutside(CalculationJobInput input, Vec3 eye)
        {
            double[] heights = RoomLightingEngine.Heights(input);
            return !Enumerable.Range(0, input.Rooms.Count).Any(i => input.Rooms[i].Vertices.Count >= 3 && eye.Z > input.Rooms[i].FloorElevationM && eye.Z < input.Rooms[i].FloorElevationM + heights[i] &&
                                                                    input.Rooms[i].ContainsPoint(new Vec2(eye.X, eye.Y)));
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

        /// <summary>The part of the model a picture from <paramref name="eye"/> needs: the room and those open to it, with what is around them, or from outside all rooms.</summary>
        public static (Vec3 Min, Vec3 Max) BoxOf(CalculationJobInput input, Vec3 eye)
        {
            int at = RoomAt(input.Rooms, eye);
            if (at < 0) throw new InvalidOperationException("The calculation has no rooms to show.");
            if (IsOutside(input, eye)) return SceneFurnisher.BoxOf(input);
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
        /// <param name="shown">The scene the 3D view shows, without furniture; calculated when null.</param>
        public static string Write(string folder, CalculationJobInput input, PhotoModel model, SceneCamera camera, int width, int height,
            List<string> notes = null, Func<string, string> findPicture = null, SurfaceScene shown = null)
        {
            if (RoomAt(input.Rooms, camera.Eye) < 0) throw new InvalidOperationException("The calculation has no rooms to show.");
            var scene = new CyclesScene(folder, input, model, shown, camera.Eye, findPicture);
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
            (Vec3 Min, Vec3 Max) box = BoxOf(_input, _eye);
            List<int> open = OpenTo(_input, RoomAt(_input.Rooms, _eye)), rooms = Enumerable.Range(0, _input.Rooms.Count).Where(i => _input.Rooms[i].Vertices.Count >= 3 &&
                (_isOutside || open.Contains(i) || _input.Rooms[i].BoundsMax.X > box.Min.X && _input.Rooms[i].BoundsMin.X < box.Max.X && _input.Rooms[i].BoundsMax.Y > box.Min.Y && _input.Rooms[i].BoundsMin.Y < box.Max.Y)).ToList();
            AddParts(rooms);
            AddLuminaires(box, rooms);

            string bounces = string.Join(" ", new[] { "max_bounce", "max_diffuse_bounce", "max_glossy_bounce", "max_transmission_bounce", "transparent_max_bounce" }.Select(b => $"{b}=\"{Bounces}\""));
            return "<cycles>\n" +
                   $"<integrator {bounces} sample_clamp_direct=\"0\" sample_clamp_indirect=\"0\" use_adaptive_sampling=\"false\" use_denoise=\"true\" denoiser_type=\"openimagedenoise\" denoiser_passes=\"3\" />\n" +
                   "<film filter_type=\"blackman_harris\" filter_width=\"1.5\" />\n" +
                   // Behind the rooms the picture is empty, for the window's background
                   (_isOutside ? "<background transparent=\"true\" />\n" : "") + Camera(camera, width, height) + "\n" + _shaders + _items + "</cycles>\n";
        }

        /// <summary>Cycles' camera looks along +Z with +Y up; the matrix is written column by column. Its angle is that of the shorter side.</summary>
        string Camera(SceneCamera c, int width, int height)
        {
            double fov = c.FieldOfViewDeg * Math.PI / 180;
            if (width < height) fov = 2 * Math.Atan(Math.Tan(fov / 2) * width / height);
            string Column(Vec3 v, int w) => $"{N(v.X)} {N(v.Y)} {N(v.Z)} {w}";
            return $"<transform matrix=\"{Column(c.Right, 0)} {Column(c.Up, 0)} {Column(c.Forward, 0)} {Column(c.Eye - _origin, 1)}\">" +
                   $"<camera width=\"{width}\" height=\"{height}\" camera_type=\"perspective\" fov=\"{N(fov)}\" /></transform>";
        }

        // ------------------------------------------------------------------ the building

        void AddParts(List<int> rooms)
        {
            var bare = new HashSet<string>();
            var meshes = new Dictionary<string, List<(PhotoMesh Mesh, double Nearer, IEnumerable<int> Triangles)>>();
            NormalLighting normal = _input.SurfacesForPictures();
            double floorLux = _scene.MeanLux(ScenePart.Floor);
            if (!(floorLux > 0)) floorLux = 1;
            double glazing = _scene.Pieces.FirstOrDefault(p => p.Part == ScenePart.Glazing)?.Reflectance ?? 0;
            foreach (PicturePart part in SceneFurnisher.ForPicture(_scene, _model, _eye, rooms, _isOutside, _input.Mode == CalculationMode.Exterior, bare))
            {
                PhotoMesh mesh = part.Mesh;
                int count = mesh.Triangles.Count / 3;
                if (count == 0) continue;
                PhotoSeen seen = part.Paint == PicturePaint.LuminaireBody ? PhotoSeen.ByCamera : part.IsUnseen ? PhotoSeen.ByLight : part.IsOneSided ? PhotoSeen.FromFront : PhotoSeen.Always;
                if (part.Paint != PicturePaint.LuminaireBody) _solid.Meshes.Add(Solid(mesh));
                void Add(string shader, IEnumerable<int> triangles)
                {
                    if (!meshes.TryGetValue(shader, out var list)) meshes[shader] = list = new List<(PhotoMesh, double, IEnumerable<int>)>();
                    list.Add((mesh, part.Nearer, triangles));
                }
                string Plain(PicturePaint paint) => paint == PicturePaint.Floor ? Matt("floor", normal.FloorReflectance, seen) : paint == PicturePaint.Ceiling ? Matt("ceiling", normal.CeilingReflectance, seen)
                    : paint == PicturePaint.Glazing ? Matt("glazing", glazing, seen) : paint == PicturePaint.LuminaireOff ? Matt("off", OffReflectance, seen) : Matt("wall", normal.WallReflectance, seen);
                _model.Materials.TryGetValue(mesh.Material, out PhotoMaterial material);
                if (_isOutside && (part.Paint == PicturePaint.LuminaireBody || part.Paint == PicturePaint.LuminaireOff))
                {
                    double grey = part.Paint == PicturePaint.LuminaireOff ? OffReflectance : 0.5;
                    Add(Named(part.Paint.ToString(), seen, n => PhotoMaterials.Glowing(n, grey, 0.5 * grey * floorLux / Math.PI, seen)), Enumerable.Range(0, count));
                }
                else if (part.Paint != PicturePaint.Material && part.Paint != PicturePaint.LuminaireBody) Add(Plain(part.Paint), Enumerable.Range(0, count));
                else if (mesh.Kind != PhotoPartKind.RoomSurface || PhotoMaterials.HasOwnLook(material)) Add(Named("m|" + mesh.Material, seen, name => _materials.Of(name, material, seen)), Enumerable.Range(0, count));
                else
                    // Nobody has given it a look: the area's reflectances, by the way each triangle faces
                    foreach (IGrouping<PicturePaint, int> side in Enumerable.Range(0, count).GroupBy(i => { double z = mesh.NormalOf(i).Z; return z > 0.7 ? PicturePaint.Floor : z < -0.7 ? PicturePaint.Ceiling : PicturePaint.Wall; }))
                        Add(Plain(side.Key), side);
            }
            foreach (var of in meshes) AddMesh(of.Key, of.Value);
            string[] added = new[] { "floor", "ceiling", "walls" }.Where(bare.Contains).ToArray();
            if (added.Length > 0) Notes.Add($"where the model has no {string.Join(" or ", added)}, plain ones with the area's reflectances are shown");
        }

        /// <summary>How much a luminaire that is off reflects: as dark as in the 3D view.</summary>
        const double OffReflectance = 0.18;

        /// <summary>The same triangles, met by light whatever they are.</summary>
        static PhotoMesh Solid(PhotoMesh m)
        {
            var solid = new PhotoMesh();
            solid.Points.AddRange(m.Points);
            solid.Triangles.AddRange(m.Triangles);
            return solid;
        }

        string Matt(string name, double reflectance, PhotoSeen seen) => Named(name, seen, n => PhotoMaterials.Diffuse(n, reflectance, seen), seen == PhotoSeen.Always ? name : name + "_" + seen);

        string Named(string key, PhotoSeen seen, Func<string, string> write, string name = null)
        {
            if (!_shaderOf.TryGetValue((key, seen), out string own))
            {
                _shaderOf[(key, seen)] = own = name ?? "m" + _shaderOf.Count;
                _shaders.AppendLine(write(own));
            }
            return own;
        }

        /// <summary>
        /// A place as the scene file has it: nearer to the camera by a share of the distance. Beyond <see cref="FarM"/> it is no more than there, or a
        /// light seen from above would come through the ceiling it hangs under.
        /// </summary>
        Vec3 Placed(Vec3 p, double nearer)
        {
            Vec3 d = _eye - p;
            return p + d * (nearer * Math.Min(1, FarM / Math.Max(d.Length, 1e-9))) - _origin;
        }

        const double FarM = 4;

        void AddMesh(string shader, List<(PhotoMesh Mesh, double Nearer, IEnumerable<int> Triangles)> parts)
        {
            StringBuilder points = new StringBuilder(), verts = new StringBuilder(), uv = new StringBuilder();
            int count = 0, numbers = 0;
            bool hasUv = parts.Any(p => p.Mesh.Uv.Count > 0);
            foreach ((PhotoMesh mesh, double nearer, IEnumerable<int> triangles) in parts)
            {
                var number = new Dictionary<int, int>();
                bool own = mesh.Uv.Count == mesh.Points.Count;
                foreach (int t in triangles)
                {
                    count++;
                    for (int k = 0; k < 3; k++)
                    {
                        int p = mesh.Triangles[t * 3 + k];
                        if (!number.TryGetValue(p, out int n))
                        {
                            number[p] = n = numbers++;
                            Vec3 v = Placed(mesh.Points[p], nearer);
                            points.Append(N(v.X)).Append(' ').Append(N(v.Y)).Append(' ').Append(N(v.Z)).Append(' ');
                        }
                        verts.Append(n).Append(' ');
                        if (hasUv) uv.Append(own ? N(mesh.Uv[p].X) + " " + N(mesh.Uv[p].Y) + " " : "0 0 ");     // one per corner
                    }
                }
            }
            if (count == 0) return;
            string nverts = string.Concat(Enumerable.Repeat("3 ", count)).TrimEnd();
            _items.Append($"<state shader=\"{shader}\" interpolation=\"flat\"><mesh P=\"").Append(points.ToString().TrimEnd())
                  .Append($"\" nverts=\"{nverts}\" verts=\"").Append(verts.ToString().TrimEnd()).Append('"');
            if (hasUv) _items.Append(" UV=\"").Append(uv.ToString().TrimEnd()).Append('"');
            _items.Append(" /></state>\n");
        }

        // ------------------------------------------------------------------ the light

        void AddLuminaires((Vec3 Min, Vec3 Max) box, List<int> rooms)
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
                if (!rooms.Any(i => _input.Rooms[i].ContainsLuminairePosition(c)) && (c.X < box.Min.X || c.Y < box.Min.Y || c.Z < box.Min.Z || c.X > box.Max.X || c.Y > box.Max.Y || c.Z > box.Max.Z)) continue;
                used++;
                if (!files.TryGetValue(m.Light, out string ies))
                {
                    files[m.Light] = ies = $"light{files.Count}.ies";
                    _files[ies] = Ies(m.Light);
                }
                bool round = m.Round || m.AlongC0 <= 0;
                double a = m.AlongC0 > 0 ? m.AlongC0 : 0.1, b = m.AlongC90 > 0 ? m.AlongC90 : 0.1;
                List<Vec2> outline = Outline(a, b, round, out double area);
                double scale = m.Dimming * (_input.MaintenanceFactor ?? 1) / (IesNode * area * m.PlaceCount);
                var key = (ies, (long)Math.Round(scale * 1e4));
                if (!shaders.TryGetValue(key, out string shader))
                {
                    shaders[key] = shader = "light" + shaders.Count;
                    _shaders.AppendLine(LightShader(shader, System.Security.SecurityElement.Escape(Path.Combine(_folder, ies).Replace('\\', '/')), scale));
                }
                // The emitter's own axes: C0, C90 and against the light, so the light goes towards its -Z
                Vec3 z = -m.Axis;
                string Column(Vec3 v, int w) => $"{N(v.X)} {N(v.Y)} {N(v.Z)} {w}";
                for (int k = 0; k < m.PlaceCount; k++)
                    _items.Append($"<transform matrix=\"{Column(m.C0, 0)} {Column(m.C90, 0)} {Column(z, 0)} {Column(Placed(InFront(m, m.Place(k)), LightNearer), 1)}\"><state shader=\"{shader}\"><mesh P=\"{string.Join(" ", outline.Select(p => $"{N(p.X)} {N(p.Y)} 0"))}\" ")
                          .Append($"nverts=\"{outline.Count}\" verts=\"{string.Join(" ", Enumerable.Range(0, outline.Count))}\" /></state></transform>\n");
            }
            if (used == 0) throw new InvalidOperationException("The calculation has no luminaires in this room.");
        }

        /// <summary>The light is before everything it lies on (<see cref="PicturePart.Nearer"/>).</summary>
        const double LightNearer = 5e-4;

        /// <summary>
        /// Where the light leaves the luminaire: below its body and below a ceiling that hides it. The calculation takes the light from
        /// the insertion point and knows neither.
        /// </summary>
        Vec3 InFront(DirectIlluminanceEngine.Emitter m, Vec3 place)
        {
            Vec3 from = place + m.ShadowOffset;
            double push = 0;
            if (m.Source.LuminaireKey.Length > 0)
                foreach (PhotoMesh body in _model.Meshes.Where(b => b.Kind == PhotoPartKind.Luminaire && b.LuminaireKey == m.Source.LuminaireKey))
                    foreach (int i in body.Triangles) push = Math.Max(push, Vec3.Dot(body.Points[i] - from, m.Axis));
            if (push > 0.6) push = 0;                       // a mast or a long pendant: the file's place is better than its foot
            push += 0.002;
            for (int i = 0; i < 6 && push < 1; i++)
            {
                double hit = _solid.Hit(from + m.Axis * push, m.Axis, 0.3);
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
        string LightShader(string name, string ies, double scale)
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
                C("div value", "scale value1") + C("scale value", "e strength") + PhotoMaterials.ToOutput("e emission", _isOutside ? PhotoSeen.FromFront : PhotoSeen.Always), " emission_sampling_method=\"front_back\"");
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
}
