using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Visualization;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>The picture of a result as DIALux evo draws it: colours, isolines and the calculation surface.</summary>
    public class PlanPictureTests
    {
        // ---- isolines: DIALux evo 13.2's own choices ("Standard") for four rooms

        [Theory]
        [InlineData(1.86, 4.78, new[] { 2.0, 2.5, 3, 4, 4.5 })]
        [InlineData(3.83, 6.35, new[] { 4.0, 4.5, 5, 5.5, 6 })]
        [InlineData(4.22, 8.14, new[] { 5.0, 6, 7, 7.5, 8 })]
        [InlineData(2.88, 7.04, new[] { 3.0, 4, 5, 6, 7 })]
        public void Isolines_AreTheOnesDialuxDraws(double min, double max, double[] levels) => Assert.Equal(levels, StandardIsolines.Levels(min, max));

        [Fact]
        public void Isolines_KeepTheLimitsOfEmergencyLighting()
        {
            foreach (double max in new[] { 1.4, 3, 8, 14, 45 })
            {
                List<double> l = StandardIsolines.Levels(0.02, max);
                Assert.Contains(0.5, l);
                Assert.Contains(1.0, l);
                Assert.InRange(l.Count, 3, 5);
            }
        }

        [Fact]
        public void Isolines_LieBetweenLowestAndHighest_AlsoInAnEvenRoom()
        {
            var random = new Random(4);
            for (int i = 0; i < 3000; i++)
            {
                double min = Math.Pow(10, random.NextDouble() * 5 - 2), max = min * (1 + Math.Pow(10, random.NextDouble() * 5 - 2));
                List<double> l = StandardIsolines.Levels(min, max);
                Assert.True(l.Count >= 1 && l.Count <= 5, $"{min} to {max}: {l.Count}");
                Assert.True(l.All(v => v > min && v < max) && l.Zip(l.Skip(1), (a, b) => a < b).All(x => x), $"{min} to {max}: {string.Join(" ", l)}");
            }
            Assert.Empty(StandardIsolines.Levels(5, 5));
            Assert.Empty(StandardIsolines.Levels(0, 0));
        }

        [Fact]
        public void IsolineLabels_AreWrittenAsInDialux() =>
            Assert.Equal(new[] { "0.5", "2.0", "7.5", "0.25", "10", "150", "4.05" }, new[] { 0.5, 2, 7.5, 0.25, 10, 150, 4.05 }.Select(StandardIsolines.Label));

        // ---- the scale

        [Fact]
        public void Scale_EachColourStartsAtItsValue()
        {
            FalseColourScale s = FalseColourScale.Standard;
            Assert.Equal(27, s.Colours.Length);
            Assert.Equal(27, s.From.Length);
            Assert.True(s.IsStandard);
            string Hex(double v) { Rgba c = s.ColourOf(v); return $"{c.R:X2}{c.G:X2}{c.B:X2}"; }
            Assert.Equal(new[] { "000000", "000000", "7D0084", "982E9C", "6E60FF", "00FF00", "00FF00", "DDFF51", "E1E3E2" }, new[] { 0, 0.15, 1.0, 4.99, 5, 100, 199.9, 500, 90000 }.Select(Hex));
        }

        [Fact]
        public void Scale_MovedHandleSpreadsTheValuesBetween()
        {
            // DIALux evo with the handle of 1 lx three colours higher
            FalseColourScale s = FalseColourScale.Standard.WithLow(8);
            Assert.Equal(new[] { "0.10", "0.13", "0.18", "0.24", "0.32", "0.42", "0.56", "0.75", "1.00", "1.77", "3.13", "5.56", "9.85", "17.4", "30.9", "54.7", "97.0" },
                s.From.Take(17).Select(FalseColourScale.Label));
            Assert.Equal(new[] { "1693", "3000", "5000", "7500", "10000", "15000" }, s.From.Skip(21).Select(FalseColourScale.Label));
            Assert.False(s.IsStandard);
            Assert.True(s.WithLow(FalseColourScale.StandardLow).IsStandard);
            for (int low = -3; low < 30; low++)
                for (int high = -3; high < 30; high++)
                {
                    FalseColourScale m = new FalseColourScale(low, high);
                    Assert.True(m.Low < m.High && m.From.Zip(m.From.Skip(1), (a, b) => a < b).All(x => x), $"{low} {high}");
                    Assert.Equal(1, m.From[m.Low], 9);
                    Assert.Equal(3000, m.From[m.High], 6);
                }
        }

        [Fact]
        public void Scale_SeamlessGoesFromOneColourToTheNext()
        {
            FalseColourScale s = FalseColourScale.Standard;
            Assert.Equal(s.ColourOf(100).ToString(), s.ColourOf(100, true).ToString());
            Rgba mid = s.ColourOf(150, true), a = s.ColourOf(100), b = s.ColourOf(200);
            Assert.InRange((int)mid.R, a.R + 1, b.R - 1);
            Assert.Equal(s.ColourOf(1e6).ToString(), s.ColourOf(1e6, true).ToString());
        }

        [Fact]
        public void Scale_LegendHoldsOnlyTheColoursThatAreThere() =>
            Assert.Equal(new[] { "5 – 7.5 lx", "3 – 5 lx", "2 – 3 lx" }, FalseColourScale.Standard.Legend(new[] { 2.9, 6, double.NaN }).Select(l => l.Label));

        // ---- the surface

        const ResultQuantity E = ResultQuantity.Illuminance;

        /// <summary>A 6 x 4 m room and a second one beside it, points every 0.5 m, 0.5 m from the walls.</summary>
        static CalculationJobOutput Output(Func<double, double, double> value, double? strip = 0.5)
        {
            RoomPolygon Room(string name, double x0, double x1) => new RoomPolygon { Name = name, Vertices = new List<Vec2> { new Vec2(x0, 0), new Vec2(x1, 0), new Vec2(x1, 4), new Vec2(x0, 4) } };
            var o = new CalculationJobOutput { Quantities = new List<ResultQuantity> { E }, Rooms = new List<RoomPolygon> { Room("Boundary – Room 1", 0, 6), Room("Boundary – Room 2", 6.2, 10) }, BoundaryOffsetM = strip };
            for (int r = 0; r < 2; r++)
                for (double x = r == 0 ? 0.5 : 6.7; x <= (r == 0 ? 5.51 : 9.51); x += 0.5)
                    for (double y = 0.5; y <= 3.51; y += 0.5)
                        o.Results.Add(new ReceiverResult { ReceiverIndex = o.Results.Count, RoomIndex = r, Position = new Vec3(x, y, 0.02), Values = new[] { value(x, y) } });
            return o;
        }

        [Fact]
        public void Surface_IsTheRoomWithoutItsEdge()
        {
            foreach (double? strip in new double?[] { 0.5, null })                // null: a result from before it was kept
            {
                PlanPicture p = PlanPicture.Of(Output((x, y) => x + 1, strip), E, null);
                Assert.Equal(new[] { "Room 1", "Room 2" }, p.Surfaces.Select(s => s.Name));
                PlanSurface s1 = p.Surfaces[0];
                Assert.True(s1.HasOutline);
                Assert.Equal(new[] { 0.5, 5.5, 0.5, 3.5 }, new[] { s1.Rings[0].Min(v => v.X), s1.Rings[0].Max(v => v.X), s1.Rings[0].Min(v => v.Y), s1.Rings[0].Max(v => v.Y) }.Select(v => Math.Round(v, 6)));
                Assert.Equal(1.5, s1.Min, 9);
                Assert.Equal(6.5, s1.Max, 9);
                Assert.Equal(77, s1.Values.Count);
                Assert.Equal("1.50", s1.Values[0].Text);
            }
        }

        [Fact]
        public void Lines_LieAtTheirValueAndEndAtTheEdge()
        {
            PlanPicture p = PlanPicture.Of(Output((x, y) => x + 1), E, null);
            foreach (PlanSurface s in p.Surfaces)
                foreach (var l in s.Lines)
                {
                    List<Vec2> line = Assert.Single(l.Lines);
                    Assert.All(line, v => Assert.Equal(l.Level - 1, v.X, 3));
                    Assert.Equal(0.5, line.Min(v => v.Y), 2);
                    Assert.Equal(3.5, line.Max(v => v.Y), 2);
                }
            // Each room has levels of its own
            Assert.Equal(new[] { 2.0, 3, 4, 5, 6 }, p.Surfaces[0].Lines.Select(l => l.Level));
            Assert.All(p.Surfaces[1].Lines, l => Assert.True(l.Level > 7.7));
        }

        [Fact]
        public void Bands_CoverWhatHasTheirValue()
        {
            CalculationJobOutput o = Output((x, y) => 19 * Math.Exp(-((x - 3) * (x - 3) + (y - 2) * (y - 2)) / 3));
            PlanPicture p = PlanPicture.Of(o, E, null, 0);
            PlanSurface s = Assert.Single(p.Surfaces);
            foreach (ReceiverResult r in o.Results.Where(r => r.RoomIndex == 0))
            {
                var at = new Vec2(r.Position.X, r.Position.Y);
                Rgba colour = s.Bands.Where(b => PlanPicture.Inside(b.Rings, at)).Select(b => b.Colour).DefaultIfEmpty(s.Lowest).Last();
                Assert.Equal(FalseColourScale.Standard.ColourOf(r.Values[0]).ToString(), colour.ToString());
            }
            // With the other scale the same surface has other colours
            PlanPicture moved = p.With(FalseColourScale.Standard.WithLow(8));
            Assert.Equal(FalseColourScale.Standard.WithLow(8).ColourOf(s.Max).ToString(), moved.Surfaces[0].Bands.Last().Colour.ToString());
        }

        [Fact]
        public void PointsWithoutValueStayEmpty()
        {
            PlanSurface s = PlanPicture.Of(Output((x, y) => x > 2.9 && x < 3.1 && y > 1.9 && y < 2.1 ? double.NaN : x), E, null).Surfaces[0];
            Assert.False(s.Contains(new Vec2(3, 2)));
            Assert.True(s.Contains(new Vec2(3.4, 2)));
            Assert.All(s.Lines.SelectMany(l => l.Lines).SelectMany(l => l), v => Assert.False(Math.Abs(v.X - 3) < 0.24 && Math.Abs(v.Y - 2) < 0.24));
        }

        [Fact]
        public void StrokeFont_WritesNamesInCapitals()
        {
            Assert.Equal(StrokeFont.Strokes("RUUM 1").Count, StrokeFont.Strokes("Ruum 1").Count);
            Assert.True(StrokeFont.Strokes("Õ").Count > StrokeFont.Strokes("O").Count);
            Assert.Empty(StrokeFont.Strokes("?"));
        }

        // ---- the surface in the 3D view

        [Fact]
        public void Plane_LiesWhereItWasCalculatedWithTheSameValues()
        {
            CalculationJobOutput o = Output((x, y) => x + y);
            PlanPicture p = PlanPicture.Of(o, E, null);
            ScenePlane plane = ScenePlane.Of(new SurfaceScene { Rooms = o.Rooms }, p);
            Assert.Equal(2, plane.Pieces.Count);
            ScenePiece s = plane.Pieces[0];
            Assert.Equal(0.02, s.At.Z, 9);
            foreach (ReceiverResult r in o.Results.Where(r => r.RoomIndex == 0))
                Assert.Equal(r.Values[0], s.LuxAt((r.Position.X - s.At.X) / s.U.X, (r.Position.Y - s.At.Y) / s.V.Y), 3);
            Assert.Contains(plane.Marks, m => m.IsLines);
            Assert.Contains(plane.Marks, m => !m.IsLines && m.Colour.B == 255);
            Assert.Null(ScenePlane.Of(new SurfaceScene(), PlanPicture.Of(new CalculationJobOutput(), E, null)));
        }
    }
}
