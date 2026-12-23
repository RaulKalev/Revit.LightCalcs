using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Photometry;
using LightCalcs.Report;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>The room-by-room report: UGR table, luminaire articles, arrangement, working plane and the report's pages.</summary>
    public class RoomReportTests
    {
        static string DataFile(string name)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "LightCalcs.Tests", "Data", name))) dir = Path.GetDirectoryName(dir);
            return Path.Combine(dir, "LightCalcs.Tests", "Data", name);
        }

        static GlareTable Table(string file) => GlareTable.For(PhotometryLibrary.Load(DataFile(file)));

        // ---- UGR table ----

        [Fact]
        public void GlareTable_OfASymmetricLuminaire_IsTheSameBothWays()
        {
            GlareTable g = Table("LC-TEST-C.ies");
            foreach (var (x, y) in GlareTable.Rooms)
                Assert.Equal(g.Ugr(x, y, 0.7, 0.5, 0.2, true), g.Ugr(x, y, 0.7, 0.5, 0.2, false), 3);
        }

        [Fact]
        public void GlareTable_BrighterSurfacesGlareLess_AndDeeperRoomsMore()
        {
            GlareTable g = Table("LC-TEST-C.ies");
            Assert.True(g.Ugr(4, 8, 0.7, 0.5, 0.2, true) < g.Ugr(4, 8, 0.7, 0.3, 0.2, true));
            Assert.True(g.Ugr(4, 8, 0.7, 0.5, 0.2, true) < g.Ugr(4, 8, 0.3, 0.3, 0.2, true));
            Assert.True(g.Ugr(4, 4, 0.7, 0.5, 0.2, true) < g.Ugr(4, 8, 0.7, 0.5, 0.2, true));
            Assert.True(double.IsNaN(g.Ugr(4, 8, 0, 0, 0, true)));
        }

        [Fact]
        public void GlareTable_IsMeasuredOncePerFile() => Assert.Same(Table("LC-TEST-C.ies"), Table("LC-TEST-C.ies"));

        // ---- Arrangement and working plane ----

        [Fact]
        public void Arrangement_FindsARegularGrid_AndNothingElse()
        {
            var grid = new List<Vec2>();
            foreach (double x in new[] { 1.0, 3.5, 6.0 }) foreach (double y in new[] { 1.0, 3.0 }) grid.Add(new Vec2(x, y));
            LuminaireArrangement a = LuminaireArrangement.Of(grid);
            Assert.Equal((3, 2), (a.CountX, a.CountY));
            Assert.Equal(2.5, a.SpacingX.Value, 6);
            Assert.Equal(2.0, a.SpacingY.Value, 6);

            Assert.Null(LuminaireArrangement.Of(grid.Take(5).ToList()));
            Assert.Null(LuminaireArrangement.Of(new List<Vec2> { new Vec2(0, 0), new Vec2(1, 0), new Vec2(3, 0) }));
            Assert.Null(LuminaireArrangement.Of(new List<Vec2> { new Vec2(0, 0) }));
        }

        static RoomPolygon L() => new RoomPolygon
        {
            Name = "L",
            Vertices = new List<Vec2> { new Vec2(0, 0), new Vec2(8, 0), new Vec2(8, 2), new Vec2(2, 2), new Vec2(2, 6), new Vec2(0, 6) }
        };

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void WorkingPlane_LeavesOutTheWallZone(bool clockwise)
        {
            RoomPolygon room = L();
            if (clockwise) room.Vertices.Reverse();
            // 24 m² less half a metre along every wall: 7 × 1 + 1 × 4
            Assert.Equal(11, WorkingPlane.AreaM2(room, 0.5), 6);
            Assert.Equal(24, WorkingPlane.AreaM2(room, 0), 6);
            // A zone that leaves nothing is no working plane
            Assert.True(double.IsNaN(WorkingPlane.AreaM2(room, 1.5)));
        }

        [Fact]
        public void WorkingPlane_MiddleLiesInsideTheRoomAndClearOfLuminaires()
        {
            var lights = new List<Vec2> { new Vec2(1, 1) };
            Vec2 p = WorkingPlane.Middle(L(), lights);
            Assert.True(L().ContainsPoint(p));
            Assert.True(Vec2.Distance(p, lights[0]) > 0.7);
        }

        // ---- The report ----

        static ReportRequest Request()
        {
            var rooms = new List<RoomPolygon> { Room("Office", 0), Room("Store", 6) };
            var input = new CalculationJobInput
            {
                AreaId = "1", Rooms = rooms, Mode = CalculationMode.Normal,
                Normal = new NormalLighting { RequiredAverageLx = 100, HighestUgr = 19, UtilisationProfile = "Desk work" },
                Settings = new AnalysisSettings { ReceiverHeightM = 0.8, BoundaryOffsetM = 0.5 },
                Sources = new List<ComputeSource> { Source(1.5), Source(4.5) }
            };
            var results = new List<ReceiverResult>();
            for (int x = 0; x < 12; x++)
                for (int y = 0; y < 4; y++)
                    results.Add(TestResults.Point(new Vec3(x + 0.5, y + 0.5, 0.8), x < 6 ? 150 : 20, index: results.Count, room: x < 6 ? 0 : 1));
            input.Receivers = results.Select((r, i) => new ReceiverPoint(r.Position, i) { RoomIndex = r.RoomIndex }).ToList();
            return new ReportRequest
            {
                Project = new ProjectInfo { ProjectName = "Test", Author = "A", Description = "About it" },
                Options = new ReportOptions
                {
                    TableModes = new List<ResultQuantity> { ResultQuantity.SyntheticTest }, PlanModes = new List<ResultQuantity> { ResultQuantity.SyntheticTest },
                    ValueChartModes = new List<ResultQuantity> { ResultQuantity.SyntheticTest }
                },
                Areas = new List<ReportAreaData> { new ReportAreaData { AreaId = "1", AreaName = "Area", LevelName = "Ground", Input = input, Output = TestResults.Output(results, rooms) } }
            };
        }

        static RoomPolygon Room(string name, double x) => new RoomPolygon
        {
            Name = name, Vertices = new List<Vec2> { new Vec2(x, 0), new Vec2(x + 6, 0), new Vec2(x + 6, 4), new Vec2(x, 4) }
        };

        static ComputeSource Source(double x) => new ComputeSource
        {
            Position = new Vec3(x, 2, 3), FacingDirection = new Vec3(0, 0, -1), TypeName = "Panel",
            Mapping = new LuminaireTypeMapping { TypeKey = "Panel", PhotometricFilePath = DataFile("LC-TEST-C.ies") }
        };

        static List<string> Headings(ReportRequest req, int level) =>
            ReportBuilder.Build(req).Document.Blocks.OfType<HeadingBlock>().Where(h => h.Level == level).Select(h => h.Text).ToList();

        [Fact]
        public void RoomByRoom_IsTheDefault_AndEveryRoomHasItsPages()
        {
            ReportRequest req = Request();
            Assert.Equal(ReportLayout.RoomByRoom, req.Options.Layout);
            Assert.Equal(new[] { "Contacts", "Description", "Summary", "Luminaire list", "Product data sheets", "Storey: Ground", "Criteria", "Calculation method", "Glossary" },
                Headings(req, 1).ToArray());
            List<string> pages = Headings(req, 3);
            Assert.Equal(2, pages.Count(h => h == "Summary"));
            Assert.Equal(1, pages.Count(h => h == "Luminaire layout plan"));       // the store has no luminaire
            Assert.Equal(2, pages.Count(h => h == "Calculation objects"));
        }

        [Fact]
        public void RoomByRoom_ARoomMayFollowOnAPageWithLittleOnIt()
        {
            List<HeadingBlock> all = ReportBuilder.Build(Request()).Document.Blocks.OfType<HeadingBlock>().ToList();
            Assert.All(all.Where(h => h.Overline.Length > 0), h => Assert.True(h.PageBreakBefore && h.FollowsBelow > 0));
            Assert.Equal(0, all.Single(h => h.Text == "Product data sheets").FollowsBelow);
        }

        [Fact]
        public void RoomByRoom_LeavesOutWhatIsUnticked()
        {
            ReportRequest req = Request();
            ReportOptions o = req.Options;
            o.IncludeContacts = o.IncludeDescription = o.IncludeLuminaireList = o.IncludeDataSheets = o.IncludeGlossary = false;
            o.IncludeRoomSummary = o.IncludeRoomLayoutPlan = o.IncludeFalseColours = o.IncludeValueCharts = false;
            Assert.Equal(new[] { "Summary", "Storey: Ground", "Criteria", "Calculation method" }, Headings(req, 1).ToArray());
            Assert.Equal(2, Headings(req, 3).Count(h => h == "Calculation objects"));
            Assert.DoesNotContain("Luminaire layout plan", Headings(req, 3));
        }

        [Fact]
        public void RoomByRoom_StoreysHaveTheirOwnLuminaireList_OnlyWhenThereAreSeveral()
        {
            ReportRequest req = Request();
            Assert.DoesNotContain("Luminaire list", Headings(req, 2));
            CalculationJobInput input = req.Areas[0].Input;
            // Two luminaires are not enough for a list of the storey: it needs several rooms
            req.Areas.Add(new ReportAreaData { AreaId = "2", AreaName = "Area 2", LevelName = "First", Input = input, Output = req.Areas[0].Output });
            Assert.Equal(2, Headings(req, 2).Count(h => h == "Luminaire list"));
        }

        [Fact]
        public void RoomByRoom_ARoomsLuminaireListEndsWithItsTotal()
        {
            TableBlock list = ReportBuilder.Build(Request()).Document.Blocks.OfType<TableBlock>().Single(t => t.Rows.Any(r => r.Cells.Contains("Total")));
            TableRow total = list.Rows.Last();
            Assert.Equal("2", total.Cells[0]);
            Assert.All(list.Rows, r => Assert.Equal(list.Columns.Count, r.Cells.Length));
        }

        [Fact]
        public void RoomByRoom_TheIndexIsOnTheLayoutPlan_OrOnAPlanOfItsOwn()
        {
            List<string> Tags(ReportRequest r) => ReportBuilder.Build(r).Document.Blocks.OfType<FigureBlock>().SelectMany(f => f.Figure.Tags).Select(t => t.Text).ToList();
            ReportRequest req = Request();
            Assert.Equal(2, Tags(req).Count);        // the store without a luminaire has no layout plan
            req.Options.IncludeRoomLayoutPlan = false;
            Assert.Equal(2, Tags(req).Count);
        }

        // ---- What light files say ----

        [Theory]
        [InlineData("Null", "")]
        [InlineData(" n/a ", "")]
        [InlineData("luminaire number", "")]
        [InlineData("G94712846", "G94712846")]
        public void Article_FillersAreNoValues(string written, string shown) => Assert.Equal(shown, LuminaireArticle.Given(written));

        [Theory]
        [InlineData("3000", "80", "3000 K", "80")]
        [InlineData("3000", "0", "3000 K", "")]
        [InlineData("840", "0", "4000 K", "≥ 80")]
        [InlineData("930", "95", "3000 K", "95")]
        [InlineData("0", "", "", "")]
        [InlineData("80", "", "", "")]
        [InlineData("2700-6500K", "90", "2700-6500K", "90")]
        public void Article_ReadsTheLampsColourCode(string temperature, string rendering, string kelvin, string ra) =>
            Assert.Equal((kelvin, ra), LuminaireArticle.ColourOf(temperature, rendering));

        [Fact]
        public void RoomByRoom_MissingPowerIsSaidAndNotGuessed()
        {
            ReportDocument doc = ReportBuilder.Build(Request()).Document;
            Assert.Single(doc.Blocks.OfType<ParagraphBlock>(), p => p.Text.Contains("gives no power"));
            Assert.DoesNotContain(doc.Blocks.OfType<TableBlock>().SelectMany(t => t.Rows).SelectMany(r => r.Cells), c => c.Contains("W/m²"));
        }

        [Fact]
        public void ProjectInfo_CloneHasItsOwnPictures()
        {
            var a = new ProjectInfo { Images = new List<ReportImage> { new ReportImage { Path = "a.png", Caption = "A" } } };
            ProjectInfo b = a.Clone();
            b.Images[0].Caption = "B";
            b.Images.Add(new ReportImage());
            Assert.Single(a.Images);
            Assert.Equal("A", a.Images[0].Caption);
        }

        [Fact]
        public void Normalise_DropsEmptyPicturesAndImpossibleHours()
        {
            var project = new LightCalcsProject { Areas = new List<AnalysisArea> { new AnalysisArea() } };
            project.ProjectInfo = new ProjectInfo { Images = new List<ReportImage> { null, new ReportImage { Path = " " }, new ReportImage { Path = "a.png" } } };
            project.ReportOptions = new ReportOptions { AnnualOperatingHours = 9000 };
            project.Normalise();
            Assert.Equal("a.png", Assert.Single(project.ProjectInfo.Images).Path);
            Assert.Null(project.ReportOptions.AnnualOperatingHours);
        }
    }
}
