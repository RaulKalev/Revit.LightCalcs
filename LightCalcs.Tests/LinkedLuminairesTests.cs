using System.Collections.Generic;
using System.Linq;
using LightCalcs.Automation;
using LightCalcs.Domain;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LightCalcs.Tests
{
    public class LinkedLuminairesTests
    {
        const string Link = "5f2a-0001", Other = "5f2a-0002";

        static readonly RoomPolygon A = new RoomPolygon { ModelRoomKey = "|A", Name = "A", Vertices = { new Vec2(0, 0), new Vec2(4, 0), new Vec2(4, 3), new Vec2(0, 3) } };

        static LuminaireInstance At(int id, string link, double x, double y = 1, double z = 2.8) =>
            new LuminaireInstance { ElementId = id, LinkId = link, TypeKey = "Panel : 30W", Position = new Vec3(x, y, z), LevelName = "1" };

        static LuminaireLink L(string id, bool used = false, int count = 0, bool loaded = true) =>
            new LuminaireLink { Id = id, Name = "Model " + id, IsUsed = used, Count = count, IsLoaded = loaded };

        [Fact]
        public void Key_TellsTheSameElementIdOfTwoModelsApart()
        {
            Assert.Equal("7", At(7, null, 0).Key);
            Assert.NotEqual(At(7, Link, 0).Key, At(7, Other, 0).Key);
            Assert.True(LuminaireKeys.TryParse(At(7, Link, 0).Key, out string link, out int id));
            Assert.Equal((Link, 7), (link, id));
            Assert.True(LuminaireKeys.TryParse("7", out link, out id));
            Assert.Equal(("", 7), (link, id));
            Assert.False(LuminaireKeys.TryParse("", out _, out _));
        }

        [Fact]
        public void Links_AreListedWithTheirCounts_AndNoneIsUsedUntilTicked()
        {
            var found = new[] { "1", Link + "|1", Link + "|2" };
            var links = RoomLuminaires.Links(new[] { L(Link), L(Other) }, null, found);
            Assert.Equal((Link, false, 2), (links.Single().Id, links[0].IsUsed, links[0].Count));
            Assert.Equal(new[] { "1" }, RoomLuminaires.OfUsed(found, links));

            links = RoomLuminaires.Links(new[] { L(Link), L(Other) }, new[] { L(Link, true, 9), L("deleted", true, 3) }, found);
            Assert.Equal(new[] { Link }, links.Select(l => l.Id));
            Assert.Equal(found, RoomLuminaires.OfUsed(found, links));
        }

        [Fact]
        public void ALinkThatIsNotLoaded_KeepsItsTickCountAndLuminaires()
        {
            LuminaireLink link = RoomLuminaires.Links(new[] { L(Link, loaded: false) }, new[] { L(Link, true, 2) }, new string[0]).Single();
            Assert.Equal((true, 2), (link.IsUsed, link.Count));

            var list = new[] { At(1, null, 1), At(1, Link, 2) };
            var wanted = RoomLuminaires.Follow(list, new[] { A }, new[] { A }, new Dictionary<string, Vec3> { ["1"] = list[0].Position }, new[] { "1" });
            Assert.Equal(list.Select(l => l.Key), wanted);
            var groups = ModelSync.GroupByType(list, k => null);
            LuminaireSyncResult r = ModelSync.MergeLuminaires(groups, new[] { At(1, null, 1) }, wanted, null, null, new[] { list[1].Key });
            Assert.Equal((1, 0, 2), (r.NotLoaded, r.MissingIds.Count, r.Groups.Single().Count));
            Assert.Equal(new[] { list[1].Key }, ModelSync.MergeLuminaires(groups, new[] { At(1, null, 1) }, wanted, null).MissingIds);
        }

        [Fact]
        public void Unticking_TakesTheLinksLuminairesOutOfTheRooms_AndLeavesTheOthers()
        {
            var list = new[] { At(1, null, 1), At(1, Link, 2), At(2, Link, 20), At(1, Other, 3) };
            var positions = list.ToDictionary(l => l.Key, l => l.Position);
            var wanted = RoomLuminaires.Follow(list, new[] { A }, new[] { A }, positions, new[] { "1" }, new[] { Link });
            Assert.Equal(new[] { list[0].Key, list[2].Key, list[3].Key }, wanted);
        }

        [Fact]
        public void AimMadeForALinkedLuminaire_WinsOverTheLinks()
        {
            LuminaireInstance old = At(1, Link, 1), fresh = At(1, Link, 1);
            old.AimOffsetDeg = 90; old.AimKeptHere = true;
            fresh.ModelAimDeg = 0; fresh.AimOffsetDeg = 10; fresh.FacingDirection = new Vec3(1, 0, 0);
            LuminaireInstance now = ModelSync.MergeLuminaires(ModelSync.GroupByType(new[] { old }, k => null), new[] { fresh }, new[] { old.Key }, null).Groups[0].Instances[0];
            Assert.Equal((90.0, true), (now.AimOffsetDeg.Value, now.AimKeptHere));
            Assert.Equal(90, LuminaireAim.HorizontalAngleDeg(now.FacingDirection).Value, 6);
        }

        static AnalysisArea Area(params LuminaireInstance[] l) => new AnalysisArea { BoundaryRooms = { A }, LuminaireGroups = ModelSync.GroupByType(l, k => new LuminaireTypeMapping { TypeKey = k }) };

        [Fact]
        public void Preflight_WarnsOfTheSameLuminaireInTwoModels_AndNamesALinkThatHasThem()
        {
            bool Warns(AnalysisArea a) => RunPreflight.Check(RunPreflight.InputFor(a, "")).Any(i => i.IsWarning && i.Title.Contains("in the place of another"));
            Assert.True(Warns(Area(At(1, null, 1), At(8, Link, 1.05))));
            Assert.False(Warns(Area(At(1, null, 1), At(8, Link, 2))));
            Assert.False(Warns(Area(At(1, null, 1), At(2, null, 1))));
            Assert.Single(RoomLuminaires.Doubled(new[] { At(1, Link, 1), At(1, Other, 1) }));

            AnalysisArea empty = Area();
            empty.LuminaireLinks.Add(L(Link, false, 6));
            Assert.Contains($"'Model {Link}' (6)", RunPreflight.Check(RunPreflight.InputFor(empty, "")).Single(i => i.Title == "No luminaires").Detail);
        }

        [Fact]
        public void Area_KeepsItsLinks_AndHostLuminairesAreStoredAsBefore()
        {
            AnalysisArea area = Area(At(1, null, 1));
            Assert.DoesNotContain("LinkId", JsonConvert.SerializeObject(area));
            string before = AreaFingerprint.Compute(area);
            area.LuminaireLinks.Add(L(Link, true, 2));
            Assert.Equal(before, AreaFingerprint.Compute(area));
            AnalysisArea copy = JsonConvert.DeserializeObject<AnalysisArea>(JsonConvert.SerializeObject(area)).DeepCopy();
            Assert.Equal((Link, true, 2), (copy.LuminaireLinks.Single().Id, copy.LuminaireLinks[0].IsUsed, copy.LuminaireLinks[0].Count));
            Assert.NotSame(area.LuminaireLinks[0], area.DeepCopy().LuminaireLinks[0]);

            area.LuminaireGroups[0].Instances[0].LinkId = Link;
            Assert.NotEqual(before, AreaFingerprint.Compute(area));
            Assert.Equal(Link + "|1", JobInputBuilder.BuildSource(area.LuminaireGroups[0].Instances[0], null, "").LuminaireKey);

            var old = new LightCalcsProject { Areas = { area } };
            area.LuminaireLinks = null;
            old.Normalise();
            Assert.Empty(area.LuminaireLinks);
        }

        [Fact]
        public void Automation_UsesTheNamedLinks_AndRefusesOthers()
        {
            var links = new[] { L(Link), L(Other, loaded: false) };
            Assert.Null(AutomationRunRequest.LinkNames(new JObject()));
            Assert.Equal(new[] { Link }, AutomationProtocol.UseLinks(links, new[] { "model " + Link }).Where(l => l.IsUsed).Select(l => l.Id));
            Assert.DoesNotContain(AutomationProtocol.UseLinks(links, new string[0]), l => l.IsUsed);
            Assert.Contains("no link", Assert.Throws<AutomationRefusedException>(() => AutomationProtocol.UseLinks(links, new[] { "x" })).Message);
            Assert.Contains("not loaded", Assert.Throws<AutomationRefusedException>(() => AutomationProtocol.UseLinks(links, new[] { Other })).Message);
            Assert.Equal(2, (int)AutomationProtocol.LeftInLinks(new[] { "1", Link + "|1", Link + "|2" }, links)["Model " + Link]);

            JObject row = AutomationProtocol.TypeRow(Area(At(1, null, 1), At(5, Link, 2)).LuminaireGroups[0], true);
            Assert.Equal(new[] { 1 }, row["elementIds"].Select(i => (int)i));
            Assert.Equal((Link, 5), ((string)row["linkedElementIds"][0]["linkUniqueId"], (int)row["linkedElementIds"][0]["elementId"]));
        }
    }
}
