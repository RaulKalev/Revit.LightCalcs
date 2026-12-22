using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LightCalcs.Automation;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Report;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>Starting a calculation, following it and reading its results through the automation API, without Revit.</summary>
    [Collection("ProjectStore")]
    public class AutomationRunTests
    {
        static readonly string LightFile = Path.Combine(AppContext.BaseDirectory, "Data", "LC-TEST-A.ldt");

        static AutomationRunRequest Parse(string json) => AutomationRunRequest.Parse(JObject.Parse(json.Replace('\'', '"')));
        static AutomationRefusedException Refused(Action a) => Assert.Throws<AutomationRefusedException>(a);

        static ModelRoom Room(string number, double x = 0)
        {
            var c = new[] { new Vec2(x, 0), new Vec2(x + 6, 0), new Vec2(x + 6, 4), new Vec2(x, 4) };
            return new ModelRoom
            {
                Key = "|" + number, Number = number, Name = "Class",
                Loops = { Enumerable.Range(0, 4).Select(i => new ModelRoomEdge { A = c[i], B = c[(i + 1) % 4], ElementName = "Wall" }).ToList() }
            };
        }

        static LuminaireTypeGroup Type(string key, int id, double x, string file) => new LuminaireTypeGroup
        {
            TypeKey = key, Mapping = new LuminaireTypeMapping { TypeKey = key, PhotometricFilePath = file },
            Instances = { new LuminaireInstance { ElementId = id, Position = new Vec3(x, 2, 2.8), FacingDirection = new Vec3(0, 0, -1) } }
        };

        static AnalysisArea Ready(LightCalcsProject project, string json)
        {
            AnalysisArea area = AutomationAreas.AddNew(project, "T4");
            Assert.Empty(Parse(json).ApplyTo(area, true));
            AutomationAreas.TakeRooms(area, new List<ModelRoom> { Room("T4") });
            area.LuminaireGroups = new List<LuminaireTypeGroup> { Type("A : 1", 1, 2, LightFile), Type("A : 2", 2, 4, LightFile) };
            return area;
        }

        const string NormalRequest = "{'operation':'run','rooms':['T4'],'mode':'normal','gridSpacingM':0.5,'heightM':0.8,'maintenanceFactor':0.8,'requiredAverageLx':1}";

        [Theory]
        [InlineData("{}", "either 'rooms'")]
        [InlineData("{'rooms':['1'],'area':'A'}", "either 'rooms'")]
        [InlineData("{'area':'A','areaName':'B'}", "belong to a new area")]
        [InlineData("{'rooms':['1'],'gridSpacing':1}", "Unknown field(s): gridSpacing")]
        [InlineData("{'rooms':['1'],'mode':'both'}", "Unknown mode")]
        [InlineData("{'rooms':['1'],'maintenanceFactor':80}", "from 0.01 to 1")]
        [InlineData("{'rooms':['1'],'heightM':'0.8'}", "must be a number")]
        [InlineData("{'rooms':['1'],'gridSpacingM':NaN}", "must be a number")]
        [InlineData("{'rooms':['1'],'mode':'Emergency','highestUgr':19}", "Only Normal lighting uses highestUgr")]
        public void WrongRequests_AreRefused(string json, string why) => Assert.Contains(why, Refused(() => Parse(json)).Message);

        [Fact]
        public void NothingIsFilledInForTheUser()
        {
            string[] Missing(string json, AnalysisArea? area = null) =>
                Parse(json).ApplyTo(area ?? new AnalysisArea(), area == null).Select(m => m.Field).ToArray();

            Assert.Equal(new[] { "mode" }, Missing("{'rooms':['1']}"));
            Assert.Equal(new[] { "gridSpacingM", "heightM", "maintenanceFactor" }, Missing("{'rooms':['1'],'mode':'Emergency'}"));
            Assert.Equal(new[] { "maintenanceFactor", "requiredAverageLx, requiredUniformity, highestUgr" },
                Missing("{'rooms':['1'],'mode':'Normal','gridSpacingM':0.5,'heightM':0.8}"));
            Assert.Empty(Missing("{'rooms':['1'],'mode':'Normal','gridSpacingM':0.5,'heightM':0.8,'withoutVerdict':true}"));

            // An area keeps what the user entered; its other lighting starts without a grid of its own
            AnalysisArea Emergency() => new AnalysisArea { MaintenanceFactor = 0.7, Settings = new AnalysisSettings { GridSpacingM = 0.25 } };
            AnalysisArea kept = Emergency();
            Assert.Empty(Missing("{'area':'a'}", kept));
            Assert.Equal((0.7, 0.25), (kept.MaintenanceFactor!.Value, kept.Settings.GridSpacingM));
            AnalysisArea both = Emergency();
            Assert.Equal(new[] { "gridSpacingM", "heightM", "maintenanceFactor", "requiredAverageLx, requiredUniformity, highestUgr" }, Missing("{'area':'a','mode':'Normal'}", both));
            Assert.Equal(2, both.Lightings.Count);
            Assert.Equal(new[] { "mode" }, Missing("{'area':'a'}", both));
            Refused(() => Missing("{'area':'a','highestUgr':19}", Emergency()));
        }

        [Fact]
        public void MissingSettingsAndLightFiles_AreToldTogether()
        {
            var area = new AnalysisArea { LuminaireGroups = { Type("A : 1", 1, 2, ""), Type("B : 1", 2, 4, LightFile) } };
            var missing = new[] { new MissingSetting { Field = "maintenanceFactor", Why = "x" } };
            AutomationRefusedException ex = Refused(() => AutomationRunRequest.RefuseIncomplete(missing, area));
            Assert.Contains("maintenanceFactor", ex.Message);
            Assert.Contains("A : 1", ex.Message);
            Assert.Equal("A : 1", (string?)Assert.Single(ex.Details["typesWithoutUsableLightFile"]!));

            Parse("{'rooms':['1'],'leaveOutTypes':['a : 1']}").LeaveOut(area, true);
            AutomationRunRequest.RefuseIncomplete(new MissingSetting[0], area);
            Parse("{'area':'a'}").LeaveOut(area, false);
            Assert.True(area.LuminaireGroups[0].Mapping.IsLeftOut);         // an area keeps its choice
            Parse("{'area':'a','leaveOutTypes':[]}").LeaveOut(area, false);
            Assert.False(area.LuminaireGroups[0].Mapping.IsLeftOut);
            Refused(() => Parse("{'area':'a','leaveOutTypes':['C']}").LeaveOut(area, false));
        }

        [Fact]
        public void Settings_TellWhatWasNotGiven()
        {
            var area = new AnalysisArea();
            AutomationRunRequest run = Parse(NormalRequest);
            run.ApplyTo(area, true);
            JObject row = run.SettingsRow(area);
            Assert.Equal(0.7, (double)row["ceilingReflectance"]!);
            var not = row["notGiven"]!.Select(t => (string)t!).ToList();
            Assert.Contains("ceilingReflectance", not);
            Assert.Contains("borderM", not);
            Assert.DoesNotContain("heightM", not);
        }

        [Fact]
        public void NewArea_ReusesOnlyAnUntouchedFirstOne_AndDoesNotChangeTheShownArea()
        {
            LightCalcsProject p = ProjectStore.Create("k", "k");
            string first = p.ActiveAreaId;
            AnalysisArea a = AutomationAreas.AddNew(p, "T1");
            Assert.Equal(first, Assert.Single(p.Areas).Id);
            AutomationAreas.TakeRooms(a, new List<ModelRoom> { Room("T1") });
            Assert.Equal("T1 (2)", AutomationAreas.AddNew(p, "t1".ToUpper()).Name);
            Assert.Equal((2, first), (p.Areas.Count, p.ActiveAreaId));
            Assert.Same(a, AutomationAreas.Find(p, "t1"));
            Assert.Same(a, AutomationAreas.Find(p, a.Id));
            Assert.NotNull(Refused(() => AutomationAreas.Find(p, "x")).Details["areas"]);
        }

        [Fact]
        public void Rooms_ReplaceBoundaryAndWalls_ButKeepWallSettingsAndDetectedWalls()
        {
            var area = new AnalysisArea();
            AutomationAreas.TakeRooms(area, new List<ModelRoom> { Room("1") });
            Assert.Equal(4, Assert.Single(area.WallGroups).SegmentCount);
            area.WallGroups[0].HeightM = 1.5;
            area.WallGroups[0].UserEdited = true;
            area.Zones.Add(new CalculationZone { Kind = ZoneKind.OpenArea, RoomKey = "|1", Outline = area.BoundaryRooms[0].Vertices.ToList() });
            AutomationAreas.TakeRooms(area, new List<ModelRoom> { Room("1", 10) });
            Assert.Equal(1.5, Assert.Single(area.WallGroups).HeightM);
            Assert.Equal(10, area.Zones[0].Outline.Min(v => v.X));

            area.WallsDetected = true;
            AutomationAreas.TakeRooms(area, new List<ModelRoom> { Room("1"), Room("2", 6) });
            Assert.Equal((2, 4), (area.BoundaryRooms.Count, area.WallGroups[0].SegmentCount));
        }

        // ---------------------------------------------------------------- jobs

        /// <summary>The real engine, held until the test lets it go.</summary>
        class HeldEngine : ICalculationEngine
        {
            readonly ICalculationEngine _real = JobRunner.DefaultEngine();
            public readonly ManualResetEventSlim Go = new ManualResetEventSlim();
            public string Id => _real.Id;
            public bool IsAvailable => true;
            public string UnavailableReason => null!;
            public CalculationJobOutput Compute(CalculationJobInput input, CancellationToken token, IProgress<double> progress)
            {
                Go.Wait(token);
                return _real.Compute(input, token, progress);
            }
        }

        static void InStore(Action<LightCalcsProject> test)
        {
            string before = ProjectStore.Folder, temp = Path.Combine(Path.GetTempPath(), "lc-" + Guid.NewGuid().ToString("N"));
            ProjectStore.Folder = temp;
            try { test(ProjectStore.Create("C:\\t.rvt", "t")); }
            finally
            {
                ProjectStore.Folder = before;
                if (Directory.Exists(temp)) Directory.Delete(temp, true);
            }
        }

        static CalculationJobInput Input(AnalysisArea a) => JobInputBuilder.FromArea(a, JobSerializer.NewJobId() + "_1", "C:\\t.rvt", "t", CalculationQuality.Full);

        static void Finish(AutomationJob job)
        {
            Assert.True(SpinWait.SpinUntil(() => !job.IsRunning, 60000));
            File.Delete(JobSerializer.GetInputPath(job.Input.JobId));
            File.Delete(JobSerializer.GetOutputPath(job.Input.JobId));
        }

        [Fact]
        public void Job_RunsToTheSameValuesAsTheWindow_AndIsSavedOnceTheWindowIsClosed() => InStore(project =>
        {
            AnalysisArea area = Ready(project, NormalRequest);
            ProjectStore.Save(project);
            CalculationJobInput input = Input(area);
            CalculationJobOutput direct = JobRunner.Compute(input, CancellationToken.None, null);

            bool open = true;
            var engine = new HeldEngine();
            AutomationJob job = AutomationJob.Start(input, area, () => open, engine);
            Assert.Equal("running", (string?)job.Row()["state"]);
            Assert.NotNull(job.Row()["progressPercent"]);
            engine.Go.Set();
            Finish(job);
            job.TrySave();
            Assert.Equal(("completed", false), ((string?)job.Row()["state"], (bool)job.Row()["savedInArea"]!));
            Assert.False(ProjectStore.Load("C:\\t.rvt").Find(area.Id).HasResults);

            open = false;
            job.TrySave();
            Assert.True((bool)job.Row()["savedInArea"]!);
            AnalysisArea saved = ProjectStore.Load("C:\\t.rvt").Find(area.Id);
            Assert.Equal((input.JobId, AreaResultStatus.Current), (saved.LastJobId, saved.ResultStatus));

            JObject row = AutomationResults.Row(job.Input, job.Output, saved, true);
            JToken room = Assert.Single(row["rooms"]!);
            RoomStatistics expected = Assert.Single(RoomStatisticsCalculator.Compute(input, direct));
            Assert.Equal(En12464.Lux(expected[ResultQuantity.Illuminance].Mean), ((double)room["averageLx"]!).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(("|T4", "Pass", "Current"), ((string?)room["key"], (string?)room["verdict"], (string?)row["results"]));
            Assert.NotNull(room["ugr"]);

            // Not judged once the inputs changed, or when the area is gone
            Assert.Equal("NotAssessed", (string?)AutomationResults.Row(job.Input, job.Output, saved, false)["rooms"]![0]!["verdict"]);
            JObject gone = AutomationResults.Row(job.Input, job.Output, null, false);
            Assert.Equal(("Outdated", "NotAssessed"), ((string?)gone["results"], (string?)gone["rooms"]![0]!["verdict"]));
        });

        [Fact]
        public void CanceledJob_LeavesTheAreaWithoutResults() => InStore(project =>
        {
            AnalysisArea area = Ready(project, NormalRequest);
            ProjectStore.Save(project);
            AutomationJob job = AutomationJob.Start(Input(area), area, () => false, new HeldEngine());
            job.Cancel();
            Finish(job);
            Assert.Equal("canceled", (string?)job.Row()["state"]);
            Assert.False(job.HasResults);
            Assert.False(ProjectStore.Load("C:\\t.rvt").Find(area.Id).HasResults);
        });

        [Fact]
        public void Emergency_ListsZonesWithTheirChecks()
        {
            LightCalcsProject project = ProjectStore.Create("k", "k");
            AnalysisArea area = Ready(project, "{'rooms':['T4'],'mode':'Emergency','gridSpacingM':0.5,'heightM':0,'maintenanceFactor':0.8}");
            area.Zones.Add(new CalculationZone { Name = "Hall", Kind = ZoneKind.OpenArea, Outline = area.BoundaryRooms[0].Vertices.ToList() });
            CalculationJobInput input = Input(area);
            CalculationJobOutput output = JobRunner.Compute(input, CancellationToken.None, null);
            JObject row = AutomationResults.Row(input, output, area, true);
            JToken zone = Assert.Single(row["zones"]!);
            Assert.Equal(En1838.Assess(output).Single().Outcome.ToString(), (string?)zone["verdict"]);
            Assert.Contains(zone["checks"]!, c => (string?)c["clause"] == "5.2.1" && (string?)c["required"] == "≥ 0.5 lx");
            Assert.Null(row["rooms"]![0]!["verdict"]);
            Assert.Equal("NotAssessed", (string?)AutomationResults.Row(input, output, area, false)["zones"]![0]!["verdict"]);
        }

        [Fact]
        public void ResultsAreRecordedForTheirOwnLighting()
        {
            var area = new AnalysisArea { MaintenanceFactor = 0.8 };
            area.SwitchTo(CalculationMode.Normal);
            area.RecordRun(CalculationMode.Emergency, new CalculationJobOutput { JobId = "job_1" }, "f");
            Assert.Equal(("", "job_1"), (area.LastJobId, area.Other.LastJobId));
        }

        [Theory]
        [InlineData("job_20261222_101112_123", true)]
        [InlineData("../job_1", false)]
        [InlineData("job_1/../x", false)]
        public void JobId_CannotNameAnotherFile(string id, bool ok)
        {
            var request = new JObject { ["jobId"] = id };
            if (ok) Assert.Equal(id, AutomationProtocol.JobId(request));
            else Refused(() => AutomationProtocol.JobId(request));
        }
    }
}
