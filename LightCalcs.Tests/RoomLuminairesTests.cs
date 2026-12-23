using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using Xunit;

namespace LightCalcs.Tests
{
    public class RoomLuminairesTests
    {
        static RoomPolygon Room(string key, double x, double w, double floor = 0) => new RoomPolygon
        {
            ModelRoomKey = "|" + key, Name = key, FloorElevationM = floor,
            Vertices = { new Vec2(x, 0), new Vec2(x + w, 0), new Vec2(x + w, 3), new Vec2(x, 3) }
        };

        static readonly RoomPolygon A = Room("A", 0, 4), B = Room("B", 4.1, 4);      // a 100 mm wall between them

        static LuminaireInstance At(int id, double x, double y, double z = 2.8) => new LuminaireInstance { ElementId = id, TypeKey = "Exit : 3W", Position = new Vec3(x, y, z) };

        static List<string> In(RoomPolygon[] rooms, params LuminaireInstance[] l) =>
            RoomLuminaires.In(rooms, l.ToDictionary(i => i.Key, i => i.Position), (p, floor) => false);

        [Fact]
        public void In_TakesTheOnesInsideAndOnTheWalls_NotTheNeighbours()
        {
            LuminaireInstance inside = At(1, 2, 1), onWall = At(2, 4.0, 1), otherSide = At(3, 4.1, 1), next = At(4, 6, 1), below = At(5, 2, 1, -0.5);
            Assert.Equal(new[] { "1", "2" }, In(new[] { A }, inside, onWall, otherSide, next, below));
            Assert.Equal(new[] { "1", "2", "3", "4" }, In(new[] { A, B }, inside, onWall, otherSide, next, below));
        }

        [Fact]
        public void In_LeavesOutAHole_AndTheStoreyAbove()
        {
            RoomPolygon room = A.Clone();
            room.Holes.Add(new List<Vec2> { new Vec2(1, 1), new Vec2(2, 1), new Vec2(2, 2), new Vec2(1, 2) });
            Assert.Equal(new[] { "2" }, In(new[] { room }, At(1, 1.5, 1.5), At(2, 3, 1.5)));

            var positions = new Dictionary<string, Vec3> { ["1"] = new Vec3(2, 1, 2.8), ["2"] = new Vec3(2, 1, 6) };
            Assert.Equal(new[] { "1" }, RoomLuminaires.In(new[] { A }, positions, (p, floor) => p.Z > floor + 3.5));
        }

        [Fact]
        public void Follow_AddsAndRemovesWithTheRooms_AndKeepsTheOnesPickedOutside()
        {
            var list = new[] { At(9, 20, 20), At(1, 2, 1) };
            var model = new[] { At(9, 20, 20), At(1, 2, 1), At(4, 6, 1) }.ToDictionary(i => i.Key, i => i.Position);
            RoomPolygon[] none = { }, a = { A }, ab = { A, B }, b = { B };

            Assert.Equal(new[] { "9", "1", "4" }, RoomLuminaires.Follow(list, a, ab, model, new[] { "1", "4" }));
            Assert.Equal(new[] { "9", "4" }, RoomLuminaires.Follow(list, a, b, model, new[] { "4" }));
            Assert.Equal(new[] { "9" }, RoomLuminaires.Follow(list, a, none, model, new string[0]));

            // Moved out of the room in the model: it goes when the same room is read again
            model["1"] = new Vec3(15, 1, 2.8);
            Assert.Equal(new[] { "9" }, RoomLuminaires.Follow(list, a, a, model, new string[0]));
        }

        static LightCalcsProject Project(params LuminaireTypeMapping[] perArea)
        {
            var p = new LightCalcsProject { ProjectKey = "K", Areas = perArea.Select((m, i) => new AnalysisArea { Name = "Area " + (i + 1), LuminaireGroups = { new LuminaireTypeGroup { TypeKey = "Exit : 3W", Mapping = m, Instances = { At(i, 1, 1) } } } }).ToList() };
            p.ActiveAreaId = p.Areas[0].Id;
            return p;
        }

