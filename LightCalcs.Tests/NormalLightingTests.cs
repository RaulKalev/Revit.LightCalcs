using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Report;
using LightCalcs.Visualization;
using Newtonsoft.Json;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>The settings, checklist, evaluation and report of normal lighting; the engine is tested in RoomLightingTests.</summary>
    public class NormalLightingTests
    {
        static readonly ReportText En = new ReportText(ReportLanguage.English);

        // Illuminance 100 to 500 lx: average 300, uniformity 0.33
        static CalculationJobOutput Output(double? factor = 0.8, bool ugr = true, params double[] lux)
        {
            if (lux.Length == 0) lux = new double[] { 100, 300, 500 };
            return new CalculationJobOutput
            {
                JobId = "j", Engine = RoomLightingEngine.EngineId, MaintenanceFactor = factor,
                Rooms = { new RoomPolygon { Name = "Office", Vertices = { new Vec2(0, 0), new Vec2(6, 0), new Vec2(6, 4), new Vec2(0, 4) } } },
                Quantities = ugr ? new List<ResultQuantity> { ResultQuantity.Illuminance, ResultQuantity.Ugr } : new List<ResultQuantity> { ResultQuantity.Illuminance },
                Results = lux.Select((e, i) => new ReceiverResult
                {
                    ReceiverIndex = i, RoomIndex = 0, Position = new Vec3(1 + i, 2, 0.8), Values = ugr ? new[] { e, 16.04 + i } : new[] { e }
                }).ToList()
            };
        }

        // UGR is 18.04 at the points and, unless given, 19.4 by the tabular method
        static RoomStatistics Statistics(CalculationJobOutput o, double? tabular = 19.4)
        {
            RoomStatistics r = RoomStatisticsCalculator.Compute(null, o).Single();
            r.TabularUgr = tabular;
            return r;
        }

        static RoomAssessment Assess(CalculationJobOutput o, NormalLighting n, bool outdated = false, double? tabular = 19.4) =>
            En12464.Assess(Statistics(o, tabular), o, n, outdated, En);

        static NormalLighting Required(double? em = null, double? u0 = null, double? ugr = null) =>
            new NormalLighting { RequiredAverageLx = em, RequiredUniformity = u0, HighestUgr = ugr };

        [Fact]
        public void Assess_ComparesAverageUniformityAndUgr()
        {
            RoomAssessment a = Assess(Output(), Required(300, 0.33, 19));
            Assert.Equal(RoomOutcome.Pass, a.Outcome);
            Assert.Equal(new[] { "≥ 300 lx", "≥ 0.33", "≤ 19" }, a.Results.Select(r => r.Target));
            Assert.Equal(new[] { "300.0 lx", "0.33", "19" }, a.Results.Select(r => r.Value));
            Assert.Equal(RoomOutcome.Fail, Assess(Output(), Required(301)).Outcome);
            Assert.Equal(RoomOutcome.Fail, Assess(Output(), Required(null, 0.34)).Outcome);
            Assert.Equal(RoomOutcome.Fail, Assess(Output(), Required(null, null, 18)).Outcome);
            Assert.Single(Assess(Output(), Required(200)).Results);
        }

        [Theory]
        [InlineData(19.49, "19", RoomOutcome.Pass)]
        [InlineData(19.5, "20", RoomOutcome.Fail)]
        [InlineData(10, "≤ 10", RoomOutcome.Pass)]
        [InlineData(10.2, "10", RoomOutcome.Pass)]
        public void Assess_JudgesUgrByTheTabularMethodRoundedToAWholeNumber(double tabular, string shown, RoomOutcome outcome)
        {
            CalculationJobOutput glaring = Output();
            foreach (ReceiverResult r in glaring.Results) r.Values[1] = 28;     // the points do not count
            RoomAssessment a = Assess(glaring, Required(null, null, 19), false, tabular);
            Assert.Equal(outcome, a.Outcome);
            Assert.Equal(shown, a.Results.Single().Value);
        }

        [Fact]
        public void TabularGlare_IsTheHighestOfTheRoomsLuminairesAndNeedsAllOfThem()
        {
            string dir = AppContext.BaseDirectory;
            while (!System.IO.File.Exists(System.IO.Path.Combine(dir, "LightCalcs.Tests", "Data", "LC-TEST-C.ies"))) dir = System.IO.Path.GetDirectoryName(dir);
            ComputeSource Source(double x, double z, string file, MountingType mounting = MountingType.Ceiling) => new ComputeSource
            {
                Position = new Vec3(x, 2, z), TypeName = file + mounting,
                Mapping = new LuminaireTypeMapping { Mounting = mounting, PhotometricFilePath = file.Length == 0 ? "" : System.IO.Path.Combine(dir, "LightCalcs.Tests", "Data", file) }
            };
            RoomPolygon room = Output().Rooms[0];
            double? Of(params ComputeSource[] s) => TabularGlare.OfRoom(new CalculationJobInput { Normal = new NormalLighting(), Rooms = { room }, Sources = s.ToList() }, room);
            double low = Of(Source(1, 2.6, "LC-TEST-C.ies")).Value, high = Of(Source(1, 3.4, "LC-TEST-C.ies")).Value;
            Assert.Equal(Math.Max(low, high), Of(Source(1, 2.6, "LC-TEST-C.ies"), Source(4, 3.4, "LC-TEST-C.ies")).Value, 9);
            Assert.Equal(low, Of(Source(1, 2.6, "LC-TEST-C.ies"), Source(9, 3.4, "")).Value, 9);     // the second is in another room
            Assert.Null(Of());
            Assert.Null(Of(Source(1, 2.6, "LC-TEST-C.ies"), Source(4, 2.6, "")));
            Assert.Null(Of(Source(1, 1.2, "LC-TEST-C.ies")));
            Assert.Null(Of(Source(1, 2.6, "LC-TEST-C.ies", MountingType.WallMounted)));
        }

        [Fact]
        public void Assess_GivesNoVerdictWithoutWhatItNeeds()
        {
            void Not(RoomNotAssessedReason why, RoomAssessment a)
            {
                Assert.Equal(RoomOutcome.NotAssessed, a.Outcome);
                Assert.Equal(why, a.Reason);
            }
            Not(RoomNotAssessedReason.NoRequirements, Assess(Output(), new NormalLighting()));
            Not(RoomNotAssessedReason.NoMaintenanceFactor, Assess(Output(null), Required(200)));
            Not(RoomNotAssessedReason.Outdated, Assess(Output(), Required(200), true));
            Not(RoomNotAssessedReason.NoValues, Assess(Output(0.8, true, 100, double.NaN), Required(20)));
            Not(RoomNotAssessedReason.NoGlare, Assess(Output(), Required(200, null, 19), false, null));
            Assert.Equal(RoomOutcome.Fail, Assess(Output(), Required(400, null, 19), false, null).Outcome);   // fails whatever its UGR
            Assert.Equal(RoomOutcome.Pass, Assess(Output(null), Required(null, 0.3)).Outcome);             // a ratio needs no factor
        }

        [Fact]
        public void Values_NeverReadBetterThanTheyAre()
        {
            Assert.Equal("500.0", En12464.Lux(499.97));
            Assert.Equal("499.9", En12464.Lux(499.97, 500));
            Assert.Equal("0.59", En12464.Uniformity(0.598));
            Assert.Equal("19.0", En12464.Glare(19.04));
            Assert.Equal("≤ 10", En12464.Glare(GlareRating.Lowest));
            Assert.Equal("Average 300.0 lx (≥ 200), uniformity 0.33, UGR 19 (≤ 19), at the points up to 18.0",
                En12464.Line(Statistics(Output()), Required(200, null, 19)));
        }

        [Theory]
        [InlineData(1, 1, 0.2)]
        [InlineData(10, 10, 1.0)]
        [InlineData(6, 4, 0.6998)]       // 0.2 x 5^log10(6)
        [InlineData(20, 5, 0.6160)]      // long: the shorter side
        [InlineData(5000, 5000, 10)]
        public void LargestGridSpacing_FollowsTheStandardsFormula(double length, double width, double want) =>
            Assert.Equal(want, NormalLighting.LargestGridSpacingM(length, width), 3);

        // ---- the area --------------------------------------------------------------------------------------------

        [Fact]
        public void Settings_AreKeptCopiedAndPutRight()
        {
            var area = new AnalysisArea { Mode = CalculationMode.Normal, Normal = Required(500, 0.6, 19) };
            area.Normal.CeilingHeightM = 2.7;
            AnalysisArea copy = area.DeepCopy();
            copy.Normal.WallReflectance = 0.3;
            Assert.Equal(0.5, area.Normal.WallReflectance);
            Assert.Equal(2.7, copy.Normal.CeilingHeightM);

            var p = JsonConvert.DeserializeObject<LightCalcsProject>(JsonConvert.SerializeObject(new LightCalcsProject { Areas = { area } }));
            p.Normalise();
            Assert.Equal(CalculationMode.Normal, p.Areas.Last().Mode);
            Assert.Equal(500, p.Areas.Last().Normal.RequiredAverageLx);

            var bad = new NormalLighting { CeilingReflectance = 1.2, WallReflectance = double.NaN, EyeHeightM = -1, CeilingHeightM = 0, RequiredUniformity = 7 };
            bad.Normalise();
            Assert.Equal(0.7, bad.CeilingReflectance);
            Assert.Equal(0.5, bad.WallReflectance);
            Assert.Equal(1.2, bad.EyeHeightM);
            Assert.Null(bad.CeilingHeightM);
            Assert.Null(bad.RequiredUniformity);
        }

        [Fact]
        public void Fingerprint_FollowsWhatChangesTheResult()
        {
            var a = new AnalysisArea();
            string emergency = AreaFingerprint.Compute(a);
            a.Normal.WallReflectance = 0.3;
            Assert.Equal(emergency, AreaFingerprint.Compute(a));         // emergency lighting reflects nothing
            a.Mode = CalculationMode.Normal;
            string normal = AreaFingerprint.Compute(a);
            Assert.NotEqual(emergency, normal);
            a.Normal.RequiredAverageLx = 500;
            a.Zones.Add(new CalculationZone { Kind = ZoneKind.OpenArea });
            Assert.Equal(normal, AreaFingerprint.Compute(a));
            a.Normal.FloorReflectance = 0.1;
            Assert.NotEqual(normal, AreaFingerprint.Compute(a));
        }

        [Fact]
        public void Job_TakesTheCeilingHeight_AndLeavesTheZonesOut()
        {
            var room = new RoomPolygon { Vertices = { new Vec2(0, 0), new Vec2(6, 0), new Vec2(6, 4), new Vec2(0, 4) }, CeilingHeightM = 2.8 };
            var area = new AnalysisArea { Mode = CalculationMode.Normal, Normal = { CeilingHeightM = 3.2 } };
            area.Zones.Add(new CalculationZone { Kind = ZoneKind.OpenArea, Outline = room.Vertices.ToList() });
            var input = new CalculationJobInput { Rooms = { room } };
            JobInputBuilder.ApplyAreaState(input, area);
            Assert.Equal(3.2, input.Rooms[0].CeilingHeightM);
            Assert.Equal(2.8, room.CeilingHeightM);
            Assert.Empty(input.ZonePoints);
            Assert.NotSame(area.Normal, input.Normal);

            // Without an entered height, a room without a ceiling luminaire takes that of the others
            area.Normal.CeilingHeightM = null;
            input = new CalculationJobInput { Rooms = { room, new RoomPolygon { Vertices = room.Vertices } } };
            JobInputBuilder.ApplyAreaState(input, area);
            Assert.Equal(new[] { 2.8, 2.8 }, input.Rooms.Select(r => r.CeilingHeightM));
        }

        // ---- the checklist -----------------------------------------------------------------------------------------

        static PreflightInput Ready() => new PreflightInput
        {
            Mode = CalculationMode.Normal, Normal = Required(500, 0.6, 19), GridSpacingM = 0.5, ReceiverHeightM = 0.8, MaintenanceFactor = 0.8, WallLineStyleCount = 1,
            Boundary = { new RoomPolygon { Vertices = { new Vec2(0, 0), new Vec2(6, 0), new Vec2(6, 4), new Vec2(0, 4) } } },
            Luminaires = { new LuminaireInstance { Position = new Vec3(3, 2, 2.8) } }, IncludedLuminaires = { new LuminaireInstance { Position = new Vec3(3, 2, 2.8) } }
        };

        static string[] Warnings(Action<PreflightInput> change)
        {
            PreflightInput i = Ready();
            change(i);
            return RunPreflight.Check(i).Where(x => !x.IsOk).Select(x => x.Title).ToArray();
        }

        [Fact]
        public void Checklist_NamesWhatIsWrong()
        {
            Assert.Empty(Warnings(i => { }));
            Assert.Contains(RunPreflight.Check(Ready()), x => x.IsOk && x.Title == "Normal lighting" && x.Detail == "Reflectances 70 / 50 / 20 %, maintenance factor 0.8");
            Assert.Equal(new[] { "Calculation points are on the floor" }, Warnings(i => i.ReceiverHeightM = 0));
            Assert.Equal(new[] { "The grid is coarser than EN 12464-1 allows" }, Warnings(i => i.GridSpacingM = 1));
            Assert.Empty(Warnings(i => i.GridSpacingM = 0.69));
            Assert.Equal(new[] { "1 luminaire above the ceiling" }, Warnings(i => i.Normal.CeilingHeightM = 2.5));
            Assert.Equal(new[] { "No required values" }, Warnings(i => i.Normal = new NormalLighting()));
            Assert.Equal(new[] { "No required values", "No maintenance factor" }, Warnings(i => { i.Normal = new NormalLighting(); i.MaintenanceFactor = null; }));
            Assert.Equal(new[] { "No maintenance factor" }, Warnings(i => i.MaintenanceFactor = null));
            Assert.Empty(Warnings(i => { i.MaintenanceFactor = null; i.Normal = Required(null, 0.6); }));
            Assert.Equal(new[] { "1 zone left out" }, Warnings(i => i.Zones.Add(new CalculationZone { Kind = ZoneKind.EscapeRoute })));
            Assert.Empty(Warnings(i => i.Zones.Add(new CalculationZone { Kind = ZoneKind.Equipment, ModelKey = "7" })));
            Assert.Empty(Warnings(i => { i.HasOtherLighting = true; i.Zones.Add(new CalculationZone { Kind = ZoneKind.EscapeRoute }); }));
            // Emergency lighting asks for none of this
            Assert.Empty(Warnings(i => { i.Mode = CalculationMode.Emergency; i.ReceiverHeightM = 0; i.GridSpacingM = 1; i.Normal = new NormalLighting(); i.MaintenanceFactor = null; }));
        }

        [Fact]
        public void Glare_IsGreenWhereItIsLow()
        {
            QuantityInfo ugr = QuantityRegistry.Get(ResultQuantity.Ugr), e = QuantityRegistry.Get(ResultQuantity.Illuminance);
            Assert.Equal(HeatmapMath.SampleGradient(1).ToString(), HeatmapMath.SampleGradient(0, ugr).ToString());
            Assert.Equal(HeatmapMath.SampleGradient(1).ToString(), HeatmapMath.SampleGradient(1, e).ToString());
            Assert.Equal(HeatmapMath.ViewerLegendColors().Select(c => c.ToString()).Reverse(), HeatmapMath.ViewerLegendColors(ugr).Select(c => c.ToString()));
            Assert.Equal(HeatmapMath.GetLegendBands(10, 26, e).First().ColorHex, HeatmapMath.GetLegendBands(10, 26, ugr).Last().ColorHex);
        }

        [Fact]
        public void Contours_FollowTheRangeOfNormalLighting()
        {
            Assert.Equal(new[] { 10.0, 20, 50, 100, 200 }, HeatmapMath.ContourLevels(8.8, 277, ResultQuantity.Illuminance));
            Assert.Equal(new[] { 1.0, 2, 3, 5, 7.5 }, HeatmapMath.ContourLevels(0.6, 8, ResultQuantity.Illuminance));
            Assert.Equal(new[] { 13.0, 16, 19, 22 }, HeatmapMath.ContourLevels(10, 23, ResultQuantity.Ugr));
        }

        // ---- the report --------------------------------------------------------------------------------------------

        static ReportRequest Request(CalculationJobOutput o, NormalLighting now, ReportLanguage language = ReportLanguage.English, AreaResultStatus status = AreaResultStatus.Current) => new ReportRequest
        {
            Options = { Layout = ReportLayout.ByArea, Language = language },
            Areas =
            {
                new ReportAreaData
                {
                    AreaId = "a", AreaName = "A", Output = o, Required = now, Status = status,
                    Input = new CalculationJobInput { Mode = CalculationMode.Normal, Normal = new NormalLighting(), Rooms = o.Rooms, MaintenanceFactor = o.MaintenanceFactor }
                }
            }
        };

        static string Text(ReportDocument d) => string.Join("\n", d.Blocks.Select(b =>
            b is ParagraphBlock p ? p.Text : b is HeadingBlock h ? h.Text : b is FigureBlock f ? f.Caption
            : b is KeyValueBlock k ? string.Join("\n", k.Items.Select(i => i.Key + ": " + i.Value))
            : b is TableBlock t ? string.Join(" | ", t.Columns.Select(c => c.Header)) + "\n" + string.Join("\n", t.Rows.Select(r => string.Join(" | ", r.Cells))) : ""));

        [Theory]
        [InlineData(ReportLanguage.English)]
        [InlineData(ReportLanguage.Estonian)]
        public void Report_ShowsTheRoomsAgainstTheValuesEnteredNow(ReportLanguage language)
        {
            var t = new ReportText(language);
            ReportBuildResult r = ReportBuilder.Build(Request(Output(), Required(200, 0.6, 19), language));
            string text = Text(r.Document);
            Assert.Contains("Office | 300.0 | ≥ 200 | 0.33 | ≥ 0.6 | – | ≤ 19 | 18.0 | " + t.Fail, text);
            Assert.Contains(t.Reflectances + ": 70 / 50 / 20 %", text);
            Assert.Contains(t.GlareNote, text);
            Assert.Contains(t.RoomMethodParagraphs[0], text);
            Assert.Contains(t.RoomMethodWithFactor, text);
            Assert.DoesNotContain(t.DirectMethodParagraphs[0], text);
            Assert.DoesNotContain(t.MethodWithFactor, text);
            Assert.Equal(new[] { ResultQuantity.Illuminance, ResultQuantity.Ugr },
                r.Document.Blocks.OfType<FigureBlock>().Where(f => f.Figure.Values.Count == 0).Select(f => f.Figure.Mode));
            string csv = ReportBuilder.SummaryCsv(r.Areas, t, CultureInfo.InvariantCulture);
            Assert.Contains("U0", csv);
            Assert.Contains("0.33", csv);
        }

        [Fact]
        public void Uniformity_IsCutOffTheSameWayInTheReportAndTheCsv()
        {
            // Lowest 22.6, average 100: 0.226 reads 0.22 in both, never 0.23
            ReportBuildResult r = ReportBuilder.Build(Request(Output(lux: new[] { 22.6, 100, 177.4 }), Required(50, 0.1, 19)));
            Assert.Contains("| 0.22 |", Text(r.Document));
            Assert.Contains(",0.22,", ReportBuilder.SummaryCsv(r.Areas, En, CultureInfo.InvariantCulture));
        }

        [Fact]
        public void Report_SaysWhyRoomsAreNotJudged()
        {
            Assert.Contains(En.NoFactorRoomsReason, Text(ReportBuilder.Build(Request(Output(null), Required(200))).Document));
            Assert.Contains(En.OutdatedRoomsReason, Text(ReportBuilder.Build(Request(Output(), Required(200), status: AreaResultStatus.Outdated)).Document));
            Assert.Contains(En.NoRequirementsReason, Text(ReportBuilder.Build(Request(Output(), new NormalLighting())).Document));
            Assert.Contains(En.NoGlareReason, Text(ReportBuilder.Build(Request(Output(0.8, false), new NormalLighting())).Document));
        }

        [Fact]
        public void ProjectCriteria_AreCheckedTogetherWithTheRequiredValues()
        {
            ReportRequest req = Request(Output(), Required(200));
            req.Criteria.SkipRoomsWithoutLuminaires = false;
            req.Criteria.CheckMinimum = true;
            req.Criteria.MinimumValue = 150;
            RoomAssessment a = ReportBuilder.Analyse(req).Single().Assessments.Single();
            Assert.Equal(RoomOutcome.Fail, a.Outcome);
            Assert.Equal(new[] { true, false }, a.Results.Select(r => r.Passed));
            req.Criteria.MinimumValue = 50;
            req.Areas[0].Required = new NormalLighting();
            Assert.Equal(RoomOutcome.Pass, ReportBuilder.Analyse(req).Single().Assessments.Single().Outcome);
        }
    }
}
