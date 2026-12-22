using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Report;
using Xunit;

namespace LightCalcs.Tests
{
    public class ReportBuilderTests
    {
        const ResultQuantity Test = ResultQuantity.SyntheticTest;

        static RoomPolygon Box(string name, double x0, double x1) => new RoomPolygon
        {
            Name = name,
            Vertices = new List<Vec2> { new Vec2(x0, 0), new Vec2(x1, 0), new Vec2(x1, 4), new Vec2(x0, 4) }
        };

        /// <summary>
        /// Two 4×4 m rooms with a 1 m grid and made-up (synthetic) values; room A has an element and values
        /// <paramref name="baseA"/> … baseA + 3, room B has none and a flat 20.
        /// </summary>
        static ReportAreaData Area(string id, double baseA = 75)
        {
            var rooms = new List<RoomPolygon> { Box("Boundary – A", 0, 4), Box("Boundary – B", 4, 8) };
            var results = new List<ReceiverResult>();
            var receivers = new List<ReceiverPoint>();
            int n = 0;
            for (int x = 0; x < 8; x++)
                for (int y = 0; y < 4; y++)
                {
                    int room = x < 4 ? 0 : 1;
                    double v = room == 0 ? baseA + (x + y) * 0.5 : 20;
                    results.Add(TestResults.Point(new Vec3(x + 0.5, y + 0.5, 0), v, index: n, room: room));
                    receivers.Add(new ReceiverPoint(new Vec3(x + 0.5, y + 0.5, 0), n) { RoomIndex = room });
                    n++;
                }
            var input = new CalculationJobInput
            {
                AreaId = id, Rooms = rooms, Receivers = receivers,
                Sources = new List<ComputeSource> { new ComputeSource { Position = new Vec3(2, 2, 3), FacingDirection = new Vec3(0, 0, -1), Mapping = new LuminaireTypeMapping() } }
            };
            return new ReportAreaData
            {
                AreaId = id, AreaName = "Area " + id, Input = input,
                Output = TestResults.Output(results, rooms)
            };
        }

        static ReportRequest Request(params ReportAreaData[] areas) => new ReportRequest
        {
            Areas = areas.ToList(),
            Options = new ReportOptions
            {
                Layout = ReportLayout.ByArea,
                TableModes = new List<ResultQuantity> { Test },
                PlanModes = new List<ResultQuantity> { Test },
                ValueChartModes = new List<ResultQuantity> { Test }
            },
            Criteria = new ReportCriteria
            {
                Quantity = Test,
                CheckMinimum = true, MinimumValue = 70,
                CheckAverage = true, AverageMin = 72,
                CheckMaxToMin = true, MaxToMinLimit = 1.2
            }
        };

        [Fact]
        public void DefaultCriteria_AreOff_WithoutRequirementValues()
        {
            var c = new ReportCriteria();
            Assert.False(c.AnyChecked);
            Assert.Equal(ResultQuantity.Illuminance, c.Quantity);
            Assert.Equal(0, c.MinimumValue);
            Assert.Equal(0, c.AverageMin);
            Assert.Equal(0, c.MaxToMinLimit);
            Assert.Equal(1.0, c.PointCoverage);
            Assert.True(c.SkipRoomsWithoutLuminaires);

            // Nothing checked: every room is listed as not assessed, and the criteria page says so
            var req = Request(Area("1"));
            req.Criteria = new ReportCriteria { Quantity = Test };
            var a = ReportBuilder.Analyse(req).Single();
            Assert.All(a.Assessments, x => Assert.Equal(RoomOutcome.NotAssessed, x.Outcome));
            var doc = ReportBuilder.Build(req).Document;
            int at = doc.Blocks.FindIndex(b => b is HeadingBlock h && h.Text == "Criteria");
            var table = doc.Blocks.Skip(at).OfType<TableBlock>().First();
            Assert.Equal("No criteria", table.Rows.Single().Cells[0]);
            Assert.Contains(doc.Blocks.OfType<ParagraphBlock>(), p => p.Text.Contains("not the requirements of a standard"));
        }

