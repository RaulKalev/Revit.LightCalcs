using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Report;
using Xunit;

namespace LightCalcs.Tests
{
    [Collection("ProjectStore")]
    public class ProjectStoreTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "lc_projects_" + Guid.NewGuid().ToString("N"));

        public ProjectStoreTests() { ProjectStore.Folder = _dir; }

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch { }
        }

        static AnalysisArea Layout(string name = "Office")
        {
            var area = new AnalysisArea { Name = name };
            area.BoundaryRooms.Add(new RoomPolygon
            {
                Name = "Boundary",
                Vertices = new List<Vec2> { new Vec2(0, 0), new Vec2(8, 0), new Vec2(8, 6), new Vec2(0, 6) },
                Holes = new List<List<Vec2>> { new List<Vec2> { new Vec2(1, 1), new Vec2(2, 1), new Vec2(2, 2) } }
            });
            area.WallGroups.Add(new WallLineGroup
            {
                LineStyleName = "Walls", WallType = WallTypeCatalog.All[2], SegmentCount = 1, TotalLengthM = 8,
                Segments = new List<WallSegment2D> { new WallSegment2D { Start = new Vec2(0, 0), End = new Vec2(8, 0), ThicknessM = 0.2 } }
            });
            area.LuminaireGroups.Add(new LuminaireTypeGroup
            {
                TypeKey = "Fam:Type", FamilyName = "Fam", TypeName = "Type",
                Mapping = new LuminaireTypeMapping { TypeKey = "Fam:Type", Mounting = MountingType.Ceiling },
                Instances = new List<LuminaireInstance> { new LuminaireInstance { ElementId = 7, TypeKey = "Fam:Type", Position = new Vec3(4, 3, 2.8) } }
            });
            area.Settings.GridSpacingM = 0.5;
            return area;
        }

        [Fact]
        public void RoundTrip_KeepsAreasGeometryAndReportSettings()
        {
            var p = new LightCalcsProject { ProjectKey = @"C:\Jobs\Office.rvt", ProjectName = "Office" };
            p.Areas.Add(Layout("Ground floor"));
            p.Areas.Add(Layout("First floor"));
            p.ActiveAreaId = p.Areas[1].Id;
            p.ProjectInfo.ProjectNumber = "P-42";
            p.Criteria.MinimumValue = 0.45;
            p.Criteria.CheckMinimum = true;
            p.ReportOptions.Language = ReportLanguage.Estonian;
            ProjectStore.Save(p);

            LightCalcsProject q = ProjectStore.Load(@"c:\jobs\office.RVT");    // the path compares without case
            Assert.NotNull(q);
            Assert.Equal(2, q.Areas.Count);
            Assert.Equal("First floor", q.ActiveArea.Name);
            Assert.Equal(new Vec2(8, 6), q.Areas[0].BoundaryRooms[0].Vertices[2]);
            Assert.Single(q.Areas[0].BoundaryRooms[0].Holes);
            Assert.Same(WallTypeCatalog.All[2], q.Areas[0].WallGroups[0].WallType);   // catalog entry, for the combo box
            Assert.Equal(new Vec3(4, 3, 2.8), q.Areas[0].LuminaireGroups[0].Instances[0].Position);
            Assert.Equal("P-42", q.ProjectInfo.ProjectNumber);
            Assert.Equal(0.45, q.Criteria.MinimumValue);
            Assert.True(q.Criteria.CheckMinimum);
            Assert.Equal(ResultQuantity.Illuminance, q.Criteria.Quantity);
            Assert.Equal(ReportLanguage.Estonian, q.ReportOptions.Language);
            Assert.Equal(AreaFingerprint.Compute(p.Areas[0]), AreaFingerprint.Compute(q.Areas[0]));
        }

        [Fact]
        public void RoundTrip_DoesNotDuplicateDefaultLists()
        {
            // Regression: Newtonsoft added the stored items to the lists' default contents on every load
            var p = new LightCalcsProject { ProjectKey = "Lists" };
            p.ReportOptions.PlanModes = new List<ResultQuantity> { ResultQuantity.SyntheticTest };
            for (int i = 0; i < 3; i++) p = ProjectStore.Deserialize(ProjectStore.Serialize(p));
            Assert.Equal(new[] { ResultQuantity.SyntheticTest }, p.ReportOptions.PlanModes);
            Assert.Equal(new ReportOptions().ValueChartModes, p.ReportOptions.ValueChartModes);
        }

        [Fact]
        public void PathFor_DiffersForSameNameInAnotherFolder()
        {
            Assert.NotEqual(ProjectStore.PathFor(@"C:\A\Office.rvt"), ProjectStore.PathFor(@"C:\B\Office.rvt"));
            Assert.StartsWith("Office_", Path.GetFileName(ProjectStore.PathFor(@"C:\A\Office.rvt")));
            Assert.StartsWith("untitled_", Path.GetFileName(ProjectStore.PathFor("")));
        }

        [Fact]
        public void Create_StartsOneAreaFromTheGivenRoomPageValues()
        {
            var start = new AnalysisSettings { GridSpacingM = 0.75, BoundaryOffsetM = 0.2 };
            var p = ProjectStore.Create(@"C:\Jobs\School.rvt", "School", start);
            Assert.Single(p.Areas);
            Assert.Equal("Area 1", p.ActiveArea.Name);
            Assert.Equal("School", p.ProjectInfo.ProjectName);
            Assert.Empty(p.ActiveArea.WallGroups);
            Assert.Equal(0.75, p.ActiveArea.Settings.GridSpacingM);
            Assert.NotSame(start, p.ActiveArea.Settings);   // a copy
            // Without values: the defaults (floor height, 0.5 m offset, lighting fixtures)
            var d = ProjectStore.Create("K2", "K2");
            Assert.Equal(0.0, d.ActiveArea.Settings.ReceiverHeightM);
            Assert.Equal(0.5, d.ActiveArea.Settings.BoundaryOffsetM);
            Assert.Equal("OST_LightingFixtures", d.ActiveArea.Settings.LuminaireCategoryName);
        }

        [Fact]
        public void LoadOrCreate_PrefersTheStoredFile()
        {
            var p = new LightCalcsProject { ProjectKey = "K" };
            p.Areas.Add(Layout("Stored"));
            ProjectStore.Save(p);
            var q = ProjectStore.LoadOrCreate("K", "K", new AnalysisSettings { GridSpacingM = 3 });
            Assert.Equal("Stored", q.ActiveArea.Name);
            Assert.Equal(0.5, q.ActiveArea.Settings.GridSpacingM);
            Assert.Equal("Area 1", ProjectStore.LoadOrCreate("New", "New").ActiveArea.Name);
        }

        [Fact]
        public void UnreadableFile_IsKeptAndANewProjectStarts()
        {
            Directory.CreateDirectory(_dir);
            File.WriteAllText(ProjectStore.PathFor("Broken"), "{ not json");
            Assert.Null(ProjectStore.Load("Broken"));
            Assert.True(File.Exists(ProjectStore.PathFor("Broken") + ".bad.json"));
        }

        [Fact]
        public void Fingerprint_FollowsInputsNotNames()
        {
            AnalysisArea a = Layout();
            string f = AreaFingerprint.Compute(a);
            a.Name = "Renamed"; a.Notes = "notes"; a.Settings.UseMinValueThreshold = true; a.Settings.MinValueThreshold = 3;
            Assert.Equal(f, AreaFingerprint.Compute(a));

            AnalysisArea moved = a.DeepCopy();
            moved.LuminaireGroups[0].Instances[0].Position = new Vec3(4.1, 3, 2.8);
            Assert.NotEqual(f, AreaFingerprint.Compute(moved));
            Assert.Equal(f, AreaFingerprint.Compute(a));     // the copy shares nothing

            AnalysisArea height = a.DeepCopy();
            height.Settings.ReceiverHeightM = 0.8;
            Assert.NotEqual(f, AreaFingerprint.Compute(height));

            AnalysisArea offset = a.DeepCopy();
            offset.Settings.BoundaryOffsetM = 0.3;
            Assert.NotEqual(f, AreaFingerprint.Compute(offset));

            AnalysisArea mounting = a.DeepCopy();
            mounting.LuminaireGroups[0].Mapping.Mounting = MountingType.WallMounted;
            Assert.NotEqual(f, AreaFingerprint.Compute(mounting));

            AnalysisArea aimed = a.DeepCopy();
            aimed.LuminaireGroups[0].Instances[0].FacingDirection = new Vec3(0, 1, 0);
            Assert.NotEqual(f, AreaFingerprint.Compute(aimed));

            AnalysisArea filtered = a.DeepCopy();
            filtered.GroupFilter = GroupFilterType.GroupA;
            Assert.NotEqual(f, AreaFingerprint.Compute(filtered));

            AnalysisArea wall = a.DeepCopy();
            wall.WallGroups[0].WallType = WallTypeCatalog.All[0];
            Assert.NotEqual(f, AreaFingerprint.Compute(wall));

            AnalysisArea low = a.DeepCopy();
            low.WallGroups[0].HeightM = 1.1;
            Assert.NotEqual(f, AreaFingerprint.Compute(low));
        }

        [Fact]
        public void ResultStatus_AndDuplicate()
        {
            AnalysisArea a = Layout();
            Assert.Equal(AreaResultStatus.NotCalculated, a.ResultStatus);
            a.LastJobId = "job_1";
            a.ResultFingerprint = AreaFingerprint.Compute(a);
            Assert.Equal(AreaResultStatus.Current, a.ResultStatus);
            a.Settings.GridSpacingM = 0.25;
            Assert.Equal(AreaResultStatus.Outdated, a.ResultStatus);

            AnalysisArea d = a.CloneAsNew("Copy");
            Assert.NotEqual(a.Id, d.Id);
            Assert.Equal(AreaResultStatus.NotCalculated, d.ResultStatus);
            Assert.Equal(a.WallGroups[0].Segments.Count, d.WallGroups[0].Segments.Count);

            var p = new LightCalcsProject();
            p.Areas.Add(new AnalysisArea { Name = "Area 1" });
            p.Areas.Add(new AnalysisArea { Name = "Area 3" });
            Assert.Equal("Area 2", p.NextAreaName());
        }
    }
}
