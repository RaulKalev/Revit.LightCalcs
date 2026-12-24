using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LightCalcs.Automation;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Report;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>Calculation surfaces the user draws, and stairs calculated on their treads.</summary>
    public class StairAndSurfaceTests
    {
        const double Rise = 0.17, Going = 0.28;

        static List<Vec2> Box(double x1, double y1, double x2, double y2) => new List<Vec2> { new Vec2(x1, y1), new Vec2(x2, y1), new Vec2(x2, y2), new Vec2(x1, y2) };
        static RoomPolygon Hall() => new RoomPolygon { Name = "Hall", Vertices = Box(0, 0, 8, 6) };

        /// <summary>A straight flight up along +Y from y = 1, 1.2 m wide, with a landing of 1.2 m on top.</summary>
        static List<(double Z, List<Vec2> Outline)> Flight(int steps, double x = 0, double from = 0, double nosing = 0)
        {
            var faces = Enumerable.Range(0, steps).Select(i => (from + (i + 1) * Rise, Box(x, 1 + i * Going - nosing, x + 1.2, 1 + (i + 1) * Going))).ToList();
            faces.Add((from + (steps + 1) * Rise, Box(x, 1 + steps * Going - nosing, x + 1.2, 2.2 + steps * Going)));
            return faces;
        }

        static string TestFile(string name) => Path.Combine(AppContext.BaseDirectory, "Data", name);

        static ComputeSource Light(double x, double y, double z, double level = 0, string file = "LC-TEST-A.ldt") => JobInputBuilder.BuildSource(
            new LuminaireInstance { Position = new Vec3(x, y, z), FacingDirection = new Vec3(0, 1, 0), LevelName = "L", LevelElevationM = level },
            new LuminaireTypeMapping { PhotometricFilePath = TestFile(file), Mounting = MountingType.Ceiling }, "Test : Type");

        // ---- reading -------------------------------------------------------------------------------------------------

        [Fact]
        public void Treads_AreFoundInAnyOrder_WithTheirRiseAndTheWayUp()
        {
            var faces = Flight(8);
            faces.Reverse();
            List<StairTread> t = StairGeometry.Treads(faces);
            Assert.Equal(9, t.Count);
            Assert.Equal(t.OrderBy(x => x.ElevationM), t);
            Assert.All(t, x => Assert.Equal(Rise, x.RiseM, 9));
            Assert.All(t.Take(8), x => { Assert.False(x.IsLanding); Assert.Equal(1, x.Up.Y, 9); });
            Assert.True(t[8].IsLanding);
        }

        [Fact]
        public void Treads_LeaveOutTheStructureUnderAFinish_AndWhatNoStepLeadsTo()
        {
            var faces = Flight(5);
            faces.AddRange(Flight(5).Select(f => (f.Z - 0.03, f.Outline)));       // the concrete under 3 cm of stone
            faces.AddRange(Flight(5));                                            // and the same solid twice
            faces.Add((1.1, Box(5, 5, 5.4, 5.4)));                                // the top of a post far away
            faces.Add((0.17, Box(0, 1, 1.2, 1.02)));                              // a strip on the front edge
            List<StairTread> t = StairGeometry.Treads(faces);
            Assert.Equal(6, t.Count);
            Assert.Equal(Enumerable.Range(1, 6).Select(i => Math.Round(i * Rise, 6)), t.Select(x => Math.Round(x.ElevationM, 6)));
            Assert.Empty(StairGeometry.Treads(null));
        }

        [Fact]
        public void Treads_WithNosing_AreStillSeparateTreads() => Assert.Equal(9, StairGeometry.Treads(Flight(8, nosing: 0.03)).Count);

        [Fact]
        public void OnStorey_TakesTheTreadsUpToTheNextFloor()
        {
            List<StairTread> t = StairGeometry.Treads(Flight(30));
            Assert.All(StairGeometry.OnStorey(t, 0, 3.0), x => Assert.InRange(x.ElevationM, 0, 3.05));
            Assert.All(StairGeometry.OnStorey(t, 3.0, null), x => Assert.True(x.ElevationM > 2.9));
        }

        [Fact]
        public void Top_IsTheTableTop_NotTheLampOnIt()
        {
            var faces = new List<(double, List<Vec2>)> { (0.74, Box(0, 0, 1.6, 0.8)), (0.1, Box(0, 0, 1.6, 0.8)), (1.2, Box(0.2, 0.2, 0.4, 0.4)) };
            Assert.Equal(0.74, StairGeometry.Top(faces)!.Value.Z);
            Assert.Null(StairGeometry.Top(new List<(double, List<Vec2>)>()));
        }

        [Fact]
        public void Fullest_TakesTheFinishedStair_NotItsConcreteParts()
        {
            var finished = Flight(8);
            var concrete = Flight(4).Select(f => (f.Z - 0.025, f.Outline)).ToList();
            var landing = new List<(double, List<Vec2>)> { (1.4, Box(0, 3, 2, 5)) };
            Assert.Same(finished, StairGeometry.Fullest(new[] { concrete, landing, finished }, 0, 3));
            // As many treads: the higher ones are the finish
            var same = Flight(8).Select(f => (f.Z - 0.025, f.Outline)).ToList();
            Assert.Same(finished, StairGeometry.Fullest(new[] { same, finished }, 0, 3));
            Assert.Null(StairGeometry.Fullest(new[] { landing }, 0, 3));
            Assert.Null(StairGeometry.Fullest(new[] { finished }, 10, null));
        }

        [Fact]
        public void TopAt_TakesTheTableUnderTheClick_NotTheChairOrTheCupboard()
        {
            List<(double, List<Vec2>)> Thing(double z, List<Vec2> outline) => new List<(double, List<Vec2>)> { (z, outline) };
            var here = new[] { Thing(0.45, Box(0.4, 0.4, 0.8, 0.8)), Thing(0.72, Box(0, 0, 1.2, 0.6)), Thing(2.3, Box(0, 0, 3, 3)), Thing(0.74, Box(4, 0, 6, 2)) };
            Assert.Equal(0.72, StairGeometry.TopAt(here, new Vec2(0.6, 0.5), 0)!.Value.Z);
            Assert.Equal(0.72, StairGeometry.TopAt(here, new Vec2(0, -0.03), 0)!.Value.Z);      // the linked drawing is a little off
            Assert.Null(StairGeometry.TopAt(here, new Vec2(3, 3), 0));
        }

        // ---- drawing -------------------------------------------------------------------------------------------------

        [Fact]
        public void TwoCorners_MakeARectangleAlongTheView()
        {
            List<Vec2> flat = StairGeometry.Drawn(new[] { new Vec2(1, 1), new Vec2(3, 2) }, new Vec2(1, 0));
            Assert.Equal(2, new RoomPolygon { Vertices = flat }.Area, 9);
            double c = Math.Sqrt(0.5);
            List<Vec2> turned = StairGeometry.Drawn(new[] { new Vec2(0, 0), new Vec2(2, 0) }, new Vec2(c, c));
            Assert.Equal(2, new RoomPolygon { Vertices = turned }.Area, 9);       // a square on its corner
            Assert.Null(StairGeometry.Drawn(new[] { new Vec2(0, 0), new Vec2(2, 0) }, new Vec2(1, 0)));
        }

        [Fact]
        public void MoreCorners_GoAround_AndMayNotCross()
        {
            var l = new[] { new Vec2(0, 0), new Vec2(2, 0), new Vec2(2, 1), new Vec2(1, 1), new Vec2(1, 2), new Vec2(0, 2), new Vec2(0, 0) };
            Assert.Equal(6, StairGeometry.Drawn(l, new Vec2(1, 0)).Count);
            Assert.Null(StairGeometry.Drawn(new[] { new Vec2(0, 0), new Vec2(2, 2), new Vec2(2, 0), new Vec2(0, 1) }, new Vec2(1, 0)));
            Assert.Null(StairGeometry.Drawn(new[] { new Vec2(0, 0) }, new Vec2(1, 0)));
        }

        // ---- points and shade ----------------------------------------------------------------------------------------

        [Fact]
        public void RoutePoints_AreOnTheFrontEdgesAndTheMiddles()
        {
            List<StairTread> treads = StairGeometry.Treads(Flight(4)).Where(t => !t.IsLanding).ToList();
            var centre = new List<int>();
            List<Vec3> p = StairGeometry.RoutePoints(treads, centre);
            Assert.Equal(4 * 2 * 5, p.Count);                                     // the middle 0.6 m of 1.2 m, every 0.15 m
            Assert.Equal(8, centre.Count);
            Assert.All(centre, i => Assert.Equal(0.6, p[i].X, 9));
            Assert.Equal(0.3, p.Min(q => q.X), 9);
            var first = p.Where(q => Math.Abs(q.Z - Rise) < 1e-9).Select(q => Math.Round(q.Y, 6)).Distinct().OrderBy(y => y);
            Assert.Equal(new[] { 1.01, 1.14 }, first);
            Assert.All(StairGeometry.AveragePoints(treads), q => Assert.InRange((q.Y - 1) % Going, Going / 2 - 1e-9, Going / 2 + 1e-9));
        }

        [Fact]
        public void Shade_TreadsAndRisersBlock_ButNotWhatIsOnThem()
        {
            List<StairShade> s = StairShade.Of(StairGeometry.Treads(Flight(8)));
            Vec3 on = new Vec3(0.6, 1.14, Rise);
            Assert.False(StairShade.IsBlocked(new Vec3(0.6, 1.14, 3), on, s));
            Assert.False(StairShade.IsBlocked(new Vec3(0.6, 0, 1), on, s));
            Assert.True(StairShade.IsBlocked(new Vec3(0.6, 3, 1.0), on, s));                                   // from under the flight, through the risers
            Assert.True(StairShade.IsBlocked(new Vec3(0.6, 3, Rise + 0.05), on, s));                           // lower than the next tread
            Assert.True(StairShade.IsBlocked(new Vec3(0.6, 2, 3), new Vec3(0.6, 2, 0), s));                    // the floor under the flight
            Assert.False(StairShade.IsBlocked(new Vec3(0.6, 2, 3), new Vec3(0.6, 2, 0), null));
            Assert.False(StairShade.IsBlocked(new Vec3(3, 2, 3), new Vec3(3, 2, 0), s));
        }

        static CalculationJobOutput Run(CalculationJobInput input)
        {
            CalculationJobOutput o = JobRunner.Compute(input, CancellationToken.None, null);
            Assert.True(o.Status == CalculationStatus.Completed, o.Error);
            return o;
        }

        // ---- emergency lighting --------------------------------------------------------------------------------------

        static CalculationJobOutput Emergency(IEnumerable<CalculationZone> zones, params ComputeSource[] lights)
        {
            var input = new CalculationJobInput
            {
                Rooms = { Hall() }, Sources = lights.ToList(), Settings = new AnalysisSettings(), Receivers = { new ReceiverPoint(new Vec3(7, 5, 0), 0) { RoomIndex = 0 } }
            };
            JobInputBuilder.ApplyAreaState(input, new AnalysisArea { Zones = zones.ToList(), MaintenanceFactor = 1 });
            return Run(input);
        }

        static CalculationZone Stairs(List<StairTread> treads) =>
            new CalculationZone { Id = "s", Name = "Stairs", Kind = ZoneKind.Stairs, Treads = treads, Outline = StairGeometry.Around(treads) };

        [Fact]
        public void Stairs_AreJudgedAsARoute_WithTheIntensityLimitInEveryDirection()
        {
            CalculationJobOutput o = Emergency(new[] { Stairs(StairGeometry.Treads(Flight(8))) }, Light(0.6, 1.5, 3.5), Light(0.6, 3.5, 4));
            ZoneAssessment a = En1838.Assess(o).Single();
            Assert.Equal(RoomOutcome.Pass, a.Outcome);
            Assert.Equal("5.1.1", a.Minimum.Clause);
            Assert.NotNull(a.SecondLuminaire);
            Assert.Equal(31.831, a.Glare.Value, 2);                               // straight down, not at 60 degrees (15.9 cd)

            // The height above the tread under the luminaire (the second one), or above the nearest one (the landing at the top, 1.53 m)
            Assert.Equal(new[] { 2.47, 3.16 }, a.Zone.Luminaires.Select(l => Math.Round(l.HeightM, 6)).OrderBy(h => h));
        }

        [Fact]
        public void Stairs_TakeALuminaireOfTheNextLevelOnlyWhenItHangsOverThem()
        {
            List<StairTread> t = StairGeometry.Treads(Flight(16));
            double Lowest(double x) => En1838.Assess(Emergency(new[] { Stairs(t) }, Light(x, 3, 5.7, 2.9), Light(7.5, 5.5, 0.1))).Single().Zone.Summary.Min;
            Assert.True(Lowest(0.6) > 0);
            Assert.Equal(0, Lowest(4));
        }

        [Fact]
        public void FloorInsideAStair_IsTheStepAboveIt_UnlessOneCanWalkUnderIt()
        {
            double Under(double light, List<StairTread> t)
            {
                var input = new CalculationJobInput
                {
                    Rooms = { Hall() }, Sources = { Light(0.6, 1.5, light) }, Settings = new AnalysisSettings(), Receivers = { new ReceiverPoint(new Vec3(0.6, 1.5, 0), 0) { RoomIndex = 0 } }
                };
                JobInputBuilder.ApplyAreaState(input, new AnalysisArea { Zones = { Stairs(t) }, MaintenanceFactor = 1 });
                return Run(input).Results.Single().Values[0];
            }
            Assert.Equal(31.831 / (3.16 * 3.16), Under(3.5, StairGeometry.Treads(Flight(8))), 1);          // the step is 0.34 m up
            Assert.Equal(0, Under(5.5, StairGeometry.Treads(Flight(8, from: 2))));                         // 2.34 m: the floor, in its shade
        }

        [Fact]
        public void Surface_HasValuesAtItsHeightAndNoVerdict_AndChangesNoOtherZone()
        {
            var open = new CalculationZone { Id = "o", Name = "Floor", Kind = ZoneKind.OpenArea, Outline = Box(0, 0, 8, 6) };
            var desk = new CalculationZone { Id = "d", Name = "Desk", Kind = ZoneKind.General, TaskHeightM = 0.8, Outline = Box(3.5, 2.5, 4.5, 3.5) };
            CalculationJobOutput with = Emergency(new[] { open, desk }, Light(4, 3, 2.8)), without = Emergency(new[] { open }, Light(4, 3, 2.8));
            ZoneAssessment a = En1838.Assess(with).Single(z => z.Zone.ZoneId == "d");
            Assert.Equal((RoomOutcome.NotAssessed, ZoneNotAssessedReason.NoRule), (a.Outcome, a.Reason));
            Assert.Equal(0.8, a.Zone.HeightM);
            Assert.InRange(a.Zone.Summary.Max, 31.831 / 4 * 0.97, 31.831 / 4 * 1.0001);
            Assert.Equal(without.ZoneResults.Single().Values, with.ZoneResults.Single(z => z.ZoneId == "o").Values);
        }

        // ---- normal lighting -----------------------------------------------------------------------------------------

        static (CalculationJobInput In, CalculationJobOutput Out) Normal(NormalLighting n)
        {
            RoomPolygon hall = Hall();
            var input = new CalculationJobInput
            {
                Mode = CalculationMode.Normal, Normal = n, MaintenanceFactor = 0.8, Rooms = { hall }, Settings = new AnalysisSettings { ReceiverHeightM = 0, GridSpacingM = 1 }, Sources = { Light(2, 3, 4, file: "LC-TEST-C.ies"), Light(6, 3, 4, file: "LC-TEST-C.ies") },
                Receivers = { new ReceiverPoint(new Vec3(4, 3, 0), 0) { RoomIndex = 0 }, new ReceiverPoint(new Vec3(1, 1, 0), 1) { RoomIndex = 0 } }
            };
            return (input, Run(input));
        }

        static NormalLighting Required(params TaskArea[] parts) =>
            new NormalLighting { CeilingHeightM = 4.2, RequiredAverageLx = 1, RequiredUniformity = 0.01, HighestUgr = 28, TaskAreas = parts.ToList() };

        static TaskArea Part(List<StairTread> treads) => new TaskArea { Id = "s", Name = "Stairs", Kind = TaskAreaKind.Stairs, Treads = treads, Outline = StairGeometry.Around(treads) };

        static RoomAssessment Judge((CalculationJobInput In, CalculationJobOutput Out) run) =>
            En12464.Assess(RoomStatisticsCalculator.Compute(run.In, run.Out).Single(), run.Out, run.In.Normal, false, new ReportText(ReportLanguage.English));

        [Fact]
        public void Surface_LeavesTheRoomsVerdictAlone_UntilItHasValuesOfItsOwn()
        {
            var desk = new TaskArea { Id = "d", Name = "Desk", Kind = TaskAreaKind.Surface, HeightM = 0.75, Outline = Box(3, 2, 4, 3) };
            RoomAssessment without = Judge(Normal(Required())), with = Judge(Normal(Required(desk)));
            Assert.Equal(without.Results.Select(r => (r.Name, r.Value, r.Passed)), with.Results.Select(r => (r.Name, r.Value, r.Passed)));

            var run = Normal(Required(desk));
            Assert.Null(run.Out.TaskAreas.Single().Surrounding);
            Assert.Equal(0.75, run.Out.TaskAreas.Single().HeightM);
            run.In.Normal.TaskAreas[0].RequiredAverageLx = 100000;
            RoomAssessment own = Judge(run);
            Assert.Equal(without.Results.Count + 1, own.Results.Count);
            Assert.Equal(RoomOutcome.Fail, own.Outcome);
        }

        [Fact]
        public void Stairs_AreJudgedBesideTheFloor_AndNotWhenPartOfThemIsAboveTheCeiling()
        {
            List<StairTread> t = StairGeometry.Treads(Flight(8));
            var run = Normal(Required(Part(t)));
            RoomAssessment a = Judge(run);
            Assert.Contains(a.Results, r => r.Name == "Stairs “Stairs”");
            Assert.Contains(a.Results, r => r.Name == new ReportText(ReportLanguage.English).CritEm);
            Assert.Equal(0, run.Out.TaskAreas.Single().LeftOutCount);

            NormalLighting low = Required(Part(t));
            low.CeilingHeightM = 1;
            run = Normal(low);
            Assert.True(run.Out.TaskAreas.Single().LeftOutCount > 0);
            Assert.Contains(run.Out.Warnings, w => w.Contains("above the room's ceiling"));
            Assert.NotEqual(RoomOutcome.Pass, Judge(run).Outcome);
        }

        [Fact]
        public void Stairs_ShadeTheirOwnTreadsOnly()
        {
            // The floor and a desk get the same light with and without the stair
            var desk = new TaskArea { Id = "d", Name = "Desk", HeightM = 0.75, Outline = Box(3, 2, 4, 3) };
            CalculationJobOutput with = Normal(Required(desk, Part(StairGeometry.Treads(Flight(8))))).Out, without = Normal(Required(desk)).Out;
            Assert.Equal(without.Results.Select(r => r.Values[0]), with.Results.Select(r => r.Values[0]));
            Assert.Equal(without.TaskAreas[0].Task.AverageLx, with.TaskAreas[0].Task.AverageLx);
        }

        // ---- storing, fingerprint, automation ------------------------------------------------------------------------

        [Fact]
        public void StairsAndSurfaces_AreStoredAndCopied_AndOldAreasStayAsTheyWere()
        {
            List<StairTread> t = StairGeometry.Treads(Flight(3));
            TaskArea part = JsonConvert.DeserializeObject<TaskArea>(JsonConvert.SerializeObject(Part(t)));
            Assert.Equal((TaskAreaKind.Stairs, 4), (part.Kind, part.Treads.Count));
            Assert.Equal(1, part.Treads[0].Up.Y, 9);
            TaskArea copy = part.Clone();
            copy.Treads[0].Outline.Clear();
            Assert.Equal(4, part.Treads[0].Outline.Count);
            CalculationZone zone = JsonConvert.DeserializeObject<CalculationZone>(JsonConvert.SerializeObject(Stairs(t)));
            Assert.Equal(4, zone.Clone().Treads.Count);
            Assert.DoesNotContain("Treads", JsonConvert.SerializeObject(new TaskArea()));
            Assert.Equal(TaskAreaKind.Task, JsonConvert.DeserializeObject<TaskArea>("{\"Name\":\"Desk 1\"}").Kind);
        }

        [Fact]
        public void Fingerprint_FollowsTheKindTheHeightAndTheTreads()
        {
            string Of(TaskArea a) => AreaFingerprint.Compute(new AnalysisArea { Mode = CalculationMode.Normal, Normal = new NormalLighting { TaskAreas = { a } } });
            TaskArea Area(TaskAreaKind kind) => new TaskArea { Id = "a", Name = "A", Kind = kind, Outline = Box(0, 0, 1, 1) };
            Assert.NotEqual(Of(Area(TaskAreaKind.Task)), Of(Area(TaskAreaKind.Surface)));
            List<StairTread> t = StairGeometry.Treads(Flight(3));
            string before = Of(Part(t));
            t[0].ElevationM += 0.01;
            Assert.NotEqual(before, Of(Part(t)));
        }

        [Fact]
        public void Automation_TakesSurfaces_AndKeepsStairs()
        {
            List<TaskArea> wanted = AutomationTaskAreas.ParseList(JArray.Parse("[{'kind':'surface','points':[{'x':0,'y':0},{'x':1,'y':0},{'x':1,'y':1}]}]"));
            Assert.Equal((TaskAreaKind.Surface, "Surface 1"), (wanted.Single().Kind, wanted.Single().Name));
            Assert.Throws<AutomationRefusedException>(() => AutomationTaskAreas.ParseList(JArray.Parse("[{'kind':'Stairs','points':[{'x':0,'y':0},{'x':1,'y':0},{'x':1,'y':1}]}]")));
            TaskArea stairs = Part(StairGeometry.Treads(Flight(3)));
            List<TaskArea> now = AutomationTaskAreas.Replace(new List<TaskArea> { new TaskArea { Name = "Old" }, stairs }, wanted);
            Assert.Equal(new[] { "Surface 1", "Stairs" }, now.Select(x => x.Name));
            JToken row = AutomationTaskAreas.Rows(now)[1];
            Assert.Equal((3, 1), ((int)row["treads"]!, (int)row["landings"]!));
        }

        // ---- plan and report -----------------------------------------------------------------------------------------

        [Fact]
        public void Plans_ShowEachTread_AndTheWholeSurface()
        {
            List<StairTread> t = StairGeometry.Treads(Flight(3));
            Assert.Equal(4, PlanFigureBuilder.Zones(new[] { Stairs(t) }, null).Single().Evaluated.Count);
            Assert.Equal(4, PlanFigureBuilder.TaskAreas(new[] { Part(t) }, null).Single().Evaluated.Count);
            var desk = new CalculationZone { Kind = ZoneKind.General, Outline = Box(0, 0, 0.8, 0.8) };
            Assert.Equal(desk.Outline, PlanFigureBuilder.Zones(new[] { desk }, null).Single().Evaluated.Single());
        }
    }
}
