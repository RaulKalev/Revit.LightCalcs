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
            Refused((i, o) => o.ZoneResults[0].ZoneId = "other");
            Refused((i, o) => o.ZoneResults.Add(o.ZoneResults[0]));
            Refused((i, o) => o.ZoneResults.Add(null!));
        }

        // ---- verdict ---------------------------------------------------------------------------------------------

        static ZoneResult Result(ZoneKind kind, params double[] values) => new ZoneResult
        {
            Kind = kind, Values = values, Summary = FieldSummary.Of(ResultQuantity.Illuminance, values), MissingCount = values.Count(double.IsNaN)
        };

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
            Not(ZoneNotAssessedReason.NoRule, En1838.Assess(Result(ZoneKind.HighRiskTaskArea, 5, 6), 1));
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
            CalculationJobInput input = Job(0.5, good, bad);
            var req = new ReportRequest { Options = { Language = language }, Areas = { new ReportAreaData { AreaId = "a", AreaName = "A", Input = input, Output = Run(input) } } };
            ReportBuildResult r = ReportBuilder.Build(req);
            Assert.Equal(new[] { RoomOutcome.Pass, RoomOutcome.Fail }, r.Areas[0].Zones.Select(z => z.Outcome));
            var tables = r.Document.Blocks.OfType<TableBlock>().Where(t => t.Rows.Any(x => x.Cells[0] == "Short")).ToList();
            Assert.Equal(2, tables.Count);                                // summary and area
            Assert.Equal(new[] { pass, fail }, tables[0].Rows.Select(x => x.Cells.Last()));
            Assert.Contains(r.Document.Blocks.OfType<ParagraphBlock>(), p => p.Text.Contains(En1838.Edition) && p.Text.Contains("0.5"));
            PlanFigure fig = r.Document.Blocks.OfType<FigureBlock>().First().Figure;
            Assert.Equal(2, fig.Zones.Count);
            Assert.All(fig.Zones, z => Assert.True(z.MinAt.HasValue && z.Evaluated.Count == 1));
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
