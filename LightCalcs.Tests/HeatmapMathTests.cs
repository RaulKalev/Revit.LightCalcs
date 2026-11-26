using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Xunit;
using LightCalcs.Domain;
using LightCalcs.Visualization;

namespace LightCalcs.Tests
{
    /// <summary>
    /// Tests for <see cref="HeatmapMath"/>, the colour mapping and grid geometry shared by
    /// the in-panel viewer and the Revit FilledRegion renderer, and for
    /// <see cref="JobInputBuilder"/>, the Revit-free steps of building a job input.
    /// </summary>
    public class HeatmapMathTests
    {
        // Made-up values of the synthetic test quantity on a grid
        private static List<ReceiverResult> Grid(int cols, int rows, double spacing,
            Func<int, int, double> value, double x0 = 0, double y0 = 0)
        {
            var list = new List<ReceiverResult>();
            int idx = 0;
            for (int c = 0; c < cols; c++)
                for (int r = 0; r < rows; r++)
                    list.Add(TestResults.Point(new Vec3(x0 + c * spacing, y0 + r * spacing, 0), value(c, r), index: idx++));
            return list;
        }

        const ResultQuantity Test = ResultQuantity.SyntheticTest;

        /// <summary>A quantity with categories, as the generic category mechanism supports (none is registered now).</summary>
        static QuantityInfo Graded() => new QuantityInfo
        {
            Quantity = Test, Key = "G", Name = "Graded", ShortName = "G", Unit = "", Decimals = 2,
            MinSpan = 0.05, HalfSpanWhenFlat = 0.25, LegendSuffix = "",
            CategoryLimits = new[] { 0.30, 0.45, 0.60, 0.75 },
            CategoryNames = new[] { "Bad", "Poor", "Fair", "Good", "Excellent" },
            CategoryNamesEt = new[] { "Halb", "Nõrk", "Rahuldav", "Hea", "Väga hea" }
        };

        // ---------------------------------------------------------------------------
        // Viewer gradient
        // ---------------------------------------------------------------------------

        [Fact]
        public void SampleGradient_EndsAreRedAndGreen_AndClamped()
        {
            Rgba lo = HeatmapMath.SampleGradient(0), hi = HeatmapMath.SampleGradient(1);
            Assert.Equal((0xCC, 0x00, 0x00), (lo.R, lo.G, lo.B));
            Assert.Equal((0x00, 0xAA, 0x00), (hi.R, hi.G, hi.B));
            Assert.Equal(lo.ToString(), HeatmapMath.SampleGradient(-5).ToString());
            Assert.Equal(hi.ToString(), HeatmapMath.SampleGradient(7).ToString());
            Assert.Equal(HeatmapMath.ViewerHeatAlpha, HeatmapMath.SampleGradient(0.3).A);
        }

        [Fact]
        public void SampleGradient_RedFallsAndGreenRisesMonotonically()
        {
            // Red channel never increases past the yellow midpoint; green never decreases before it.
            Rgba prev = HeatmapMath.SampleGradient(0);
            for (int i = 1; i <= 100; i++)
            {
                double t = i / 100.0;
                Rgba c = HeatmapMath.SampleGradient(t);
                if (t <= 0.5) Assert.True(c.G >= prev.G, $"green dropped at t={t}");
                else Assert.True(c.R <= prev.R, $"red rose at t={t}");
                prev = c;
            }
        }

        [Fact]
        public void ViewerLegendColors_AreEightOpaqueSamplesLowToHigh()
        {
            Rgba[] colors = HeatmapMath.ViewerLegendColors();
            Assert.Equal(8, colors.Length);
            Assert.All(colors, c => Assert.Equal(255, c.A));
            Assert.Equal(0xCC, colors[0].R);
            Assert.Equal(0xAA, colors[7].G);
        }

