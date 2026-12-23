#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using LightCalcs.Domain;
using LightCalcs.Photometry;
using LightCalcs.Rendering;
using LightCalcs.Visualization;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>The photorealistic picture without the Cycles program: the scene file, the materials, the program's words and the picture file.</summary>
    public class PhotoTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "lightcalcs-" + Guid.NewGuid().ToString("N"));

        public PhotoTests() => Directory.CreateDirectory(_dir);
        public void Dispose() => Directory.Delete(_dir, true);

        static CalculationJobInput Job()
        {
            Vec2[] c = { new Vec2(0, 0), new Vec2(6, 0), new Vec2(6, 2), new Vec2(2, 2), new Vec2(2, 5), new Vec2(0, 5) };      // an L
            return new CalculationJobInput
            {
                JobId = "photo", Mode = CalculationMode.Normal, MaintenanceFactor = 0.8, Normal = new NormalLighting(), Settings = new AnalysisSettings(),
                Rooms = { new RoomPolygon { Vertices = c.ToList(), CeilingHeightM = 3, Name = "L" } },
                Walls = c.Select((p, i) => JobInputBuilder.ToComputeWall(new WallSegment2D { Start = p, End = c[(i + 1) % c.Length], ThicknessM = 0.2 })).ToList(),
                Sources =
                {
                    JobInputBuilder.BuildSource(new LuminaireInstance { ElementId = 7, Position = new Vec3(1, 1, 2.8), FacingDirection = new Vec3(0, 1, 0), ModelAimDeg = 90 },
                        new LuminaireTypeMapping { PhotometricFilePath = Path.Combine(AppContext.BaseDirectory, "Data", "LC-TEST-A.ldt") }, "Test : A")
                }
            };
        }

        static readonly SceneCamera Eye = SceneCamera.Standing(new Vec3(0.5, 0.5, 1.6), 0);

        XElement Scene(PhotoModel model, List<string> notes = null, Func<string, string> find = null) =>
            XDocument.Load(CyclesScene.Write(_dir, Job(), model, Eye, 300, 200, notes, find ?? (s => null))).Root;

        static double[] Numbers(XElement e, string name) => e.Attribute(name).Value.Split(' ').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();

        static double AreaXy(IEnumerable<XElement> meshes) => meshes.Sum(m =>
        {
            double[] p = Numbers(m, "P");
            int n = p.Length / 3;
            return Enumerable.Range(0, n).Sum(i => p[i * 3] * p[(i + 1) % n * 3 + 1] - p[(i + 1) % n * 3] * p[i * 3 + 1]) / 2;
        });

        static IEnumerable<XElement> With(XElement scene, string shader) => scene.Descendants("state").Where(s => (string)s.Attribute("shader") == shader).Elements("mesh");

        static void Quad(PhotoMesh m, Vec3 a, Vec3 b, Vec3 c, Vec3 d)
        {
            int n = m.Points.Count;
            m.Points.AddRange(new[] { a, b, c, d });
            m.Triangles.AddRange(new[] { n, n + 1, n + 2, n, n + 2, n + 3 });
        }

        [Fact]
        public void AnEmptyModel_GetsAClosedRoomInTheAreasReflectances()
        {
            var notes = new List<string>();
            XElement s = Scene(new PhotoModel(), notes);
            Assert.Equal(18, AreaXy(With(s, "floor")), 6);              // faces up, the L is not filled
            Assert.Equal(-18, AreaXy(With(s, "ceiling")), 6);           // faces down
            Assert.Equal(6, With(s, "wall").Count());
            Assert.Contains("floor", notes.Single());
        }

        [Fact]
        public void WhatTheModelHas_IsNotAddedAgain_AndAPlainSurfaceGetsTheReflectances()
        {
            var model = new PhotoModel();
            model.Materials["grey"] = new PhotoMaterial { Color = new[] { 127, 127, 127 } };
            var slab = new PhotoMesh { Material = "grey", Kind = PhotoPartKind.RoomSurface };
            Quad(slab, new Vec3(-1, -1, 0), new Vec3(7, -1, 0), new Vec3(7, 6, 0), new Vec3(-1, 6, 0));                 // the top of a floor
            Quad(slab, new Vec3(-1, -1, 3), new Vec3(-1, 6, 3), new Vec3(7, 6, 3), new Vec3(7, -1, 3));                 // the underside of a ceiling
            Quad(slab, new Vec3(-0.1, 6, 0), new Vec3(-0.1, -1, 0), new Vec3(-0.1, -1, 3), new Vec3(-0.1, 6, 3));       // the wall at x = 0
            model.Meshes.Add(slab);
            var notes = new List<string>();
            XElement s = Scene(model, notes);
            Assert.Single(With(s, "floor"));
            Assert.Single(With(s, "ceiling"));
            Assert.Equal(1 + 5, With(s, "wall").Count());
            Assert.DoesNotContain("floor", notes.Single());
        }

        [Fact]
        public void ARoomSeparationLine_StaysOpen_AndTheRoomBehindItIsThere()
        {
            CalculationJobInput job = Job();
            job.Rooms[0].Vertices = new List<Vec2> { new Vec2(0, 0), new Vec2(6, 0), new Vec2(6, 2), new Vec2(0, 2) };
            // One behind the line and one elsewhere
            job.Rooms.Add(new RoomPolygon { Vertices = { new Vec2(0, 2), new Vec2(2, 2), new Vec2(2, 5), new Vec2(0, 5) }, CeilingHeightM = 3, Name = "behind" });
            job.Rooms.Add(new RoomPolygon { Vertices = { new Vec2(20, 0), new Vec2(22, 0), new Vec2(22, 2), new Vec2(20, 2) }, CeilingHeightM = 3, Name = "elsewhere" });
            job.Walls.Add(new ComputeWall { Start = new Vec2(2, 2), End = new Vec2(0, 2), Kind = WallKind.Open });
            var notes = new List<string>();
            XElement scene = XDocument.Load(CyclesScene.Write(_dir, job, new PhotoModel(), Eye, 300, 200, notes, s => null)).Root;

            Assert.Equal(18, AreaXy(With(scene, "floor")), 6);
            Assert.Equal(-18, AreaXy(With(scene, "ceiling")), 6);
            double wall = With(scene, "wall").Sum(m => { double[] p = Numbers(m, "P"); return Math.Sqrt(Math.Pow(p[3] - p[0], 2) + Math.Pow(p[4] - p[1], 2)); });
            Assert.Equal(22, wall, 6);                      // the L's outline: 6 + 2 + 4 + 3 + 2 + 5, without the line
            Assert.Single(notes);
            (Vec3 min, Vec3 max) = CyclesScene.BoxOf(job, Eye.Eye);
            Assert.Equal((-4, 9, 10), (min.X, max.Y, max.X));
        }

        [Fact]
        public void TheLight_IsBelowTheBody_AndPointsDown()
        {
            var model = new PhotoModel();
            var body = new PhotoMesh { Material = "x", Kind = PhotoPartKind.Luminaire, LuminaireKey = "7" };
            Quad(body, new Vec3(0.9, 0.9, 2.7), new Vec3(0.9, 1.1, 2.7), new Vec3(1.1, 1.1, 2.7), new Vec3(1.1, 0.9, 2.7));
            model.Meshes.Add(body);
            XElement s = Scene(model);
            XElement light = s.Elements("transform").Single(t => t.Descendants("state").Any());
            double[] m = Numbers(light, "matrix");
            Assert.Equal(2.698, m[14], 6);
            Assert.Equal(new[] { 1.0, 0, 0 }, new[] { m[0], m[1], m[2] }.Select(v => Math.Round(v, 9) + 0.0));      // C0 of an LDT with the front to +Y is +X
            Assert.Equal(1, m[10], 9);                                      // the light goes to -Z
            // Clockwise from above: its front looks down
            double[] p = Numbers(light.Descendants("mesh").Single(), "P");
            Assert.True((p[3] - p[0]) * (p[7] - p[1]) - (p[4] - p[1]) * (p[6] - p[0]) < 0);
            string ies = s.Descendants("ies_light").Single().Attribute("filename").Value;
            Assert.True(File.Exists(ies));
            // Seen by the camera only, so it takes no light away
            Assert.Contains(s.Elements("shader"), x => x.Elements("connect").Any(c => (string)c.Attribute("from") == "path is_camera_ray"));
        }

        [Fact]
        public void TheIesFile_HasTheSameLight()
        {
            LightDistribution light = PhotometryLibrary.Load(Path.Combine(AppContext.BaseDirectory, "Data", "LC-TEST-B.ldt")).Distribution;
            string path = Path.Combine(_dir, "b.ies");
            File.WriteAllText(path, CyclesScene.Ies(light));
            LoadedPhotometry again = PhotometryLibrary.Load(path);
            Assert.Null(again.Problem);
            foreach (double c in new[] { 0.0, 35, 90, 200, 270, 355 })
                foreach (double g in new[] { 0.0, 20, 61, 90, 120 }) Assert.Equal(light.IntensityAt(c, g), again.Distribution.IntensityAt(c, g), 3);
        }

        [Fact]
        public void Materials_ColourPictureGlassAndMetal()
        {
            string file = Path.Combine(_dir, "wood & oak.JPG");
            File.WriteAllText(file, "x");
            var m = new PhotoMaterials(s => s == "wood.jpg" ? file : null);
            XElement wood = XElement.Parse(m.Of("a", new PhotoMaterial
            {
                Schema = "PrismOpaqueSchema",
                Properties =
                {
                    ["opaque_albedo"] = new[] { 1.0, 0.5, 0, 1 }, ["surface_roughness"] = 0.4, ["opaque_f0"] = 0.04, ["opaque_albedo>unifiedbitmap_Bitmap"] = "wood.jpg",
                    ["opaque_albedo>texture_RealWorldScaleX"] = 0.6096, ["opaque_albedo>texture_RealWorldScaleY"] = 0.0254
                }
            }));
            XElement b = wood.Element("principled_bsdf");
            Assert.Equal(new[] { 0.9, 0.2140411, 0 }, Numbers(b, "base_color"));
            Assert.Equal(1.5, double.Parse(b.Attribute("ior").Value, CultureInfo.InvariantCulture), 6);
            Assert.Equal(new[] { 0.5, 1, 1 }, Numbers(wood.Element("mapping"), "scale"));           // 2 ft wide; an inch means that nobody set it
            Assert.Equal("tex/0.jpg", (string)wood.Element("image_texture").Attribute("filename"));
            Assert.Equal(file, m.Pictures.Single().Key);

            Assert.Contains("glass_bsdf", m.Of("b", new PhotoMaterial { Color = new[] { 200, 220, 230 }, Transparency = 0.75 }));
            Assert.Contains("metallic=\"1\"", m.Of("c", new PhotoMaterial { Schema = "PrismMetalSchema", Properties = { ["metal_f0"] = new[] { 0.9, 0.9, 0.9, 1 } } }));
            Assert.False(PhotoMaterials.HasOwnLook(new PhotoMaterial { Color = new[] { 127, 127, 127 } }));
            Assert.True(PhotoMaterials.HasOwnLook(new PhotoMaterial { Color = new[] { 160, 90, 40 } }));
        }

        [Fact]
        public void TheProgramsWords()
        {
            Assert.Equal(0.6289, CyclesRunner.ProgressOf("Progress 62.89   Sample 161/256      ").Value, 9);
            Assert.Null(CyclesRunner.ProgressOf("Finished Rendering."));
            Assert.True(CyclesRunner.Judge(0, true, "Progress 100.00   Finished\r\nFinished Rendering.").Ok);
            Assert.False(CyclesRunner.Judge(0, true, "ERROR: Could not read IES file from x").Ok);
            Assert.False(CyclesRunner.Judge(1, false, "Unknown device: CUDA").Ok);
            Assert.False(CyclesRunner.Judge(0, false, "").Ok);
            // A card without a kernel of its own (ends with 0) and an old driver: the processor takes over
            Assert.Contains("(12.0)", CyclesRunner.Judge(0, false, "ERROR: CUDA binary kernel for this graphics card compute capability (12.0) not found.").Problem);
            Assert.False(CyclesRunner.Judge(1, false, "Device driver outdated: CUDA").Ok);
            Assert.False(CyclesRunner.Judge(0, false, "System is out of GPU memory").Ok);
            CyclesRunner.Outcome o = CyclesRunner.Judge(0, true, "WARNING: Image file 'a.jpg' does not exist.");
            Assert.True(o.Ok);
            Assert.Equal(1, o.MissingPictures);
        }

        [Fact]
        public void TheCardTest_SaysWhatIsWrong()
        {
            string[] kernels = { "kernel_sm_86.cubin.zst (3.2 MB)", "kernel_sm_89.cubin.zst (3.2 MB)", "kernel_sm_120.cubin.zst (4.3 MB)" };
            Assert.Equal("kernel_sm_120.cubin.zst", CardTest.KernelFor("12.0", kernels));
            Assert.Equal("kernel_sm_89.cubin.zst", CardTest.KernelFor("8.9", kernels));
            Assert.Equal("kernel_sm_86.cubin.zst", CardTest.KernelFor("8.7", kernels));
            Assert.Null(CardTest.KernelFor("7.5", kernels));
            Assert.Null(CardTest.KernelFor("[N/A]", kernels));

            CardTest Test(string driver, string problem, bool processor = true)
            {
                var t = new CardTest { Program = "cycles.exe", Card = new CardTest.Trial { Problem = problem }, Processor = new CardTest.Trial { Problem = processor ? "" : "broken" } };
                t.Nvidia.AddRange(CardTest.CardsOf($"0, NVIDIA RTX A2000, {driver}, 6138, 812, 8.6\r\n"));
                return t;
            }
            Assert.Contains("Install NVIDIA driver 580", Test("552.22", "Device driver outdated: CUDA").Verdict());
            CardTest noKernel = Test("610.88", "ERROR: CUDA binary kernel for this graphics card compute capability (12.0) not found.");
            Assert.Contains("files are missing", noKernel.Verdict());
            noKernel.Kernels.AddRange(kernels);
            Assert.Contains("no kernel file for this kind", noKernel.Verdict());
            CardTest.Trial full = new CardTest.Trial { Problem = "System is out of GPU memory" };
            CardTest small = Test("610.88", "");
            Assert.True(small.IsCardUsed);
            small.CardFull = full;
            Assert.False(small.IsCardUsed);
            Assert.Contains("memory ran out", small.Verdict());
            small.CardFull = new CardTest.Trial { Seconds = 14.6 };
            small.MeanOff = 0.0001; small.PixelOff = 0.002;
            Assert.Equal("The NVIDIA RTX A2000 is used and works correctly: a test picture took 15 s.", small.Verdict());
            small.PixelOff = 0.3;
            Assert.Contains("differs", small.Verdict());
            Assert.Contains("could not make", Test("610.88", "x", processor: false).Verdict());
            Assert.Contains("not on this computer", new CardTest().Verdict());
            Assert.Contains("No NVIDIA", new CardTest { Program = "x", Card = full, Processor = new CardTest.Trial() }.Verdict());

            CardTest.Note(small.Nvidia, "0, 2400, 97"); CardTest.Note(small.Nvidia, "0, 2100, 12"); CardTest.Note(small.Nvidia, "[N/A]");
            string log = small.Text(new DateTime(2026, 1, 2));
            Assert.Contains("up to 2400 MB in use, up to 97 % busy", log);
            Assert.Equal(@"%USERPROFILE%\x (user) on (computer), marinated", CardTest.Nameless(@"C:\Users\mari\x Mari on PC-17, marinated", @"C:\Users\mari", "mari", "PC-17"));
        }

        [Fact]
        public void TheCardTestsRoom_HasLightPictureMetalAndGlass()
        {
            XElement s = XDocument.Load(CardTest.WriteScene(_dir, 480, 270)).Root;
            Assert.Equal(2, s.Elements("transform").Count(t => t.Descendants("state").Any()));
            Assert.True(File.Exists(s.Descendants("ies_light").First().Attribute("filename").Value));
            Assert.True(File.Exists(Path.Combine(_dir, s.Descendants("image_texture").Single().Attribute("filename").Value)));
            Assert.Single(s.Descendants("glass_bsdf"));
            var a = new PhotoPicture(1, 2, new float[] { 1, 1, 1, 1, 1, 1 });
            Assert.Equal((0, 0), CardTest.Compare(a, a));
            Assert.Equal(1, CardTest.Compare(new PhotoPicture(1, 2, new float[] { 2, 2, 2, 2, 2, 2 }), a).Mean, 9);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(3)]
        public void Exr_IsRead(int compression)
        {
            const int w = 5, h = 20;
            float Value(int x, int y, int c) => x + 10 * y + 0.25f * c;             // c: 0 = B, 1 = G, 2 = R
            string path = Path.Combine(_dir, "p.exr");
            using (var o = new BinaryWriter(File.Create(path)))
            {
                void Text(string s) { o.Write(Encoding.ASCII.GetBytes(s)); o.Write((byte)0); }
                o.Write(20000630); o.Write(2);
                Text("channels"); Text("chlist"); o.Write(3 * 18 + 1);
                foreach (string c in new[] { "B", "G", "R" }) { Text(c); o.Write(2); o.Write(0); o.Write(1); o.Write(1); }
                o.Write((byte)0);
                Text("compression"); Text("compression"); o.Write(1); o.Write((byte)compression);
                Text("dataWindow"); Text("box2i"); o.Write(16); o.Write(0); o.Write(0); o.Write(w - 1); o.Write(h - 1);
                o.Write((byte)0);
                int per = compression == 3 ? 16 : 1;
                var blocks = new List<byte[]>();
                for (int y = 0; y < h; y += per)
                {
                    var raw = new List<byte>();
                    for (int r = y; r < Math.Min(h, y + per); r++) for (int c = 0; c < 3; c++) for (int x = 0; x < w; x++) raw.AddRange(BitConverter.GetBytes(Value(x, r, c)));
                    byte[] d = raw.ToArray();
                    if (compression == 3)
                    {
                        byte[] split = d.Where((_, i) => i % 2 == 0).Concat(d.Where((_, i) => i % 2 == 1)).ToArray();
                        for (int i = split.Length - 1; i > 0; i--) split[i] = (byte)(split[i] - split[i - 1] + 128);
                        var packed = new MemoryStream();
                        packed.Write(new byte[] { 0x78, 0x9C }, 0, 2);
                        using (var z = new DeflateStream(packed, CompressionLevel.Optimal, true)) z.Write(split, 0, split.Length);
                        packed.Write(new byte[4], 0, 4);
                        if (packed.Length < d.Length) d = packed.ToArray();
                    }
                    blocks.Add(d);
                }
                long at = o.BaseStream.Position + 8 * blocks.Count;
                foreach (byte[] d in blocks) { o.Write(at); at += 8 + d.Length; }
                for (int i = 0; i < blocks.Count; i++) { o.Write(i * per); o.Write(blocks[i].Length); o.Write(blocks[i]); }
            }
            PhotoPicture p = PhotoPicture.ReadExr(path);
            Assert.Equal((w, h), (p.Width, p.Height));
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) for (int c = 0; c < 3; c++) Assert.Equal(Value(x, y, 2 - c), p.Rgb[(y * w + x) * 3 + c]);
        }

        [Fact]
        public void Brightness_IsTheSameForADimAndABrightRoom_AndGreyStaysGrey()
        {
            float[] ramp = Enumerable.Range(1, 64).SelectMany(i => Enumerable.Repeat(i / 64f, 3)).ToArray();
            byte[] dim = new PhotoPicture(64, 1, ramp).ToBgra(), bright = new PhotoPicture(64, 1, ramp.Select(v => v * 500).ToArray()).ToBgra();
            Assert.Equal(dim, bright);
            for (int i = 0; i < 64; i++) Assert.InRange(dim[i * 4] - dim[i * 4 + 2], -1, 1);
            for (int i = 1; i < 64; i++) Assert.True(dim[i * 4] >= dim[i * 4 - 4]);
            Assert.InRange(dim[31 * 4], 90, 170);
            Assert.Equal(0, new PhotoPicture(1, 1, new[] { float.NaN, 0f, 0f }).ToBgra()[1]);
        }
    }
}
