using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LightCalcs.Automation;
using LightCalcs.Compute;
using LightCalcs.Domain;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>Calculating layouts that are not in the model through the automation API, without Revit.</summary>
    [Collection("ProjectStore")]
    public class AutomationTrialTests
    {
        static readonly string LightFile = Path.Combine(AppContext.BaseDirectory, "Data", "LC-TEST-A.ldt");
        const string Settings = "'mode':'Normal','gridSpacingM':0.5,'heightM':0.8,'maintenanceFactor':0.8,'requiredAverageLx':1";

        static JObject Json(string json) => JObject.Parse(json.Replace('\'', '"'));
        static AutomationTrialRequest Parse(string more = "", string layouts = "[{'columns':3,'rows':2}]", string settings = Settings) =>
            AutomationTrialRequest.Parse(Json($"{{'operation':'tryLayout','room':'204','type':'F : A','mountingHeightM':2.8,{settings},'layouts':{layouts}{more}}}"));
        static AutomationRefusedException Refused(Action a) => Assert.Throws<AutomationRefusedException>(a);

        static ModelRoom Room(params Vec2[] corners) => new ModelRoom
        {
            Key = "|204", Number = "204", Name = "Class", LevelName = "02", FloorElevationM = 3, LevelElevationM = 3,
            Loops = { corners.Select((c, i) => new ModelRoomEdge { A = c, B = corners[(i + 1) % corners.Length], ElementName = "Wall" }).ToList() }
        };
        static ModelRoom Room6x4() => Room(new Vec2(10, 0), new Vec2(16, 0), new Vec2(16, 4), new Vec2(10, 4));

        static LuminaireTypeGroup Type(string name = "A") =>
            new LoadedLuminaireType { FamilyName = "F", TypeName = name }.ToGroup(new[] { new LuminaireTypeMapping { TypeKey = "F : " + name, PhotometricFilePath = LightFile } });

        static AnalysisArea Area(ModelRoom room, params LuminaireTypeGroup[] inRoom)
        {
            var area = new AnalysisArea { LuminaireGroups = inRoom.ToList() };
            AutomationAreas.TakeRooms(area, new List<ModelRoom> { room });
            return area;
        }

        static TrialCase Case(AutomationTrialRequest wanted, AnalysisArea area, TrialLayout layout)
        {
            LayoutPlaces places = layout.In(area.BoundaryRooms[0]);
            AnalysisArea trial = wanted.Place(area, Type(), 0, "02", places);
            return new TrialCase
            {
                Layout = layout, Places = places, Area = trial, Input = JobInputBuilder.FromArea(trial, "job_1", "k", "k", CalculationQuality.Full),
                Place = new TrialPlacing { TypeId = 7, PlacementType = "OneLevelBased", LevelName = "02", LevelElevationM = 3 }.Row(places, 5.8, wanted.RotationDeg)
            };
        }

        static JObject Finished(AutomationTrial t)
        {
            Assert.True(SpinWait.SpinUntil(() => !t.IsRunning, 60000));
            return t.Row();
        }

        [Theory]
        [InlineData(",'rooms':['1']", "Unknown field(s): rooms")]
        [InlineData(",'leaveOutTypes':[]", "Unknown field(s): leaveOutTypes")]
        [InlineData(",'rotationDeg':'x'", "must be a number")]
        [InlineData(",'keepTypes':'x'", "must be a list")]
        public void WrongFields_AreRefused(string more, string why) => Assert.Contains(why, Refused(() => Parse(more)).Message);

        [Theory]
        [InlineData("[]", "list of 1 to 12")]
        [InlineData("[{'columns':3}]", "Layout 1: 'rows' must be a whole number")]
        [InlineData("[{'columns':1,'rows':1},{'columns':0,'rows':1}]", "Layout 2: 'columns'")]
        [InlineData("[{'columns':1.5,'rows':1}]", "'columns' must be a whole number")]
        [InlineData("[{'columns':100,'rows':6}]", "at most 500")]
        [InlineData("[{'columns':1,'rows':1,'step':2}]", "unknown field(s) step")]
        [InlineData("[{'columns':1,'points':[{'x':1,'y':1}]}]", "either 'columns' and 'rows' or 'points'")]
        [InlineData("[{'points':[{'x':1}]}]", "'x' and 'y' in metres")]
        [InlineData("[{'points':[1]}]", "'x' and 'y' in metres")]
        [InlineData("[3]", "Layout 1: give")]
        public void WrongLayouts_AreRefused(string layouts, string why) => Assert.Contains(why, Refused(() => Parse("", layouts)).Message);

        [Fact]
        public void EmergencyLighting_IsNotTried() =>
            Assert.Contains("Normal lighting", Refused(() => Parse(settings: "'mode':'Emergency','gridSpacingM':1,'heightM':0,'maintenanceFactor':0.8,'requiredAverageLx':1")).Message);

        [Fact]
        public void NothingIsFilledInForTheUser()
        {
            string[] Missing(string json, params LuminaireTypeGroup[] inRoom) =>
                AutomationTrialRequest.Parse(Json(json)).ApplyTo(Area(Room6x4(), inRoom)).Select(m => m.Field).ToArray();
            Assert.Equal(new[] { "gridSpacingM", "heightM", "maintenanceFactor", "requiredAverageLx, requiredUniformity, highestUgr", "type", "mountingHeightM" }, Missing("{'room':'204','layouts':[{'columns':1,'rows':1}]}"));
            Assert.Equal(new[] { "gridSpacingM", "heightM", "maintenanceFactor", "requiredAverageLx, requiredUniformity, highestUgr" },
                Missing("{'room':'204','mode':'Normal','type':'F : A','mountingHeightM':3,'layouts':[{'columns':1,'rows':1}]}"));
            Assert.Empty(Parse().ApplyTo(Area(Room6x4())));

            // Whether the luminaires already there count is the user's choice; their light files are asked for only then
            LuminaireTypeGroup old = Type("Old");
            old.Mapping.PhotometricFilePath = "";
            old.Instances.Add(new LuminaireInstance { ElementId = 1, Position = new Vec3(12, 2, 5.8) });
            AnalysisArea area = Area(Room6x4(), old);
            List<MissingSetting> missing = Parse().ApplyTo(area);
            Assert.Equal("keepTypes", Assert.Single(missing).Field);
            Assert.Contains("1 x F : Old", missing[0].Why);
            Assert.Empty(Refused(() => AutomationRunRequest.RefuseIncomplete(missing, area, Json("{'loadedTypes':['F : A']}"))).Details["typesWithoutUsableLightFile"]!);

            Assert.Empty(Parse(",'keepTypes':['f : old']").ApplyTo(area));
            Assert.Contains("F : Old", Refused(() => AutomationRunRequest.RefuseIncomplete(new MissingSetting[0], area)).Message);
            Assert.Empty(Parse(",'keepTypes':[]").ApplyTo(area));
            Assert.Empty(area.LuminaireGroups);
            Refused(() => Parse(",'keepTypes':['F : C']").ApplyTo(area));
        }

        [Fact]
        public void ColumnsRunAlongTheLongestWall_HalfAStepFromTheWalls()
        {
            LayoutPlaces p = Parse().Layouts[0].In(Room6x4().ToPolygon());
            Assert.Equal(new[] { (11.0, 1.0), (13.0, 1.0), (15.0, 1.0), (11.0, 3.0), (13.0, 3.0), (15.0, 3.0) }, p.At.Select(a => (Math.Round(a.X, 6), Math.Round(a.Y, 6))));
            Assert.Equal((2.0, 2.0, 0.0), (Math.Round(p.ColumnStepM, 6), Math.Round(p.RowStepM, 6), Math.Round(p.DirectionDeg!.Value, 6)));

            // The same room turned by 30 degrees: the same places turned
            double c = Math.Cos(Math.PI / 6), s = Math.Sin(Math.PI / 6);
            Vec2 Turn(Vec2 v) => new Vec2(v.X * c - v.Y * s, v.X * s + v.Y * c);
            LayoutPlaces t = Parse().Layouts[0].In(Room(new[] { new Vec2(10, 0), new Vec2(16, 0), new Vec2(16, 4), new Vec2(10, 4) }.Select(Turn).ToArray()).ToPolygon());
            Assert.Equal(30, t.DirectionDeg!.Value, 6);
            foreach (Vec2 q in p.At) Assert.Contains(t.At, a => Vec2.Distance(a, Turn(q)) < 1e-6);

            // The longest wall runs north, whichever way round it is drawn
            LayoutPlaces north = Parse().Layouts[0].In(Room(new Vec2(0, 0), new Vec2(4, 0), new Vec2(4, 6), new Vec2(0, 6)).ToPolygon());
            Assert.Equal((90.0, 2.0), (Math.Round(north.DirectionDeg!.Value, 6), Math.Round(north.ColumnStepM, 6)));
        }

        [Fact]
        public void PlacesOutsideTheRoom_AreLeftOut_AndPointsOutsideRefused()
        {
            RoomPolygon l = Room(new Vec2(0, 0), new Vec2(6, 0), new Vec2(6, 2), new Vec2(2, 2), new Vec2(2, 4), new Vec2(0, 4)).ToPolygon();
            LayoutPlaces p = Parse().Layouts[0].In(l);
            Assert.Equal((4, 2), (p.At.Count, p.LeftOut));
            Assert.Single(Parse("", "[{'points':[{'x':1,'y':3}]}]").Layouts[0].In(l).At);
            Assert.Contains("1 of the points", Refused(() => Parse("", "[{'points':[{'x':1,'y':3},{'x':5,'y':3}]}]").Layouts[0].In(l)).Message);
        }

        [Fact]
        public void Trial_GivesTheValuesOfTheSameLuminairesInTheModel()
        {
            AutomationTrialRequest wanted = Parse(",'rotationDeg':90", "[{'columns':3,'rows':2},{'columns':1,'rows':1}]");
            AnalysisArea area = Area(Room6x4());
            Assert.Empty(wanted.ApplyTo(area));
            AutomationTrial trial = AutomationTrial.Start("job_1", "k", "204 Class", wanted.Layouts.Select(l => Case(wanted, area, l)).ToList());
            JObject row = Finished(trial);
            Assert.Equal(("completed", 2, 2), ((string?)row["state"], (int)row["calculated"]!, row["layouts"]!.Count()));
            Assert.Null(trial.Row(true)["layouts"]);

            // The same luminaires read from the model: a family that faces the way it is drawn faces north, turned by 90 degrees west
            AnalysisArea placed = area.DeepCopy();
            LuminaireTypeGroup group = Type();
            group.Instances = wanted.Layouts[0].In(area.BoundaryRooms[0]).At.Select((p, i) => new LuminaireInstance
            {
                ElementId = 100 + i, TypeKey = "F : A", Position = new Vec3(p.X, p.Y, 5.8), BodyBelowM = 0, FacingDirection = new Vec3(-1, 0, 0),
                ModelAimDeg = 180, LevelName = "02", LevelElevationM = 3
            }).ToList();
            placed.LuminaireGroups.Add(group);
            CalculationJobInput input = JobInputBuilder.FromArea(placed, "job_2", "k", "k", CalculationQuality.Full);
            CalculationJobOutput output = JobRunner.Compute(input, CancellationToken.None, null);
            JToken expected = AutomationResults.Row(input, output, placed, true)["rooms"]![0]!, got = row["layouts"]![0]!;
            foreach (string field in new[] { "averageLx", "minimumLx", "maximumLx", "uniformity", "ugr", "verdict", "checks", "luminaires", "points" })
                Assert.True(JToken.DeepEquals(expected[field], got[field]), $"{field}: {expected[field]} / {got[field]}");
            Assert.True((double)got["averageLx"]! > (double)row["layouts"]![1]!["averageLx"]!);
            Assert.Empty(area.LuminaireGroups);
        }

        [Fact]
        public void Place_IsGivenForLayoutsThatDoNotFail()
        {
            AutomationTrialRequest wanted = Parse("", "[{'columns':1,'rows':1},{'columns':2,'rows':1}]", Settings.Replace("'requiredAverageLx':1", "'requiredAverageLx':100000"));
            AnalysisArea area = Area(Room6x4());
            wanted.ApplyTo(area);
            List<TrialCase> cases = wanted.Layouts.Select(l => Case(wanted, area, l)).ToList();
            Assert.All(Finished(AutomationTrial.Start("job_1", "k", "r", cases))["layouts"]!, l => { Assert.Equal("Fail", (string?)l["verdict"]); Assert.Null(l["place"]); });
            Assert.NotNull(Finished(AutomationTrial.Start("job_1", "k", "r", cases.Take(1).ToList()))["layouts"]![0]!["place"]);
        }

        [Fact]
        public void Placing_FollowsWhatTheFamilyStandsOn()
        {
            var at = new LayoutPlaces { At = { new Vec2(1.5, -2) } };
            JObject On(string type) => new TrialPlacing { TypeId = 7, PlacementType = type, LevelName = "02", LevelElevationM = 3 }.Row(at, 5.8, 90);
            string Point(JObject r) => r["placements"]![0]!.ToString(Newtonsoft.Json.Formatting.None);
            JObject level = On("OneLevelBased"), face = On("WorkPlaneBased"), other = On("OneLevelBasedHosted");
            Assert.Equal(("level", "{\"x\":1500.0,\"y\":-2000.0,\"z\":2800.0,\"rotationDegrees\":90.0}"), ((string?)level["on"], Point(level)));
            Assert.Equal(("ceilingFace", "{\"x\":1500.0,\"y\":-2000.0,\"z\":5700.0,\"rotationDegrees\":-90.0}", 200.0), ((string?)face["on"], Point(face), (double)face["maxDistanceMm"]!));
            Assert.Equal("other", (string?)other["on"]);
        }

        /// <summary>Waits until the calculation is canceled.</summary>
        class WaitingEngine : ICalculationEngine
        {
            public string Id => "wait";
            public bool IsAvailable => true;
            public string UnavailableReason => null!;
            public CalculationJobOutput Compute(CalculationJobInput input, CancellationToken token, IProgress<double> progress)
            {
                token.WaitHandle.WaitOne(60000);
                token.ThrowIfCancellationRequested();
                return null!;
            }
        }

        [Fact]
        public void CanceledTrial_StopsAndGivesNoValues()
        {
            AutomationTrialRequest wanted = Parse();
            AnalysisArea area = Area(Room6x4());
            wanted.ApplyTo(area);
            AutomationTrial t = AutomationTrial.Start("job_1", "k", "r", new List<TrialCase> { Case(wanted, area, wanted.Layouts[0]) }, new WaitingEngine());
            Assert.Equal("running", (string?)t.Row()["state"]);
            t.Cancel();
            JObject row = Finished(t);
            Assert.Equal(("canceled", 0), ((string?)row["state"], row["layouts"]!.Count()));
        }
    }
}