        [Fact]
        public void ViewerLegendLabel_NarrowBandsGetADecimal()
        {
            Assert.Equal("60 \u2013 65 lx", HeatmapMath.ViewerLegendLabel(60, 65, ResultQuantity.Illuminance));
            Assert.Equal("85.5 \u2013 86.0 lx", HeatmapMath.ViewerLegendLabel(85.5, 86.0, ResultQuantity.Illuminance));
            Assert.Equal("0.5 \u2013 1.0 lx", HeatmapMath.ViewerLegendLabel(0.5, 1.0, ResultQuantity.Illuminance));
            Assert.Equal("70 \u2013 75", HeatmapMath.ViewerLegendLabel(70, 75, Test));
            var graded = Graded();
            graded.ViewerLegendDecimals = 2;
            Assert.Equal("0.40 \u2013 0.45", HeatmapMath.ViewerLegendLabel(0.4, 0.45, graded));
        }

        /// <summary>Restores the thread's culture after a test that changes it.</summary>
        sealed class CultureScope : IDisposable
        {
            readonly CultureInfo _culture = CultureInfo.CurrentCulture, _ui = CultureInfo.CurrentUICulture;
            public CultureScope(string name) { CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(name); }
            public void Dispose() { CultureInfo.CurrentCulture = _culture; CultureInfo.CurrentUICulture = _ui; }
        }

        [Theory]
        [InlineData("et-EE")]
        [InlineData("de-DE")]
        [InlineData("en-US")]
        public void LegendAndRegionTypeLabels_UseADecimalPointInEveryCulture(string culture)
        {
            using (new CultureScope(culture))
            {
                Assert.Equal("85.5 \u2013 86.0 lx", HeatmapMath.ViewerLegendLabel(85.5, 86.0, ResultQuantity.Illuminance));
                Assert.Equal("75.0 – 80.0 lx", HeatmapMath.GetLegendBands(40, 80, QuantityRegistry.Get(ResultQuantity.Illuminance))[0].Label);
                Assert.StartsWith("0.55 – 0.60 (", HeatmapMath.GetLegendBands(0.2, 0.6, Graded())[0].Label);
                Assert.Equal("LightCalcs_E_0.5-1.0 lx #2", HeatmapMath.RegionTypeName(QuantityRegistry.Get(ResultQuantity.Illuminance), 0.5, 1.0, 1));
            }
        }

        // ---------------------------------------------------------------------------
        // Viewer range and grid
        // ---------------------------------------------------------------------------

        [Fact]
        public void ComputeViewerRange_UsesPercentiles_IgnoringOutliers()
        {
            var vals = Enumerable.Range(0, 100).Select(i => (double)i).ToArray();
            vals[0] = -1000; vals[99] = 1000;
            var (min, max) = HeatmapMath.ComputeViewerRange(vals, Test);
            Assert.Equal(2, min);
            Assert.Equal(98, max);
        }

        [Theory]
        [InlineData(ResultQuantity.Illuminance, 2.0, 1.5, 2.5)]
        [InlineData(ResultQuantity.SyntheticTest, 42.0, 37.0, 47.0)]
        public void ComputeViewerRange_WidensFlatFields(ResultQuantity mode, double v, double lo, double hi)
        {
            var (min, max) = HeatmapMath.ComputeViewerRange(Enumerable.Repeat(v, 20).ToArray(), mode);
            Assert.Equal(lo, min, 6);
            Assert.Equal(hi, max, 6);
        }

        [Fact]
        public void ComputeViewerRange_SkipsPointsWithoutAValue()
        {
            var vals = Enumerable.Range(0, 100).Select(i => i % 10 == 0 ? double.NaN : (double)i).ToArray();
            var (min, max) = HeatmapMath.ComputeViewerRange(vals, Test);
            Assert.False(double.IsNaN(min) || double.IsNaN(max));
            Assert.True(min >= 1 && max <= 99 && max > min);
            var (lo, hi) = HeatmapMath.ComputeViewerRange(new[] { double.NaN, double.NaN }, Test);
            Assert.True(hi > lo && !double.IsNaN(lo));
        }

