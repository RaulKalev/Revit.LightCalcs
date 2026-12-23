using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using LightCalcs.Dialux;
using LightCalcs.Domain;
using LightCalcs.Rendering;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>
    /// Data/two-rooms.evo is a project DIALux evo 13.2 saved right after importing the rooms of <see cref="Sent"/>: 6 × 5 m and 4 × 5 m,
    /// 0.2 m apart, the second one lower, with two luminaires and one.
    /// </summary>
    public class DialuxTests
    {
        static string Evo => Path.Combine(AppContext.BaseDirectory, "Data", "two-rooms.evo");

        static EvoProject Read(Func<string, string>? edit = null)
        {
            if (edit == null) return EvoProject.Read(Evo);
            var copy = new MemoryStream();
            using (ZipArchive from = ZipFile.OpenRead(Evo))
            using (var to = new ZipArchive(copy, ZipArchiveMode.Create, true))
                foreach (ZipArchiveEntry e in from.Entries)
                {
                    using var r = new StreamReader(e.Open());
                    string text = r.ReadToEnd();
                    using var w = new StreamWriter(to.CreateEntry(e.FullName).Open(), new UTF8Encoding(true));
                    w.Write(e.Name.EndsWith(".dat") ? edit(text) : text);
                }
            copy.Position = 0;
            return EvoProject.Read(copy);
        }

        static string Change(string text, string from, string to)
        {
            Assert.Equal(text.IndexOf(from, StringComparison.Ordinal), text.LastIndexOf(from, StringComparison.Ordinal));
            Assert.Contains(from, text);
            return text.Replace(from, to);
        }

        static List<Vec2> Rectangle(double x, double y, double w, double d) => new List<Vec2> { new Vec2(x, y), new Vec2(x, y + d), new Vec2(x + w / 2, y + d), new Vec2(x + w, y + d), new Vec2(x + w, y) };

        static ComputeSource Source(int id, string type, double x, double y, double z, double front, string? link = null) => new ComputeSource
        {
            ElementId = id, LinkId = link, Position = new Vec3(x, y, z), FacingDirection = new Vec3(0, 0, -1), RotationDeg = front, TypeName = type, Mapping = new LuminaireTypeMapping { TypeKey = type }
        };

        /// <summary>The job the project came from; its STF had the luminaires' tops at 2.8 and 2.6 m, so their light is 0.1 m lower.</summary>
        static CalculationJobInput Job(double shiftX = 0, double floor = 0) => new CalculationJobInput
        {
            AreaId = "a", AreaName = "Korrus [1]", Mode = CalculationMode.Normal, Normal = new NormalLighting(), Settings = new AnalysisSettings { ReceiverHeightM = 0.75 },
            Rooms =
            {
                new RoomPolygon { Name = "101 Klass", Vertices = Rectangle(shiftX, 0, 6, 5), CeilingHeightM = 3, FloorElevationM = floor },
                new RoomPolygon { Name = "102 Kabinet", Vertices = Rectangle(shiftX + 6.2, 0, 4, 5), CeilingHeightM = 2.7, FloorElevationM = floor }
            },
            Sources = { Source(3, "V1 : Tava", shiftX + 8.2, 2.5, floor + 2.5, 90), Source(1, "V1 : Tava", shiftX + 2, 2.5, floor + 2.7, 90), Source(2, "V2 : Tahvel", shiftX + 4, 2.5, floor + 2.7, 180) }
        };

        static DialuxExport Sent(double shiftX = 0, double floor = 0) => DialuxExport.Of(Job(shiftX, floor));

        // ---- Writing

        [Fact]
        public void Stf_HasTheRoomsAndTheLuminairesWithTheirLightWhereItIs()
        {
            string text = StfWriter.Text(Sent());
            Assert.Contains("[VERSION]\r\nSTFF=1.0.5\r\n", text);
            Assert.Contains("NrRooms=2\r\nRoom1=ROOM.R1\r\nRoom2=ROOM.R2\r\n", text);
            // Counter-clockwise, without the point in the middle of a side
            Assert.Contains("Name=101 Klass\r\nHeight=3.000\r\nWorkingPlane=0.750\r\nNrPoints=4\r\n", text);
            Assert.Contains("Lum1.Pos=2.000 2.500 2.800\r\nLum1.Rot=0 0 0.000\r\n", text);
            Assert.Contains("Lum2.Pos=4.000 2.500 2.800\r\nLum2.Rot=0 0 90.000\r\nNrLums=2\r\n", text);
            Assert.Contains("Name=102 Kabinet\r\nHeight=2.700\r\n", text);
            Assert.Contains("Name=Korrus (1)\r\n", text);
            Assert.True(RoomPolygonArea(Sent().Rooms[0].Outline) > 0);
        }

        static double RoomPolygonArea(List<Vec2> p) => Enumerable.Range(0, p.Count).Sum(i => Vec2.Cross(p[i], p[(i + 1) % p.Count])) / 2;

        [Fact]
        public void Export_NumbersTheTypesInTheOrderOfTheFile()
        {
            // The job's first luminaire is in the second room; DIALux numbers its stand-ins as it meets them
            DialuxExport e = Sent();
            Assert.Equal(new[] { "1", "2", "3" }, e.Luminaires.Select(l => l.Key));
            Assert.Equal(new[] { ("V1 : Tava", 1), ("V2 : Tahvel", 2) }, e.Types.Select(t => (t.TypeKey, t.Number)));
            CalculationJobInput job = Job();
            job.Sources.Reverse();
            job.Sources[2].Mapping.TypeKey = "V3";
            Assert.Equal(new[] { "V2 : Tahvel", "V1 : Tava", "V3" }, DialuxExport.Of(job).Types.OrderBy(t => t.Number).Select(t => t.TypeKey));
        }

        [Fact]
        public void Export_KeepsLightUnderTheCeilingAndHeightsAboveTheFloor()
        {
            CalculationJobInput job = Job(0, 3.5);
            job.Sources[1].Position = new Vec3(2, 2.5, 6.5);                     // recessed in a ceiling 3 m above the floor
            DialuxExport e = DialuxExport.Of(job);
            Assert.Equal(2.99, e.Luminaires[0].Light.Z, 6);
            Assert.Equal(2.7, e.Luminaires[1].Light.Z, 6);
        }

        [Fact]
        public void Export_MovesAFarBuildingNearTheOrigin()
        {
            DialuxExport e = Sent(5432.1);
            Assert.Equal(5430, e.Shift.X, 9);
            Assert.Contains("Point1=", StfWriter.Text(e));
            Assert.Contains("Lum1.Pos=4.100 2.500 2.800", StfWriter.Text(e));
        }

        [Fact]
        public void Export_SaysWhatDoesNotGoOver()
        {
            CalculationJobInput job = Job();
            job.Sources.Add(Source(9, "V1 : Tava", 50, 50, 2.7, 90));
            job.Rooms[0].Holes.Add(new List<Vec2> { new Vec2(1, 1), new Vec2(2, 1), new Vec2(2, 2), new Vec2(1, 2) });
            DialuxExport e = DialuxExport.Of(job);
            Assert.Equal(3, e.Luminaires.Count);
            Assert.Contains(e.Notes, n => n.StartsWith("1 luminaire(s) are not in any"));
            SentBox shaft = Assert.Single(e.Boxes);
            Assert.Equal((1.5, 1.5, 1.5, 3.0), (Math.Round(shaft.Middle.X, 6), Math.Round(shaft.Middle.Y, 6), Math.Round(shaft.Middle.Z, 6), shaft.HeightM));
            Assert.Contains("Furn1.Size=1.000 1.000 3.000\r\nNrFurns=1\r\n", StfWriter.Text(e));

            job.Mode = CalculationMode.Exterior;
            Assert.Throws<InvalidOperationException>(() => DialuxExport.Of(job));
            Assert.Throws<InvalidOperationException>(() => DialuxExport.Of(new CalculationJobInput()));
        }

        [Fact]
        public void Stf_IsInWindows1252()
        {
            Assert.Equal(new byte[] { 0xD5, 0xE4, 0x9A, 0x9E, 0x8E, 0x80, (byte)'c', (byte)'?' }, StfWriter.Bytes("Õäšž Ž€č中".Replace(" ", "")));
        }

        // ---- Reading

        [Fact]
        public void Evo_IsReadAsDialuxSavedIt()
        {
            EvoProject p = Read();
            Assert.Equal("13.2", p.Version);
            Assert.Equal(new[] { ("101 Klass", "ROOM.R1", 3.0), ("102 Kabinet", "ROOM.R2", 2.7) }, p.Rooms.Select(r => (r.Name, r.Section, Math.Round(r.HeightM, 6))));
            Assert.Equal(30, RoomPolygonArea(p.Rooms[0].Outline), 6);
            Assert.Equal(new[] { (2.0, 2.5, 2.7, 0.0, 1), (4.0, 2.5, 2.7, 90.0, 2), (8.2, 2.5, 2.5, 0.0, 1) },
                p.Luminaires.Select(l => (Math.Round(l.Light.X, 6), Math.Round(l.Light.Y, 6), Math.Round(l.Light.Z, 6), Math.Round(l.TurnDeg!.Value, 6), l.Product.Placeholder)));
        }

        [Fact]
        public void Evo_RefusesOtherFiles()
        {
            Assert.Throws<InvalidDataException>(() => EvoProject.Read(new MemoryStream(Encoding.ASCII.GetBytes("not a project"))));
            Assert.Throws<InvalidDataException>(() => Read(t => t.Substring(0, t.Length / 2)));
            Assert.Throws<InvalidDataException>(() => Read(t => t.Replace("DATA;", "")));
        }

        // ---- Comparing

        [Fact]
        public void Comparison_FindsNothingInAnUntouchedProject()
        {
            DialuxComparison c = DialuxComparison.Of(Sent(), Read());
            Assert.Empty(c.Changes);
            Assert.Empty(c.RoomNotes);
            Assert.Equal(3, c.Unchanged);
            Assert.Equal(new[] { "V1 : Tava", "V2 : Tahvel" }, c.Products.Select(p => Assert.Single(p.TypeKeys)));
        }

        [Fact]
        public void Comparison_FindsAMovedLuminaire()
        {
            DialuxComparison c = DialuxComparison.Of(Sent(), Read(t => Change(t, "(2., 2.5, 2.7999999999999998)", "(2.5, 2.5, 2.6)")));
            DialuxChange moved = Assert.Single(c.Changes);
            Assert.Equal((DialuxChangeKind.Moved, "1", "101 Klass", "Moved 0.50 m, Lowered 0.20 m"), (moved.Kind, moved.Sent.Key, moved.Room, moved.Text));
        }

        static EvoProject With(params (double X, double Y, double Z, double Turn, EvoProduct Product)[] luminaires)
        {
            EvoProject p = Read();
            p.Luminaires.Clear();
            for (int i = 0; i < luminaires.Length; i++)
                p.Luminaires.Add(new EvoLuminaire { Id = "g" + i, Order = i, Light = new Vec3(luminaires[i].X, luminaires[i].Y, luminaires[i].Z), TurnDeg = luminaires[i].Turn, Product = luminaires[i].Product });
            return p;
        }

        static readonly EvoProduct P1 = new EvoProduct { Name = "STF placeholder 1", Placeholder = 1 }, P2 = new EvoProduct { Name = "STF placeholder 2", Placeholder = 2 },
            Real = new EvoProduct { Manufacturer = "EATON", Name = "A" }, New = new EvoProduct { Manufacturer = "Glamox", Name = "B" };

        [Fact]
        public void Comparison_KeepsTheTypeWhenThePlaceholderIsReplaced()
        {
            DialuxComparison c = DialuxComparison.Of(Sent(), With((2, 2.5, 2.7, 0, Real), (4, 2.5, 2.7, 90, P2), (8.2, 2.5, 2.5, 0, Real)));
            Assert.Empty(c.Changes);
            Assert.Equal("V1 : Tava", Assert.Single(c.Products.Single(p => p.Product.Name == "A").TypeKeys));
        }

        [Fact]
        public void Comparison_TakesASmallHeightDifferenceOfARealProductAsItsShape()
        {
            // The product's light is 2 cm lower in its body; 20 cm is a move, and so is 2 cm of a stand-in
            DialuxComparison c = DialuxComparison.Of(Sent(), With((2, 2.5, 2.68, 0, New), (4, 2.5, 2.68, 90, P2), (8.2, 2.5, 2.3, 0, New)));
            Assert.Equal(new[] { "Lowered 0.02 m", "Lowered 0.20 m" }, c.Changes.Select(x => x.Text));
        }

        [Fact]
        public void Comparison_KnowsAProductOnceItsTypeWasChosen()
        {
            // One of the two of a type gets a product whose type was not in what was sent
            DialuxExport sent = Sent();
            EvoProject project = With((2, 2.5, 2.7, 0, New), (4, 2.5, 2.7, 90, P2), (8.2, 2.5, 2.5, 0, P1));
            DialuxComparison c = DialuxComparison.Of(sent, project);
            DialuxChange change = Assert.Single(c.Changes);
            Assert.Equal("Other luminaire", change.Text);
            c.Remember(new Dictionary<DialuxChange, LuminaireInstance> { [change] = new LuminaireInstance { ElementId = 1, Position = change.Sent.Insertion } }, _ => "V9 : Uus");
            DialuxComparison again = DialuxComparison.Of(sent, project);
            Assert.Empty(again.Changes);
            Assert.Equal("V9 : Uus", Assert.Single(again.Products.Single(p => p.Product.Name == "B").TypeKeys));
        }

        [Fact]
        public void Comparison_FindsAddedRemovedTurnedAndOtherLuminaires()
        {
            // The first is gone, the second turned, a new one of a known product and one of a new product come in the second room
            DialuxComparison c = DialuxComparison.Of(Sent(), With((4, 2.5, 2.7, 0, P2), (8.2, 2.5, 2.5, 0, P1), (9, 1, 2.5, 0, P1), (9, 4, 2.5, 0, New)));
            Assert.Equal(new[] { "Removed", "Turned -90°", "Added, 2.50 m above the floor", "Added, 2.50 m above the floor" }, c.Changes.Select(x => x.Text));
            Assert.Equal("1", c.Changes[0].Sent.Key);
            Assert.All(c.Changes.Skip(2), x => Assert.Equal("102 Kabinet", x.Room));
            Assert.Equal("V1 : Tava", Assert.Single(c.ProductOf(c.Changes[2].Now).TypeKeys));
            Assert.Empty(c.ProductOf(c.Changes[3].Now).TypeKeys);
        }

        [Fact]
        public void Comparison_PairsByOrderWhenARowIsMoved()
        {
            // Six in a row 2 m apart, all moved 1.2 m: each is nearer to its neighbour's old place than to its own
            CalculationJobInput job = Job();
            job.Rooms[0].Vertices = Rectangle(0, 0, 20, 5);
            job.Rooms.RemoveAt(1);
            job.Sources = Enumerable.Range(0, 6).Select(i => Source(i + 1, "V1 : Tava", 1 + 2 * i, 2, 2.7, 90)).ToList();
            DialuxComparison c = DialuxComparison.Of(DialuxExport.Of(job), With(Enumerable.Range(0, 6).Select(i => (2.2 + 2 * i, 2.0, 2.7, 0.0, P1)).ToArray()));
            Assert.Equal(6, c.Changes.Count);
            Assert.All(c.Changes, x => Assert.Equal("Moved 1.20 m", x.Text));
        }

        [Fact]
        public void Comparison_AddsTheShiftBack()
        {
            DialuxExport sent = Sent(5432.1);
            DialuxComparison c = DialuxComparison.Of(sent, With((4.1, 2.5, 2.7, 0, P1), (6.1, 2.5, 2.7, 90, P2), (10.3, 3.5, 2.5, 0, P1)));
            Assert.Equal("Moved 1.00 m", Assert.Single(c.Changes).Text);
        }

        [Fact]
        public void Comparison_TellsWhichWallsAreMoved()
        {
            EvoProject p = Read();
            p.Rooms[0].Outline = Rectangle(0, 0, 6, 6);
            p.Rooms[1].HeightM = 3;
            p.Rooms.Add(new EvoRoom { Name = "Uus" });
            Assert.Equal(new[] { "101 Klass: the walls are in other places in DIALux (30.0 → 36.0 m²).", "102 Kabinet: the room is 3.00 m high in DIALux, 2.70 m when it was sent.", "Uus: drawn in DIALux, not in Revit." },
                DialuxComparison.Of(Sent(), p).RoomNotes);
        }

        [Fact]
        public void Comparison_OnlyFindsWhatIsNewAfterChangesWereMade()
        {
            DialuxExport sent = Sent();
            EvoProject now = With((3, 2.5, 2.7, 0, P1), (4, 2.5, 2.7, 90, P2), (9, 1, 2.5, 45, P1));
            DialuxComparison c = DialuxComparison.Of(sent, now);
            Assert.Equal(2, c.Changes.Count);                                   // the first and the last moved
            c.Remember(c.Changes.ToDictionary(x => x, x => new LuminaireInstance { ElementId = 77, Position = new Vec3(1, 1, 1) }), x => "");
            Assert.Empty(DialuxComparison.Of(sent, now).Changes);
            Assert.Equal("77", sent.Luminaires[0].Key);

            // Left out: it is found again. Added: it is known from then on. Removed: it is not missed any more.
            now = With((3, 2.5, 2.7, 0, P1), (9, 1, 2.5, 45, P1), (5, 1, 2.7, 0, P1));
            now.Luminaires[1].Id = "g2";
            now.Luminaires[2].Id = "new";
            c = DialuxComparison.Of(sent, now);
            DialuxChange added = c.Changes.Single(x => x.Kind == DialuxChangeKind.Added), removed = c.Changes.Single(x => x.Kind == DialuxChangeKind.Removed);
            c.Remember(new Dictionary<DialuxChange, LuminaireInstance?> { [added] = new LuminaireInstance { ElementId = 5 } }!, x => "V1 : Tava");
            Assert.Equal(DialuxChangeKind.Removed, Assert.Single(DialuxComparison.Of(sent, now).Changes).Kind);
            Assert.Equal("2", removed.Sent.Key);
        }

        [Fact]
        public void Export_IsTheOneBeforeWhenTheChangesWereUndoneInRevit()
        {
            DialuxExport sent = Sent();
            LuminaireInstance Here(SentLuminaire l) => new LuminaireInstance { ElementId = int.Parse(l.Key), TypeKey = l.TypeKey, Position = l.Insertion };
            Dictionary<string, LuminaireInstance> before = sent.Luminaires.ToDictionary(l => l.Key, Here);
            EvoProject now = With((3, 2.5, 2.7, 0, P1), (4, 2.5, 2.7, 0, P2), (9, 1, 2.5, 45, P1));
            now.Luminaires.RemoveAt(1);
            DialuxComparison c = DialuxComparison.Of(sent, now);
            int found = c.Changes.Count, luminaires = sent.Luminaires.Count;
            Assert.Contains(c.Changes, x => x.Kind == DialuxChangeKind.Removed);
            c.Remember(c.Changes.ToDictionary(x => x, x => x.Sent == null ? new LuminaireInstance { ElementId = 77 } : new LuminaireInstance { ElementId = int.Parse(x.Sent.Key), TypeKey = x.Sent.TypeKey, Position = new Vec3(1, 1, 1) }), x => "V1 : Tava");
            Dictionary<string, LuminaireInstance> after = sent.Luminaires.ToDictionary(l => l.Key, Here);
            Assert.Same(sent, sent.AsIn(after));
            Assert.Empty(DialuxComparison.Of(sent.AsIn(after), now).Changes);

            DialuxExport undone = sent.AsIn(before);
            Assert.Same(sent.Before, undone);
            Assert.Equal(luminaires, undone.Luminaires.Count);
            Assert.Equal(found, DialuxComparison.Of(undone, now).Changes.Count);

            // It is kept in the project's file too, and no more of them than can be undone
            var project = new LightCalcsProject();
            project.Keep(sent);
            Assert.Same(sent, project.DialuxExports[0]);
            Assert.Equal(luminaires, IO.ProjectStore.Deserialize(IO.ProjectStore.Serialize(project)).DialuxExports[0].Before.Luminaires.Count);
            for (int i = 0; i < 9; i++) sent.KeepBefore();
            Assert.Equal(DialuxExport.KeptBefore + 1, sent.Versions().Count());
        }

        [Fact]
        public void Source_IsTheExportWithTheSameRooms()
        {
            DialuxExport other = Sent(), older = Sent(), newer = Sent();
            other.Rooms.ForEach(r => r.Name += " x");
            older.SentUtc = older.SentUtc.AddDays(-1);
            other.SentUtc = other.SentUtc.AddDays(1);
            Assert.Same(newer, DialuxComparison.SourceOf(Read(), new[] { newer, older, other }));
            Assert.Null(DialuxComparison.SourceOf(Read(), new[] { other }));
        }

        [Fact]
        public void Project_KeepsItsExportsWithoutTheirPassingParts()
        {
            var project = new LightCalcsProject();
            for (int i = 0; i < 7; i++) { DialuxExport e = Sent(); e.File = i.ToString(); project.Keep(e); }
            LightCalcsProject read = IO.ProjectStore.Deserialize(IO.ProjectStore.Serialize(project));
            read.Normalise();
            Assert.Equal(new[] { "2", "3", "4", "5", "6" }, read.DialuxExports.Select(e => e.File));
            Assert.Equal(new Vec3(2, 2.5, 2.7), read.DialuxExports[0].Luminaires[0].Light);
            Assert.Equal(new Vec2(6, 5), read.DialuxExports[0].Rooms[0].Outline.OrderBy(p => p.X + p.Y).Last());
        }

        // ---- Boxes

        static PhotoMesh Block(int element, PhotoRole role, double x, double y, double z, double w, double d, double h)
        {
            var mesh = new PhotoMesh { Element = element, Role = role };
            for (int i = 0; i < 8; i++) mesh.Points.Add(new Vec3(x + (i & 1) * w, y + (i >> 1 & 1) * d, z + (i >> 2) * h));
            mesh.Triangles.AddRange(new[] { 0, 1, 2, 5, 6, 7, 1, 2, 3, 4, 5, 6 });
            return mesh;
        }

        [Fact]
        public void Boxes_AreColumnsAndFurnitureInsideTheRooms()
        {
            var model = new PhotoModel();
            model.Meshes.Add(Block(1, PhotoRole.Structure, 101, 1, 9, 0.4, 0.3, 6));       // through both slabs
            model.Meshes.Add(Block(2, PhotoRole.Object, 107, 1, 10, 1.6, 0.8, 0.75));      // a table in the other room
            model.Meshes.Add(Block(3, PhotoRole.Structure, 120, 1, 10, 0.4, 0.3, 3));      // outside
            model.Meshes.Add(Block(4, PhotoRole.Structure, 101, 1, 9.8, 5, 3, 0.4));       // a slab
            CalculationJobInput job = Job(100, 10);

            List<SentBox> boxes = DialuxBoxes.Of(model, job, true, true);
            Assert.Equal(2, boxes.Count);
            SentBox column = boxes.Single(b => b.Name == "Column"), table = boxes.Single(b => b.Name == "Furniture");
            Assert.Equal((0, 3.0), (column.Room, Math.Round(column.HeightM, 3)));
            Assert.Equal(1.5, column.Middle.Z, 3);                                         // above its room's floor
            Assert.Equal((1, 0.75), (table.Room, Math.Round(table.HeightM, 3)));
            Assert.Single(DialuxBoxes.Of(model, job, true, false));
            Assert.Contains("NrFurns=1", StfWriter.Text(DialuxExport.Of(job, boxes)));
        }
    }
}
