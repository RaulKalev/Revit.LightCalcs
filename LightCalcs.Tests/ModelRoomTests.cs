using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using Xunit;

namespace LightCalcs.Tests
{
    public class ModelRoomTests
    {
        static List<ModelRoomEdge> Loop(string name, params (double X, double Y)[] p) => p.Select((a, i) => new ModelRoomEdge
        {
            A = new Vec2(a.X, a.Y), B = new Vec2(p[(i + 1) % p.Length].X, p[(i + 1) % p.Length].Y), ElementName = name
        }).ToList();

        static ModelRoom Box(string number, double x, double y, double w, double h, string wall = "Wall 200") => new ModelRoom
        {
            Key = "|" + number, Number = number, Name = "Office", FloorElevationM = 3.2, Loops = { Loop(wall, (x, y), (x + w, y), (x + w, y + h), (x, y + h)) }
        };

        [Fact]
        public void Polygon_TakesTheLargestLoopAsOutline_AndTheOthersAsHoles()
        {
            ModelRoom r = Box("104", 0, 0, 10, 6);
            r.Loops.Insert(0, Loop("Column", (4, 2), (4, 3), (5, 3), (5, 2)));
            r.Loops[1].Reverse();                                           // clockwise
            foreach (ModelRoomEdge e in r.Loops[1]) (e.A, e.B) = (e.B, e.A);
            RoomPolygon p = r.ToPolygon();
            Assert.Equal(59, p.Area, 9);
            Assert.True(p.SignedArea > 0);
            Assert.False(p.ContainsPoint(new Vec2(4.5, 2.5)));
            Assert.Equal("104 Office", p.Name);
            Assert.Equal(3.2, p.FloorElevationM);
            Assert.True(p.IsModelRoom);
            Assert.Null(new ModelRoom().ToPolygon());
        }

        [Fact]
        public void Walls_AreGroupedByType_AndSeparationLinesAreOpen()
        {
            ModelRoom a = Box("1", 0, 0, 4, 4), b = Box("2", 4, 0, 4, 4, "Glass wall");
            a.Loops[0][1].ElementName = b.Loops[0][3].ElementName = ModelRooms.SeparationName;
            a.Loops[0][1].Kind = b.Loops[0][3].Kind = WallKind.Open;
            List<WallLineGroup> g = ModelRooms.WallGroups(new[] { a, b });
            Assert.Equal(new[] { "Wall 200", ModelRooms.SeparationName, "Glass wall" }, g.Select(x => x.LineStyleName));
            Assert.Equal(new[] { 3, 2, 3 }, g.Select(x => x.SegmentCount));
            Assert.Equal(12, g[0].TotalLengthM, 9);
            Assert.True(g[1].WallType.IsOpening);
            Assert.All(g.SelectMany(x => x.Segments), s => Assert.Equal(3.2, s.BaseElevationM));
        }

        [Fact]
        public void SeveralRooms_StayApart_KeepTheirNames_AndShareOneGrid()
        {
            var rooms = new[] { Box("1", 0, 0, 4, 4), Box("2 (old)", 4.27, 0.13, 4, 4) };
            var polygons = rooms.Select(r => r.ToPolygon()).ToList();
            var walls = ModelRooms.WallGroups(rooms).SelectMany(g => g.Segments).ToList();
            var built = JobInputBuilder.BuildRoomsAndReceivers(polygons, walls, new AnalysisSettings { GridSpacingM = 0.5, BoundaryOffsetM = 0.5 });
            RoomDetector.ComputeEnclosureRatios(built.Rooms, walls);
            Assert.Equal(new[] { "1 Office", "2 (old) Office" }, built.Rooms.Select(r => r.Name));
            Assert.Equal(1.0, built.Rooms[1].EnclosureRatio, 6);
            Assert.All(built.Receivers, r => Assert.True(built.Rooms[r.RoomIndex].ContainsPoint(new Vec2(r.Position.X, r.Position.Y))));
            Assert.All(built.Receivers, r => { Assert.Equal(0, r.Position.X * 2 % 1, 6); Assert.Equal(0, r.Position.Y * 2 % 1, 6); });
            Assert.Contains(built.Receivers, r => r.RoomIndex == 1);
        }

        [Fact]
        public void NarrowRoom_BetweenTheSharedGridLines_StillGetsPoints()
        {
            var polygons = new[] { Box("1", 0, 0, 4, 4), Box("2", 5.1, 0, 1.2, 4) }.Select(r => r.ToPolygon()).ToList();
            var built = JobInputBuilder.BuildRoomsAndReceivers(polygons, new List<WallSegment2D>(), new AnalysisSettings { GridSpacingM = 0.5, BoundaryOffsetM = 0.5 });
            Assert.Equal(7, built.Receivers.Count(r => r.RoomIndex == 1));
            Assert.Equal(built.Receivers.Count, built.Receivers.Select(r => r.Index).Distinct().Count());
        }

        [Fact]
        public void WallsInsideARevitRoom_DoNotSplitIt()
        {
            RoomPolygon room = Box("1", 0, 0, 10, 4).ToPolygon();
            var walls = ModelRooms.WallGroups(new[] { Box("a", 0, 0, 5, 4), Box("b", 5, 0, 5, 4) }).SelectMany(g => g.Segments).ToList();
            Assert.Equal("1 Office", Assert.Single(JobInputBuilder.BuildRoomsAndReceivers(new[] { room }, walls, new AnalysisSettings()).Rooms).Name);
        }

        [Fact]
        public void Order_ComparesNumbersAsNumbers()
        {
            var rooms = new[] { "10", "9", "101A", "101" }.Select(n => new ModelRoom { Number = n });
            Assert.Equal(new[] { "9", "10", "101", "101A" }, ModelRooms.InOrder(rooms, r => r).Select(r => r.Number));
        }

        [Theory]
        [InlineData("New", "New")]           // the plan's phase has rooms
        [InlineData("Demolition", "New")]    // it has none: the latest that does
        [InlineData(null, "New")]
        [InlineData("Existing", "Existing")]
        public void Phase_IsThePlansElseTheLatestWithRooms(string plan, string expected) =>
            Assert.Equal(expected, ModelRooms.ChoosePhase(new[] { "Existing", "New", "Later" }, new[] { "New", "Existing" }, plan));

        [Fact]
        public void Key_RoundTrips()
        {
            Assert.True(ModelRooms.TryParseKey(ModelRooms.Key("link-1", "room-2"), out string link, out string room));
            Assert.Equal(("link-1", "room-2"), (link, room));
            Assert.True(ModelRooms.TryParseKey(ModelRooms.Key("", "room-2"), out link, out room));
            Assert.Equal(("", "room-2"), (link, room));
            Assert.False(ModelRooms.TryParseKey("", out _, out _));
        }

        [Fact]
        public void Preflight_WarnsAboutRoomsOnDifferentFloors()
        {
            RoomPolygon low = Box("1", 0, 0, 4, 4).ToPolygon(), high = Box("2", 0, 0, 4, 4).ToPolygon();
            high.FloorElevationM += 3;
            bool Warned(params RoomPolygon[] b) => RunPreflight.Check(new PreflightInput { Boundary = b.ToList() }).Any(i => i.Title.Contains("different floors"));
            Assert.True(Warned(low, high));
            Assert.False(Warned(low));
        }
    }
}