        // Illuminance has a lower bound of 0 lx: a widened range is shifted up instead of going negative
        [Theory]
        [InlineData(new[] { 0.1, 0.2, 0.3, 0.4 }, 0.0, 1.0)]                  // narrow: mid 0.25 ± 0.5 → 0…1
        [InlineData(new[] { 0.0, 0.0, 0.0, 0.0 }, 0.0, 1.0)]                  // all zeros
        [InlineData(new[] { double.NaN, double.PositiveInfinity }, 0.0, 1.0)] // no finite value
        [InlineData(new[] { 3.0, 3.1, 3.2 }, 2.6, 3.6)]                        // narrow but well above 0: unchanged rule
        public void ComputeViewerRange_IlluminanceNeverGoesBelowZero(double[] vals, double lo, double hi)
        {
            var (min, max) = HeatmapMath.ComputeViewerRange(vals, ResultQuantity.Illuminance);
            Assert.Equal(lo, min, 9);
            Assert.Equal(hi, max, 9);
            Assert.True(QuantityRegistry.Get(ResultQuantity.Illuminance).MinValue == 0.0);
            Assert.Null(QuantityRegistry.Get(Test).MinValue);
        }

        [Fact]
        public void ComputeViewerRange_OrdinaryIlluminanceRange_IsUnchanged()
        {
            var vals = Enumerable.Range(0, 101).Select(i => 100 + 4.0 * i).ToArray();   // 100 … 500 lx
            var (min, max) = HeatmapMath.ComputeViewerRange(vals, ResultQuantity.Illuminance);
            Assert.Equal(108, min, 9);     // P2
            Assert.Equal(492, max, 9);     // P98
            // The flat-field widening of a quantity without a bound still centres on the value
            var (tlo, thi) = HeatmapMath.ComputeViewerRange(new[] { 1.0, 1.0 }, Test);
            Assert.Equal(-4, tlo, 9);
            Assert.Equal(6, thi, 9);
        }

        [Fact]
        public void BuildViewerGrid_OnePixelPerReceiver_RowZeroIsLowestY()
        {
            var results = Grid(6, 4, 0.5, (c, r) => 60 + r * 10, x0: -1.0, y0: 2.0);
            double[] vals = results.Select(r => r.Get()).ToArray();
            HeatmapGrid g = HeatmapMath.BuildViewerGrid(results, vals, 60, 30, 0.5);

            Assert.Equal(6, g.Cols);
            Assert.Equal(4, g.Rows);
            Assert.Equal(0, g.Collisions);
            Assert.Equal(0, g.OutOfBounds);
            Assert.Equal(results.Count, g.Filled.Count(f => f));
            Assert.Equal(0xCC, g.Pixels[0].R);                         // row 0 = y 2.0 = lowest value
            Assert.Equal(0xAA, g.Pixels[3 * g.Cols].G);                // row 3 = highest
            Assert.Equal(-1.25, g.WorldLeft, 9);
            Assert.Equal(1.75, g.WorldBottom, 9);
            Assert.Equal(1.75, g.WorldRight, 9);
            Assert.Equal(3.75, g.WorldTop, 9);
        }

        [Fact]
        public void BuildViewerGrid_WithCoarserSpacingThanResults_ReportsCollisions()
        {
            var results = Grid(10, 10, 0.5, (c, r) => 60 + c);
            double[] vals = results.Select(r => r.Get()).ToArray();
            HeatmapGrid g = HeatmapMath.BuildViewerGrid(results, vals, 60, 10, 1.0);
            Assert.True(g.Collisions > 0);
        }

        [Fact]
        public void BuildViewerGrid_PointsWithoutAValueLeaveTheirPixelEmpty()
        {
            var results = Grid(4, 3, 1.0, (c, r) => 10 + c);
            double[] vals = results.Select(r => r.Get()).ToArray();
            vals[5] = double.NaN;
            HeatmapGrid g = HeatmapMath.BuildViewerGrid(results, vals, 10, 3, 1.0);
            Assert.Equal(4, g.Cols);
            Assert.Equal(results.Count - 1, g.Filled.Count(f => f));
            Assert.Equal(0, g.Collisions);
        }