        [Fact]
        public void Criteria_PassFailAndNotAssessed()
        {
            var a = ReportBuilder.Analyse(Request(Area("1"))).Single();
            Assert.Equal(2, a.Rooms.Count);
            // Room A: 75..78 (min ≥ 70, mean 76.5 ≥ 72, 78/75 ≤ 1.2) → pass; room B has no element → not assessed
            Assert.Equal(RoomOutcome.Pass, a.Assessments[0].Outcome);
            Assert.Equal(new[] { "Minimum at the points", "Room average", "Max : min ratio" }, a.Assessments[0].Results.Select(r => r.Name));
            Assert.Equal("≥ 70.0 test units", a.Assessments[0].Results[0].Target);
            Assert.Equal("75.0 test units", a.Assessments[0].Results[0].Value);
            Assert.Equal("1 : 1", a.Assessments[0].Results[2].Value);
            Assert.Equal(RoomOutcome.NotAssessed, a.Assessments[1].Outcome);

            var low = ReportBuilder.Analyse(Request(Area("1", baseA: 60))).Single();
            Assert.Equal(RoomOutcome.Fail, low.Assessments[0].Outcome);
            Assert.False(low.Assessments[0].Results.Single(r => r.Name == "Minimum at the points").Passed);
            Assert.True(low.Assessments[0].Results.Single(r => r.Name == "Max : min ratio").Passed);    // 63 : 60
        }

        [Fact]
        public void Criteria_MaxToMinAndZeroMinimum()
        {
            Assert.Equal("12.5 : 1", CriteriaEvaluator.RatioText(12.5));
            Assert.Equal("∞ : 1", CriteriaEvaluator.RatioText(double.PositiveInfinity));
            var req = Request(Area("1", baseA: 0));     // A: 0..3 → max : min infinite
            req.Criteria.CheckMinimum = false; req.Criteria.CheckAverage = false;
            req.Criteria.MaxToMinLimit = 40;
            var r = ReportBuilder.Analyse(req).Single().Assessments[0];
            Assert.Equal(RoomOutcome.Fail, r.Outcome);
            Assert.Equal("∞ : 1", r.Results.Single().Value);
        }

        [Fact]
        public void Criteria_OnAQuantityTheJobLacks_AreNotAssessed()
        {
            var req = Request(Area("1"));
            req.Criteria.Quantity = ResultQuantity.Illuminance;
            Assert.All(ReportBuilder.Analyse(req).Single().Assessments, a => Assert.Equal(RoomOutcome.NotAssessed, a.Outcome));
        }

        [Fact]
        public void Criteria_CoverageIgnoresTheWorstPoints()
        {
            var req = Request(Area("1", baseA: 69.5));    // one point at 69.5, the rest 70 and up
            req.Criteria.CheckMaxToMin = false; req.Criteria.CheckAverage = false;
            Assert.Equal(RoomOutcome.Fail, ReportBuilder.Analyse(req).Single().Assessments[0].Outcome);
            req.Criteria.PointCoverage = 0.7;            // the worst 30 % left out
            Assert.Equal(RoomOutcome.Pass, ReportBuilder.Analyse(req).Single().Assessments[0].Outcome);
            req.Criteria.SkipRoomsWithoutLuminaires = false;
            Assert.Equal(RoomOutcome.Fail, ReportBuilder.Analyse(req).Single().Assessments[1].Outcome);
        }

        [Fact]
        public void Options_SelectAreasAndExcludeRooms()
        {
            var req = Request(Area("1"), Area("2"), new ReportAreaData { AreaId = "3", AreaName = "Not calculated" });
            Assert.Equal(new[] { "1", "2" }, ReportBuilder.IncludedAreas(req).Select(a => a.AreaId));
            req.Options.ExcludedAreaIds = new List<string> { "1" };
            req.Options.ExcludedRooms = new List<string> { ReportOptions.RoomKey("2", "Boundary – B") };
            var a = ReportBuilder.Analyse(req).Single();
            Assert.Equal("2", a.Area.AreaId);
            Assert.Equal(new[] { "Boundary – A" }, a.Rooms.Select(r => r.Name));
        }

        [Fact]
        public void OutdatedArea_IsMarkedInTheSummaryToo()
        {
            ReportAreaData old = Area("2");
            old.Status = AreaResultStatus.Outdated;
            string outdated = new ReportText(ReportLanguage.English).Outdated;
            var warnings = ReportBuilder.Build(Request(Area("1"), old)).Document.Blocks.OfType<ParagraphBlock>()
                .Where(b => b.Style == ParagraphStyle.Warning && b.Text.EndsWith(outdated)).Select(b => b.Text).ToList();
            Assert.Equal(new[] { old.AreaName + ": " + outdated, outdated }, warnings);
        }

