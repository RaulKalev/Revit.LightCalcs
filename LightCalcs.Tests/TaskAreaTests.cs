using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LightCalcs.Automation;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Report;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>Room types, task areas and their surroundings, and the cylindrical, wall and ceiling values (EN 12464-1).</summary>
    public class TaskAreaTests
    {
        static readonly ReportText En = new ReportText(ReportLanguage.English);

        static List<Vec2> Box(double x1, double y1, double x2, double y2) => new List<Vec2> { new Vec2(x1, y1), new Vec2(x2, y1), new Vec2(x2, y2), new Vec2(x1, y2) };
        static RoomPolygon Room(double x1 = 0, double x2 = 6) => new RoomPolygon { Name = "Office", Vertices = Box(x1, 0, x2, 4) };
        static TaskArea Desk(string name, double x1, double y1, double x2, double y2) => new TaskArea { Name = name, Outline = Box(x1, y1, x2, y2) };
        static LightLevel Level(double average, double lowest) => new LightLevel { AverageLx = average, LowestLx = lowest };

        // ---- room types ----------------------------------------------------------------------------------------------

        [Fact]
        public void RoomTypes_AreFilledInOnlyWhenPicked_AndKnownAgain()
        {
            Assert.Equal(RoomProfiles.All.Count, RoomProfiles.All.Select(p => p.Key).Distinct().Count());
            Assert.All(RoomProfiles.All, p => Assert.True(p.AverageLx >= p.CylindricalLx && p.WallLx >= p.CeilingLx && p.Uniformity >= 0.4 && p.HighestUgr <= 28, p.Key));
            Assert.Equal(new[] { "44.19", "44.20", "9.1", "9.2", "9.4" }, RoomProfiles.All.Where(p => p.OnFloor).Select(p => p.Key));
            var n = new NormalLighting();
            Assert.False(n.HasRequirements);
            Assert.Null(RoomProfiles.Of(n));

            RoomProfiles.ByKey("34.2").ApplyTo(n);
            Assert.Equal((500, 0.6, 19), (n.RequiredAverageLx!.Value, n.RequiredUniformity!.Value, n.HighestUgr!.Value));
            Assert.Equal((150, 150, 100), (n.RequiredCylindricalLx!.Value, n.RequiredWallLx!.Value, n.RequiredCeilingLx!.Value));
            NormalLighting stored = JsonConvert.DeserializeObject<NormalLighting>(JsonConvert.SerializeObject(n));
            Assert.Equal("34.2", RoomProfiles.Of(stored).Key);
            Assert.True(RoomProfiles.Of(stored).Matches(stored));
            Assert.StartsWith("Büroo", RoomProfiles.Describe(stored, true));
            stored.RequiredAverageLx = 750;
            Assert.Contains("changed", RoomProfiles.Describe(stored, false));
            Assert.Equal("Desk work", RoomProfiles.Describe(new NormalLighting { UtilisationProfile = "Desk work" }, false));
        }

        // ---- points and outlines ---------------------------------------------------------------------------------------

        [Fact]
        public void Points_CoverTheAreaAndHalfAMetreAroundIt()
        {
            TaskArea desk = Desk("1", 2, 1, 3.6, 1.8);
            TaskAreaPoints p = TaskAreaGeometry.Points(desk, new[] { desk }, new[] { Room() });
            Assert.Equal((0, 0), (p.RoomIndex, p.OutsideCount));
            Assert.All(p.Task, q => Assert.True(q.X > 2 && q.X < 3.6 && q.Y > 1 && q.Y < 1.8));
            Assert.Equal(2.8, p.Task.Average(q => q.X), 9);
            Assert.Equal(1.4, p.Task.Average(q => q.Y), 9);
            Assert.All(p.Surrounding, q => Assert.False(q.X > 2 && q.X < 3.6 && q.Y > 1 && q.Y < 1.8));
            Assert.InRange(p.Surrounding.Min(q => q.X), 1.5, 1.7);
            Assert.InRange(p.Surrounding.Max(q => q.Y), 2.1, 2.3);
            // Area of the strip with round corners: 2 (1.6 + 0.8) 0.5 + pi / 4
            Assert.InRange(p.Surrounding.Count * 1.28 / p.Task.Count, 3.185 * 0.93, 3.185 * 1.07);
        }

        [Fact]
        public void Points_KeepToTheRoomAndOffOtherTaskAreas()
        {
            TaskArea a = Desk("1", 4.6, 1, 5.8, 1.8), b = Desk("2", 3.4, 1, 4.6, 1.8);
            TaskAreaPoints p = TaskAreaGeometry.Points(a, new[] { a, b }, new[] { Room(), Room(6, 9) });
            Assert.All(p.Surrounding, q => Assert.True(q.X < 6 && !(q.X < 4.6 && q.Y > 1 && q.Y < 1.8)));

            // Partly behind the wall: the room with most of it counts
            TaskArea across = Desk("3", 5, 1, 6.4, 1.8);
            p = TaskAreaGeometry.Points(across, new[] { across }, new[] { Room(), Room(6, 9) });
            Assert.Equal(0, p.RoomIndex);
            Assert.True(p.OutsideCount > 0 && p.OutsideCount < p.Task.Count);
            Assert.Equal(-1, TaskAreaGeometry.Points(Desk("4", 20, 1, 21, 2), null, new[] { Room() }).RoomIndex);
            Assert.Empty(TaskAreaGeometry.Points(new TaskArea(), null, new[] { Room() }).Task);
        }

        [Fact]
        public void Outlines_FindEveryDeskInLinesPickedInAnyOrder()
        {
            IEnumerable<WallSegment2D> Lines(List<Vec2> ring) => ring.Select((p, i) => i % 2 == 0 ? new WallSegment2D { Start = p, End = ring[(i + 1) % ring.Count] } : new WallSegment2D { Start = ring[(i + 1) % ring.Count], End = p });
            List<WallSegment2D> lines = Lines(Box(0, 0, 1.6, 0.8)).Concat(Lines(Box(2, 0, 3, 0.8))).ToList();
            lines.Add(new WallSegment2D { Start = new Vec2(5, 5), End = new Vec2(6, 5) });
            lines = new[] { 7, 2, 8, 0, 5, 1, 4, 3, 6 }.Select(i => lines[i]).ToList();
            List<List<Vec2>> found = TaskAreaGeometry.Outlines(lines, out int open);
            Assert.Equal((2, 1), (found.Count, open));
            Assert.Equal(new[] { 0.8, 1.28 }, found.Select(o => Math.Round(new RoomPolygon { Vertices = o }.Area, 6)).OrderBy(x => x));
            Assert.All(found, o => Assert.Equal(4, o.Count));

            // Two desks that share a corner run round no single area
            Assert.Empty(TaskAreaGeometry.Outlines(Lines(Box(0, 0, 1, 1)).Concat(Lines(Box(1, 1, 2, 2))), out open));
            Assert.Equal(1, open);
        }

        // ---- the area ----------------------------------------------------------------------------------------------------

        [Fact]
        public void Fingerprint_FollowsTheTaskAreasShape_NotWhatTheyNeed()
        {
            var area = new AnalysisArea { Mode = CalculationMode.Normal };
            string none = AreaFingerprint.Compute(area);
            area.Normal.RequiredWallLx = 100;
            Assert.Equal(none, AreaFingerprint.Compute(area));
            area.Normal.TaskAreas.Add(Desk("1", 1, 1, 2, 2));
            string one = AreaFingerprint.Compute(area);
            Assert.NotEqual(none, one);
            area.Normal.TaskAreas[0].Name = "Desk";
            area.Normal.TaskAreas[0].RequiredAverageLx = 750;
            Assert.Equal(one, AreaFingerprint.Compute(area));
            area.Normal.TaskAreas[0].HeightM = 0.75;
            Assert.NotEqual(one, AreaFingerprint.Compute(area));
            string high = AreaFingerprint.Compute(area);
            AnalysisArea copy = area.DeepCopy();
            copy.Normal.TaskAreas[0].Outline[0] = new Vec2(0, 0);
            Assert.Equal(high, AreaFingerprint.Compute(area));
            Assert.NotEqual(high, AreaFingerprint.Compute(copy));
            area.Mode = CalculationMode.Emergency;
            string emergency = AreaFingerprint.Compute(area);
            area.Normal.TaskAreas.Clear();
            Assert.Equal(emergency, AreaFingerprint.Compute(area));
        }

        [Fact]
        public void Checklist_WarnsOfTaskAreasOutsideTheRooms()
        {
            string[] Titles(params TaskArea[] desks)
            {
                var i = new PreflightInput
                {
                    Mode = CalculationMode.Normal, Normal = new NormalLighting { RequiredAverageLx = 500, TaskAreas = desks.ToList() }, GridSpacingM = 0.5, ReceiverHeightM = 0.8,
                    MaintenanceFactor = 0.8, WallLineStyleCount = 1, Boundary = { Room() },
                    Luminaires = { new LuminaireInstance { Position = new Vec3(3, 2, 2.8) } }, IncludedLuminaires = { new LuminaireInstance { Position = new Vec3(3, 2, 2.8) } }
                };
                return RunPreflight.Check(i).Where(x => !x.IsOk && x.FixPage == "Zones").Select(x => x.Title).ToArray();
            }
            Assert.Empty(Titles(Desk("1", 1, 1, 2, 2)));
            Assert.Single(Titles(Desk("1", 1, 1, 2, 2), Desk("2", 20, 1, 21, 2)));
            Assert.Single(Titles(Desk("1", 5, 1, 6.5, 2)));
        }

        [Fact]
        public void Background_IsTheFloorUpToThreeMetresPastTheSurroundings_WithoutOtherTaskAreas()
        {
            var hall = new RoomPolygon { Name = "Hall", Vertices = Box(0, 0, 20, 12) };
            TaskArea a = Desk("1", 8, 5, 9.6, 5.8), b = Desk("2", 11, 5, 12.6, 5.8), table = Desk("3", 6, 5, 7, 6);
            table.Kind = TaskAreaKind.Surface;                  // takes nothing away
            List<Vec2> floor = TaskAreaGeometry.FloorPoints(hall);
            double cell = 240.0 / floor.Count;
            List<Vec2> Of(params TaskArea[] all) => TaskAreaGeometry.Background(a, all, floor).Select(i => floor[i]).ToList();
            double Far(TaskArea t, Vec2 p) => TaskAreaGeometry.Distance(t.Outline, p);

            List<Vec2> alone = Of(a, table);
            Assert.All(alone, p => Assert.InRange(Far(a, p), 0.5, 3.5));
            // Two strips with round corners: 2 (1.6 + 0.8) w + pi w² for 3.5 and for 0.5 m
            Assert.InRange(alone.Count * cell, 52.10 * 0.97, 52.10 * 1.03);
            List<Vec2> both = Of(a, b, table);
            Assert.True(both.Count < alone.Count);
            Assert.All(both, p => Assert.True(Far(b, p) > 0.5 && !(p.X > 11 && p.X < 12.6 && p.Y > 5 && p.Y < 5.8)));

            // The room's walls end it, and a closet has none
            TaskArea desk = Desk("4", 0.5, 0.5, 2.1, 1.3);
            Assert.Empty(TaskAreaGeometry.Background(desk, new[] { desk }, TaskAreaGeometry.FloorPoints(new RoomPolygon { Vertices = Box(0, 0, 2.6, 1.8) })));
            Assert.Empty(TaskAreaGeometry.Background(table, new[] { a, table }, floor));
        }

        // ---- the verdict ----------------------------------------------------------------------------------------------------

        static CalculationJobOutput Output(LightLevel desk, LightLevel around, double? factor = 0.8, RoomLight light = null, LightLevel background = null, int? backgroundPoints = 0)
        {
            var o = new CalculationJobOutput
            {
                JobId = "j", Engine = RoomLightingEngine.EngineId, MaintenanceFactor = factor, Rooms = { Room() }, Quantities = { ResultQuantity.Illuminance, ResultQuantity.Ugr },
                Results = new double[] { 100, 300, 500 }.Select((e, i) => new ReceiverResult { ReceiverIndex = i, RoomIndex = 0, Position = new Vec3(1 + i, 2, 0.8), Values = new[] { e, 16 } }).ToList()
            };
            if (light != null) o.RoomLights.Add(light);
            if (desk != null) o.TaskAreas.Add(new TaskAreaResult { TaskAreaId = "d", RoomIndex = 0, HeightM = 0.75, PointCount = 28, SurroundingPointCount = 60, Task = desk, Surrounding = around, BackgroundPointCount = backgroundPoints, Background = background, LowestAt = new Vec2(2.1, 1.1) });
            return o;
        }

        static NormalLighting Required(double? lux = 500, double? u0 = 0.6)
        {
            TaskArea desk = Desk("Desk 1", 2, 1, 3.6, 1.8);
            desk.Id = "d";
            return new NormalLighting { RequiredAverageLx = lux, RequiredUniformity = u0, TaskAreas = { desk } };
        }

        static RoomAssessment Assess(CalculationJobOutput o, NormalLighting n, bool outdated = false) =>
            En12464.Assess(RoomStatisticsCalculator.Compute(null, o).Single(), o, n, outdated, En);

        [Theory]
        [InlineData(1000, 500)]
        [InlineData(750, 500)]
        [InlineData(500, 300)]
        [InlineData(300, 200)]
        [InlineData(200, 150)]
        [InlineData(150, 150)]
        [InlineData(100, 100)]
        [InlineData(400, 200)]        // between two steps: the lower one
        public void Surroundings_NeedTheStandardsSteps(double task, double around) => Assert.Equal(around, En12464.SurroundingLx(task));

        [Theory]
        [InlineData(500, 300, 300, 120, true, true)]
        [InlineData(499.9, 400, 300, 120, false, true)]
        [InlineData(500, 299, 300, 120, false, true)]       // uniformity 0.598
        [InlineData(500, 300, 299, 200, true, false)]
        [InlineData(500, 300, 300, 119, true, false)]       // uniformity 0.397
        public void TaskArea_IsJudgedWithItsSurroundings_InsteadOfTheWholeRoom(double task, double lowest, double around, double lowestAround, bool taskPasses, bool aroundPasses)
        {
            // Over the whole room the average is 300 lx and the uniformity 0.33: it does not count
            RoomAssessment a = Assess(Output(Level(task, lowest), Level(around, lowestAround)), Required());
            Assert.Equal(new[] { taskPasses, aroundPasses }, a.Results.Select(r => r.Passed));
            Assert.Equal(taskPasses && aroundPasses ? RoomOutcome.Pass : RoomOutcome.Fail, a.Outcome);
            Assert.All(a.Results, r => Assert.Contains("Desk 1", r.Name));
        }

        [Theory]
        [InlineData(500, 100)]
        [InlineData(300, 66.7)]
        [InlineData(100, 33.3)]
        public void Background_NeedsAThirdOfWhatTheSurroundingsNeed(double task, double background) => Assert.Equal(background, En12464.BackgroundLx(En12464.SurroundingLx(task)));

        [Theory]
        [InlineData(100, 10, true)]
        [InlineData(99.9, 50, false)]
        [InlineData(100, 9.9, false)]
        public void Background_IsJudged(double average, double lowest, bool passes)
        {
            CalculationJobOutput o = Output(Level(500, 300), Level(300, 120), background: Level(average, lowest), backgroundPoints: 90);
            RoomAssessment a = Assess(o, Required());
            Assert.Equal(new[] { true, true, passes }, a.Results.Select(r => r.Passed));
            Assert.Equal("≥ 100 lx, U0 ≥ 0.1", a.Results[2].Target);
            Assert.Equal(passes ? RoomOutcome.Pass : RoomOutcome.Fail, a.Outcome);
            Assert.Contains($"; background {En12464.Lux(average, 100)} lx (≥ 100), uniformity", En12464.Line(En12464.TaskAreas(o, Required(), null, true, En).Single()));
        }

        [Fact]
        public void Background_OfAnOlderResult_GivesNoPass_ButAFailStays()
        {
            RoomAssessment a = Assess(Output(Level(500, 300), Level(300, 120), backgroundPoints: null), Required());
            Assert.Equal((RoomOutcome.NotAssessed, RoomNotAssessedReason.OlderResult), (a.Outcome, a.Reason));
            Assert.Equal(RoomOutcome.Fail, Assess(Output(Level(400, 300), Level(300, 120), backgroundPoints: null), Required()).Outcome);
            // A room that ends before the background area begins has none to judge
            Assert.Equal(RoomOutcome.Pass, Assess(Output(Level(500, 300), Level(300, 120)), Required()).Outcome);
        }

        [Fact]
        public void TaskArea_HasItsOwnRequiredValues_AndNeedsAFactor()
        {
            CalculationJobOutput o = Output(Level(600, 400), Level(400, 200));
            NormalLighting n = Required();
            n.TaskAreas[0].RequiredAverageLx = 750;
            Assert.Equal(RoomOutcome.Fail, Assess(o, n).Outcome);
            Assert.Equal(new[] { "≥ 750 lx, U0 ≥ 0.6", "≥ 500 lx, U0 ≥ 0.4" }, Assess(o, n).Results.Select(r => r.Target));
            n.TaskAreas[0].RequiredAverageLx = 600;
            Assert.Equal(RoomOutcome.Pass, Assess(o, n).Outcome);

            // Only the desk asks for something
            n.RequiredAverageLx = n.RequiredUniformity = null;
            Assert.Equal(RoomOutcome.Pass, Assess(o, n).Outcome);
            Assert.Equal(RoomNotAssessedReason.NoMaintenanceFactor, Assess(Output(Level(600, 400), null, null), n).Reason);
            Assert.Equal(RoomNotAssessedReason.Outdated, Assess(o, n, true).Reason);
            Assert.Equal(RoomOutcome.NotAssessed, En12464.TaskAreas(o, n, null, false, En).Single().Outcome);
            Assert.Equal("600.0 lx (≥ 600), uniformity 0.66; around it 400.0 lx (≥ 300), uniformity 0.50", En12464.Line(En12464.TaskAreas(o, n, null, true, En).Single()));
        }

        [Fact]
        public void CylindricalWallsAndCeiling_AreJudgedWhenRequired()
        {
            var light = new RoomLight { Cylindrical = Level(150, 15), Walls = Level(149.98, 60), Ceiling = Level(120, 11) };
            var n = new NormalLighting { RequiredCylindricalLx = 150, RequiredWallLx = 150, RequiredCeilingLx = 100 };
            RoomAssessment a = Assess(Output(null, null, 0.8, light), n);
            Assert.Equal(new[] { true, false, false }, a.Results.Select(r => r.Passed));       // walls too dark, ceiling too uneven
            Assert.Equal("149.9 lx, U0 0.40", a.Results[1].Value);
            Assert.Equal(RoomNotAssessedReason.NoMaintenanceFactor, Assess(Output(null, null, null, light), n).Reason);

            // A result of an older version does not have them
            RoomAssessment old = Assess(Output(null, null), n);
            Assert.Equal((RoomOutcome.NotAssessed, RoomNotAssessedReason.OlderResult), (old.Outcome, old.Reason));
        }

        // ---- the report --------------------------------------------------------------------------------------------------------

        [Theory]
        [InlineData(ReportLanguage.English, ReportLayout.RoomByRoom)]
        [InlineData(ReportLanguage.English, ReportLayout.ByArea)]
        [InlineData(ReportLanguage.Estonian, ReportLayout.RoomByRoom)]
        [InlineData(ReportLanguage.Estonian, ReportLayout.ByArea)]
        public void Report_ShowsTaskAreasSurfacesAndTheRoomType(ReportLanguage language, ReportLayout layout)
        {
            CalculationJobOutput o = Output(Level(512.3, 400), Level(420, 200), 0.8, new RoomLight { Cylindrical = Level(151.2, 80), Walls = Level(162.4, 60), Ceiling = Level(71.7, 30) }, Level(187.6, 60), 90);
            NormalLighting n = Required();
            RoomProfiles.ByKey("34.2").ApplyTo(n);
            var request = new ReportRequest
            {
                Options = { Language = language, Layout = layout },
                Areas =
                {
                    new ReportAreaData
                    {
                        AreaId = "a", AreaName = "A", Output = o, Required = n, Status = AreaResultStatus.Current,
                        Input = new CalculationJobInput { Mode = CalculationMode.Normal, Normal = n, Rooms = o.Rooms, MaintenanceFactor = 0.8 }
                    }
                }
            };
            ReportBuildResult r = ReportBuilder.Build(request);
            string text = string.Join("\n", r.Document.Blocks.Select(b => b is ParagraphBlock p ? p.Text : b is TableBlock t ? string.Join("\n", t.Rows.Select(x => string.Join(" | ", x.Cells))) : ""));
            foreach (string value in new[] { "Desk 1", "512.3", "420.0", "187.6", "151.2", "162.4", "71.7", RoomProfiles.ByKey("34.2").Text(language == ReportLanguage.Estonian) }) Assert.Contains(value, text);
            Assert.Contains(r.Document.Blocks.OfType<FigureBlock>(), f => f.Figure.Zones.Any(z => z.Name == "Desk 1"));
            Assert.Contains("162.4", ReportBuilder.SummaryCsv(r.Areas, new ReportText(language), CultureInfo.InvariantCulture));
        }

        // ---- the automation -----------------------------------------------------------------------------------------------------

        static AutomationRunRequest Parse(string json) => AutomationRunRequest.Parse(JObject.Parse(json.Replace('\'', '"')));
        const string Run = "{'rooms':['1'],'mode':'Normal','gridSpacingM':0.5,'heightM':0.8,'maintenanceFactor':0.8";

        [Fact]
        public void Automation_TakesARoomTypeAndTaskAreas()
        {
            var area = new AnalysisArea();
            AutomationRunRequest run = Parse(Run + ",'profile':'34.2','requiredAverageLx':750,'taskAreas':[{'points':[{'x':1,'y':1},{'x':2.6,'y':1},{'x':2.6,'y':1.8},{'x':1,'y':1.8}],'heightM':0.75}]}");
            Assert.Empty(run.ApplyTo(area, true));
            Assert.Equal((750, 19, 150), (area.Normal.RequiredAverageLx!.Value, area.Normal.HighestUgr!.Value, area.Normal.RequiredWallLx!.Value));
            JObject row = run.SettingsRow(area);
            Assert.Equal(("Task area 1", 0.75, 1.28), ((string)row["taskAreas"][0]["name"], (double)row["taskAreas"][0]["heightM"], (double)row["taskAreas"][0]["areaM2"]));
            Assert.DoesNotContain("requiredWallLx", row["notGiven"].Select(x => (string)x));

            Parse("{'area':'a'}").ApplyTo(area, false);
            Assert.Single(area.Normal.TaskAreas);               // missing keeps them
            Parse("{'area':'a','taskAreas':[]}").ApplyTo(area, false);
            Assert.Empty(area.Normal.TaskAreas);
            Assert.Equal(RoomProfiles.All.Count, AutomationTaskAreas.Profiles().Count);
        }

        [Theory]
        [InlineData(",'profile':'99'}", "no room type '99'")]
        [InlineData(",'taskAreas':{}}", "must be a list")]
        [InlineData(",'taskAreas':[{'name':'A'}]}", "Task area 1: 'points'")]
        [InlineData(",'taskAreas':[{'points':[{'x':0,'y':0},{'x':1,'y':0},{'x':2,'y':0}]}]}", "enclose no area")]
        [InlineData(",'taskAreas':[{'points':[{'x':0,'y':0},{'x':1,'y':0},{'x':1,'y':1}],'heightM':20}]}", "Task area 1: 'heightM'")]
        [InlineData(",'taskAreas':[{'points':[{'x':0,'y':0},{'x':1,'y':0},{'x':1,'y':1}],'lux':20}]}", "unknown field(s) lux")]
        public void Automation_RefusesWhatItCannotUse(string more, string why) =>
            Assert.Contains(why, Assert.Throws<AutomationRefusedException>(() => Parse(Run + more)).Message);

        [Fact]
        public void Automation_EmergencyHasNoTaskAreas() =>
            Assert.Throws<AutomationRefusedException>(() => Parse("{'area':'a','taskAreas':[]}").ApplyTo(new AnalysisArea(), false));

        [Fact]
        public void Automation_GivesTheResultsOfTaskAreasAndSurfaces()
        {
            CalculationJobOutput o = Output(Level(512.3, 400), Level(280, 200), 0.8, new RoomLight { Cylindrical = Level(151.2, 80), Walls = Level(162.4, 60) }, Level(187.6, 60), 90);
            var area = new AnalysisArea { Mode = CalculationMode.Normal, Normal = Required() };
            var input = new CalculationJobInput { Mode = CalculationMode.Normal, Normal = area.Normal, Rooms = o.Rooms, MaintenanceFactor = 0.8, Settings = new AnalysisSettings() };
            JToken room = AutomationResults.Row(input, o, area, true)["rooms"]!.Single();
            JToken desk = room["taskAreas"]!.Single();
            Assert.Equal((512.3, 280, 300, "Fail"), ((double)desk["averageLx"], (double)desk["surroundingAverageLx"], (double)desk["requiredSurroundingLx"], (string)desk["verdict"]));
            Assert.Equal((187.6, 0.31, 100, 0.1), ((double)desk["backgroundAverageLx"], (double)desk["backgroundUniformity"], (double)desk["requiredBackgroundLx"], (double)desk["requiredBackgroundUniformity"]));
            Assert.Equal((151.2, 162.4), ((double)room["cylindricalLx"], (double)room["wallLx"]));
            Assert.Equal(JTokenType.Null, room["ceilingLx"]!.Type);
            Assert.Equal("Fail", (string)room["verdict"]);
            Assert.Equal("NotAssessed", (string)AutomationResults.Row(input, o, area, false)["rooms"]![0]!["taskAreas"]![0]!["verdict"]);
        }
    }
}