        // ---------------------------------------------------------------------------
        // Revit filled-region plan
        // ---------------------------------------------------------------------------

        [Fact]
        public void PlanFilledRegions_StripsTileEveryCellOnceInTheRightBand()
        {
            var results = Grid(12, 9, 0.5, (c, r) => 50 + 3 * c + (r % 3));
            FilledRegionPlan plan = HeatmapMath.PlanFilledRegions(TestResults.Output(results), Test, null);

            Assert.NotNull(plan);
            Assert.Equal(0.5, plan.GridSpacingM, 9);
            Assert.Equal(results.Min(r => r.Get()), plan.MinVal);
            Assert.Equal(results.Max(r => r.Get()), plan.MaxVal);

            var strips = plan.Strips.SelectMany(kv => kv.Value.Select(s => (Band: kv.Key, S: s))).ToList();
            double area = strips.Sum(x => (x.S.x1 - x.S.x0) * (x.S.y1 - x.S.y0));
            Assert.Equal(results.Count * 0.25, area, 9);
            Assert.True(strips.Count < results.Count, "strips should merge cells");

            for (int i = 0; i < plan.Results.Count; i++)
            {
                var p = plan.Results[i].Position;
                var hits = strips.Where(x => p.X > x.S.x0 && p.X < x.S.x1 && p.Y > x.S.y0 && p.Y < x.S.y1).ToList();
                Assert.Single(hits);
                Assert.Equal(plan.BandIndex[i], hits[0].Band);
            }
        }

        [Fact]
        public void PlanFilledRegions_ThresholdDropsLowPoints_RangeIsTheDrawnValues()
        {
            var results = Grid(10, 1, 1.0, (c, r) => 50 + c * 5);
            CalculationJobOutput output = TestResults.Output(results);
            // The synthetic quantity thresholds on itself; the range is the remaining values' min and max
            FilledRegionPlan plan = HeatmapMath.PlanFilledRegions(output, Test, 62);
            Assert.Equal(7, plan.Results.Count);
            Assert.Equal(65, plan.MinVal);
            Assert.Equal(95, plan.MaxVal);
            Assert.Null(HeatmapMath.PlanFilledRegions(output, Test, 1000));

            // Illuminance: same rule; the range starts at the lowest drawn value, not at the threshold
            var lux = new CalculationJobOutput { Quantities = { ResultQuantity.Illuminance } };
            for (int i = 0; i < 10; i++)
                lux.Results.Add(new ReceiverResult { ReceiverIndex = i, Position = new Vec3(i, 0, 0), Values = new[] { 0.5 + 0.5 * i } });
            FilledRegionPlan l = HeatmapMath.PlanFilledRegions(lux, ResultQuantity.Illuminance, 1.2);
            Assert.Equal(8, l.Results.Count);
            Assert.Equal(1.5, l.MinVal, 9);

            // An all-zero lux field is widened upwards, never below 0 lx
            var zero = new CalculationJobOutput { Quantities = { ResultQuantity.Illuminance } };
            for (int i = 0; i < 4; i++)
                zero.Results.Add(new ReceiverResult { ReceiverIndex = i, Position = new Vec3(i, 0, 0), Values = new[] { 0.0 } });
            FilledRegionPlan z = HeatmapMath.PlanFilledRegions(zero, ResultQuantity.Illuminance, null);
            Assert.Equal(0.0, z.MinVal);
            Assert.True(z.MaxVal > 0);
        }