        [Fact]
        public void Document_HasTheRequestedSections()
        {
            var req = Request(Area("1"), Area("2"));
            req.Options.IncludeCover = true;
            var doc = ReportBuilder.Build(req).Document;
            Assert.IsType<CoverBlock>(doc.Blocks[0]);
            Assert.IsType<ContentsBlock>(doc.Blocks[1]);
            var h1 = doc.Blocks.OfType<HeadingBlock>().Where(h => h.Level == 1).Select(h => h.Text).ToList();
            Assert.Equal(new[] { "Summary", "Area: Area 1", "Area: Area 2", "Criteria", "Calculation method" }, h1);
            Assert.Equal(doc.Blocks.OfType<HeadingBlock>().Count(), doc.Blocks.OfType<HeadingBlock>().Select(h => h.Anchor).Distinct().Count());
            var h2 = doc.Blocks.OfType<HeadingBlock>().Where(h => h.Level == 2).Select(h => h.Text).Distinct().ToList();
            Assert.Equal(new[] { "Inputs", "Walls", "Luminaire types", "Room results" }, h2);

            // One plan figure per area, a value chart per room and quantity
            var figs = doc.Blocks.OfType<FigureBlock>().ToList();
            Assert.Equal(2 * 1 + 2 * 2 * 1, figs.Count);

            // The method says what synthetic data is; nothing acoustic is left in the text
            var t = new ReportText(ReportLanguage.English);
            Assert.Equal("Lighting calculation report", t.ReportTitle);
            Assert.Contains(doc.Blocks.OfType<ParagraphBlock>(), p => p.Text.Contains("synthetic test data"));
            string all = string.Join("\n", doc.Blocks.OfType<ParagraphBlock>().Select(p => p.Text)
                .Concat(doc.Blocks.OfType<TableBlock>().SelectMany(tb => tb.Columns.Select(c => c.Header).Concat(tb.Rows.SelectMany(r => r.Cells)))));
            foreach (string word in new[] { "STI", "SPL", "dBA", "RT60", "reverberation", "octave", "STC", "acoustic" })
                Assert.DoesNotContain(word, all, System.StringComparison.OrdinalIgnoreCase);

            req.Options = new ReportOptions
            {
                Layout = ReportLayout.ByArea,
                IncludeCover = false, IncludeContents = false, IncludeValueCharts = false, IncludeMethod = false,
                PlanModes = new List<ResultQuantity>(), Language = ReportLanguage.Estonian
            };
            doc = ReportBuilder.Build(req).Document;
            Assert.Empty(doc.Blocks.OfType<FigureBlock>());
            Assert.DoesNotContain(doc.Blocks, b => b is CoverBlock || b is ContentsBlock);
            Assert.Contains(doc.Blocks.OfType<HeadingBlock>(), h => h.Text == "Kokkuvõte");
        }

