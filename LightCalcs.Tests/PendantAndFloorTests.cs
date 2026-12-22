using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using LightCalcs.Compute;
using LightCalcs.Domain;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>Pendants inserted at the ceiling, and rooms whose floor is not at their level.</summary>
    public class PendantAndFloorTests : IDisposable
    {
        readonly string _file = Path.Combine(Path.GetTempPath(), "lightcalcs-" + Guid.NewGuid().ToString("N") + ".ies");

        public PendantAndFloorTests()
        {
            string angles = string.Join(" ", Enumerable.Range(0, 181)), candela = string.Join(" ", Enumerable.Repeat("1000", 181));
            File.WriteAllText(_file, new StringBuilder("IESNA:LM-63-2002\nTILT=NONE\n1 -1 1 181 1 1 2 0 0 0\n1 1 0\n").Append(angles).Append("\n0\n").Append(candela).Append('\n').ToString());
        }

        public void Dispose() => File.Delete(_file);

        /// <summary>A 4 x 4 m Revit room of level 2 (5.0 m) with one luminaire in the middle, inserted at 8.0 m.</summary>
        AnalysisArea Area(double floor, double? below, CalculationMode mode = CalculationMode.Emergency, MountingType mounting = MountingType.Ceiling)
        {
            var edges = new[] { (0.0, 0.0), (4.0, 0.0), (4.0, 4.0), (0.0, 4.0) }.Select(p => new Vec2(p.Item1, p.Item2)).ToArray();
            var room = new ModelRoom
            {
                Key = "|1", Number = "200", Name = "Dining", FloorElevationM = floor, LevelElevationM = 5,
                Loops = { edges.Select((a, i) => new ModelRoomEdge { A = a, B = edges[(i + 1) % 4], ElementName = "Wall" }).ToList() }
            };
            var area = new AnalysisArea { Mode = mode };
            area.BoundaryRooms.Add(room.ToPolygon());
            area.WallGroups.AddRange(ModelRooms.WallGroups(new[] { room }));
            area.Settings.ReceiverHeightM = 0;
            area.LuminaireGroups.Add(new LuminaireTypeGroup
            {
                TypeKey = "Pendant : A", FamilyName = "Pendant", TypeName = "A",
                Mapping = new LuminaireTypeMapping { TypeKey = "Pendant : A", PhotometricFilePath = _file, Mounting = mounting },
                Instances = new List<LuminaireInstance>
                {
                    new LuminaireInstance { ElementId = 7, TypeKey = "Pendant : A", Position = new Vec3(2, 2, 8), FacingDirection = new Vec3(0, 1, 0),
                        LevelName = "L2", LevelElevationM = 5, ElevationFromLevelM = 3, BodyBelowM = below }
                }
            });
            return area;
        }

        static CalculationJobInput Job(AnalysisArea a) => JobInputBuilder.FromArea(a, "j", "", "", CalculationQuality.Draft);

        /// <summary>Checks each point against I h / d³ for a light at a height above the floor.</summary>
        static void CheckLux(CalculationJobInput job, double lightAboveFloor)
        {
            CalculationJobOutput o = JobRunner.Compute(job, CancellationToken.None, null);
            Assert.True(o.Status == CalculationStatus.Completed, o.Error);
            Assert.NotEmpty(o.Results);
            foreach (ReceiverResult r in o.Results)
            {
                double x = r.Position.X - 2, y = r.Position.Y - 2, d2 = x * x + y * y + lightAboveFloor * lightAboveFloor;
                Assert.Equal(1000 * lightAboveFloor / (d2 * Math.Sqrt(d2)), r.Values[0], 6);
            }
        }

        [Fact]
        public void Pendant_ShinesFromItsLowerEdge_AndTheCeilingStaysAtTheInsertionPoint()
        {
            CalculationJobInput job = Job(Area(5, 1.2));
            Assert.Equal(6.8, job.Sources[0].Position.Z, 9);
            Assert.Equal(3.0, job.Rooms[0].CeilingHeightM, 9);
            CheckLux(job, 1.8);
        }

        [Theory]
        [InlineData(null)]
        [InlineData(0.0)]
        [InlineData(0.2)]
        public void LuminaireInOrOnTheCeiling_StaysAsItWas(double? below)
        {
            Assert.Equal(new Vec3(2, 2, 8), Job(Area(5, below)).Sources[0].Position);
            Assert.Equal(AreaFingerprint.Compute(Area(5, null)), AreaFingerprint.Compute(Area(5, below)));
        }

        [Fact]
        public void TallLuminaireOnAWall_StaysAtItsInsertionPoint() =>
            Assert.Equal(8, Job(Area(5, 0.6, mounting: MountingType.WallMounted)).Sources[0].Position.Z);

        [Theory]
        [InlineData(1.7)]   // floor on the level below, as in a room over two storeys
        [InlineData(5.9)]
        public void RoomWithItsFloorOffTheLevel_IsCalculatedFromThatFloor(double floor)
        {
            CalculationJobInput job = Job(Area(floor, 0));
            Assert.Equal(8 - floor, job.Rooms[0].CeilingHeightM, 9);
            CheckLux(job, 8 - floor);
        }

        [Fact]
        public void RoomWithItsFloorOffTheLevel_ReflectsLightToo()
        {
            AnalysisArea a = Area(1.7, 2.1, CalculationMode.Normal);
            CalculationJobOutput o = JobRunner.Compute(Job(a), CancellationToken.None, null);
            Assert.True(o.Status == CalculationStatus.Completed, o.Error);
            Assert.DoesNotContain(o.Warnings, w => w.Contains("another level") || w.Contains("above the ceiling"));
            // 4.2 m above the floor: more than the direct light alone
            foreach (ReceiverResult r in o.Results)
            {
                double x = r.Position.X - 2, y = r.Position.Y - 2, d2 = x * x + y * y + 4.2 * 4.2;
                Assert.True(r.Values[0] > 1000 * 4.2 / (d2 * Math.Sqrt(d2)));
            }
        }

        [Fact]
        public void LuminaireOfAnotherStorey_IsStillLeftOut()
        {
            AnalysisArea a = Area(1.7, 0);
            a.LuminaireGroups[0].Instances[0].LevelElevationM = 9;
            CalculationJobOutput o = JobRunner.Compute(Job(a), CancellationToken.None, null);
            Assert.Equal(CalculationStatus.Failed, o.Status);
            Assert.Contains("another level", o.Error);
        }

        [Fact]
        public void Checklist_AcceptsTheFloor_AndTellsAboutPendants()
        {
            List<PreflightItem> items = RunPreflight.Check(RunPreflight.InputFor(Area(1.7, 2.13), ""));
            Assert.DoesNotContain(items, i => i.Title.Contains("another level") || i.Title.Contains("below the floor") || i.Title.Contains("read again"));
            Assert.Contains(items, i => i.IsOk && i.Title == "Pendants" && i.Detail.Contains("13 m below"));
            Assert.Contains(RunPreflight.Check(RunPreflight.InputFor(Area(5, null), "")), i => i.IsWarning && i.Title.Contains("read again"));
        }

        [Fact]
        public void Fingerprint_FollowsTheDropAndTheLevel()
        {
            Assert.NotEqual(AreaFingerprint.Compute(Area(5, 0)), AreaFingerprint.Compute(Area(5, 1.2)));
            AnalysisArea before = Area(1.7, 0), now = Area(1.7, 0);
            before.BoundaryRooms[0].LevelElevationM = null;
            Assert.NotEqual(AreaFingerprint.Compute(before), AreaFingerprint.Compute(now));
        }
    }
}