        [Fact]
        public void PlanFilledRegions_SkipsPointsWithoutAValueAndMissingQuantities()
        {
            var results = Grid(4, 1, 1.0, (c, r) => 60 + c);
            results[1].Set(double.NaN);
            CalculationJobOutput output = TestResults.Output(results);
            FilledRegionPlan plan = HeatmapMath.PlanFilledRegions(output, Test, null);
            Assert.Equal(3, plan.Results.Count);
            Assert.Equal(plan.Results.Select(r => r.Get()), plan.Values);
            Assert.Null(HeatmapMath.PlanFilledRegions(output, ResultQuantity.Illuminance, null));
        }

        [Theory]
        [InlineData(0.0, 0)]
        [InlineData(12.4, 0)]
        [InlineData(12.5, 1)]
        [InlineData(99.9, 7)]
        [InlineData(100.0, 7)]
        [InlineData(150.0, 7)]
        [InlineData(-5.0, 0)]
        public void ValueToBand_EightEqualBinsClamped(double v, int band)
        {
            Assert.Equal(band, HeatmapMath.ValueToBand(v, 0, 100, 8));
        }

        [Fact]
        public void LegendBands_HighestFirst_ContiguousAndSpanRange()
        {
            var bands = HeatmapMath.GetLegendBands(40, 80, QuantityRegistry.Get(ResultQuantity.Illuminance));
            Assert.Equal(8, bands.Count);
            Assert.Equal(7, bands[0].Band);
            Assert.Equal("75.0 – 80.0 lx", bands[0].Label);
            Assert.Equal("40.0 – 45.0 lx", bands[7].Label);
            Assert.Equal("#D20000", bands[7].ColorHex);
            Assert.Equal("75.0 – 80.0 test units", HeatmapMath.GetLegendBands(40, 80, QuantityRegistry.Get(Test))[0].Label);

            // Categories follow the value, not the colour position
            var graded = HeatmapMath.GetLegendBands(0.2, 0.6, Graded());
            Assert.EndsWith("(Fair)", graded[0].Label);      // 0.55–0.60
            Assert.EndsWith("(Bad)", graded[7].Label);       // 0.20–0.25
            var high = HeatmapMath.GetLegendBands(0.74, 0.83, Graded());
            Assert.All(high.Take(7), b => Assert.EndsWith("(Excellent)", b.Label));
            Assert.EndsWith("(Good)", high[7].Label);     // 0.740–0.751
        }

        [Fact]
        public void GetValue_ReadsByQuantity()
        {
            var r = new ReceiverResult { Position = new Vec3(0, 0, 0), Values = new[] { 12.5, 7.0 } };
            var output = new CalculationJobOutput { Quantities = { ResultQuantity.Illuminance, Test }, Results = { r } };
            Assert.Equal(12.5, HeatmapMath.GetValue(output, r, ResultQuantity.Illuminance));
            Assert.Equal(7.0, HeatmapMath.GetValue(output, r, Test));
            Assert.Equal(7.0, HeatmapMath.GetValue(r, output.IndexOf(Test)));
            var only = new CalculationJobOutput { Quantities = { Test }, Results = { TestResults.Point(new Vec3(0, 0, 0), 3) } };
            Assert.True(double.IsNaN(HeatmapMath.GetValue(only, only.Results[0], ResultQuantity.Illuminance)));   // not produced
        }

        // ---------------------------------------------------------------------------
        // JobInputBuilder
        // ---------------------------------------------------------------------------

        [Fact]
        public void ResolveFacing_WallMountedIsHorizontal_CeilingPointsDown()
        {
            Vec3 wall = JobInputBuilder.ResolveFacing(MountingType.WallMounted, new Vec3(0, 3, -1));
            Assert.Equal(new Vec3(0, 1, 0), wall);
            Assert.Equal(new Vec3(1, 0, 0), JobInputBuilder.ResolveFacing(MountingType.WallMounted, new Vec3(0, 0, -1)));
            Assert.Equal(new Vec3(0, 0, -1), JobInputBuilder.ResolveFacing(MountingType.Ceiling, new Vec3(1, 0, 0)));
        }