        static LuminaireTypeMapping Type(string file, int turn = 0, bool leftOut = false, MountingType mounting = MountingType.Ceiling) =>
            new LuminaireTypeMapping { TypeKey = "Exit : 3W", PhotometricFilePath = file, PhotometryTurnDeg = turn, IsLeftOut = leftOut, Mounting = mounting };

        [Fact]
        public void LightFile_ChosenInOneArea_AppliesInAll_AndKeepsTheirOtherSettings()
        {
            LightCalcsProject p = Project(Type("new.ldt", 90), Type("old.ldt", 0, false, MountingType.WallMounted), Type("", 0, true), Type("new.ldt", 90));
            string before = AreaFingerprint.Compute(p.Areas[1]);
            var changed = p.ShareLightFile(p.Areas[0].LuminaireGroups[0].Mapping, p.Areas[0]);
            Assert.Equal(new[] { "Area 2", "Area 3" }, changed.Select(a => a.Name));
            Assert.All(p.Areas, a => Assert.Equal(("new.ldt", 90), (a.LuminaireGroups[0].Mapping.PhotometricFilePath, a.LuminaireGroups[0].Mapping.PhotometryTurnDeg)));
            Assert.Equal(MountingType.WallMounted, p.Areas[1].LuminaireGroups[0].Mapping.Mounting);
            Assert.True(p.Areas[2].LuminaireGroups[0].Mapping.IsLeftOut);
            Assert.NotEqual(before, AreaFingerprint.Compute(p.Areas[1]));     // its results are outdated
        }

        [Fact]
        public void ALightFile_IsNotCarriedToAnotherProject_ButTheMountingIs()
        {
            var library = new List<LuminaireTypeMapping> { Type("old.ldt", 90) };           // settings from before: no project known
            LuminaireTypeMapping In(string key) => LuminaireTypeMapping.InProject(library, key).Single();
            Assert.Equal(("", 0), (In("A").PhotometricFilePath, In("A").PhotometryTurnDeg));

            Type("a.ldt", 90, false, MountingType.WallMounted).KeepIn(library, "A");
            Assert.Equal("A", Assert.Single(library).ProjectKey);
            Assert.Equal(("a.ldt", 90), (In("a").PhotometricFilePath, In("a").PhotometryTurnDeg));
            Assert.Equal(("", 0, MountingType.WallMounted), (In("B").PhotometricFilePath, In("B").PhotometryTurnDeg, In("B").Mounting));
            Assert.Null(In("B").ProjectKey);
            Assert.Equal("", new LightCalcsProject { ProjectKey = "B" }.KnownMappings(library).Single().PhotometricFilePath);

            // Each project keeps its own; no file does not replace one
            Type("b.ldt").KeepIn(library, "B");
            Type("").KeepIn(library, "A");
            Assert.Equal(("a.ldt", "b.ldt", ""), (In("A").PhotometricFilePath, In("B").PhotometricFilePath, In("C").PhotometricFilePath));

            LuminaireTypeMapping.CopyProject(library, "A", "A2");                           // Save As
            Assert.Equal(("a.ldt", "a.ldt"), (In("A").PhotometricFilePath, In("A2").PhotometricFilePath));
        }

