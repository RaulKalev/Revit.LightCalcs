using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LightCalcs.Automation;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Report;
using LightCalcs.UI.Language;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>
    /// Outdoor areas (EN 12464-2). The numbers of a whole area are checked against a script that shares no code with the plugin in
    /// the harness (exterior_car_park); here are hand calculations and the rules around it.
    /// </summary>
    public class ExteriorLightingTests
    {
        /// <summary>1000 cd x cos(gamma) from a 0.6 m square.</summary>
        static readonly string Light = Path.Combine(AppContext.BaseDirectory, "Data", "LC-TEST-C.ies");
        static readonly ReportText En = new ReportText(ReportLanguage.English);

        static Vec2[] Box(double x1, double y1, double x2, double y2) => new[] { new Vec2(x1, y1), new Vec2(x2, y1), new Vec2(x2, y2), new Vec2(x1, y2) };

        static List<WallSegment2D> WallsAround(Vec2[] c) => c.Select((p, i) => new WallSegment2D { Start = p, End = c[(i + 1) % c.Length], ThicknessM = 0.2 }).ToList();

        static LuminaireTypeGroup Type(LuminaireTypeMapping m, params LuminaireInstance[] all)
        {
            m.TypeKey = "Post : 1"; m.PhotometricFilePath = Light;
            return new LuminaireTypeGroup { TypeKey = m.TypeKey, Mapping = m, Instances = all.ToList() };
        }

        static LuminaireInstance At(double x, double y, double z, double fx = 0, double fy = -1, int id = 1) =>
            new LuminaireInstance { ElementId = id, Position = new Vec3(x, y, z), FacingDirection = new Vec3(fx, fy, 0) };

        static AnalysisArea Yard(params LuminaireTypeGroup[] types)
        {
            var a = new AnalysisArea { Name = "Car park", Mode = CalculationMode.Exterior, MaintenanceFactor = 0.8, LuminaireGroups = types.ToList() };
            a.BoundaryRooms.Add(new RoomPolygon { Vertices = Box(0, 0, 20, 20).ToList(), Name = "Yard" });
            a.Settings.ReceiverHeightM = 0;
            a.Settings.GridSpacingM = 2;
            return a;
        }

        static LuminaireTypeGroup OnePost() => Type(new LuminaireTypeMapping { LightAboveM = 6 }, At(10, 10, 0));

        static CalculationJobOutput Run(AnalysisArea a, out CalculationJobInput input)
        {
            input = JobInputBuilder.FromArea(a, "job_1", "", "", CalculationQuality.Full);
            return JobRunner.Compute(input, CancellationToken.None, null);
        }

        // ------------------------------------------------------------------ RG

        [Fact]
        public void Rg_IsThatOfTheHandCalculation()
        {
            // Light 5 m above the eye and 10 m in front of it: 447.2 cd, 3.578 lx at the eye, 28.57° from a line of sight 2° down.
            // Lvl = 10 x 3.578 x 0.8783 / 28.57² = 0.03851, Lve = 0.035 x 0.15 x 20 / pi = 0.03342, RG = 27 + 24 log(0.03851 / 0.03342^0.9)
            CalculationJobInput input = JobInputBuilder.FromArea(Yard(Type(new LuminaireTypeMapping { LightAboveM = 6.5 }, At(10, 0, 0))), "job_1", "", "", CalculationQuality.Full);
            var emitters = DirectIlluminanceEngine.BuildEmitters(input, new List<ComputeWall>(), new List<string>(), out _);
            double lve = OutdoorGlareRating.Environment(20, 0.15);
            Assert.Equal(0.03342, lve, 4);
            Assert.Equal(24.9, ExteriorLightingEngine.HighestGlare(emitters, new List<ComputeWall>(), new Vec3(0, 0, 1.5), new Vec2(1, 0), lve), 1);
            // Turning the first direction by a step of the eight changes nothing
            Assert.Equal(24.9, ExteriorLightingEngine.HighestGlare(emitters, new List<ComputeWall>(), new Vec3(0, 0, 1.5), new Vec2(1, 1), lve), 1);
        }

        [Fact]
        public void Rg_InTheDarkOrWithoutLight()
        {
            Assert.Equal(10, OutdoorGlareRating.Rg(0, 0));                   // nothing glares
            Assert.True(double.IsNaN(OutdoorGlareRating.Rg(0.1, 0)));        // light in the eyes and none on the ground: no value
            Assert.Equal(0, OutdoorGlareRating.Veiling(100, -0.1));          // behind the observer
            Assert.Equal(OutdoorGlareRating.Veiling(1, 1), OutdoorGlareRating.Veiling(1, Math.Cos(1 * Math.PI / 180)) / Math.Cos(1 * Math.PI / 180), 9);
        }

        // ------------------------------------------------------------------ the luminaires

        [Fact]
        public void APostLightsFromItsTop()
        {
            CalculationJobOutput o = Run(Yard(OnePost()), out CalculationJobInput input);
            Assert.Equal(CalculationStatus.Completed, o.Status);
            Assert.Equal(6, input.Sources.Single().Position.Z, 9);
            ReceiverResult r = o.Results.OrderBy(p => Vec3.Distance(p.Position, new Vec3(10, 10, 0))).First();
            double dx = r.Position.X - 10, dy = r.Position.Y - 10, d2 = dx * dx + dy * dy + 36;
            Assert.Equal(1, 0.8 * 1000 * 36 / (d2 * d2) / r.Values[0], 1);
            Assert.Equal(0, o.UpwardShare!.Value, 3);
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(30, 0.0670)]
        [InlineData(90, 0.5)]
        public void Upwards_IsTheShareOfATiltedCosineLobe(double tilt, double expected)       // (1 - cos t) / 2
        {
            CalculationJobOutput o = Run(Yard(Type(new LuminaireTypeMapping { LightAboveM = 6, TiltDeg = tilt }, At(10, 10, 0))), out _);
            Assert.Equal(expected, o.UpwardShare!.Value, 3);
        }

        [Fact]
        public void Tilt_AimsTowardsTheFront()
        {
            Vec3 f = JobInputBuilder.ResolveFacing(MountingType.Ceiling, new Vec3(0, -1, 0), 30);
            Assert.Equal(0, f.X, 9); Assert.Equal(-0.5, f.Y, 9); Assert.Equal(-Math.Cos(Math.PI / 6), f.Z, 9);
            CalculationJobOutput o = Run(Yard(Type(new LuminaireTypeMapping { LightAboveM = 6, TiltDeg = 30 }, At(10, 10, 0))), out _);
            Assert.True(o.Results.Where(r => r.Position.Y < 10).Average(r => r.Values[0]) > 1.5 * o.Results.Where(r => r.Position.Y > 10).Average(r => r.Values[0]));
        }

        [Fact]
        public void ATiltedLuminaireOnAFacadeKeepsAllItsLight()
        {
            // Turned 45°, the back of the opening would start behind the facade it hangs on
            AnalysisArea free = Yard(Type(new LuminaireTypeMapping { Mounting = MountingType.WallMounted, TiltDeg = 45 }, At(10, 8, 3.5, 0, 1)));
            AnalysisArea facade = Yard(Type(new LuminaireTypeMapping { Mounting = MountingType.WallMounted, TiltDeg = 45 }, At(10, 8, 3.5, 0, 1)));
            facade.WallGroups.Add(new WallLineGroup { WallType = new WallTypeInfo("house", "House", WallKind.Solid), HeightM = 4, Segments = WallsAround(Box(5, 4, 15, 8)) });
            CalculationJobOutput a = Run(free, out _), b = Run(facade, out _);
            var ahead = b.Results.Where(r => r.Position.Y > 9).ToList();
            Assert.NotEmpty(ahead);
            foreach (ReceiverResult r in ahead)
            {
                double open = a.Results.OrderBy(q => Vec3.Distance(q.Position, r.Position)).First().Values[0];
                Assert.True(Math.Abs(r.Values[0] / open - 1) < 0.01, $"{r.Position.X}, {r.Position.Y}: {r.Values[0]} instead of {open}");
            }
        }

        // ------------------------------------------------------------------ the area

        [Fact]
        public void BuildingsAreCutOut_AndLowOnesLetLightOver()
        {
            AnalysisArea a = Yard(OnePost());
            a.WallGroups.Add(new WallLineGroup { WallType = new WallTypeInfo("house", "House", WallKind.Solid), HeightM = 3, Segments = WallsAround(Box(12, 6, 18, 14)) });
            CalculationJobOutput low = Run(a, out CalculationJobInput input);
            Assert.Single(input.Rooms);
            Assert.Single(input.Rooms[0].Holes);
            Assert.DoesNotContain(low.Results, r => r.Position.X > 12 && r.Position.X < 18 && r.Position.Y > 6 && r.Position.Y < 14);
            a.WallGroups[0].HeightM = 8;
            CalculationJobOutput high = Run(a, out _);
            double Behind(CalculationJobOutput o) => o.Results.Where(r => r.Position.X > 18 && Math.Abs(r.Position.Y - 10) < 3).Max(r => r.Values[0]);
            Assert.Equal(0, Behind(high), 9);
            Assert.True(low.Results.Count == high.Results.Count);
        }

        [Fact]
        public void EmergencyAndNormalLighting_IgnoreTheOutdoorSettings()
        {
            foreach (CalculationMode mode in new[] { CalculationMode.Emergency, CalculationMode.Normal })
            {
                AnalysisArea a = Yard(OnePost());
                a.Mode = mode;
                CalculationJobInput input = JobInputBuilder.FromArea(a, "job_1", "", "", CalculationQuality.Full);
                Assert.Null(input.Exterior);
                Assert.DoesNotContain("OutdoorGlare", JsonConvert.SerializeObject(JobRunner.Compute(input, CancellationToken.None, null).Quantities.Select(q => q.ToString())));
            }
        }

        [Fact]
        public void AnAreaHoldsTwoLightings()
        {
            AnalysisArea a = Yard(OnePost());
            a.Exterior.HighestGlare = 50;
            a.SwitchTo(CalculationMode.Normal);
            a.Normal.RequiredAverageLx = 300;
            Assert.Equal(new[] { CalculationMode.Normal, CalculationMode.Exterior }, a.Lightings);
            Assert.False(a.CanSwitchTo(CalculationMode.Emergency));
            a.SwitchTo(CalculationMode.Emergency);
            Assert.Equal(CalculationMode.Normal, a.Mode);
            Assert.True(a.CanSwitchTo(CalculationMode.Exterior));
            foreach (CalculationMode m in a.Lightings) Assert.Equal(a.Id, AnalysisArea.IdOf(a.KeyOf(m)));
            Assert.NotEqual(a.KeyOf(CalculationMode.Normal), a.KeyOf(CalculationMode.Exterior));
            a.SwitchTo(CalculationMode.Exterior);
            Assert.Equal(50, a.Exterior.HighestGlare);
        }

        [Fact]
        public void SettingsAreCopiedStoredAndPutRight()
        {
            AnalysisArea a = Yard(OnePost());
            a.Exterior.Zone = EnvironmentalZone.E2;
            a.Exterior.TaskAreas.Add(new TaskArea { Name = "Bay", Outline = Box(1, 1, 5, 5).ToList() });
            AnalysisArea copy = JsonConvert.DeserializeObject<AnalysisArea>(JsonConvert.SerializeObject(a))!;
            Assert.Equal(EnvironmentalZone.E2, copy.Exterior.Zone);
            Assert.Equal("Bay", copy.Exterior.TaskAreas.Single().Name);
            Assert.Equal(6, copy.LuminaireGroups[0].Mapping.LightAboveM);
            var bad = new ExteriorLighting { EyeHeightM = -1, GroundReflectance = 2, RequiredUniformity = 3, Zone = (EnvironmentalZone)9 };
            bad.Normalise();
            Assert.Equal((1.5, 0.15, null, null), (bad.EyeHeightM, bad.GroundReflectance, bad.RequiredUniformity, bad.Zone));
        }

        // ------------------------------------------------------------------ required values

        [Fact]
        public void Profiles_AreWholeAndTranslated()
        {
            Assert.Equal(ExteriorProfiles.All.Count(), ExteriorProfiles.All.Select(p => p.Key).Distinct().Count());
            foreach (ExteriorProfile p in ExteriorProfiles.All)
            {
                Assert.True(p.AverageLx > 0 && p.Uniformity > 0 && p.Uniformity < 1 && !(p.HighestGlare < 40), p.Key);
                Assert.NotEqual(p.Name, p.NameEt);
            }
            Assert.False(new ExteriorLighting().HasRequirements);                              // nothing is chosen for the user
            var e = new ExteriorLighting();
            ExteriorProfiles.ByKey("8.2").ApplyTo(e);
            Assert.DoesNotContain("changed", ExteriorProfiles.Describe(e, false));
            e.RequiredAverageLx += 1;
            Assert.Contains("changed", ExteriorProfiles.Describe(e, false));
        }

        [Theory]
        [InlineData(750, 100.0)]
        [InlineData(300, 75.0)]
        [InlineData(200, 50.0)]
        [InlineData(150, 30.0)]
        [InlineData(50, 20.0)]
        [InlineData(49, null)]
        public void Surroundings(double task, double? expected) => Assert.Equal(expected, En12464Part2.SurroundingLx(task));

        [Fact]
        public void TheAreaIsJudged()
        {
            AnalysisArea a = Yard(OnePost());
            CalculationJobOutput o = Run(a, out CalculationJobInput input);
            RoomAssessment Judge(bool outdated = false) => En12464Part2.Assess(RoomStatisticsCalculator.Compute(input, o).Single(), o, a.Exterior, outdated, En);
            Assert.Equal(RoomNotAssessedReason.NoRequirements, Judge().Reason);
            a.Exterior.RequiredAverageLx = 1; a.Exterior.RequiredUniformity = 0.01; a.Exterior.HighestGlare = 90; a.Exterior.Zone = EnvironmentalZone.E1;
            Assert.Equal(RoomOutcome.Pass, Judge().Outcome);
            Assert.Equal(4, Judge().Results.Count);
            Assert.Equal(RoomNotAssessedReason.Outdated, Judge(true).Reason);
            a.Exterior.HighestGlare = 11;
            Assert.Equal(En.CritRg, Assert.Single(Judge().Results, r => !r.Passed).Name);
            o.MaintenanceFactor = null;
            Assert.Equal(RoomNotAssessedReason.NoMaintenanceFactor, Judge().Reason);
        }

        [Fact]
        public void TaskAreasTakeTheVerdictOfTheAverage()
        {
            AnalysisArea a = Yard(OnePost());
            a.Exterior.RequiredAverageLx = 50;
            a.Exterior.TaskAreas.Add(new TaskArea { Name = "Bay", Outline = Box(8, 8, 12, 12).ToList(), RequiredAverageLx = 5 });
            CalculationJobOutput o = Run(a, out CalculationJobInput input);
            TaskAreaResult task = Assert.Single(o.TaskAreas);
            Assert.True(task.SurroundingPointCount > 0 && task.Surrounding.AverageLx < task.Task.AverageLx);
            Assert.Null(task.BackgroundPointCount);             // EN 12464-1 only
            RoomAssessment judged = En12464Part2.Assess(RoomStatisticsCalculator.Compute(input, o).Single(), o, a.Exterior, false, En);
            Assert.DoesNotContain(judged.Results, r => r.Name == En.CritEm);
            Assert.Equal(RoomOutcome.Pass, judged.Outcome);
        }

        [Fact]
        public void UpwardAndGlare_AreShownAsTheyAreJudged()
        {
            Assert.Equal("50.1", En12464Part2.Glare(50.04, 50));
            Assert.Equal("≤ 10", En12464Part2.Glare(10));
            Assert.Equal("–", En12464Part2.Glare(double.NaN));
            Assert.Equal(new[] { 0, 0, 2.5, 5, 15 }, Enum.GetValues(typeof(EnvironmentalZone)).Cast<EnvironmentalZone>().Select(En12464Part2.HighestUpward));
        }

        // ------------------------------------------------------------------ before the run, report, automation, language

        [Fact]
        public void ThePickedOutline_IsNoWall_UnlessItHasAHeight()
        {
            // The post stands outside the area: the line that ends the area must not take its light
            AnalysisArea bare = Yard(Type(new LuminaireTypeMapping { LightAboveM = 6 }, At(-1, 10, 0)));
            AnalysisArea lined = Yard(Type(new LuminaireTypeMapping { LightAboveM = 6 }, At(-1, 10, 0)));
            lined.WallGroups.Add(new WallLineGroup { WallType = new WallTypeInfo("line", "Thin Lines", WallKind.Solid), Segments = WallsAround(Box(0, 0, 20, 20)) });
            double[] free = Run(bare, out _).Results.Select(r => r.Values[0]).ToArray();
            CalculationJobOutput o = Run(lined, out CalculationJobInput input);
            Assert.True(free.Max() > 1);
            Assert.Equal(free, o.Results.Select(r => r.Values[0]).ToArray());
            Assert.Empty(input.Walls);
            Assert.Equal("Car park", Assert.Single(input.Rooms).Name);
            string[] Titles() => RunPreflight.Check(RunPreflight.InputFor(lined, "")).Select(i => i.Title).ToArray();
            Assert.DoesNotContain(Titles(), t => t.Contains("Walls without a height"));
            // A height makes it a fence, and lines read as walls are walls
            lined.WallGroups[0].HeightM = 3;
            Assert.True(Run(lined, out _).Results.Sum(r => r.Values[0]) < free.Sum() * 0.9);
            lined.WallGroups[0].HeightM = 0;
            lined.WallsDetected = true;
            Assert.True(Run(lined, out _).Results.Sum(r => r.Values[0]) < 1e-6);
            Assert.Contains(Titles(), t => t.Contains("Walls without a height"));
            // Indoors nothing changes
            lined.WallsDetected = false;
            Assert.False(JobInputBuilder.IsAreaOutline(new AnalysisArea { Mode = CalculationMode.Normal, BoundaryRooms = lined.BoundaryRooms }, lined.WallGroups[0], lined.WallGroups[0].Segments[0]));
        }

        [Fact]
        public void Preflight_NamesWhatIsWrongOutdoors()
        {
            AnalysisArea a = Yard(Type(new LuminaireTypeMapping(), At(10, 10, 0), At(80, 10, 0, id: 2)));
            a.Settings.GridSpacingM = 6;
            a.WallGroups.Add(new WallLineGroup { WallType = new WallTypeInfo("house", "House", WallKind.Solid), Segments = WallsAround(Box(12, 6, 18, 14)) });
            string[] titles = RunPreflight.Check(RunPreflight.InputFor(a, "")).Select(i => i.Title).ToArray();
            foreach (string part in new[] { "with the light on the ground", "far from the area", "Walls without a height", "coarser than EN 12464-2 allows", "No required values" })
                Assert.True(titles.Any(t => t.Contains(part)), part + " is not in: " + string.Join(" | ", titles));
            AnalysisArea good = Yard(OnePost());
            // Every text of the checklist has its Estonian, also with the numbers in it
            UiLanguage before = UiText.Language;
            UiText.Language = UiLanguage.Estonian;
            try
            {
                foreach (AnalysisArea x in new[] { a, good, Zoned() })
                    foreach (PreflightItem i in RunPreflight.Check(RunPreflight.InputFor(x, "")))
                        foreach (string text in new[] { i.Title, i.Detail })
                            Assert.False(System.Text.RegularExpressions.Regex.IsMatch(UiText.T(text) ?? "", @"\b(the|of|area|height|light|factor|luminaires?|with)\b"), text + " -> " + UiText.T(text));
            }
            finally { UiText.Language = before; }
            AnalysisArea Zoned()
            {
                AnalysisArea z = Yard(OnePost(), Type(new LuminaireTypeMapping { LightAboveM = 6 }, At(25, 10, 0, id: 3)));
                z.Settings.GridSpacingM = 1.5;
                z.Exterior.RequiredAverageLx = 5;
                z.Exterior.TaskAreas.Add(new TaskArea { Name = "Bay", Outline = Box(18, 8, 24, 12).ToList() });
                z.Exterior.TaskAreas.Add(new TaskArea { Name = "Dock", Outline = Box(40, 8, 44, 12).ToList() });
                z.Zones.Add(new CalculationZone { Name = "Route" });
                z.WallGroups.Add(new WallLineGroup { WallType = new WallTypeInfo("house", "House", WallKind.Solid), HeightM = 4, Segments = WallsAround(Box(2, 2, 8, 8)) });
                return z;
            }
            good.Exterior.Zone = EnvironmentalZone.E2;
            good.Settings.GridSpacingM = 1.5;
            Assert.True(RunPreflight.CanRun(RunPreflight.Check(RunPreflight.InputFor(good, ""))));
            Assert.Contains(RunPreflight.Check(RunPreflight.InputFor(good, "")), i => i.Title == "Outdoor lighting");
        }

        [Theory]
        [InlineData(ReportLayout.ByArea)]
        [InlineData(ReportLayout.RoomByRoom)]
        public void Report_ShowsTheOutdoorArea(ReportLayout layout)
        {
            AnalysisArea a = Yard(OnePost());
            ExteriorProfiles.ByKey("8.2").ApplyTo(a.Exterior);
            CalculationJobOutput o = Run(a, out CalculationJobInput input);
            foreach (ReportLanguage lang in new[] { ReportLanguage.English, ReportLanguage.Estonian })
            {
                var t = new ReportText(lang);
                var req = new ReportRequest { Areas = { new ReportAreaData { AreaName = "Car park", Input = input, Output = o } } };
                req.Options.Layout = layout; req.Options.Language = lang;
                ReportBuildResult built = ReportBuilder.Build(req);
                Assert.NotEqual(RoomOutcome.NotAssessed, built.Areas.Single().Assessments.Single().Outcome);
                Assert.Contains(built.Document.Blocks.OfType<ParagraphBlock>(), p => p.Text == t.OutdoorNotChecked);
                Assert.DoesNotContain(built.Document.Blocks.OfType<ParagraphBlock>(), p => p.Text == t.RoomMethodParagraphs[0]);
            }
        }

        [Fact]
        public void Automation_RunsAnAreaMadeInTheWindow_AndMakesNone()
        {
            static AutomationRunRequest Parse(string json) => AutomationRunRequest.Parse(JObject.Parse(json.Replace('\'', '"')));
            Assert.Throws<AutomationRefusedException>(() => Parse("{'rooms':['1'],'mode':'exterior'}").ApplyTo(new AnalysisArea(), true));
            Assert.Throws<AutomationRefusedException>(() => Parse("{'area':'Car park','mode':'exterior','highestUgr':19}").ApplyTo(Yard(OnePost()), false));
            AnalysisArea a = Yard(OnePost());
            a.Exterior.HighestGlare = 50;
            Assert.Empty(Parse("{'area':'Car park','mode':'exterior','gridSpacingM':1.5}").ApplyTo(a, false));
            Assert.Equal((1.5, CalculationMode.Exterior), (a.Settings.GridSpacingM, a.Mode));
            CalculationJobOutput o = Run(a, out CalculationJobInput input);
            JObject row = AutomationResults.Row(input, o, a, true);
            Assert.Equal(0, (double)row["upwardSharePercent"]!);
            Assert.NotNull(row["notChecked"]);
            Assert.NotNull(row["rooms"]![0]!["rgUpTo"]);
        }

        [Fact]
        public void TheResultQuantityAndModeKeepTheirNumbers()
        {
            Assert.Equal((2, 2), ((int)CalculationMode.Exterior, (int)ResultQuantity.OutdoorGlare));
            Assert.Equal("RG", QuantityRegistry.Get(ResultQuantity.OutdoorGlare).Key);
        }
    }
}
