using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Report;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>Escape routes and open areas: where their points are, how they are calculated and how they are judged.</summary>
    public class ZoneTests
    {
        static List<Vec2> L(params (double X, double Y)[] p) => p.Select(q => new Vec2(q.X, q.Y)).ToList();

        static CalculationZone Route(double width, params (double X, double Y)[] line) =>
            new CalculationZone { Name = "Route", Kind = ZoneKind.EscapeRoute, WidthM = width, CentreLine = L(line) };

        static CalculationZone Open(params (double X, double Y)[] outline) =>
            new CalculationZone { Name = "Open", Kind = ZoneKind.OpenArea, Outline = L(outline) };

        static List<RoomPolygon> Room(params (double X, double Y)[] outline) =>
            new List<RoomPolygon> { new RoomPolygon { Vertices = L(outline), FloorElevationM = 3 } };

        static bool Has(ZonePointSet s, double x, double y) =>
            s.Points.Any(p => Math.Abs(p.Position.X - x) < 1e-6 && Math.Abs(p.Position.Y - y) < 1e-6);

        // ---- the evaluated part --------------------------------------------------------------------------------

        [Theory]
        [InlineData(1.2, 0.3)]   // a quarter of the width left out on each side
        [InlineData(2.0, 0.5)]
        [InlineData(3.0, 1.0)]   // 0.5 m left out on each side
        [InlineData(0.0, 0.0)]
        public void Route_EvaluatedWidth(double width, double half) => Assert.Equal(half, ZoneGeometry.EvaluatedHalfWidth(width), 9);

        [Fact]
        public void StraightRoute_CoversTheMiddleHalfToItsEdges()
        {
            ZonePointSet s = ZoneGeometry.Points(Route(2, (0, 1), (10, 1)), Room((0, 0), (10, 0), (10, 2), (0, 2)));
            Assert.Equal(41 * 5, s.Points.Count);                       // every 0.25 m, both ends and both edges
            Assert.Equal(41, s.CentreLine.Count);
            Assert.All(s.CentreLine, i => Assert.Equal(1.0, s.Points[i].Position.Y, 9));
            Assert.Equal(0.5, s.Points.Min(p => p.Position.Y), 9);
            Assert.Equal(1.5, s.Points.Max(p => p.Position.Y), 9);
            Assert.True(Has(s, 0, 0.5) && Has(s, 10, 1.5));
            Assert.All(s.Points, p => Assert.Equal(3.0, p.Position.Z)); // on the room's floor
            Assert.All(s.Points, p => Assert.Equal(0, p.RoomIndex));
            Assert.Equal(0, s.OutsideCount);
        }

        [Fact]
        public void RouteBend_FillsTheOuterCornerAndHasNoRepeats()
        {
            ZonePointSet s = ZoneGeometry.Points(Route(2, (0, 0), (5, 0), (5, 5)), null!);
            Assert.True(Has(s, 5.5, -0.5));                              // outer corner of the band
            Assert.True(Has(s, 4.5, 0.5));                               // inner corner
            Assert.All(s.Points, p => Assert.True(
                (p.Position.X <= 5.5 + 1e-6 && Math.Abs(p.Position.Y) <= 0.5 + 1e-6) || (Math.Abs(p.Position.X - 5) <= 0.5 + 1e-6 && p.Position.Y <= 5 + 1e-6)));
            var keys = s.Points.Select(p => (Math.Round(p.Position.X, 3), Math.Round(p.Position.Y, 3))).ToList();
            Assert.Equal(keys.Count, keys.Distinct().Count());
        }

        [Theory]
        [InlineData(5.0, 5.0)]     // 90 degrees back on the diagonal
        [InlineData(0.0, 1.5)]     // a sharp turn, nearly back
        [InlineData(10.0, 0.5)]    // nearly straight
        public void RouteBend_AnyAngle_StaysInTheBand(double x, double y)
        {
            CalculationZone z = Route(2, (0, 0), (5, 0), (x, y));
            foreach (ReceiverPoint p in ZoneGeometry.Points(z, null!).Points)
            {
                var q = new Vec2(p.Position.X, p.Position.Y);
                double d = Math.Min(ToSegment(q, new Vec2(0, 0), new Vec2(5, 0)), ToSegment(q, new Vec2(5, 0), new Vec2(x, y)));
                Assert.True(d <= 0.5 * Math.Sqrt(2) + 1e-6, $"{q} is {d:0.000} m from the line");
            }
        }

        static double ToSegment(Vec2 p, Vec2 a, Vec2 b)
        {
            double t = Math.Max(0, Math.Min(1, Vec2.Dot(p - a, b - a) / (b - a).LengthSquared));
            return Vec2.Distance(p, a + (b - a) * t);
        }

        [Fact]
        public void OpenArea_LeavesOutTheBorderAndReachesItsEdge()
        {
            ZonePointSet s = ZoneGeometry.Points(Open((0, 0), (10, 0), (10, 8), (0, 8)), Room((0, 0), (10, 0), (10, 8), (0, 8)));
            Assert.Equal(0.5, s.Points.Min(p => p.Position.X), 6);
            Assert.Equal(9.5, s.Points.Max(p => p.Position.X), 6);
            Assert.True(Has(s, 0.5, 0.5) && Has(s, 9.5, 7.5));
            Assert.Empty(s.CentreLine);
        }

        [Fact]
        public void OpenArea_Concave_SlantedOrClockwise_KeepsTheBorder()
        {
            var shapes = new[]
            {
                Open((0, 0), (8, 0), (8, 3), (3, 3), (3, 8), (0, 8)),
                Open((0, 8), (3, 8), (3, 3), (8, 3), (8, 0), (0, 0)),
                Open((0, 0), (6, 2), (4, 8), (-2, 6))
            };
            foreach (CalculationZone z in shapes)
            {
                ZonePointSet s = ZoneGeometry.Points(z, null!);
                double Edge(ReceiverPoint p) => Enumerable.Range(0, z.Outline.Count)
                    .Min(i => ToSegment(new Vec2(p.Position.X, p.Position.Y), z.Outline[i], z.Outline[(i + 1) % z.Outline.Count]));
                Assert.NotEmpty(s.Points);
                Assert.Equal(0.5, s.Points.Min(Edge), 5);
                Assert.True(ZoneGeometry.CoreOutline(z.Outline).Count == z.Outline.Count);
            }
        }

        [Fact]
        public void ColumnsAreLeftOut_AndPointsOutsideTheBoundaryAreCounted()
        {
            List<RoomPolygon> room = Room((0, 0), (10, 0), (10, 8), (0, 8));
            room[0].Holes.Add(L((4, 3), (6, 3), (6, 5), (4, 5)));
            ZonePointSet s = ZoneGeometry.Points(Open((0, 0), (10, 0), (10, 8), (0, 8)), room);
            Assert.DoesNotContain(s.Points, p => p.Position.X > 4.01 && p.Position.X < 5.99 && p.Position.Y > 3.01 && p.Position.Y < 4.99);
            Assert.Equal(0, s.OutsideCount);

            ZonePointSet r = ZoneGeometry.Points(Route(1, (8, 1), (12, 1)), room);
            Assert.Equal(8 * 3, r.OutsideCount);                         // 10.25 ... 12, three points across
            Assert.All(r.Points, p => Assert.Equal(3.0, p.Position.Z));
        }

        // Rooms found by their walls are holes in the open area around them. Their zones once lost nearly all points
        [Fact]
        public void ZonesInsideEnclosedRooms_KeepAllTheirPoints()
        {
            var ring = L((0, 0), (8, 0), (8, 2), (0, 2));
            var rooms = new List<RoomPolygon>
            {
                new RoomPolygon { Vertices = ring },
                new RoomPolygon { Vertices = L((0, 0), (18, 0), (18, 2), (0, 2)), Holes = { ring.ToList() } }
            };
            Assert.Equal(33 * 5, ZoneGeometry.Points(Route(2, (0, 1), (8, 1)), rooms).Points.Count);
            Assert.Equal(73 * 5, ZoneGeometry.Points(Route(2, (0, 1), (18, 1)), rooms).Points.Count);      // through both
        }

        [Fact]
        public void UnfinishedZones_HaveNoPoints()
        {
            Assert.Empty(ZoneGeometry.Points(Route(0, (0, 0), (5, 0)), null!).Points);
            Assert.Empty(ZoneGeometry.Points(Route(2, (0, 0), (0, 0)), null!).Points);
            Assert.Empty(ZoneGeometry.Points(Open((0, 0), (5, 0)), null!).Points);
            Assert.Empty(ZoneGeometry.Points(Open((0, 0), (5, 0), (5, 0.9), (0, 0.9)), null!).Points);
        }

        [Fact]
        public void Chain_JoinsLinesInAnyOrderAndDirection_AndRefusesBranches()
        {
            WallSegment2D S(double a, double b, double c, double d) => new WallSegment2D { Start = new Vec2(a, b), End = new Vec2(c, d) };
            List<Vec2> line = ZoneGeometry.Chain(new[] { S(5, 5, 5, 0), S(0, 0, 5, 0.02), S(5, 5, 9, 5) });
            Assert.Equal(4, line.Count);
            Assert.Equal(new[] { 0.0, 9.0 }, new[] { line[0].X, line[3].X }.OrderBy(v => v));
            Assert.Null(ZoneGeometry.Chain(new[] { S(0, 0, 5, 0), S(5, 0, 9, 0), S(5, 0, 5, 5) }));   // a branch
            Assert.Null(ZoneGeometry.Chain(new[] { S(0, 0, 5, 0), S(6, 0, 9, 0) }));                   // a gap
            Assert.Null(ZoneGeometry.Chain(new[] { S(0, 0, 5, 0), S(5, 0, 5, 5), S(5, 5, 0, 0) }));   // closed
            Assert.Null(ZoneGeometry.Chain(new WallSegment2D[0]));
        }

        [Fact]
        public void Strip_MitresTheCorner()
        {
            List<Vec2> s = ZoneGeometry.Strip(L((0, 0), (5, 0), (5, 5)), 0.5);
            Assert.Equal(6, s.Count);
            Assert.Contains(s, p => Vec2.Distance(p, new Vec2(5.5, -0.5)) < 1e-9);
            Assert.Contains(s, p => Vec2.Distance(p, new Vec2(4.5, 0.5)) < 1e-9);
        }

        // ---- calculation ----------------------------------------------------------------------------------------

        static CalculationJobInput Job(double? factor, params CalculationZone[] zones)
        {
            var input = new CalculationJobInput
            {
                Sources =
                {
                    JobInputBuilder.BuildSource(new LuminaireInstance { Position = new Vec3(3, 3, 5.8), FacingDirection = new Vec3(0, 1, 0) },
                        new LuminaireTypeMapping { PhotometricFilePath = Path.Combine(AppContext.BaseDirectory, "Data", "LC-TEST-A.ldt") }, "Test : A")
                },
                Rooms = Room((0, 0), (6, 0), (6, 6), (0, 6)),
                Receivers = { new ReceiverPoint(new Vec3(3, 3, 3.8), 0) { RoomIndex = 0 } },
                Settings = new AnalysisSettings { ReceiverHeightM = 0.8 }
            };
            JobInputBuilder.ApplyAreaState(input, new AnalysisArea { Zones = zones.ToList(), MaintenanceFactor = factor });
            return input;
        }

        static CalculationJobOutput Run(CalculationJobInput input)
        {
            CalculationJobOutput o = JobRunner.Compute(input, CancellationToken.None, null);
            Assert.True(o.IsCompleted(), o.Error);
            return o;
        }

        [Fact]
        public void Engine_CalculatesZonesOnTheFloor_BesideTheGrid()
        {
            CalculationJobOutput o = Run(Job(null, Route(2, (0, 3), (6, 3)), Route(0, (0, 3), (6, 3)), Open((0, 0), (6, 0), (6, 6), (0, 6))));
            Assert.Single(o.Results);
            Assert.Equal(2, o.ZoneResults.Count);                         // the route without a width has none
            ZoneResult route = o.ZoneResults[0], open = o.ZoneResults[1];
            // The floor 2.8 m below the light, not the grid 0.8 m above it
            Assert.Equal(4.060, route.Summary.Max, 2);
            Assert.True(o.Results[0].Values[0] > route.Summary.Max * 1.5);
            Assert.Equal(open.Summary.Max, route.Summary.Max, 6);
            Assert.Equal(0.603, open.Summary.Min, 2);                     // the corner 0.5 m from both walls
            Assert.True(route.CentreLineMin >= route.Summary.Min);
            Assert.True(double.IsNaN(open.CentreLineMin));
            Assert.Equal(route.CentreLineMax / route.CentreLineMin, route.MaxToMinRatio(), 9);
            Assert.True(route.MaxToMinRatio() < route.Summary.MaxToMinRatio());
            Assert.Equal(open.Summary.MaxToMinRatio(), open.MaxToMinRatio(), 9);
            Assert.Null(o.MaintenanceFactor);
        }

        [Fact]
        public void MaintenanceFactor_ScalesEverythingOnce()
        {
            CalculationZone z = Route(2, (0, 3), (6, 3));
            CalculationJobOutput full = Run(Job(null, z)), less = Run(Job(0.8, z));
            Assert.Equal(0.8, less.MaintenanceFactor);
            Assert.Equal(full.Results[0].Values[0] * 0.8, less.Results[0].Values[0], 9);
            Assert.Equal(full.ZoneResults[0].Summary.Min * 0.8, less.ZoneResults[0].Summary.Min, 9);
            Assert.Equal(full.ZoneResults[0].MaxToMinRatio(), less.ZoneResults[0].MaxToMinRatio(), 6);
        }

        class BadEngine : ICalculationEngine
        {
            public Action<CalculationJobInput, CalculationJobOutput> Break = (i, o) => { };
            public string Id => "bad";
            public bool IsAvailable => true;
            public string? UnavailableReason => null;
            public CalculationJobOutput Compute(CalculationJobInput input, CancellationToken token, IProgress<double> progress)
            {
                CalculationJobOutput o = new DirectIlluminanceEngine().Compute(input, token, progress);
                Break(input, o);
                return o;
            }
        }

        [Fact]
        public void JobRunner_RefusesZoneResultsThatDoNotFitTheJob()
        {
            void Refused(Action<CalculationJobInput, CalculationJobOutput> how)
            {
                CalculationJobOutput o = JobRunner.Compute(new BadEngine { Break = how }, Job(1, Route(2, (0, 3), (6, 3))), CancellationToken.None, null);
                Assert.Equal(CalculationStatus.Failed, o.Status);
                Assert.Empty(o.ZoneResults);
            }
            Refused((i, o) => o.ZoneResults[0].Values = new double[3]);
            Refused((i, o) => o.ZoneResults[0].ValuesWithoutStrongest = new double[3]);
            Refused((i, o) => o.ZoneResults[0].ZoneId = "other");
            Refused((i, o) => o.ZoneResults.Add(o.ZoneResults[0]));
            Refused((i, o) => o.ZoneResults.Add(null!));
        }

        // ---- verdict ---------------------------------------------------------------------------------------------

        static ZoneResult Result(ZoneKind kind, params double[] values) => new ZoneResult
        {
            Kind = kind, Values = values, Summary = FieldSummary.Of(ResultQuantity.Illuminance, values), MissingCount = values.Count(double.IsNaN),
            ValuesWithoutStrongest = values, MinWithoutStrongest = values.Length > 0 ? 0.3 : double.NaN, Luminaires = new List<ZoneLuminaire>()
        };

        // Table 3 of EN 1838 for escape routes and open areas
        [Theory]
        [InlineData(2.2, 500)] [InlineData(2.49, 500)] [InlineData(2.4999, 900)] [InlineData(2.5, 900)] [InlineData(2.99, 900)] [InlineData(3.0, 1600)]
        [InlineData(3.5, 2500)] [InlineData(4.0, 3500)] [InlineData(4.49, 3500)] [InlineData(4.5, 5000)] [InlineData(12, 5000)]
        public void GlareLimit_FollowsTheMountingHeight(double height, double cd) => Assert.Equal(cd, En1838.GlareLimitCd(height));

        [Fact]
        public void Verdict_GlareCountsEachLuminaireAtItsOwnHeight()
        {
            ZoneLuminaire At(double h, double cd) => new ZoneLuminaire { HeightM = h, MaxIntensityCd = cd };
            foreach (ZoneKind kind in new[] { ZoneKind.EscapeRoute, ZoneKind.OpenArea })
            {
                ZoneResult z = Result(kind, 2, 3);
                z.Luminaires.AddRange(new[] { At(3, 1600), At(2.8, 900) });
                Assert.Equal(RoomOutcome.Pass, En1838.Assess(z, 1).Outcome);
                z.Luminaires.Add(At(2.4, 501));                             // far fewer candela than the others, but hangs lower
                ZoneAssessment a = En1838.Assess(z, 1);
                Assert.Equal(RoomOutcome.Fail, a.Outcome);
                Assert.Equal(2.4, a.GlareAt.HeightM);
                Assert.Equal(500, a.Glare.Limit);
                Assert.Equal(kind == ZoneKind.EscapeRoute ? "5.1.3" : "5.2.3", a.Glare.Clause);
                Assert.Same(a.GlareAt, Assert.Single(a.Glaring));
            }
        }

        [Fact]
        public void Verdict_OnlyARouteNeedsASecondLuminaire()
        {
            foreach (double left in new[] { 0, 0.0099, 0.01 })
            {
                ZoneResult route = Result(ZoneKind.EscapeRoute, 2, 3), open = Result(ZoneKind.OpenArea, 2, 3);
                route.MinWithoutStrongest = open.MinWithoutStrongest = left;
                Assert.Equal(left >= 0.01 ? RoomOutcome.Pass : RoomOutcome.Fail, En1838.Assess(route, 1).Outcome);
                Assert.Equal(RoomOutcome.Pass, En1838.Assess(open, 1).Outcome);
            }
        }

        [Fact]
        public void Verdict_ResultOfAnOlderVersion_IsNotJudged()
        {
            ZoneResult z = Result(ZoneKind.EscapeRoute, 2, 3);
            z.Luminaires = null;
            z.ValuesWithoutStrongest = null;
            ZoneAssessment a = En1838.Assess(z, 1);
            Assert.Equal(RoomOutcome.NotAssessed, a.Outcome);
            Assert.Equal(ZoneNotAssessedReason.OlderResult, a.Reason);
        }

        static CalculationJobInput With(CalculationJobInput input, string file, Vec3 at, Vec3 facing, MountingType mounting = MountingType.Ceiling, double? rotation = 90)
        {
            input.Sources.Add(JobInputBuilder.BuildSource(new LuminaireInstance { Position = at, FacingDirection = facing, ModelHandDeg = rotation },
                new LuminaireTypeMapping { Mounting = mounting, PhotometricFilePath = Path.Combine(AppContext.BaseDirectory, "Data", file) }, "Test : " + file));
            return input;
        }

        [Fact]
        public void Engine_LeavesOutTheStrongestLuminaireOfEachPoint()
        {
            CalculationZone z = Route(2, (0, 3), (6, 3));
            ZoneResult one = Run(Job(1, z)).ZoneResults[0];
            Assert.All(one.ValuesWithoutStrongest, v => Assert.Equal(0, v));
            Assert.Equal(one.Values.Length, one.DarkWithoutStrongest.Count);

            // A second one in the same place: exactly half is left.
            CalculationJobInput input = With(Job(0.8, z), "LC-TEST-A.ldt", new Vec3(3, 3, 5.8), new Vec3(0, 1, 0));
            ZoneResult two = Run(input).ZoneResults[0];
            for (int i = 0; i < two.Values.Length; i++) Assert.Equal(two.Values[i] / 2, two.ValuesWithoutStrongest[i], 9);
            Assert.Equal(two.Values.Min() / 2, two.MinWithoutStrongest, 9);
            Assert.Empty(two.DarkWithoutStrongest);
            Assert.Equal(2, two.Luminaires.Count);
        }

        [Fact]
        public void Engine_GlareIntensity_IsMeasuredFromTheVerticalOfTheRoom_WithoutTheFactor()
        {
            CalculationZone z = Route(2, (0, 3), (6, 3));
            ZoneLuminaire down = Assert.Single(Run(Job(0.5, z)).ZoneResults[0].Luminaires);
            Assert.Equal(2.8, down.HeightM, 6);
            Assert.Equal(15.9155, down.MaxIntensityCd, 0.001);                  // the cosine distribution at 60°

            // On a wall the same light aims at the horizon: its full 31.83 cd is inside the range
            ZoneLuminaire wall = Run(With(Job(0.5, z), "LC-TEST-A.ldt", new Vec3(3, 0.1, 5.4), new Vec3(0, 1, 0), MountingType.WallMounted)).ZoneResults[0].Luminaires[1];
            Assert.Equal(2.4, wall.HeightM, 6);
            Assert.Equal(31.8310, wall.MaxIntensityCd, 0.001);

            // The asymmetric one: 25.158 cd at C25 γ60, whichever way it is turned
            foreach (double turn in new[] { 0.0, 37, 90 })
                Assert.Equal(25.1581, Run(With(Job(0.5, z), "LC-TEST-B.ldt", new Vec3(2, 3, 5.8), new Vec3(0, 1, 0), rotation: turn)).ZoneResults[0].Luminaires[1].MaxIntensityCd, 0.001);
        }

        [Theory]
        [InlineData(ZoneKind.EscapeRoute, 1.0, 40, RoomOutcome.Pass)]
        [InlineData(ZoneKind.EscapeRoute, 0.997, 5, RoomOutcome.Fail)]
        [InlineData(ZoneKind.EscapeRoute, 1.0, 40.1, RoomOutcome.Fail)]
        [InlineData(ZoneKind.OpenArea, 0.5, 20, RoomOutcome.Pass)]
        [InlineData(ZoneKind.OpenArea, 0.49, 5, RoomOutcome.Fail)]
        [InlineData(ZoneKind.OpenArea, 0.5, 20.1, RoomOutcome.Fail)]
        [InlineData(ZoneKind.OpenArea, 0.0, 5, RoomOutcome.Fail)]
        public void Verdict_FollowsTheLimits(ZoneKind kind, double min, double max, RoomOutcome expected)
        {
            ZoneAssessment a = En1838.Assess(Result(kind, min, max, (min + max) / 2), 0.8);
            Assert.Equal(expected, a.Outcome);
            Assert.Equal(kind == ZoneKind.EscapeRoute ? "5.1.1" : "5.2.1", a.Minimum.Clause);
        }

        // 5.1.2 asks for the ratio along the centre line of a route, 5.2.2 over the whole open area
        [Theory]
        [InlineData(ZoneKind.EscapeRoute, 1.5, 60, RoomOutcome.Pass)]
        [InlineData(ZoneKind.EscapeRoute, 1.5, 60.1, RoomOutcome.Fail)]
        [InlineData(ZoneKind.OpenArea, 1.5, 60, RoomOutcome.Fail)]
        public void Verdict_RatioOfARouteIsAlongItsCentreLine(ZoneKind kind, double lineMin, double lineMax, RoomOutcome expected)
        {
            ZoneResult z = Result(kind, 1.0, lineMin, lineMax);
            z.CentreLineMin = lineMin;
            z.CentreLineMax = lineMax;
            ZoneAssessment a = En1838.Assess(z, 0.8);
            Assert.Equal(expected, a.Outcome);
            Assert.Equal(1.0, a.Minimum.Value);
        }

        [Fact]
        public void Verdict_NeedsAFactorValuesAndARule()
        {
            void Not(ZoneNotAssessedReason why, ZoneAssessment a)
            {
                Assert.Equal(RoomOutcome.NotAssessed, a.Outcome);
                Assert.Equal(why, a.Reason);
                Assert.Null(a.Minimum);
            }
            Not(ZoneNotAssessedReason.NoMaintenanceFactor, En1838.Assess(Result(ZoneKind.EscapeRoute, 5, 6), null));
            Not(ZoneNotAssessedReason.NoValues, En1838.Assess(Result(ZoneKind.EscapeRoute), 1));
            Not(ZoneNotAssessedReason.NoValues, En1838.Assess(Result(ZoneKind.EscapeRoute, 5, double.NaN), 1));
            Not(ZoneNotAssessedReason.NoRule, En1838.Assess(Result(ZoneKind.General, 5, 6), 1));
            Not(ZoneNotAssessedReason.NoTaskIlluminance, En1838.Assess(Result(ZoneKind.HighRiskTaskArea, 50, 60), 1));
        }

        [Fact]
        public void ShownNumbers_NeverLookBetterThanTheVerdict()
        {
            Assert.Equal("0.99", En1838.Lux(0.997));
            Assert.Equal("1.00", En1838.Lux(1.0));
            Assert.Equal("40.1 : 1", En1838.Ratio(40.02));
            Assert.Equal("40 : 1", En1838.Ratio(40));
            Assert.Equal("∞ : 1", En1838.Ratio(double.PositiveInfinity));
        }

        // ---- checklist, storage, report ---------------------------------------------------------------------------

        static List<PreflightItem> Checklist(double? factor, params CalculationZone[] zones) => RunPreflight.Check(new PreflightInput
        {
            Boundary = Room((0, 0), (6, 0), (6, 6), (0, 6)), WallLineStyleCount = 1, Zones = zones.ToList(), MaintenanceFactor = factor
        }).Where(i => i.FixPage == "Zones" || i.Title == "Escape routes and open areas").ToList();

        [Fact]
        public void Checklist_SaysWhatKeepsAZoneFromBeingJudged()
        {
            Assert.Empty(Checklist(null));
            Assert.True(Assert.Single(Checklist(0.8, Route(2, (0, 3), (6, 3)))).IsOk);
            Assert.Contains("maintenance factor", Assert.Single(Checklist(null, Route(2, (0, 3), (6, 3)))).Title);
            Assert.Contains("without a width", Assert.Single(Checklist(0.8, Route(0, (0, 3), (6, 3)))).Title);
            Assert.Contains("outside the boundary", Assert.Single(Checklist(0.8, Route(2, (0, 3), (9, 3)))).Title);
            Assert.Contains("without calculation points", Assert.Single(Checklist(0.8, Open((0, 0), (5, 0), (5, 0.9), (0, 0.9)))).Title);
            Assert.All(Checklist(null, Route(0, (0, 3), (6, 3))), i => Assert.True(i.IsWarning));
        }

        [Fact]
        public void MaintenanceFactor_IsPartOfTheFingerprint_AndCheckedOnLoad()
        {
            var a = new AnalysisArea();
            string without = AreaFingerprint.Compute(a);
            a.MaintenanceFactor = 0.8;
            string with = AreaFingerprint.Compute(a);
            Assert.NotEqual(without, with);
            Assert.Equal(0.8, a.DeepCopy().MaintenanceFactor);
            foreach (double bad in new[] { 0, -1, 1.5, double.NaN })
            {
                var p = new LightCalcsProject { Areas = { new AnalysisArea { MaintenanceFactor = bad } } };
                p.Normalise();
                Assert.Null(p.Areas[0].MaintenanceFactor);
            }
        }

        [Theory]
        [InlineData(ReportLanguage.English, "Pass", "Fail")]
        [InlineData(ReportLanguage.Estonian, "Vastab", "Ei vasta")]
        public void Report_ListsZonesWithTheirVerdict(ReportLanguage language, string pass, string fail)
        {
            CalculationZone good = Route(1, (2.5, 3), (3.5, 3)), bad = Route(2, (0, 3), (6, 3));
            good.Name = "Short";
            bad.Name = "Long";
            CalculationJobInput input = With(Job(0.25, good, bad), "LC-TEST-A.ldt", new Vec3(3, 3, 5.8), new Vec3(0, 1, 0));
            var req = new ReportRequest { Options = { Language = language }, Areas = { new ReportAreaData { AreaId = "a", AreaName = "A", Input = input, Output = Run(input) } } };
            ReportBuildResult r = ReportBuilder.Build(req);
            Assert.Equal(new[] { RoomOutcome.Pass, RoomOutcome.Fail }, r.Areas[0].Zones.Select(z => z.Outcome));
            var tables = r.Document.Blocks.OfType<TableBlock>().Where(t => t.Rows.Any(x => x.Cells[0] == "Short")).ToList();
            Assert.Equal(2, tables.Count);                                // summary and area
            Assert.Equal(new[] { pass, fail }, tables[0].Rows.Select(x => x.Cells.Last()));
            Assert.Contains(r.Document.Blocks.OfType<ParagraphBlock>(), p => p.Text.Contains(En1838.Edition) && p.Text.Contains("0.25"));
            PlanFigure fig = r.Document.Blocks.OfType<FigureBlock>().First().Figure;
            Assert.Equal(2, fig.Zones.Count);
            Assert.All(fig.Zones, z => Assert.True(z.MinAt.HasValue && z.Evaluated.Count == 1));
        }

        [Theory]
        [InlineData(ReportLanguage.English)]
        [InlineData(ReportLanguage.Estonian)]
        public void Report_NamesWhatFailsOnGlareAndOnASecondLuminaire(ReportLanguage language)
        {
            CalculationJobInput input = Job(1, Route(2, (0, 3), (6, 3)));
            input.Sources.Clear();
            With(input, "LC-TEST-A-6000.ldt", new Vec3(3, 3, 5.8), new Vec3(0, 1, 0));
            var t = new ReportText(language);
            ReportBuildResult r = ReportBuilder.Build(new ReportRequest
            {
                Options = { Language = language }, Areas = { new ReportAreaData { AreaId = "a", AreaName = "A", Input = input, Output = Run(input) } }
            });
            ZoneAssessment z = Assert.Single(r.Areas[0].Zones);
            Assert.True(z.Minimum.Passed && z.MaxToMin.Passed && !z.Glare.Passed && !z.SecondLuminaire.Passed);
            List<string> warnings = r.Document.Blocks.OfType<ParagraphBlock>().Where(p => p.Style == ParagraphStyle.Warning).Select(p => p.Text).ToList();
            Assert.Contains(warnings, w => w.Contains("955 cd") && w.Contains("900 cd") && w.Contains("2.80 m"));
            Assert.Contains(warnings, w => w.Contains("5.1.8") && w.Contains("8 m²"));
            FigureBlock plan = r.Document.Blocks.OfType<FigureBlock>().First();
            Assert.Equal(z.Zone.Values.Length, plan.Figure.Zones[0].Dark.Count);
            Assert.Single(plan.Figure.Zones[0].Glaring);
            Assert.Contains(t.ZonesCaptionDark, plan.Caption);
            Assert.Contains(t.ZonesCaptionGlare, plan.Caption);
            var row = new LightCalcs.UI.ViewModels.ZoneViewModel(input.Zones[0]) { Assessment = z };
            Assert.Contains("955 cd (at most 900 at 2.80 m, cl. 5.1.3). Over the limit: 1 luminaire,", row.VerdictDetail);
            Assert.Contains("can go dark", row.VerdictDetail);
        }

        // ---- high-risk task areas (5.3) ----------------------------------------------------------------------------

        static CalculationZone Risk(double? height, double? lx, params (double X, double Y)[] outline) =>
            new CalculationZone { Name = "Saw", Kind = ZoneKind.HighRiskTaskArea, TaskHeightM = height, TaskLx = lx, Outline = L(outline) };

        [Theory]
        [InlineData(100, 15, 150, RoomOutcome.Pass)]      // 10 % would be 10 lx, but never under 15
        [InlineData(100, 14.99, 100, RoomOutcome.Fail)]
        [InlineData(500, 50, 500, RoomOutcome.Pass)]
        [InlineData(500, 49.9, 400, RoomOutcome.Fail)]
        [InlineData(500, 50, 500.6, RoomOutcome.Fail)]    // max : min over 10
        public void Verdict_HighRiskAreaNeedsATenthOfItsTask(double task, double min, double max, RoomOutcome expected)
        {
            ZoneResult z = Result(ZoneKind.HighRiskTaskArea, min, max);
            z.TaskLx = task;
            ZoneAssessment a = En1838.Assess(z, 0.8);
            Assert.Equal(expected, a.Outcome);
            Assert.Equal(("5.3.2", "5.3.3", Math.Max(15, task / 10)), (a.Minimum.Clause, a.MaxToMin.Clause, a.Minimum.Limit));
            Assert.Null(a.SecondLuminaire);

            z.Luminaires.Add(new ZoneLuminaire { HeightM = 2.8, MaxIntensityCd = 1800 });
            a = En1838.Assess(z, 0.8);
            Assert.True(a.Glare.Passed && a.Glare.Limit == 1800 && a.Glare.Clause == "5.3.4");
            z.Luminaires[0].MaxIntensityCd = 1801;
            Assert.Equal(RoomOutcome.Fail, En1838.Assess(z, 0.8).Outcome);
        }

        [Fact]
        public void HighRiskArea_IsCalculatedWhole_AtTheHeightOfTheWork()
        {
            // Along the wall x = 0: the points keep off it
            List<RoomPolygon> room = Room((0, 0), (6, 0), (6, 6), (0, 6));
            ZonePointSet s = ZoneGeometry.Points(Risk(0.8, 500, (0, 1), (2, 1), (2, 2), (0, 2)), room);
            Assert.Equal(new List<Vec2>(s.Points.Select(p => new Vec2(p.Position.X, p.Position.Y))), TaskAreaGeometry.Cells(L((0, 1), (2, 1), (2, 2), (0, 2))));
            Assert.All(s.Points, p => Assert.Equal(3.8, p.Position.Z, 9));
            Assert.InRange(s.Points.Min(p => p.Position.X), 0.05, 0.125);
            Assert.InRange(s.Points.Max(p => p.Position.Y), 1.875, 1.95);
            Assert.Equal(0, s.OutsideCount);
            Assert.All(ZoneGeometry.Points(Risk(0, 500, (1, 1), (2, 1), (2, 2)), room).Points, p => Assert.Equal(3.0, p.Position.Z, 9));
            Assert.Empty(ZoneGeometry.Points(Risk(null, 500, (1, 1), (2, 1), (2, 2)), room).Points);

            ZoneResult r = Run(Job(0.5, Risk(0.8, 500, (2.5, 2.5), (3.5, 2.5), (3.5, 3.5), (2.5, 3.5)))).ZoneResults.Single();
            Assert.Equal(0.5 * 31.831 / 4, r.Summary.Max, 0.02);
            Assert.Equal((0.8, 500.0), (r.HeightM, r.TaskLx!.Value));
            Assert.Equal(2.8, r.Luminaires.Single().HeightM, 6);                  // above the floor, not above the work
        }

        [Fact]
        public void HighRiskArea_AsksForItsHeightAndLux()
        {
            (double, double)[] at = { (1, 1), (2, 1), (2, 2), (1, 2) };
            Assert.Equal(2, Checklist(0.8, Risk(null, null, at)).Count);
            Assert.Contains("the task's lux", Assert.Single(Checklist(0.8, Risk(0.8, null, at))).Title);
            Assert.True(Assert.Single(Checklist(0.8, Risk(0, 300, at))).IsOk);

            var row = new LightCalcs.UI.ViewModels.ZoneViewModel(Risk(null, null, at));
            Assert.Null(row.ZoneHeight);
            row.ZoneHeight = 0;
            row.TaskLux = 300;
            row.TaskLux = -5;                                                     // no lux value: keeps the last
            Assert.Equal((0.0, 300.0), (row.GetZone().TaskHeightM!.Value, row.GetZone().TaskLx!.Value));

            var a = new AnalysisArea { Zones = { row.GetZone() } };
            string before = AreaFingerprint.Compute(a);
            a.Zones[0].TaskLx = 500;
            string after = AreaFingerprint.Compute(a);
            Assert.NotEqual(before, after);
            a.Zones[0].TaskHeightM = 1;
            Assert.NotEqual(after, AreaFingerprint.Compute(a));
            Assert.Equal((1.0, 500.0), (a.DeepCopy().Zones[0].TaskHeightM!.Value, a.DeepCopy().Zones[0].TaskLx!.Value));
        }

        // ---- places and equipment (4.2) ----------------------------------------------------------------------------

        static CalculationZone Place(double x, double y) => new CalculationZone { Name = "Exit", Kind = ZoneKind.Place, CentreLine = L((x, y)) };

        static CalculationZone Equipment(double height, double x, double y, double dx, double dy) =>
            new CalculationZone { Name = "Call point", Kind = ZoneKind.Equipment, HeightM = height, CentreLine = L((x, y), (x + dx, y + dy)) };

        [Fact]
        public void Equipment_IsCalculatedOnItsVerticalSurface_InTheDirectionItFaces()
        {
            // Light at (3, 3), 2.8 m above the floor; equipment 1 m away at 1.5 m: E = 31.831 x 1.3 x 1 / (1 + 1.69)^2
            ZoneResult Of(CalculationZone z, params ComputeWall[] walls)
            {
                CalculationJobInput input = Job(1, z);
                input.Walls.AddRange(walls);
                return Run(input).ZoneResults.Single();
            }
            ComputeWall wall = new ComputeWall { Start = new Vec2(0, 4), End = new Vec2(6, 4), BaseElevationM = 3, HalfThicknessM = 0.05 };
            Assert.Equal(5.7187, Of(Equipment(1.5, 3, 4, 0, -1)).Summary.Min, 0.01);
            Assert.Equal(0, Of(Equipment(1.5, 3, 4, 0, 1)).Summary.Min);              // faces away
            Assert.Equal(5.7187, Of(Equipment(1.5, 3, 4, 0, -0.2), wall).Summary.Min, 0.02);    // on the wall's line
            Assert.Equal(5.7187, Of(Equipment(1.5, 3, 4.04, 0, -0.2), wall).Summary.Min, 0.05); // drawn just behind it
            Assert.Equal(0, Of(Equipment(1.5, 3, 4.5, 0, -1), wall).Summary.Min);     // in the next room
            Assert.Equal(2.8, Of(Equipment(1.5, 3, 4, 0, -1)).Luminaires.Single().HeightM, 6);  // above the floor, not above the point
        }

        [Fact]
        public void Equipment_FacesSquarelyAwayFromItsWall()
        {
            var walls = new[] { new WallSegment2D { Start = new Vec2(0, 4), End = new Vec2(6, 4) }, new WallSegment2D { Start = new Vec2(6, 4), End = new Vec2(6, 0) } };
            Vec2 To(double x, double y, double fx, double fy) => ZoneGeometry.SquareToWall(new Vec2(x, y), new Vec2(fx, fy), walls) - new Vec2(x, y);
            void Near(Vec2 want, Vec2 got) => Assert.True(Vec2.Distance(want, got) < 1e-6, $"{got.X}, {got.Y}");
            Near(new Vec2(0, -Math.Sqrt(0.2504)), To(3, 4, 3.02, 3.5));              // 2.3 degrees off, same length
            Near(new Vec2(0, Math.Sqrt(0.2504)), To(3, 4, 3.02, 4.5));               // the other side of the wall
            Near(new Vec2(-0.5, 0), To(5.95, 3.95, 5.45, 3.95));                     // in the corner: the wall it faces away from
            Near(new Vec2(0, -Math.Sqrt(0.5)), To(3, 4, 3.5, 3.5));                  // 45 degrees off, turned by a snap
            Near(new Vec2(0.5, 0), To(3, 4, 3.5, 4));                                // along the wall: no side chosen
            Near(new Vec2(0.02, -0.5), To(3, 3, 3.02, 2.5));                         // no wall near
        }

        [Fact]
        public void Places_AreMarkedInThePlanBeforeTheyAreCalculated()
        {
            FigureZone f = PlanFigureBuilder.Zones(new[] { Place(3, 5) }, new List<ZoneAssessment>()).Single();
            Assert.Equal(new Vec2(3, 5), f.MinAt);
            Assert.Equal("Exit", f.Label);
        }

        [Theory]
        [InlineData(5.0, RoomOutcome.Pass)]
        [InlineData(4.99, RoomOutcome.Fail)]
        public void Verdict_EquipmentNeedsFiveLux(double lux, RoomOutcome expected)
        {
            ZoneAssessment a = En1838.Assess(Result(ZoneKind.Equipment, lux), 1);
            Assert.Equal(expected, a.Outcome);
            Assert.Equal("4.2", a.Minimum.Clause);
            Assert.Null(a.Glare);
            Assert.Null(a.SecondLuminaire);
        }

        // Raul's decision, 2026-12-22: both a luminaire within 2 m and the 1 lx of a route
        [Theory]
        [InlineData(1.0, 2.0, RoomOutcome.Pass)]
        [InlineData(1.0, 2.001, RoomOutcome.Fail)]
        [InlineData(0.99, 1.0, RoomOutcome.Fail)]
        public void Verdict_PlaceNeedsANearLuminaireAndOneLux(double lux, double metres, RoomOutcome expected)
        {
            ZoneResult z = Result(ZoneKind.Place, lux);
            z.Nearest = new ZoneLuminaire();
            z.NearestM = metres;
            Assert.Equal(expected, En1838.Assess(z, 1).Outcome);
        }

        [Fact]
        public void Place_FindsTheNearestLuminaireThatLightsIt()
        {
            // The nearer luminaire is behind a wall
            CalculationJobInput input = With(Job(1, Place(3, 5)), "LC-TEST-A.ldt", new Vec3(3, 5.5, 5.8), new Vec3(0, 1, 0));
            input.Walls.Add(new ComputeWall { Start = new Vec2(0, 5.2), End = new Vec2(6, 5.2), BaseElevationM = 3, HalfThicknessM = 0.05 });
            Assert.Equal(2.0, Run(input).ZoneResults[0].NearestM, 6);
            input.Sources.RemoveAt(0);
            ZoneAssessment dark = En1838.Assess(Run(input)).Single();
            Assert.Equal(RoomOutcome.Fail, dark.Outcome);
            Assert.Null(dark.Zone.Nearest);
            Assert.Contains("No luminaire lights it", new LightCalcs.UI.ViewModels.ZoneViewModel(input.Zones[0]) { Assessment = dark }.VerdictDetail);
        }

        [Fact]
        public void Equipment_WithoutAHeight_HasNoPoint_AndTheChecklistSaysSo()
        {
            Assert.Empty(ZoneGeometry.Points(Equipment(0, 3, 4, 0, -1), null!).Points);
            Assert.Contains("without a height", Assert.Single(Checklist(0.8, Equipment(0, 3, 4, 0, -1))).Title);
            Assert.True(Assert.Single(Checklist(0.8, Equipment(1.5, 3, 4, 0, -1), Place(1, 1))).IsOk);
            Assert.Contains("outside the boundary", Assert.Single(Checklist(0.8, Place(9, 1))).Title);
        }

        [Fact]
        public void ZoneHeight_IsPartOfTheFingerprint_AndAnEdit()
        {
            var area = new AnalysisArea { Zones = { Equipment(1.5, 3, 4, 0, -1) } };
            string before = AreaFingerprint.Compute(area);
            var row = new LightCalcs.UI.ViewModels.ZoneViewModel(area.Zones[0]);
            var changed = new List<string>();
            row.PropertyChanged += (s, e) => changed.Add(e.PropertyName);
            row.ZoneHeight = 1.2;
            Assert.NotEqual(before, AreaFingerprint.Compute(area));
            Assert.Contains(changed, LightCalcs.UI.ViewModels.ZoneViewModel.IsEdit);
        }

        [Theory]
        [InlineData(ReportLanguage.English)]
        [InlineData(ReportLanguage.Estonian)]
        public void Report_ListsPlacesAndEquipmentInTheirOwnTable(ReportLanguage language)
        {
            CalculationJobInput input = Job(1, Equipment(1.5, 3, 4, 0, -1), Place(3, 0.5));
            var t = new ReportText(language);
            ReportDocument doc = ReportBuilder.Build(new ReportRequest
            {
                Options = { Language = language }, Areas = { new ReportAreaData { AreaId = "a", AreaName = "A", Input = input, Output = Run(input) } }
            }).Document;
            TableBlock table = doc.Blocks.OfType<TableBlock>().First(x => x.Rows.Any(r => r.Cells[0] == "Exit"));
            Assert.Equal(new[] { t.Pass, t.Fail }, table.Rows.Select(r => r.Cells.Last()));
            Assert.Equal("2.50", table.Rows[1].Cells[5]);
            Assert.DoesNotContain(doc.Blocks.OfType<ParagraphBlock>(), p => t.ZoneMethodParagraphs.Contains(p.Text));   // no routes here
            Assert.Contains(doc.Blocks.OfType<ParagraphBlock>(), p => p.Text == t.PlaceMethod);
        }

        // A verdict is refreshed after every save: if it counted as an edit, saving would never end
        [Fact]
        public void ZoneRow_VerdictIsNotAnEdit()
        {
            var row = new LightCalcs.UI.ViewModels.ZoneViewModel(Route(2, (0, 1), (6, 1)));
            var changed = new List<string>();
            row.PropertyChanged += (s, e) => changed.Add(e.PropertyName);
            ZoneAssessment verdict = En1838.Assess(Result(ZoneKind.EscapeRoute, 2, 3), 1);
            row.Assessment = verdict;
            Assert.NotEmpty(changed);
            Assert.DoesNotContain(changed, LightCalcs.UI.ViewModels.ZoneViewModel.IsEdit);
            changed.Clear();
            row.Assessment = verdict;
            Assert.Empty(changed);
            row.RouteWidth = 1.5;
            row.ZoneName = "North";
            Assert.Equal(2, changed.Count(LightCalcs.UI.ViewModels.ZoneViewModel.IsEdit));
        }

        [Fact]
        public void Report_OutdatedArea_GivesNoVerdict()
        {
            CalculationJobInput input = Job(1, Route(2, (0, 1), (6, 1)));
            AreaAnalysis a = ReportBuilder.Build(new ReportRequest
            {
                Areas = { new ReportAreaData { AreaId = "a", AreaName = "A", Input = input, Output = Run(input), Status = AreaResultStatus.Outdated } }
            }).Areas.Single();
            Assert.All(a.Zones, z => { Assert.Equal(RoomOutcome.NotAssessed, z.Outcome); Assert.Equal(ZoneNotAssessedReason.Outdated, z.Reason); });
            Assert.NotEmpty(a.Zones);
        }

        [Fact]
        public void Report_WithoutAFactor_SaysWhyZonesAreNotJudged()
        {
            CalculationJobInput input = Job(null, Route(2, (0, 3), (6, 3)));
            var t = new ReportText(ReportLanguage.English);
            ReportDocument doc = ReportBuilder.Build(new ReportRequest
            {
                Areas = { new ReportAreaData { AreaId = "a", AreaName = "A", Input = input, Output = Run(input) } }
            }).Document;
            Assert.Contains(doc.Blocks.OfType<ParagraphBlock>(), p => p.Style == ParagraphStyle.Warning && p.Text == t.NoFactorReason);
            Assert.Contains(doc.Blocks.OfType<ParagraphBlock>(), p => p.Text == t.MethodWithoutFactor);
        }
    }
}
