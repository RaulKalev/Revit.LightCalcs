using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Photometry;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>What the first run on a real project found: rooms without walls, long luminaires, two light parts, no factor.</summary>
    public class RealProjectFixTests : IDisposable
    {
        readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "lc-" + Guid.NewGuid().ToString("N"))).FullName;
        public void Dispose() => Directory.Delete(_dir, true);

        /// <summary>A long LDT luminaire: 1000 cd/klm × 1 klm down (or up), 20 W.</summary>
        string Ldt(string name, double length = 1200, double width = 100, bool up = false, string product = "LINE", double lm = 1000, bool round = false)
        {
            var lines = new List<string>
            {
                "Maker", "2", round ? "1" : "4", round ? "1" : "4", round ? "0" : "90", "3", "90", "", product, "A1", name, "", $"{length}", $"{width}", "50", $"{length}", $"{width}",
                "0", "0", "0", "0", up ? "0" : "100", "100", "1", "0", "1", "-1", "LED", $"{lm}", "3000", "80", "20"
            };
            lines.AddRange(Enumerable.Repeat("1", 10));
            lines.AddRange(round ? new[] { "0" } : new[] { "0", "90", "180", "270" });
            lines.AddRange(new[] { "0", "90", "180" });
            for (int i = 0; i < (round ? 1 : 2); i++) lines.AddRange(up ? new[] { "0", "0", "1000" } : new[] { "1000", "0", "0" });
            string path = Path.Combine(_dir, name);
            File.WriteAllLines(path, lines);
            Assert.Null(PhotometryLibrary.Load(path).Problem);
            return path;
        }

        static ModelRoom Room(params string[] edges)
        {
            var p = new[] { new Vec2(0, 0), new Vec2(4, 0), new Vec2(4, 3), new Vec2(0, 3) };
            return new ModelRoom
            {
                Key = "|r", Loops =
                {
                    p.Select((a, i) => new ModelRoomEdge { A = a, B = p[(i + 1) % 4], ElementName = edges[i], Kind = edges[i] == ModelRooms.SeparationName ? WallKind.Open : WallKind.Solid }).ToList()
                }
            };
        }

        [Fact]
        public void ARoomOfSeparationLinesOnly_HasWalls_ButOneOpenSideStaysOpen()
        {
            string line = ModelRooms.SeparationName;
            WallLineGroup all = Assert.Single(ModelRooms.WallGroups(new[] { Room(line, line, line, line) }));
            Assert.Equal((ModelRooms.OutlineName, WallKind.Solid, 14.0), (all.LineStyleName, all.WallType.Kind, Math.Round(all.TotalLengthM, 6)));

            List<WallLineGroup> mixed = ModelRooms.WallGroups(new[] { Room("Wall", "Wall", line, "Wall") });
            Assert.Equal(WallKind.Open, mixed.Single(g => g.LineStyleName == line).WallType.Kind);

            // A zone of lines beside a room with walls that is open to it: open there, walls on the other sides
            ModelRoom zone = Room(line, line, line, line);
            zone.Key = "|zone";
            foreach (ModelRoomEdge e in zone.Loops[0]) { e.A = new Vec2(e.A.X, e.A.Y + 3); e.B = new Vec2(e.B.X, e.B.Y + 3); }
            List<WallLineGroup> joined = ModelRooms.WallGroups(new[] { Room("Wall", "Wall", line, "Wall"), zone });
            Assert.Equal(8, joined.Single(g => g.LineStyleName == line).TotalLengthM, 6);
            Assert.Equal(10, joined.Single(g => g.LineStyleName == ModelRooms.OutlineName).TotalLengthM, 6);

            // A column in the room is no wall around it
            ModelRoom column = Room(line, line, line, line);
            column.Loops.Add(new List<ModelRoomEdge> { new ModelRoomEdge { A = new Vec2(1, 1), B = new Vec2(1, 2), ElementName = "Column", IsObstacle = true } });
            Assert.Contains(ModelRooms.WallGroups(new[] { column }), g => g.LineStyleName == ModelRooms.OutlineName);
        }

        [Fact]
        public void AssumedWalls_AreSaid_UntilTheUserConfirmsThem()
        {
            string line = ModelRooms.SeparationName;
            var area = new AnalysisArea { WallGroups = ModelRooms.WallGroups(new[] { Room(line, line, line, line) }), BoundaryRooms = { Room(line, line, line, line).ToPolygon() } };
            Assert.Contains(RunPreflight.Check(RunPreflight.InputFor(area, "")), i => i.IsWarning && i.Title == "Rooms without walls" && i.Detail.Contains("14 m"));
            area.WallGroups[0].UserEdited = true;
            Assert.DoesNotContain(RunPreflight.Check(RunPreflight.InputFor(area, "")), i => i.Title == "Rooms without walls");
        }

        [Theory]
        [InlineData(1.2, 0.1, 1200, 100, 90)]     // drawn along its right-hand side
        [InlineData(0.1, 1.2, 1200, 100, 0)]
        [InlineData(1.2, 0.1, 100, 1200, 0)]
        [InlineData(0.6, 0.6, 1200, 100, null)]   // a square body tells nothing
        [InlineData(1.2, 0.1, 600, 600, null)]
        public void LongLuminaire_IsTurnedAsTheFamilyIsDrawn(double across, double along, double length, double width, int? turn)
        {
            var body = new[] { new LuminaireInstance(), new LuminaireInstance { BodyAcrossM = across, BodyAlongM = along } };
            var m = new LuminaireTypeMapping { PhotometricFilePath = Ldt($"{length}x{width}.ldt", length, width) };
            Assert.Equal(turn, LightDirection.Of(body, m)?.TurnDeg);
            m.Mounting = MountingType.WallMounted;
            Assert.Null(LightDirection.Of(body, m));
        }

        [Fact]
        public void Turn_KeepsTheUsersEnd_AndRoundLightNeedsNone()
        {
            var body = new[] { new LuminaireInstance { BodyAcrossM = 1.2, BodyAlongM = 0.1 } };
            LightDirection d = LightDirection.Of(body, new LuminaireTypeMapping { PhotometricFilePath = Ldt("a.ldt") });
            Assert.Equal(new[] { 90, 90, 90, 270 }, new[] { 0, 90, 180, 270 }.Select(d.Keep));
            Assert.Null(LightDirection.Of(body, new LuminaireTypeMapping { PhotometricFilePath = Ldt("r.ldt", round: true) }));
        }

        [Fact]
        public void Checklist_NamesALuminaireWithItsLightAcross_AndAPossibleSecondPart()
        {
            string file = Ldt("L.ldt");
            Ldt("L (2).ldt");
            var group = new LuminaireTypeGroup
            {
                TypeKey = "F : T", Mapping = new LuminaireTypeMapping { TypeKey = "F : T", PhotometricFilePath = file },
                Instances = { new LuminaireInstance { TypeKey = "F : T", BodyAcrossM = 1.2, BodyAlongM = 0.1, Position = new Vec3(2, 1, 3) } }
            };
            var area = new AnalysisArea { LuminaireGroups = { group } };
            List<PreflightItem> Items() => RunPreflight.Check(RunPreflight.InputFor(area, ""));
            Assert.Contains(Items(), i => i.IsWarning && i.Title == "The light lies across the luminaire" && i.Detail.Contains("90°"));
            Assert.Contains(Items(), i => i.IsWarning && i.Title == "A luminaire may have a second light part" && i.Detail.Contains("'L (2).ldt'"));
            group.Mapping.PhotometryTurnDeg = 270;
            group.Mapping.PhotometricFilePath = LightFileParts.Join(new[] { file, file });
            Assert.DoesNotContain(Items(), i => i.Title.StartsWith("The light lies") || i.Title.StartsWith("A luminaire may"));
        }

        [Fact]
        public void LightParts_AreAddedTogether()
        {
            string down = Ldt("L.ldt"), up = Ldt("L (2).ldt", up: true, lm: 500);
            double one = PhotometryLibrary.Load(down).Distribution.FluxLm();
            LoadedPhotometry twice = PhotometryLibrary.Load(LightFileParts.Join(new[] { down, down }));
            Assert.Equal(2 * one, twice.Distribution.FluxLm(), 6);
            Assert.Equal(40, twice.Result.Data.InputPowerW);
            Assert.Equal(PhotometricSymmetry.AboutBothPlanes, twice.Result.Data.Symmetry);

            LoadedPhotometry both = PhotometryLibrary.Load(LightFileParts.Join(new[] { down, up }));
            Assert.Equal(1000, both.Distribution.IntensityAt(30, 0), 6);
            Assert.Equal(500, both.Distribution.IntensityAt(30, 180), 6);
            Assert.Equal(1500, both.Result.Data.LampSets.Single().TotalFluxLm, 6);

            // Other symmetries go together too
            string round = Ldt("r.ldt", round: true);
            LoadedPhotometry mixed = PhotometryLibrary.Load(LightFileParts.Join(new[] { down, round }));
            Assert.Equal(one + PhotometryLibrary.Load(round).Distribution.FluxLm(), mixed.Distribution.FluxLm(), 6);
        }

        [Fact]
        public void LightParts_NeedAllFiles()
        {
            string down = Ldt("L.ldt"), several = LightFileParts.Join(new[] { down, Path.Combine(_dir, "gone.ldt") });
            Assert.Contains("gone.ldt", PhotometryLibrary.Load(several).Problem);
            Assert.Equal(PhotometricFileStamp.Missing, PhotometricFileStamp.Of(several));
            Assert.Equal("", TypeLightFile.Locate("L.ldt | gone.ldt", _dir));
            Assert.Equal(LightFileParts.Join(new[] { down, down }), TypeLightFile.Locate("L.ldt | L.ldt", _dir));
            Assert.Equal(@"L.ldt | up\L.ldt", TypeLightFile.ToStored(@"C:\lights\L.ldt|C:\lights\up\L.ldt", @"C:\lights"));
            Assert.Equal("L.ldt + M.ldt", LightFileParts.Names(@"C:\lights\L.ldt|C:\lights\M.ldt"));
            Assert.Equal("2 × L.ldt", LightFileParts.Names(@"C:\lights\L.ldt|C:\lights\L.ldt"));
        }

        [Fact]
        public void AnotherProductBeside_IsNoSecondPart()
        {
            string file = Ldt("L.ldt");
            Ldt("L (2).ldt", product: "OTHER");
            Assert.Empty(LightFileParts.NotChosenBeside(file));
            Assert.Empty(LightFileParts.NotChosenBeside(""));
        }

        // ------------------------------------------------------------------ where the light is

        static DownwardFace Face(double x0, double y0, double x1, double y1, double height = 0, params (double X0, double Y0, double X1, double Y1)[] holes)
        {
            List<Vec2> R(double a, double b, double c, double d) => new List<Vec2> { new Vec2(a, b), new Vec2(c, b), new Vec2(c, d), new Vec2(a, d) };
            return new DownwardFace { HeightM = height, Outline = R(x0, y0, x1, y1), Holes = holes.Select(h => R(h.X0, h.Y0, h.X1, h.Y1)).ToList() };
        }

        static void At(double x, double y, Vec2 p) => Assert.True(Math.Abs(p.X - x) < 1e-9 && Math.Abs(p.Y - y) < 1e-9, $"({p.X}, {p.Y}) is not ({x}, {y})");

        [Fact]
        public void TheLowestFace_IsTheLuminousSurface()
        {
            LuminousFace plain = Assert.Single(LuminousFaces.Find(new[] { Face(0, 0, 1.5, 0.1), Face(-1, -1, 3, 1, 0.05) }, 0));
            At(0.75, 0.05, plain.Offset);
            At(1.5, 0, plain.Along);
            Assert.Equal(0.1, plain.WidthM, 9);

            // What a frame leaves open, whether the panel in it is level with it or deeper; a screw hole is none
            var frame = Face(-0.3, -0.3, 0.3, 0.3, 0, (-0.25, -0.28, 0.25, 0.28), (0.28, 0.28, 0.29, 0.29));
            foreach (double panel in new[] { 0, 0.005 })
                Assert.Equal(0.5, Assert.Single(LuminousFaces.Find(new[] { frame, Face(-0.24, -0.27, 0.24, 0.27, panel) }, 0)).WidthM, 9);
            Assert.Equal(0.6, Assert.Single(LuminousFaces.Find(new[] { Face(-0.3, -0.3, 0.3, 0.3, 0, (0, 0, 0.01, 0.01)) }, 0)).WidthM, 9);

            Assert.Equal(new[] { -0.5, 0.5 }, LuminousFaces.Find(new[] { Face(0.35, 0, 0.65, 0.04), Face(-0.65, 0, -0.35, 0.04) }, 0).Select(f => Math.Round(f.Offset.X, 9)));
            Assert.Empty(LuminousFaces.Find(new[] { Face(0, 0, 1, 1, 0.1) }, 0));     // a dome below it
            Assert.Empty(LuminousFaces.Find(new DownwardFace[0], 0));
        }

        [Fact]
        public void EqualParts_AreOnTheirSurfaces_ElseSideBySideAlongTheLongOne()
        {
            var line = new[] { new LuminousFace { Offset = new Vec2(0.1, 0), Along = new Vec2(0, 1.5), WidthM = 0.1 } };
            var ends = new[] { -0.5, 0.5 }.Select(x => new LuminousFace { Offset = new Vec2(x, 0), Along = new Vec2(0.3, 0), WidthM = 0.04 }).ToArray();
            var square = new[] { new LuminousFace { Offset = new Vec2(0.002, 0), Along = new Vec2(0.6, 0), WidthM = 0.6 } };

            At(0.1, 0, Assert.Single(LuminousFaces.Places(line, 1, null)));
            List<Vec2> halves = LuminousFaces.Places(line, 2, new Vec2(1, 0));
            At(0.1, -0.375, halves[0]);
            At(0.1, 0.375, halves[1]);
            At(-0.5, 0, LuminousFaces.Places(ends, 2, null)[0]);
            At(0, 0, LuminousFaces.Places(ends, 3, null)[1]);
            At(0, 0, Assert.Single(LuminousFaces.Places(ends, 1, null)));
            At(0, 0, Assert.Single(LuminousFaces.Places(square, 2, new Vec2(1, 0))));  // no long side; 2 mm off is on the point
            At(0.25, 0, LuminousFaces.Places(null, 2, new Vec2(1, 0))[1]);
            At(0, 0, Assert.Single(LuminousFaces.Places(null, 2, null)));
        }

        static double[] Lux(string file, IEnumerable<Vec2> lamps, List<LuminousFace> faces, Action<LuminaireTypeMapping> set = null)
        {
            var mapping = new LuminaireTypeMapping { TypeKey = "F : T", PhotometricFilePath = file };
            set?.Invoke(mapping);
            var input = new CalculationJobInput
            {
                Sources = lamps.Select(p => JobInputBuilder.BuildSource(new LuminaireInstance
                {
                    TypeKey = "F : T", Position = new Vec3(p.X, p.Y, 3), FacingDirection = new Vec3(0, 1, 0), ModelAimDeg = 90, LuminousFaces = faces
                }, mapping, "F : T")).ToList(),
                Receivers = new[] { 0.0, 0.5, 1, 2 }.Select((y, i) => new ReceiverPoint(new Vec3(0, y, 0), i)).ToList()
            };
            CalculationJobOutput o = LightCalcs.Compute.JobRunner.Compute(input, System.Threading.CancellationToken.None, null);
            Assert.Null(o.Error);
            return o.Results.Select(r => r.Values[0]).ToArray();
        }

        static void Same(double[] a, double[] b) { for (int i = 0; i < a.Length; i++) Assert.Equal(a[i], b[i], 9); }

        [Fact]
        public void EqualPartsInOneLuminaire_LightAsLuminairesInTheirPlaces()
        {
            string file = Ldt("L.ldt", 300, 40), copy = Ldt("L (2).ldt", 300, 40), up = Ldt("U.ldt", 300, 40, up: true);
            string two = LightFileParts.Join(new[] { file, copy });
            var ends = new[] { -0.5, 0.5 }.Select(y => new LuminousFace { Offset = new Vec2(0, y), Along = new Vec2(0, 0.3), WidthM = 0.04 }).ToList();
            var middle = new[] { new Vec2(0, 0) };
            Same(Lux(file, new[] { new Vec2(0, -0.5), new Vec2(0, 0.5) }, null), Lux(two, middle, ends));
            Same(Lux(file, new[] { new Vec2(0, -0.075), new Vec2(0, 0.075) }, null), Lux(two, middle, null));  // the file's body, 300 mm

            // Parts that differ, such as one up and one down, stay together, and one part is in the middle of the surface
            Same(Lux(file, middle, null), Lux(LightFileParts.Join(new[] { file, up }), middle, ends));
            var beside = new List<LuminousFace> { new LuminousFace { Offset = new Vec2(0, 0.4), Along = new Vec2(0, 1), WidthM = 0.1 } };
            Same(Lux(file, new[] { new Vec2(0, 0.4) }, null), Lux(file, middle, beside));
            // On a mast, or tilted, the underside says nothing
            Same(Lux(file, middle, null, m => m.LightAboveM = 1), Lux(file, middle, beside, m => m.LightAboveM = 1));
        }

        [Fact]
        public void ThePlanShowsAllPartsOfALuminaire()
        {
            string file = Ldt("L.ldt", 300, 40);
            (double X, double Y) Size(string files, List<LuminousFace> faces)
            {
                List<Vec2> ring = LightCalcs.Report.LuminaireArticle.OutlineOrPlace(JobInputBuilder.BuildSource(
                    new LuminaireInstance { TypeKey = "F : T", Position = new Vec3(1, 1, 3), FacingDirection = new Vec3(0, 1, 0), ModelAimDeg = 90, LuminousFaces = faces },
                    new LuminaireTypeMapping { TypeKey = "F : T", PhotometricFilePath = files }, "F : T"));
                return (ring.Max(p => p.X) - ring.Min(p => p.X), ring.Max(p => p.Y) - ring.Min(p => p.Y));
            }
            var one = Size(file, null);
            Assert.Equal(0.3, Math.Max(one.X, one.Y), 6);
            var line = new List<LuminousFace> { new LuminousFace { Along = new Vec2(0, 1.5), WidthM = 0.05 } };
            var all = Size(LightFileParts.Join(new[] { file, file }), line);
            Assert.Equal(0.05, all.X, 6);
            Assert.Equal(1.5, all.Y, 6);
        }

        [Fact]
        public void EqualParts_HaveAnOpeningEach()
        {
            string file = Ldt("L.ldt"), up = Ldt("U.ldt", up: true);
            PhotometricData Of(params string[] files) => PhotometryLibrary.Load(LightFileParts.Join(files)).Result.Data;
            Assert.Equal(1, Of(file).EqualParts);
            Assert.Equal(2, Of(file, Ldt("L (2).ldt")).EqualParts);
            Assert.Equal(1, Of(file, up).EqualParts);
            Assert.Equal(1, Of(file, Ldt("half.ldt", lm: 500)).EqualParts);

            // Twice the light from twice the area: glare and background both double, so UGR stays
            double Ugr(string path) => LightCalcs.Compute.GlareTable.For(PhotometryLibrary.Load(path)).Ugr(4, 8, 0.7, 0.5, 0.2, true);
            Assert.Equal(Ugr(file), Ugr(LightFileParts.Join(new[] { file, file })), 6);
        }

        [Fact]
        public void Surfaces_OutdateAResultOnlyWhenTheyMoveTheLight()
        {
            string file = Ldt("L.ldt");
            string Of(string path, double y, bool known = true) => AreaFingerprint.Compute(new AnalysisArea
            {
                LuminaireGroups =
                {
                    new LuminaireTypeGroup
                    {
                        TypeKey = "F : T", Mapping = new LuminaireTypeMapping { TypeKey = "F : T", PhotometricFilePath = path },
                        Instances = { new LuminaireInstance { TypeKey = "F : T", LuminousFaces = known ? new List<LuminousFace> { new LuminousFace { Offset = new Vec2(0, y), Along = new Vec2(0, 1), WidthM = 0.1 } } : null } }
                    }
                }
            });
            Assert.Equal(Of(file, 0, false), Of(file, 0.001));
            Assert.NotEqual(Of(file, 0, false), Of(file, 0.2));
            string two = LightFileParts.Join(new[] { file, file });
            Assert.NotEqual(Of(two, 0, false), Of(two, 0));
        }
    }
}