        [Fact]
        public void IsAimAdjustable_OnlyForWallMounted()
        {
            Assert.True(JobInputBuilder.IsAimAdjustable(MountingType.WallMounted));
            Assert.False(JobInputBuilder.IsAimAdjustable(MountingType.Ceiling));
            Assert.Equal(MountingType.Ceiling, new LuminaireTypeMapping().Mounting);
            Assert.Equal(0, (int)MountingType.Ceiling);
            Assert.Equal(1, (int)MountingType.WallMounted);
        }

        [Fact]
        public void ToComputeWall_ExtendsBothEnds_AndSetsHalfThickness()
        {
            var seg = new WallSegment2D { Start = new Vec2(0, 0), End = new Vec2(4, 0), ThicknessM = 0.3, BaseElevationM = 2 };
            ComputeWall w = JobInputBuilder.ToComputeWall(seg);
            Assert.Equal(new Vec2(-0.1, 0), w.Start);
            Assert.Equal(new Vec2(4.1, 0), w.End);
            Assert.Equal(WallKind.Solid, w.Kind);
            Assert.Equal(0.15, w.HalfThicknessM, 9);
            Assert.Equal(2, w.BaseElevationM);
            Assert.Equal(0.05, JobInputBuilder.ToComputeWall(
                new WallSegment2D { Start = new Vec2(0, 0), End = new Vec2(0, 1), ThicknessM = 0.02 }).HalfThicknessM, 9);
        }

        [Fact]
        public void ToComputeWall_WithWallType_CarriesItsKindAndHeight()
        {
            var seg = new WallSegment2D { Start = new Vec2(0, 0), End = new Vec2(4, 0), ThicknessM = 0.1 };
            ComputeWall glass = JobInputBuilder.ToComputeWall(seg, WallTypeCatalog.FindByKey("glazing"), 1.5);
            Assert.Equal(WallKind.Glazing, glass.Kind);
            Assert.Equal(1.5, glass.HeightM);
            Assert.False(glass.IsOpening);

            ComputeWall none = JobInputBuilder.ToComputeWall(seg, (WallTypeInfo)null);
            Assert.Equal(WallKind.Solid, none.Kind);
            Assert.Equal(0, none.HeightM);

            Assert.True(JobInputBuilder.ToComputeWall(seg, WallTypeCatalog.FindByKey("open")).IsOpening);
            Assert.True(JobInputBuilder.IsOpening(WallTypeCatalog.FindByKey("open")));
            Assert.False(JobInputBuilder.IsOpening(WallTypeCatalog.FindByKey("partition")));
            Assert.False(JobInputBuilder.IsOpening(null));
        }

        [Fact]
        public void WallTypeCatalog_IsNeutral_AndOnlyOpenIsAnOpening()
        {
            Assert.Equal(new[] { "solid", "glazing", "door", "partition", "open" }, WallTypeCatalog.All.Select(t => t.Key));
            Assert.Equal("solid", WallTypeCatalog.Default.Key);
            Assert.Equal(WallTypeCatalog.Default, WallTypeCatalog.FindByKey("concrete_200"));   // unknown key: the default
            Assert.All(WallTypeCatalog.All, t => Assert.DoesNotContain("STC", t.DisplayName));
            Assert.Single(WallTypeCatalog.All, t => t.IsOpening);
            Assert.Equal(WallKind.Door, WallTypeCatalog.FindByKind(WallKind.Door).Kind);
            Assert.Equal(new[] { 0, 1, 2, 3, 4 }, WallTypeCatalog.All.Select(t => (int)t.Kind));
            // Enclosing: every type but open, at full height or at least 2.4 m
            Assert.True(JobInputBuilder.IsEnclosing(WallTypeCatalog.FindByKey("glazing"), 0));
            Assert.True(JobInputBuilder.IsEnclosing(WallTypeCatalog.FindByKey("door"), 0));
            Assert.True(JobInputBuilder.IsEnclosing(WallTypeCatalog.FindByKey("partition"), 2.5));
            Assert.False(JobInputBuilder.IsEnclosing(WallTypeCatalog.FindByKey("partition"), 1.2));
            Assert.False(JobInputBuilder.IsEnclosing(WallTypeCatalog.FindByKey("open"), 0));
        }