        [Fact]
        public void SyntheticData_IsLabelledOnTheCoverHeaderAreasAndLegends()
        {
            var req = Request(Area("1"));
            req.Options.IncludeCover = true;
            var doc = ReportBuilder.Build(req).Document;
            string notice = QuantityRegistry.SyntheticTestLabel;
            Assert.Contains(notice, doc.Title);
            Assert.Equal(notice, doc.Subject);
            // The page header's notice has its own line (never shortened with the project name)
            Assert.Equal(notice, doc.HeaderNotice);
            Assert.DoesNotContain(notice, doc.HeaderLeft);
            CoverBlock cover = doc.Blocks.OfType<CoverBlock>().Single();
            Assert.Equal(notice, cover.Title);
            Assert.Contains(notice, cover.Note);
            Assert.Contains(doc.Blocks.OfType<ParagraphBlock>(), p => p.Text == notice && p.Style == ParagraphStyle.Warning);
            Assert.All(doc.Blocks.OfType<FigureBlock>(), f => Assert.Equal(notice, f.Figure.LegendTitle));

            // Estonian: the Estonian notice in the header and in every plan legend
            var etReq = Request(Area("1"));
            etReq.Options.Language = ReportLanguage.Estonian;
            ReportDocument et = ReportBuilder.Build(etReq).Document;
            Assert.Equal(QuantityRegistry.SyntheticTestLabelEt, et.HeaderNotice);
            Assert.NotEmpty(et.Blocks.OfType<FigureBlock>());
            Assert.All(et.Blocks.OfType<FigureBlock>(), f => Assert.Equal(QuantityRegistry.SyntheticTestLabelEt, f.Figure.LegendTitle));

            // CSV with synthetic data starts with a notice line
            var t = new ReportText(ReportLanguage.English);
            var built = ReportBuilder.Build(req);
            Assert.Equal("# " + notice, ReportBuilder.SummaryCsv(built.Areas, t, CultureInfo.InvariantCulture, req.Options).Split('\n')[0].Trim());
            Assert.Equal("# " + notice, ReportBuilder.ValuesCsv(built.Areas, t, CultureInfo.InvariantCulture, req.Options).Split('\n')[0].Trim());
            Assert.Equal("# " + QuantityRegistry.SyntheticTestLabelEt,
                ReportBuilder.ValuesCsv(built.Areas, new ReportText(ReportLanguage.Estonian), CultureInfo.InvariantCulture, req.Options).Split('\n')[0].Trim());

            // A job without synthetic quantities carries no notice
            ReportAreaData real = Area("2");
            real.Output.Quantities = new List<ResultQuantity> { ResultQuantity.Illuminance };
            real.Output.ComputeSummaries();
            var plainBuilt = ReportBuilder.Build(new ReportRequest { Areas = { real } });
            var plain = plainBuilt.Document;
            Assert.DoesNotContain(notice, plain.HeaderLeft);
            Assert.Equal("", plain.HeaderNotice);
            Assert.DoesNotContain(notice, plain.Title);
            Assert.Equal("Lighting calculation report", plain.Blocks.OfType<CoverBlock>().Single().Title);
            // Values of a real quantity: the method says nothing about synthetic data
            Assert.Contains(plain.Blocks.OfType<HeadingBlock>(), h => h.Text == "Calculation method");
            Assert.DoesNotContain(plain.Blocks.OfType<ParagraphBlock>(), p => p.Text.Contains("synthetic test data"));
            Assert.Contains(doc.Blocks.OfType<ParagraphBlock>(), p => p.Text.Contains("synthetic test data"));
            // ... and its CSV files have no notice line: they start with the header row
            Assert.StartsWith("Area,Room,", ReportBuilder.SummaryCsv(plainBuilt.Areas, t, CultureInfo.InvariantCulture));
            Assert.StartsWith("Area,Room,X m,Y m", ReportBuilder.ValuesCsv(plainBuilt.Areas, t, CultureInfo.InvariantCulture));
        }

        [Fact]
        public void TableQuantities_LimitSummaryStatisticsAndCsv()
        {
            var req = Request(Area("1"));
            ReportBuildResult built = ReportBuilder.Build(req);

            // Summary: the synthetic quantity's mean (min–max) column
            TableBlock summary = built.Document.Blocks.OfType<TableBlock>().First();
            var headers = summary.Columns.Select(c => c.Header).ToList();
            Assert.Equal(new[] { "Room", "Area m²", "Luminaires", "TEST mean (min–max)", "Result" }, headers);
            Assert.Equal("76.5 (75.0–78.0)", summary.Rows[0].Cells[3]);
            Assert.All(summary.Rows, r => Assert.Equal(headers.Count, r.Cells.Length));

            // Room statistics: one row per tabled quantity
            var stats = built.Document.Blocks.OfType<TableBlock>().Where(tb => tb.Columns.Count > 0 && tb.Columns[0].Header == "Quantity").ToList();
            Assert.NotEmpty(stats);
            Assert.All(stats, tb => Assert.Equal(new[] { "TEST" }, tb.Rows.Select(r => r.Cells[0])));
            Assert.Empty(built.Document.Blocks.OfType<DistributionBlock>());

            var t = new ReportText(ReportLanguage.English);
            string rooms = ReportBuilder.SummaryCsv(built.Areas, t, CultureInfo.InvariantCulture, req.Options);
            Assert.Contains("TEST mean,TEST min,TEST max", rooms);
            string values = ReportBuilder.ValuesCsv(built.Areas, t, CultureInfo.InvariantCulture, req.Options);
            Assert.Equal("Area,Room,X m,Y m,TEST", values.Split('\n')[1].Trim());

            // Nothing tabled: no quantity columns or statistics; criteria are still checked
            req.Options.TableModes = new List<ResultQuantity>();
            built = ReportBuilder.Build(req);
            Assert.DoesNotContain(built.Document.Blocks.OfType<TableBlock>().First().Columns, c => c.Header.StartsWith("TEST"));
            Assert.Equal("Area,Room,X m,Y m", ReportBuilder.ValuesCsv(built.Areas, t, CultureInfo.InvariantCulture, req.Options).Split('\n')[1].Trim());
            Assert.Equal(RoomOutcome.Pass, built.Areas[0].Assessments[0].Outcome);

            // A tabled quantity the jobs lack adds no column
            req.Options.TableModes = new List<ResultQuantity> { ResultQuantity.Illuminance, Test };
            Assert.Equal("Area,Room,X m,Y m,TEST", ReportBuilder.ValuesCsv(ReportBuilder.Build(req).Areas, t, CultureInfo.InvariantCulture, req.Options).Split('\n')[1].Trim());
        }

