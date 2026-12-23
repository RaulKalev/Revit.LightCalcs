using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Compute;
using LightCalcs.Visualization;
using Xunit;

namespace LightCalcs.Tests
{
    public class AreaMenuTests
    {
        static RoomPolygon Room(string name, double x0, double x1, string? key = null) => new RoomPolygon
        {
            Name = name, ModelRoomKey = key ?? "|" + name, CeilingHeightM = 3,
            Vertices = new List<Vec2> { new Vec2(x0, 0), new Vec2(x1, 0), new Vec2(x1, 4), new Vec2(x0, 4) }
        };

        static AnalysisArea Area(string name, params RoomPolygon[] rooms) => new AnalysisArea { Name = name, BoundaryRooms = rooms.ToList() };

        static string[] Titles(string filter, params AnalysisArea[] areas) =>
            AreaMenu.Entries(areas, a => a.BoundaryRooms, filter).Select(e => (e.IsRoom ? "- " : "") + e.Title).ToArray();

        static readonly AnalysisArea School = Area("1. korrus", Room("10 Klass", 5, 10), Room("9 Klass", 0, 5));
        static readonly AnalysisArea Corridor = Area("100 Koridor", Room("100 Koridor", 0, 5));
        static readonly AnalysisArea Drawn = Area("Parkla", Room("Boundary", 0, 5, ""));

        [Fact]
        public void Entries_ListRoomsByNumberUnderTheirArea()
        {
            // One room of the area's name, and a boundary that is no Revit room, add no line
            Assert.Equal(new[] { "1. korrus", "- 9 Klass", "- 10 Klass", "100 Koridor", "Parkla" }, Titles("", School, Corridor, Drawn));
        }

        [Theory]
        [InlineData("klass", new[] { "1. korrus", "- 9 Klass", "- 10 Klass" }, 1)]
        [InlineData("10", new[] { "1. korrus", "- 10 Klass", "100 Koridor" }, 1)]
        [InlineData(" KORRUS ", new[] { "1. korrus", "- 9 Klass", "- 10 Klass" }, 0)]
        [InlineData("saal", new string[0], -1)]
        public void Filter_KeepsTheAreaOfAMatchingRoom(string filter, string[] titles, int first)
        {
            Assert.Equal(titles, Titles(filter, School, Corridor, Drawn));
            Assert.Equal(first, AreaMenu.FirstMatch(AreaMenu.Entries(new[] { School, Corridor, Drawn }, a => a.BoundaryRooms, filter), filter));
        }

        [Fact]
        public void ResultsIn_SumsUpOneRoomOnly()
        {
            RoomPolygon a = Room("A", 0, 5), b = Room("B", 5, 10);
            ReceiverResult At(double x, int room, double lux) => new ReceiverResult { Position = new Vec3(x, 2, 0.8), RoomIndex = room, Values = new[] { lux } };
            var output = new CalculationJobOutput
            {
                Rooms = { a, b }, Quantities = { ResultQuantity.Illuminance }, ReceiverCount = 4,
                Results = { At(1, 0, 100), At(2, 0, 300), At(6, 1, 500), At(7, -1, 700) }       // the last from before rooms were recorded
            };
            CalculationJobOutput part = AreaMenu.ResultsIn(output, b);
            Assert.Equal(2, part.ReceiverCount);
            Assert.Equal(600, part.SummaryOf(ResultQuantity.Illuminance).Avg);
            Assert.Same(output, AreaMenu.ResultsIn(output, null!));
            Assert.Equal(0, AreaMenu.ResultsIn(output, Room("new", 10, 15)).ReceiverCount);     // ticked after the run
            Assert.Equal(4, output.Results.Count);
        }

        [Fact]
        public void Zones_BelongToEveryRoomTheyPass()
        {
            RoomPolygon a = Room("A", 0, 5), b = Room("B", 5, 10), c = Room("C", 10, 15);
            var route = new CalculationZone { Kind = ZoneKind.EscapeRoute, CentreLine = { new Vec2(1, 2), new Vec2(14, 2) }, WidthM = 1 };
            Assert.All(new[] { a, b, c }, r => Assert.True(AreaMenu.IsIn(route, r)));
            var open = new CalculationZone { Kind = ZoneKind.OpenArea, Outline = a.Vertices.ToList() };
            Assert.Equal(new[] { true, false, false }, new[] { a, b, c }.Select(r => AreaMenu.IsIn(open, r)));
            open.RoomKey = c.ModelRoomKey;
            Assert.Equal(new[] { false, false, true }, new[] { a, b, c }.Select(r => AreaMenu.IsIn(open, r)));
        }

        [Fact]
        public void Overview_OfARoom_IsCloserAndOverIt()
        {
            var input = new CalculationJobInput { Rooms = { Room("A", 0, 5), Room("B", 20, 25) } };
            SurfaceScene scene = SurfaceSceneBuilder.ForJob(input, default, null);
            SceneCamera all = SceneCamera.Overview(scene, 1.5), one = SceneCamera.Overview(scene, 1.5, -65, 1);
            Assert.True(one.OrbitM < 0.6 * all.OrbitM);
            Assert.InRange(one.Target.X, 20, 25);
        }
    }
}