        private static WallSegment2D Seg(double x1, double y1, double x2, double y2) =>
            new WallSegment2D { Start = new Vec2(x1, y1), End = new Vec2(x2, y2), ThicknessM = 0.1 };

        private static RoomPolygon Box(double x0, double y0, double x1, double y1) => new RoomPolygon
        {
            Vertices = { new Vec2(x0, y0), new Vec2(x1, y0), new Vec2(x1, y1), new Vec2(x0, y1) },
            Name = "Boundary"
        };

        [Fact]
        public void BuildRoomsAndReceivers_SplitsWalledRooms_AndAssignsReceivers()
        {
            var segs = new List<WallSegment2D>
            {
                Seg(0, 0, 16, 0), Seg(16, 0, 16, 8), Seg(16, 8, 0, 8), Seg(0, 8, 0, 0), Seg(10, 0, 10, 8)
            };
            var settings = new AnalysisSettings { GridSpacingM = 1.0, BoundaryOffsetM = 0.3 };
            var (rooms, receivers) = JobInputBuilder.BuildRoomsAndReceivers(new[] { Box(0, 0, 16, 8) }, segs, settings);

            Assert.Equal(2, rooms.Count);
            Assert.All(receivers, rc => Assert.Equal(0.0, rc.Position.Z));   // the default calculation height: the floor
            Assert.Contains(rooms, r => Math.Abs(r.EffectiveAreaM2 - 80) < 0.5);
            Assert.Contains(rooms, r => Math.Abs(r.EffectiveAreaM2 - 48) < 0.5);
            Assert.All(receivers, rc => Assert.True(
                rooms[rc.RoomIndex].ContainsPoint(new Vec2(rc.Position.X, rc.Position.Y))));
            Assert.Equal(Enumerable.Range(0, receivers.Count), receivers.Select(r => r.Index));
        }

        [Fact]
        public void BuildRoomsAndReceivers_OpenRemainderAndSingleRoom()
        {
            // One enclosed 4×4 m room inside a 16×8 m boundary: room + "Open area" of 112 m²
            var segs = new List<WallSegment2D> { Seg(0, 0, 4, 0), Seg(4, 0, 4, 4), Seg(4, 4, 0, 4), Seg(0, 4, 0, 0) };
            var settings = new AnalysisSettings { GridSpacingM = 1.0 };
            var (rooms, receivers) = JobInputBuilder.BuildRoomsAndReceivers(new[] { Box(0, 0, 16, 8) }, segs, settings);
            Assert.Equal(2, rooms.Count);
            Assert.Equal(16, rooms[0].EffectiveAreaM2, 1);
            Assert.Equal(112, rooms[1].EffectiveAreaM2, 1);
            Assert.EndsWith("Open area", rooms[1].Name);
            Assert.Contains(receivers, r => r.RoomIndex == 0);
            Assert.Contains(receivers, r => r.RoomIndex == 1);

            // A boundary that is itself the only room stays unchanged
            var box = Box(0, 0, 10, 8);
            var single = JobInputBuilder.BuildRoomsAndReceivers(new[] { box },
                new List<WallSegment2D> { Seg(0, 0, 10, 0), Seg(10, 0, 10, 8), Seg(10, 8, 0, 8), Seg(0, 8, 0, 0) }, settings);
            Assert.Single(single.Rooms);
            Assert.Same(box, single.Rooms[0]);
            Assert.All(single.Receivers, r => Assert.Equal(0, r.RoomIndex));
        }