        [Fact]
        public void SummaryCsv_UsesTheCulturesSeparators()
        {
            var req = Request(Area("1"));
            var areas = ReportBuilder.Analyse(req);
            var t = new ReportText(ReportLanguage.English);
            string et = ReportBuilder.SummaryCsv(areas, t, new CultureInfo("et-EE"), req.Options);
            string[] lines = et.Trim().Split('\n');
            Assert.Equal(4, lines.Length);            // synthetic-data notice, header, two rooms
            Assert.Contains(";", lines[2]);
            Assert.Contains(";16,0;", lines[2]);      // floor area with a decimal comma
            Assert.Contains(";76,5;", lines[2]);
            string inv = ReportBuilder.SummaryCsv(areas, t, CultureInfo.InvariantCulture, req.Options);
            Assert.Contains(",16.0,", inv);
            Assert.Equal("Area,Room,Area m²,Volume m³,Luminaires,Points,TEST mean,TEST min,TEST max,Result", inv.Split('\n')[1].Trim());
            string values = ReportBuilder.ValuesCsv(areas, t, CultureInfo.InvariantCulture, req.Options);
            Assert.Equal(2 + 32, values.Trim().Split('\n').Length);
        }

        [Fact]
        public void Figures_RoomLayersAndValuesStayInTheirRoom()
        {
            ReportAreaData area = Area("1");
            var stats = RoomStatisticsCalculator.Compute(area.Input, area.Output);
            var fig = PlanFigureBuilder.ForRoom(area.Input, area.Output, stats[0], Test, (70, 80), true, false);
            Assert.True(Assert.Single(fig.Picture.Surfaces).HasOutline);
            Assert.False(fig.ShowColours);
            Assert.Equal(16, fig.Values.Count);
            Assert.All(fig.Values, v => Assert.True(v.Position.X < 4));
            Assert.Equal(1, fig.Values.Count(v => v.IsMin));
            Assert.Equal(1, fig.Values.Count(v => v.IsMax));

            // A point without a value is listed but is neither min nor max; a flat room has no separate max
            area.Output.Results[0].Values[0] = double.NaN;
            fig = PlanFigureBuilder.ForRoom(area.Input, area.Output, stats[0], Test, (70, 80), true, false);
            Assert.Equal("–", fig.Values[0].Text);
            Assert.False(fig.Values[0].IsMin || fig.Values[0].IsMax);
            Assert.Equal(1, fig.Values.Count(v => v.IsMin));
            var flat = PlanFigureBuilder.ForRoom(area.Input, area.Output, stats[1], Test, (10, 30), true, false);
            Assert.Equal(1, flat.Values.Count(v => v.IsMin));
            Assert.Equal(0, flat.Values.Count(v => v.IsMax));

            var whole = PlanFigureBuilder.ForArea(area.Input, area.Output, Test, true);
            Assert.Equal(new[] { 0, 1 }, whole.Picture.Surfaces.Select(s => s.Room));
            Assert.True(whole.ShowColours);
            Assert.Equal("L1", whole.Luminaires.Single().Label);
            Assert.InRange(whole.Legend.Count, 2, 8);
            Assert.Equal("A", whole.Rooms[0].Label);
        }
    }
}
