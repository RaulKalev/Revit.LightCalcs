using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Report;
using Xunit;

namespace LightCalcs.Tests
{
    public class RoomStatisticsTests
    {
        static RoomPolygon Box(string name, double x0, double y0, double x1, double y1, double ceiling = 0) => new RoomPolygon
        {
            Name = name,
            Vertices = new List<Vec2> { new Vec2(x0, y0), new Vec2(x1, y0), new Vec2(x1, y1), new Vec2(x0, y1) },
            CeilingHeightM = ceiling
        };

        static ReceiverResult R(double x, double y, double value, int room = -1) =>
            TestResults.Point(new Vec3(x, y, 0), value, room: room);

        const ResultQuantity Test = ResultQuantity.SyntheticTest;

        [Fact]
        public void ForValues_GivesMeanMinMaxPercentiles()
        {
            var s = RoomStatisticsCalculator.ForValues(Test, new[] { 70.0, 72, 74, 76, 78 });
            Assert.Equal(5, s.Count);
            Assert.Equal(74, s.Mean, 9);
            Assert.Equal(70, s.Min);
            Assert.Equal(78, s.Max);
            Assert.Equal(8, s.Spread);
            Assert.Equal(74, s.Median, 9);
            Assert.Equal(70.8, s.P10, 9);   // 0.1 * 4 = 0.4 of the way from 70 to 72
            Assert.Equal(77.2, s.P90, 9);
            Assert.Equal(System.Math.Sqrt(8), s.StdDev, 9);
        }

        [Fact]
        public void ForValues_EmptyAndNonFinite()
        {
            var s = RoomStatisticsCalculator.ForValues(Test, new[] { double.NaN, double.PositiveInfinity });
            Assert.Equal(0, s.Count);
            Assert.True(double.IsNaN(s.Mean));
        }

        [Fact]
        public void Compute_GroupsByRecordedRoomAndGeometry()
        {
            var rooms = new List<RoomPolygon> { Box("A", 0, 0, 4, 5, 2.5), Box("B", 4, 0, 10, 5) };
            var input = new CalculationJobInput
            {
                Rooms = rooms,
                Sources = new List<ComputeSource> { new ComputeSource { Position = new Vec3(1, 1, 2.5) } }
            };
            var output = TestResults.Output(new List<ReceiverResult>
                {
                    R(1, 1, 80, 0), R(2, 2, 76, 0),
                    R(5, 1, 60),                // no recorded room: found by position (B)
                    R(20, 20, 50),              // in no room
                    R(3, 3, double.NaN, 0)      // in A, without a value
                }, rooms);
            var stats = RoomStatisticsCalculator.Compute(input, output);
            Assert.Equal(3, stats.Count);

            RoomStatistics a = stats[0];
            Assert.Equal("A", a.Name);
            Assert.Equal(3, a.ReceiverCount);
            Assert.Equal(20, a.AreaM2, 9);
            Assert.Equal(50, a.VolumeM3, 9);
            Assert.Equal(1, a.LuminaireCount);
            Assert.Equal(2, a[Test].Count);                // the point without a value is not counted
            Assert.Equal(78, a[Test].Mean, 9);
            Assert.Equal(4, a[Test].Spread, 9);
            Assert.Empty(a.CategoryCounts);                // no quantity with categories

            RoomStatistics b = stats[1];
            Assert.Equal("B", b.Name);
            Assert.Equal(1, b.ReceiverCount);
            Assert.Equal(90, b.VolumeM3, 9);       // 30 m² × the default 3 m ceiling
            Assert.Equal(0, b.LuminaireCount);

            Assert.Equal(-1, stats[2].RoomIndex);
            Assert.Equal("Outside rooms", stats[2].Name);

            Assert.Equal(1 / 3.0, RoomStatisticsCalculator.ShareAtLeast(a, output, Test, 78), 9);
        }
    }
}