        [Fact]
        public void ApplyCeilingHeights_UsesTallestElementInRoom()
        {
            var room = new RoomPolygon
            {
                Vertices = { new Vec2(0, 0), new Vec2(5, 0), new Vec2(5, 5), new Vec2(0, 5) }
            };
            var luminaires = new[]
            {
                new LuminaireInstance { Position = new Vec3(1, 1, 2.7), ElevationFromLevelM = 2.7 },
                new LuminaireInstance { Position = new Vec3(2, 2, 3.1), ElevationFromLevelM = 3.1 },
                new LuminaireInstance { Position = new Vec3(9, 9, 6.0), ElevationFromLevelM = 6.0 },  // outside
            };
            JobInputBuilder.ApplyCeilingHeights(new[] { room }, luminaires);
            Assert.Equal(3.1, room.CeilingHeightM, 9);
        }

        [Fact]
        public void ConvexHull_DropsInteriorAndDuplicatePoints()
        {
            var pts = new List<Vec2>
            {
                new Vec2(0, 0), new Vec2(4, 0), new Vec2(4, 3), new Vec2(0, 3),
                new Vec2(2, 1), new Vec2(4, 0), new Vec2(1, 2)
            };
            var hull = JobInputBuilder.ConvexHull(pts);
            Assert.Equal(4, hull.Count);
            Assert.Equal(12, new RoomPolygon { Vertices = hull }.Area, 9);
        }

        // ── Plan viewer wall picking ─────────────────────────────────────

        [Fact]
        public void DistanceToSegment_PerpendicularEndsAndDegenerate()
        {
            // Perpendicular foot inside the segment
            Assert.Equal(2.0, HeatmapMath.DistanceToSegment(5, 2, 0, 0, 10, 0), 9);
            // Beyond the end: distance to the end point
            Assert.Equal(5.0, HeatmapMath.DistanceToSegment(13, 4, 0, 0, 10, 0), 9);
            // Before the start
            Assert.Equal(1.0, HeatmapMath.DistanceToSegment(-1, 0, 0, 0, 10, 0), 9);
            // Zero-length segment is a point
            Assert.Equal(5.0, HeatmapMath.DistanceToSegment(3, 4, 0, 0, 0, 0), 9);
        }

        [Fact]
        public void NearestWallSegment_PicksClosestWithinTolerance()
        {
            var segs = new List<WallSegment2D>
            {
                new WallSegment2D { Start = new Vec2(0, 0), End = new Vec2(10, 0) },   // horizontal at y=0
                new WallSegment2D { Start = new Vec2(0, 1), End = new Vec2(10, 1) },   // horizontal at y=1
                new WallSegment2D { Start = new Vec2(20, 0), End = new Vec2(20, 10) }, // vertical at x=20
            };

            Assert.Equal(0, HeatmapMath.NearestWallSegment(segs, 5, 0.3, 0.4));
            Assert.Equal(1, HeatmapMath.NearestWallSegment(segs, 5, 0.7, 0.4));
            Assert.Equal(2, HeatmapMath.NearestWallSegment(segs, 19.8, 5, 0.4));
            // Too far from everything
            Assert.Equal(-1, HeatmapMath.NearestWallSegment(segs, 15, 5, 0.4));
            // Past a segment's end counts the distance to the end point
            Assert.Equal(-1, HeatmapMath.NearestWallSegment(segs, 10.5, 0, 0.4));
            Assert.Equal(-1, HeatmapMath.NearestWallSegment(new List<WallSegment2D>(), 0, 0, 1));
            Assert.Equal(-1, HeatmapMath.NearestWallSegment(null, 0, 0, 1));
        }

        [Fact]
        public void AnalysisSettings_DefaultsForTheFloorAndLighting()
        {
            var s = new AnalysisSettings();
            Assert.Equal(0.0, s.ReceiverHeightM);
            Assert.Equal(0.5, s.BoundaryOffsetM);
            Assert.Equal("OST_LightingFixtures", s.LuminaireCategoryName);
            Assert.False(s.UseMinValueThreshold);
            var c = s.Clone();
            Assert.NotSame(s, c);
            Assert.Equal(s.GridSpacingM, c.GridSpacingM);
        }
    }
}
