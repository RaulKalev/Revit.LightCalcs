using System.Collections.Generic;
using System.IO;
using System.Linq;
using LightCalcs.Domain;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>The job and the checklist made from an area alone, as a caller without the window makes them.</summary>
    public class AreaJobTests
    {
        static readonly string LightFile = Path.Combine("Data", "LC-TEST-A.ldt");

        static LuminaireInstance Lamp(int id, double x, string group = "", double z = 2.8) => new LuminaireInstance
        {
            ElementId = id, Position = new Vec3(x, 2, z), FacingDirection = new Vec3(0, 0, -1), Group = group, LevelName = "Level 1"
        };

        static LuminaireTypeGroup Type(string family, params LuminaireInstance[] lamps) => new LuminaireTypeGroup
        {
            TypeKey = family + " : T", FamilyName = family, TypeName = "T", Instances = lamps.ToList(),
            Mapping = new LuminaireTypeMapping { TypeKey = family + " : T", PhotometricFilePath = LightFile }
        };

        static WallLineGroup Wall(string type, Vec2 a, Vec2 b, double heightM = 0) => new WallLineGroup
        {
            LineStyleName = type, WallType = WallTypeCatalog.FindByKey(type), HeightM = heightM, SegmentCount = 1,
            Segments = new List<WallSegment2D> { new WallSegment2D { Start = a, End = b } }
        };

        // 6 x 4 m
        static AnalysisArea Area() => new AnalysisArea
        {
            Name = "Office",
            BoundaryRooms = { new RoomPolygon { Name = "Room 1", Vertices = new List<Vec2> { new Vec2(0, 0), new Vec2(6, 0), new Vec2(6, 4), new Vec2(0, 4) } } },
            Settings = new AnalysisSettings { GridSpacingM = 1, ReceiverHeightM = 0.8, BoundaryOffsetM = 0.5 },
            LuminaireGroups = { Type("Exit", Lamp(1, 1, "A"), Lamp(2, 2, "B")), Type("Panel", Lamp(3, 3, "A", 3.1)) }
        };

        static CalculationJobInput Job(AnalysisArea a) => JobInputBuilder.FromArea(a, "job1", "C:\\p.rvt", "p", CalculationQuality.Full);
        static string Ids(CalculationJobInput j) => string.Join(",", j.Sources.Select(s => s.ElementId));

        [Fact]
        public void JobCarriesTheArea()
        {
            AnalysisArea a = Area();
            a.Mode = CalculationMode.Normal;
            a.MaintenanceFactor = 0.8;
            CalculationJobInput j = Job(a);

            Assert.Equal(("job1", "C:\\p.rvt", "p", a.Id, "Office"), (j.JobId, j.ProjectKey, j.ProjectName, j.AreaId, j.AreaName));
            Assert.Equal("1,2,3", Ids(j));
            Assert.Equal("Exit : T", j.Sources[0].TypeName);
            Assert.NotEmpty(j.Receivers);
            Assert.All(j.Receivers, r => Assert.Equal(0.8, r.Position.Z, 9));
            Assert.Equal(3.1, Assert.Single(j.Rooms).CeilingHeightM, 9);
            Assert.Equal(CalculationMode.Normal, j.Mode);
            Assert.Equal(0.8, j.MaintenanceFactor);
            Assert.NotNull(j.Normal);
            // Later edits of the area do not reach a running job's settings
            Assert.NotSame(a.Settings, j.Settings);
        }

        [Fact]
        public void LeftOutTypesAndOtherGroupsAreNotInTheJob()
        {
            AnalysisArea a = Area();
            a.GroupFilter = GroupFilterType.GroupA;
            Assert.Equal("1,3", Ids(Job(a)));

            a.LuminaireGroups[1].Mapping.IsLeftOut = true;
            CalculationJobInput j = Job(a);
            Assert.Equal("1", Ids(j));

            a.GroupFilter = GroupFilterType.GroupB;
            Assert.Equal("2", Ids(Job(a)));
        }

        [Fact]
        public void EveryWallIsInTheJob_OnlyEnclosingOnesSplitTheRoom()
        {
            AnalysisArea a = Area();
            Vec2[] c = { new Vec2(0, 0), new Vec2(6, 0), new Vec2(6, 4), new Vec2(0, 4) };
            for (int i = 0; i < 4; i++) a.WallGroups.Add(Wall("partition", c[i], c[(i + 1) % 4]));
            a.WallGroups.Add(Wall("partition", new Vec2(3, 0), new Vec2(3, 4), heightM: 1.2));
            a.WallGroups[4].IsObstacle = true;

            CalculationJobInput low = Job(a);
            Assert.Single(low.Rooms);
            Assert.Equal(5, low.Walls.Count);
            Assert.Equal(1.2, low.Walls[4].HeightM);
            Assert.Equal(new[] { false, false, false, false, true }, low.Walls.Select(w => w.IsObstacle));

            a.WallGroups[4].HeightM = 0;
            Assert.Equal(2, Job(a).Rooms.Count);
        }

        [Fact]
        public void AnAreaWithoutABoundaryGivesAJobWithoutPoints()
        {
            AnalysisArea a = Area();
            a.BoundaryRooms.Clear();
            Assert.Empty(Job(a).Receivers);
        }

        [Fact]
        public void ChecklistOfAnArea()
        {
            AnalysisArea a = Area();
            PreflightInput i = RunPreflight.InputFor(a, "C:\\p.rvt");
            Assert.Equal((3, 0, 3), (i.Luminaires.Count, i.LeftOutCount, i.IncludedLuminaires.Count));
            Assert.Empty(i.PhotometryProblems);
            Assert.Null(RunPreflight.BlockReason(RunPreflight.Check(i)));

            // A type without a light file blocks, but only while its luminaires are calculated
            a.LuminaireGroups[1].Mapping.PhotometricFilePath = "";
            Assert.StartsWith("Panel : T: ", Assert.Single(RunPreflight.InputFor(a, "").PhotometryProblems));
            Assert.NotNull(RunPreflight.BlockReason(RunPreflight.Check(RunPreflight.InputFor(a, ""))));
            a.GroupFilter = GroupFilterType.GroupB;
            i = RunPreflight.InputFor(a, "");
            Assert.Empty(i.PhotometryProblems);
            Assert.Equal("group B", i.GroupFilterName);
            a.GroupFilter = GroupFilterType.All;
            a.LuminaireGroups[1].Mapping.IsLeftOut = true;
            i = RunPreflight.InputFor(a, "");
            Assert.Empty(i.PhotometryProblems);
            Assert.Equal(1, i.LeftOutCount);
        }

        [Fact]
        public void DisplayNameIsNotStored() =>
            Assert.DoesNotContain("DisplayName", Newtonsoft.Json.JsonConvert.SerializeObject(Area()));
    }
}
