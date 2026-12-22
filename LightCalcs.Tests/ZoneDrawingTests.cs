using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Report;
using LightCalcs.Visualization;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>What the plugin draws for zones in a Revit view: decided without Revit.</summary>
    public class ZoneDrawingTests
    {
        static readonly ReportText English = new ReportText(ReportLanguage.English);

        static FigureZone Route(RoomOutcome outcome = RoomOutcome.Pass, double y = 1) => new FigureZone
        {
            Name = "Route", Outcome = outcome, MinAt = new Vec2(4, y), MinText = "1.20 lx",
            Evaluated = { new List<Vec2> { new Vec2(0, y - 0.5), new Vec2(10, y - 0.5), new Vec2(10, y + 0.5), new Vec2(0, y + 0.5) } },
            CentreLine = { new Vec2(0, y), new Vec2(10, y) }
        };

        static bool Overlap(ZoneLabel a, ZoneLabel b) =>
            a.Left < b.Left + b.Width && b.Left < a.Left + a.Width && a.Bottom < b.Bottom + b.Height && b.Bottom < a.Bottom + a.Height;

        [Fact]
        public void Route_HasItsOutlineCentreLineMarkerAndLabel()
        {
            ZoneDrawingPlan p = ZoneDrawing.Plan(new[] { Route() }, 100, English);
            Assert.Equal(4, p.Lines.Count(l => !l.IsCentre));
            Assert.Single(p.Lines, l => l.IsCentre);
            Assert.Single(p.Fills);
            Assert.Equal("Route: 1.20 lx, pass", Assert.Single(p.Labels).Text);
        }

        [Fact]
        public void Verdict_IsInWordsInTheReportsLanguage_AndMissingWithoutOne()
        {
            Assert.Equal("Route: 1.20 lx, ei vasta", ZoneDrawing.LabelText(Route(RoomOutcome.Fail), new ReportText(ReportLanguage.Estonian)));
            Assert.Equal("Route: 1.20 lx", ZoneDrawing.LabelText(Route(RoomOutcome.NotAssessed), English));
        }

        [Fact]
        public void EverythingDrawn_HasThePluginsPrefix_AndAStyleOfItsOwn()
        {
            var names = new[] { RoomOutcome.Pass, RoomOutcome.Fail, RoomOutcome.NotAssessed }
                .SelectMany(o => new[] { ZoneDrawing.StyleName(o), ZoneDrawing.StyleName(o, true) }).ToList();
            Assert.Equal(6, names.Distinct().Count());
            Assert.All(names, n => Assert.True(HeatmapMath.IsPluginRegionType(n)));
            Assert.All(names, n => Assert.Equal(-1, n.IndexOfAny("\\:{}[]|;<>?`~".ToCharArray())));   // not allowed in Revit names
        }

        [Fact]
        public void PaperSizes_FollowTheViewsScale()
        {
            ZoneLabel a = ZoneDrawing.Plan(new[] { Route() }, 50, English).Labels[0], b = ZoneDrawing.Plan(new[] { Route() }, 100, English).Labels[0];
            Assert.Equal(2, b.Height / a.Height, 6);
            Assert.Equal(2, b.Width / a.Width, 6);
        }

        [Fact]
        public void ZonesWithTheSameLowestPoint_GetLabelsBesideEachOther()
        {
            ZoneDrawingPlan p = ZoneDrawing.Plan(Enumerable.Range(0, 14).Select(i => Route()), 100, English);
            Assert.Equal(14, p.Labels.Count);
            for (int i = 0; i < p.Labels.Count; i++)
                for (int j = i + 1; j < p.Labels.Count; j++) Assert.False(Overlap(p.Labels[i], p.Labels[j]));
        }

        [Fact]
        public void Label_KeepsOffLuminaires()
        {
            ZoneLabel l = ZoneDrawing.Plan(new[] { Route() }, 100, English, new[] { new Vec2(4.6, 1) }).Labels[0];
            Assert.Equal(ZoneLabelAlign.Right, l.Align);
            Assert.True(l.At.X < 4);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(100)]
        [InlineData(2000)]
        public void DarkPoints_BecomeOneRegionOfSeparateSquares(double scale)
        {
            FigureZone z = Route(RoomOutcome.Fail);
            for (int i = 0; i < 20; i++) z.Dark.Add(new Vec2(i * 0.25, 1));
            z.Dark.Add(new Vec2(0.01, 1));                       // almost on the first one
            ZoneFill f = ZoneDrawing.Plan(new[] { z }, scale, English).Fills[0];
            Assert.InRange(f.Squares.Count, 20, 21);
            double side = Vec2.Distance(f.Squares[0][0], f.Squares[0][1]);
            Assert.True(side >= 0.001);                          // Revit's shortest curve is 0.8 mm
            Assert.All(f.Squares.Skip(1), q => Assert.True(Vec2.Distance(q[0], f.Squares[0][0]) > side));
        }

        [Fact]
        public void WhiteEdge_OnAHeatmapOnly()
        {
            FigureZone z = Route(RoomOutcome.Fail);
            z.Glaring.Add(new Vec2(5, 1));
            Assert.Empty(ZoneDrawing.Plan(new[] { z }, 100, English).Halos);
            ZoneDrawingPlan p = ZoneDrawing.Plan(new[] { z }, 100, English, onHeatmap: true);
            Assert.Equal(5 + 1 + 1, p.Halos.Count);              // the lines, the marker and the ring, which has a hole
            Assert.Single(p.Halos, h => h.Count == 2);
            Assert.True(HeatmapMath.IsPluginRegionType(ZoneDrawing.HaloStyleName));
        }

        [Fact]
        public void RotatedView_TurnsTheTextsPlace()
        {
            ZoneLabel l = ZoneDrawing.Plan(new[] { Route() }, 100, English, null, new Vec2(0, 1)).Labels[0];
            Assert.Equal(4, l.At.X, 6);
            Assert.True(l.At.Y > 1);                             // right of the marker is up in the model
        }

        [Fact]
        public void LinesRevitWouldRefuse_AreLeftOut()
        {
            FigureZone z = Route();
            z.Evaluated[0].Insert(1, new Vec2(0.0005, 0.5));
            Assert.All(ZoneDrawing.Plan(new[] { z }, 100, English).Lines, l => Assert.True(Vec2.Distance(l.A, l.B) > 0.001));
        }

        [Fact]
        public void NoZones_NothingToDraw()
        {
            Assert.True(ZoneDrawing.Plan(null, 100, English).IsEmpty);
            Assert.Equal("", ZoneDrawing.Summary(new List<FigureZone>(), false, "L1"));
        }

        [Fact]
        public void Summary_CountsVerdicts_OrSaysWhyThereAreNone()
        {
            Assert.Equal("2 zones drawn on 'L1' (1 pass, 1 fail).", ZoneDrawing.Summary(new[] { Route(), Route(RoomOutcome.Fail) }, false, "L1"));
            Assert.Contains("without verdicts", ZoneDrawing.Summary(new[] { Route(RoomOutcome.NotAssessed) }, true, "L1"));
        }
    }
}