        [Fact]
        public void NewLuminaires_StartFromTheProjectsLightFile_ThenTheLibrarys()
        {
            var library = new[] { Type("library.ldt"), new LuminaireTypeMapping { TypeKey = "Other : X", PhotometricFilePath = "x.ies" } };
            LightCalcsProject p = Project(Type(""), Type("project.ldt", 180));
            foreach (LuminaireTypeMapping m in library) m.ProjectKey = p.ProjectKey;
            var known = p.KnownMappings(library);
            Assert.Equal("project.ldt", known.Single(m => m.TypeKey == "Exit : 3W").PhotometricFilePath);
            Assert.Equal("x.ies", known.Single(m => m.TypeKey == "Other : X").PhotometricFilePath);
            Assert.Equal("library.ldt", Project(Type("")).KnownMappings(library)[0].PhotometricFilePath);
            Assert.Equal("", p.Areas[0].LuminaireGroups[0].Mapping.PhotometricFilePath);     // looking changes nothing

            // A type already in the area without a file gets it too, and keeps its own mounting
            var current = new LuminaireTypeGroup { TypeKey = "Exit : 3W", Mapping = Type("", 0, false, MountingType.WallMounted), Instances = { At(1, 1, 1) } };
            LuminaireTypeMapping merged = ModelSync.MergeLuminaires(new[] { current }, new[] { At(1, 1, 1) }, new[] { "1" }, known).Groups.Single().Mapping;
            Assert.Equal(("project.ldt", 180, MountingType.WallMounted), (merged.PhotometricFilePath, merged.PhotometryTurnDeg, merged.Mounting));
        }

        [Fact]
        public void LeftOutType_ChangesTheFingerprintLikeARemovedOne()
        {
            LightCalcsProject p = Project(Type("a.ldt", 0, true));
            AnalysisArea empty = p.Areas[0].DeepCopy();
            empty.LuminaireGroups.Clear();
            Assert.Equal(AreaFingerprint.Compute(empty), AreaFingerprint.Compute(p.Areas[0]));
            p.Areas[0].LuminaireGroups[0].Mapping.IsLeftOut = false;
            Assert.NotEqual(AreaFingerprint.Compute(empty), AreaFingerprint.Compute(p.Areas[0]));
        }

        [Fact]
        public void Preflight_NamesLeftOutLuminaires_AndBlocksWhenAllAre()
        {
            var all = new List<LuminaireInstance> { At(1, 1, 1), At(2, 2, 1) };
            var input = new PreflightInput { Boundary = { A }, WallLineStyleCount = 1, Luminaires = all, IncludedLuminaires = all.Take(1).ToList(), LeftOutCount = 1 };
            Assert.Equal("1 luminaire, 1 left out (type not ticked)", RunPreflight.Check(input).Single(i => i.Title == "Luminaires").Detail);
            input.IncludedLuminaires = new List<LuminaireInstance>();
            input.LeftOutCount = 2;
            Assert.StartsWith("No luminaire type is ticked", RunPreflight.BlockReason(RunPreflight.Check(input)));
        }

        [Fact]
        public void OpenArea_FollowsItsRoom()
        {
            RoomPolygon wider = Room("A", 0, 5);
            var made = new CalculationZone { Kind = ZoneKind.OpenArea, Outline = A.Vertices.ToList(), Source = "Room", RoomKey = "|A" };
            var older = new CalculationZone { Kind = ZoneKind.OpenArea, Outline = A.Vertices.ToList(), Source = "Room" };
            var drawn = new CalculationZone { Kind = ZoneKind.OpenArea, Outline = A.Vertices.ToList(), Source = "Detail lines" };
            var other = new CalculationZone { Kind = ZoneKind.OpenArea, Outline = B.Vertices.ToList(), Source = "Room", RoomKey = "|B" };
            var zones = new[] { made, older, drawn, other };

            Assert.Empty(ModelRooms.OutdatedOpenAreas(zones, new[] { A, B }, new[] { A, B }));
            var outdated = ModelRooms.OutdatedOpenAreas(zones, new[] { A, B }, new[] { wider, B });
            Assert.Equal(new[] { made, older }, outdated.Select(o => o.Key));
            Assert.All(outdated, o => Assert.Same(wider, o.Value));
            // A room that is no longer used leaves its area as it is
            Assert.Empty(ModelRooms.OutdatedOpenAreas(zones, new[] { A, B }, new[] { B }));
        }
    }
}
