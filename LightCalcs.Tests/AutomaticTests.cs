using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>What decides whether the window follows the model and calculates by itself.</summary>
    public class AutomaticTests
    {
        static LuminaireInstance Lamp(int id, double x, string type = "A : 1") => new LuminaireInstance
        {
            ElementId = id, TypeKey = type, Position = new Vec3(x, 2, 2.7), AimOffsetDeg = 30,
            LuminousFaces = new List<LuminousFace> { new LuminousFace { Offset = new Vec2(0.1, 0), WidthM = 0.6 } }
        };

        static List<LuminaireTypeGroup> Groups(params LuminaireInstance[] lamps) =>
            ModelSync.GroupByType(lamps, k => new LuminaireTypeMapping { TypeKey = k, PhotometricFilePath = "a.ldt" });

        [Fact]
        public void StoppedRun_IsNotStartedAgainUntilTheInputsChange()
        {
            var runs = new AutomaticRuns();
            Assert.True(runs.MayStart("a", CalculationMode.Normal, "1"));
            runs.Started("a", CalculationMode.Normal, "1");
            Assert.False(runs.MayStart("a", CalculationMode.Normal, "1"));
            Assert.True(runs.MayStart("a", CalculationMode.Normal, "2"));
            Assert.True(runs.MayStart("a", CalculationMode.Emergency, "1"));
            Assert.True(runs.MayStart("b", CalculationMode.Normal, "1"));
        }

        [Fact]
        public void SupersededRun_MayStartAgainWithTheSameInputs()
        {
            var runs = new AutomaticRuns();
            runs.Started("a", CalculationMode.Normal, "1");
            runs.Superseded("a", CalculationMode.Normal);
            Assert.True(runs.MayStart("a", CalculationMode.Normal, "1"));
        }

        [Fact]
        public void SameLuminaires_IgnoresOrderAndRounding()
        {
            LuminaireInstance rounded = Lamp(1, 1 + 1e-9);
            rounded.AimOffsetDeg = 30 + 1e-9;
            Assert.True(ModelSync.SameLuminaires(Groups(Lamp(1, 1), Lamp(2, 5)), Groups(Lamp(2, 5), rounded)));
        }

        [Fact]
        public void SameLuminaires_SeesEveryChange()
        {
            List<LuminaireTypeGroup> before = Groups(Lamp(1, 1), Lamp(2, 5));
            void Differs(params LuminaireInstance[] now) => Assert.False(ModelSync.SameLuminaires(before, Groups(now)));

            Differs(Lamp(1, 1.01), Lamp(2, 5));
            Differs(Lamp(1, 1));
            Differs(Lamp(1, 1), Lamp(2, 5), Lamp(3, 9));
            Differs(Lamp(1, 1), Lamp(2, 5, "A : 2"));
            LuminaireInstance changed = Lamp(2, 5);
            changed.AimOffsetDeg = null;
            Differs(Lamp(1, 1), changed);
            changed = Lamp(2, 5);
            changed.Group = "K1";
            Differs(Lamp(1, 1), changed);
            changed = Lamp(2, 5);
            changed.LuminousFaces[0].WidthM = 1.2;
            Differs(Lamp(1, 1), changed);

            List<LuminaireTypeGroup> otherFile = Groups(Lamp(1, 1), Lamp(2, 5));
            otherFile[0].Mapping.PhotometricFilePath = "b.ldt";
            Assert.False(ModelSync.SameLuminaires(before, otherFile));
        }

        static ModelRoom Room(double width, string wall = "Wall 100")
        {
            var c = new[] { new Vec2(0, 0), new Vec2(width, 0), new Vec2(width, 4), new Vec2(0, 4) };
            return new ModelRoom
            {
                Key = "|r1", Number = "1", Name = "Office",
                Loops = { Enumerable.Range(0, 4).Select(i => new ModelRoomEdge { A = c[i], B = c[(i + 1) % 4], ElementName = i == 0 ? wall : "Wall 100" }).ToList() }
            };
        }

        [Fact]
        public void SameRooms_SeesOutlineFloorNameAndWalls()
        {
            ModelRoom was = Room(6);
            var area = new[] { was.ToPolygon() };
            List<WallLineGroup> walls = ModelRooms.WallGroups(new[] { was });
            walls[0].WallType = WallTypeCatalog.FindByKind(WallKind.Glazing);      // the user's choice is not a change of the model

            Assert.True(ModelRooms.AreSame(area, walls, new[] { Room(6) }));
            Assert.False(ModelRooms.AreSame(area, walls, new[] { Room(6.05) }));
            Assert.False(ModelRooms.AreSame(area, walls, new[] { Room(6, "Glass") }));
            Assert.True(ModelRooms.AreSame(area, null, new[] { Room(6, "Glass") }));
            Assert.False(ModelRooms.AreSame(area, walls, new ModelRoom[0]));
            ModelRoom raised = Room(6);
            raised.FloorElevationM = 0.2;
            Assert.False(ModelRooms.AreSame(area, walls, new[] { raised }));
            ModelRoom renamed = Room(6);
            renamed.Name = "Store";
            Assert.False(ModelRooms.AreSame(area, walls, new[] { renamed }));
        }

        [Fact]
        public void SameRooms_SurvivesStoring()
        {
            var project = new LightCalcsProject();
            project.Areas.Add(new AnalysisArea { BoundaryRooms = { Room(20 / 3.0).ToPolygon() }, WallGroups = ModelRooms.WallGroups(new[] { Room(20 / 3.0) }) });
            AnalysisArea back = IO.ProjectStore.Deserialize(IO.ProjectStore.Serialize(project)).Areas.Last();
            Assert.True(ModelRooms.AreSame(back.BoundaryRooms, back.WallGroups, new[] { Room(20 / 3.0) }));
        }
    }
}
