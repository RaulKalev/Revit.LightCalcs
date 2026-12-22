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
using LightCalcs.Visualization;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>The report and the drawing in a Revit view asked for through the automation API, without Revit.</summary>
    [Collection("ProjectStore")]
    public class AutomationReportTests : IDisposable
    {
        static readonly string LightFile = Path.Combine(AppContext.BaseDirectory, "Data", "LC-TEST-A.ldt");

        readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "lc-" + Guid.NewGuid().ToString("N"))).FullName;
        readonly List<string> _jobs = new List<string>();

        public void Dispose()
        {
            Directory.Delete(_folder, true);
            foreach (string id in _jobs) { File.Delete(JobSerializer.GetInputPath(id)); File.Delete(JobSerializer.GetOutputPath(id)); }
        }

        static AutomationReportRequest Report(string json) => AutomationReportRequest.Parse(JObject.Parse(json.Replace('\'', '"')));
        static AutomationDrawing Drawing(string json) => AutomationDrawing.Parse(JObject.Parse(json.Replace('\'', '"')));
        static string Refused(Action a) => Assert.Throws<AutomationRefusedException>(a).Message;

        /// <summary>A project with an area calculated for both lightings, one for emergency lighting and one that is not calculated.</summary>
        LightCalcsProject Calculated()
        {
            var project = new LightCalcsProject { ProjectKey = Path.Combine(_folder, "t.rvt"), ProjectName = "t", Areas = { Area("Hall"), Area("Stair"), Area("Shaft") } };
            project.Normalise();
            Run(project.Areas[0]);
            project.Areas[0].SwitchTo(CalculationMode.Normal);
            project.Areas[0].Normal.RequiredAverageLx = 1;
            Run(project.Areas[0]);
            Run(project.Areas[1]);
            return project;
        }

        static AnalysisArea Area(string name)
        {
            var outline = new List<Vec2> { new Vec2(0, 0), new Vec2(6, 0), new Vec2(6, 4), new Vec2(0, 4) };
            return new AnalysisArea
            {
                Name = name, MaintenanceFactor = 0.8, Settings = new AnalysisSettings { GridSpacingM = 1, ReceiverHeightM = 0 },
                BoundaryRooms = { new RoomPolygon { Name = name + " A", Vertices = outline } },
                Zones = { new CalculationZone { Name = "Open", Kind = ZoneKind.OpenArea, Outline = outline } },
                LuminaireGroups = { new LuminaireTypeGroup
                {
                    TypeKey = "F : A", Mapping = new LuminaireTypeMapping { TypeKey = "F : A", PhotometricFilePath = LightFile },
                    Instances = { new LuminaireInstance { ElementId = 1, Position = new Vec3(2, 2, 2.8), FacingDirection = new Vec3(0, 0, -1) } }
                } }
            };
        }

        void Run(AnalysisArea area)
        {
            CalculationJobInput input = JobInputBuilder.FromArea(area, JobSerializer.NewJobId() + "_" + _jobs.Count, "k", "t", CalculationQuality.Full);
            CalculationJobOutput output = JobRunner.Compute(input, CancellationToken.None, null);
            _jobs.Add(input.JobId);
            JobSerializer.SaveInput(input);
            JobSerializer.SaveOutput(output);
            area.RecordRun(area.Mode, output, AreaFingerprint.Compute(area));
        }

        static string[] Included(ReportRequest r) => ReportBuilder.IncludedAreas(r).Select(a => a.AreaName + " " + a.Mode).ToArray();

        [Theory]
        [InlineData("{'areas':['A'],'file':'x'}", "Unknown field(s): file")]
        [InlineData("{'areas':[]}", "'areas' is empty")]
        [InlineData("{'mode':'Normal'}", "of the 'areas' given")]
        [InlineData("{'language':'Finnish'}", "English, Estonian")]
        [InlineData("{'path':'report.pdf'}", "no full path")]
        public void WrongReportRequests_AreRefused(string json, string why) => Assert.Contains(why, Refused(() => Report(json)));

        [Fact]
        public void Report_HasWhatTheDialogHas_UnlessAreasAreNamed()
        {
            LightCalcsProject p = Calculated();
            p.ReportOptions.ExcludedAreaIds = new List<string> { p.Areas[1].Id };
            p.ReportOptions.Language = ReportLanguage.Estonian;
            List<ReportAreaData> data = ProjectReport.AreasOf(p);

            ReportRequest asDialog = Report("{}").Choose(p, data);
            Assert.Equal(new[] { "Hall Emergency", "Hall Normal" }, Included(asDialog));
            Assert.Equal(ReportLanguage.Estonian, asDialog.Options.Language);
            Assert.Equal(new[] { "Stair Emergency" }, Included(Report("{'areas':['stair']}").Choose(p, data)));
            Assert.Equal(new[] { "Hall Normal" }, Included(Report("{'areas':['Hall'],'mode':'Normal'}").Choose(p, data)));
            Assert.Equal(ReportLanguage.English, Report("{'language':'english'}").Choose(p, data).Options.Language);
            Assert.Contains("'Shaft' has no results", Refused(() => Report("{'areas':['Shaft']}").Choose(p, data)));

            // The dialog's own settings stay
            Assert.Equal(new[] { p.Areas[1].Id }, p.ReportOptions.ExcludedAreaIds);
            Assert.Equal(ReportLanguage.Estonian, p.ReportOptions.Language);

            JObject contents = Report("{}").Contents(asDialog);
            Assert.Equal(new[] { "Stair Current", "Shaft NotCalculated" }, contents["areasLeftOut"]!.Select(a => $"{a["name"]} {a["results"]}"));
            Assert.Contains("client", contents["emptyProjectFields"]!.Select(f => (string)f!));
        }

        [Fact]
        public void RoomsUntickedInTheDialog_StayOut_ButANamedAreaIsNeverEmpty()
        {
            LightCalcsProject p = Calculated();
            List<ReportAreaData> data = ProjectReport.AreasOf(p);
            string room = RoomStatisticsCalculator.Compute(data[2].Input, data[2].Output).Single().Name;
            p.ReportOptions.ExcludedRooms = new List<string> { ReportOptions.RoomKey(p.Areas[1].Id, room), ReportOptions.RoomKey(p.Areas[0].Id, "x") };
            Assert.Equal(PlanFigureBuilder.RoomDisplayName(room), (string?)Report("{}").Contents(Report("{}").Choose(p, data))["areas"]!.Last!["roomsLeftOut"]!.Single());
            Assert.Equal(new[] { ReportOptions.RoomKey(p.Areas[0].Id, "x") }, Report("{'areas':['Stair']}").Choose(p, data).Options.ExcludedRooms);
            Assert.Equal(2, p.ReportOptions.ExcludedRooms.Count);
        }

        [Fact]
        public void AFile_IsWrittenOverOnlyWhenAsked()
        {
            var p = new LightCalcsProject { ProjectKey = Path.Combine(_folder, "t.rvt"), ProjectName = "t" };
            string At(string json, string path) => Report(json.Replace("PATH", path.Replace("\\", "\\\\"))).FileFor(p, ReportLanguage.English);
            string file = Path.Combine(_folder, "a.pdf");
            Assert.Equal(file, At("{'path':'PATH'}", file));
            File.WriteAllText(file, "x");
            Assert.Contains("already exists", Refused(() => At("{'path':'PATH'}", file)));
            Assert.Equal(file, At("{'path':'PATH','overwrite':true}", file));
            Assert.Contains("neither a .pdf", Refused(() => At("{'path':'PATH'}", Path.Combine(_folder, "a.docx"))));
            Assert.Contains("no folder", Refused(() => At("{'path':'PATH'}", Path.Combine(_folder, "none", "a.pdf"))));

            // The model's folder and the dialog's name, with a free number
            string offered = At("{}", "");
            Assert.Equal(Path.Combine(_folder, ProjectReport.FileName(p, ReportLanguage.English)), offered);
            File.WriteAllText(ProjectReport.CsvFiles(offered).Rooms, "x");
            Assert.Equal(offered, At("{'path':'PATH'}", _folder));
            Assert.EndsWith(" (2).pdf", At("{'csv':true}", ""));
        }

        [Fact]
        public void WritingIsFollowedLikeACalculation()
        {
            AutomationReport Ended(Func<CancellationToken, int> write, bool cancel = false)
            {
                AutomationReport r = AutomationReport.Start("job_1", "k", Path.Combine(_folder, "a.pdf"), true, write);
                if (cancel) r.Cancel();
                Assert.True(SpinWait.SpinUntil(() => !r.IsRunning, 60000));
                return r;
            }
            JObject done = Ended(t => 7).Row();
            Assert.Equal(("completed", 7, 2), ((string?)done["state"], (int)done["pages"]!, done["csvFiles"]!.Count()));
            JObject failed = Ended(t => throw new IOException("in use")).Row();
            Assert.Equal("failed", (string?)failed["state"]);
            Assert.Contains("open in another program", (string?)failed["error"]);
            Assert.Null(failed["pages"]);
            Assert.Equal("canceled", (string?)Ended(t => { t.WaitHandle.WaitOne(); t.ThrowIfCancellationRequested(); return 1; }, true).Row()["state"]);
        }

        [Theory]
        [InlineData("{'area':'A','colour':'x'}", "Unknown field(s): colour")]
        [InlineData("{'area':'A','quantity':'lux'}", "Illuminance, Ugr")]
        [InlineData("{'area':'A','quantity':'SyntheticTest'}", "Illuminance, Ugr")]
        [InlineData("{'area':'A','zonesOnly':true,'quantity':'Ugr'}", "either 'zonesOnly'")]
        [InlineData("{'area':'A','remove':true}", "only 'view'")]
        public void WrongDrawingRequests_AreRefused(string json, string why) => Assert.Contains(why, Refused(() => Drawing(json)));

        [Fact]
        public void Drawing_IsTheWindows_AndGivesNoVerdictOnceTheAreaChanged()
        {
            LightCalcsProject p = Calculated();
            Assert.Contains("Give 'mode'", Refused(() => AutomationAreas.Calculated(p, "Hall", null, "")));
            Assert.Contains("no results", Refused(() => AutomationAreas.Calculated(p, "Shaft", null, "")));
            AnalysisArea hall = AutomationAreas.Calculated(p, "Hall", CalculationMode.Emergency, "");
            CalculationJobOutput output = JobSerializer.TryLoad(hall.LastJobId).Output;

            DrawnResults drawn = Drawing("{}").Results(hall, output);
            FilledRegionPlan expected = HeatmapMath.PlanFilledRegions(output, ResultQuantity.Illuminance, null);
            Assert.Equal(expected.Strips.Values.Sum(s => s.Count), (int)drawn.Row()["regions"]!);
            Assert.Equal(En1838.Assess(output).Single().Outcome, drawn.Zones.Single().Outcome);
            Assert.NotEqual(RoomOutcome.NotAssessed, drawn.Zones.Single().Outcome);
            Assert.NotEmpty(drawn.ZonesAt(50, new Vec2(1, 0), ReportLanguage.English).Labels);
            Assert.Null(Drawing("{'zonesOnly':true}").Results(hall, output).Heatmap);
            Assert.Contains("no Ugr", Refused(() => Drawing("{'quantity':'ugr'}").Results(hall, output)));

            hall.Settings.UseMinValueThreshold = true;
            hall.Settings.MinValueThreshold = 90000;
            Assert.Contains("Nothing would be drawn", Refused(() => Drawing("{}").Results(hall, output)));
            hall.Settings.UseMinValueThreshold = false;

            hall.MaintenanceFactor = 0.7;
            DrawnResults outdated = Drawing("{}").Results(hall, output);
            Assert.Equal(("Outdated", RoomOutcome.NotAssessed), ((string?)outdated.Row()["results"], outdated.Zones.Single().Outcome));

            // Normal lighting: no zones, and UGR can be drawn
            AnalysisArea normal = AutomationAreas.Calculated(p, "Hall", CalculationMode.Normal, "");
            DrawnResults ugr = Drawing("{'quantity':'Ugr'}").Results(normal, JobSerializer.TryLoad(normal.LastJobId).Output);
            Assert.Equal((ResultQuantity.Ugr, 0), (ugr.Heatmap.Quantity, ugr.Zones.Count));
            Assert.Contains("no zones", Refused(() => Drawing("{'zonesOnly':true}").Results(normal, output)));
        }
    }
}
