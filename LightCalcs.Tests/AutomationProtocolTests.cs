using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LightCalcs.Automation;
using LightCalcs.Domain;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LightCalcs.Tests
{
    public class AutomationProtocolTests
    {
        static ModelRoom Room(string number, string name = "Class", string key = "") =>
            new ModelRoom { Key = key.Length > 0 ? key : "|" + number, Number = number, Name = name, LevelName = "02", AreaM2 = 52.04 };

        static ModelLevel Level(string name, double m) => new ModelLevel { Name = name, ElevationM = m };

        static AutomationRefusedException Refused(Action a) => Assert.Throws<AutomationRefusedException>(a);

        [Fact]
        public void Request_ReadsFields_AndRefusesWrongTypes()
        {
            JObject r = AutomationProtocol.ParseRequest("{\"operation\":\"LISTROOMS\",\"level\":\" 02 \",\"rooms\":[204,\"205\",\"204\",\"\"],\"includeElementIds\":true,\"find\":null}");
            Assert.Equal(AutomationProtocol.OpListRooms, AutomationProtocol.Operation(r));
            Assert.Equal("02", AutomationProtocol.Text(r, "level"));
            Assert.Equal("", AutomationProtocol.Text(r, "find"));
            Assert.Equal(new[] { "204", "205" }, AutomationProtocol.Texts(r, "rooms"));
            Assert.Empty(AutomationProtocol.Texts(r, "none"));
            Assert.True(AutomationProtocol.Flag(r, "includeElementIds"));

            Refused(() => AutomationProtocol.ParseRequest("[1]"));
            Refused(() => AutomationProtocol.Texts(r, "level"));
            Refused(() => AutomationProtocol.Text(r, "rooms"));
            Refused(() => AutomationProtocol.Flag(r, "level"));
            Assert.Contains("listRooms", Refused(() => AutomationProtocol.Operation(AutomationProtocol.ParseRequest(""))).Message);
        }

        [Fact]
        public void Answers_CarryStatusAndDetails()
        {
            JObject done = JObject.Parse(AutomationProtocol.Done(1, "2 room(s).", new JObject { ["rooms"] = new JArray(1, 2) }));
            Assert.True((bool)done["ok"]!);
            Assert.Equal("done", (string?)done["status"]);
            Assert.Equal(2, ((JArray)done["rooms"]!).Count);
            JObject refused = JObject.Parse(AutomationProtocol.Refused(1, new AutomationRefusedException("No.", new JObject { ["levels"] = new JArray() })));
            Assert.False((bool)refused["ok"]!);
            Assert.Equal("refused", (string?)refused["status"]);
            Assert.NotNull(refused["levels"]);
            Assert.Equal("failed", (string?)JObject.Parse(AutomationProtocol.Failed(1, new InvalidOperationException("x")))["status"]);
        }

        [Fact]
        public void Levels_OfLinksAreListedOnlyWhereTheModelHasNone_AndRoomsAreCountedByHeight()
        {
            List<ModelLevel> levels = ModelRooms.Levels(new[] { Level("02 Floor", 3.6), Level("01 Floor", 0) },
                new[] { Level("AR 02", 3.55), Level("AR 03", 7.2) }, new[] { 0.0, 3.55, 3.6, 7.2 });
            Assert.Equal(new[] { "01 Floor", "02 Floor", "AR 03" }, levels.Select(l => l.Name));
            Assert.Equal(new[] { 1, 2, 1 }, levels.Select(l => l.Rooms));
        }

        [Fact]
        public void Level_IsFoundByWholeName_ThenByPart_ButNeverGuessed()
        {
            var levels = new[] { Level("Level 1", 0), Level("Level 10", 30), Level("Level 1 ceiling", 0.4), Level("Roof", 40) };
            Assert.Equal("Level 1", AutomationProtocol.FindLevel(levels, "level 1").Name);
            Assert.Equal("Roof", AutomationProtocol.FindLevel(levels, "roo").Name);
            AutomationRefusedException several = Refused(() => AutomationProtocol.FindLevel(levels, "Level"));
            Assert.Contains("several", several.Message);
            Assert.Equal(4, ((JArray)several.Details["levels"]!).Count);
            Refused(() => AutomationProtocol.FindLevel(levels, "Basement"));
        }

        [Fact]
        public void Rooms_ArePickedByKeyNumberOrTitle_AndAmbiguousOnesAreRefusedTogether()
        {
            var rooms = new[] { Room("204"), Room("205", "Corridor"), Room("101", "Hall", "|a"), Room("101", "Hall", "L|b") };
            Assert.Equal(new[] { "205", "204" }, AutomationProtocol.PickRooms(rooms, new[] { "205 corridor", "204", "|204" }).Select(r => r.Number));
            Assert.Equal("205", AutomationProtocol.PickRooms(rooms, new[] { "corridor" }).Single().Number);
            Assert.Contains("fits 2 rooms", Refused(() => AutomationProtocol.PickRooms(rooms, new[] { "Hall" })).Message);
            Assert.Equal("L|b", AutomationProtocol.PickRooms(rooms, new[] { "L|b" }).Single().Key);
            AutomationRefusedException ex = Refused(() => AutomationProtocol.PickRooms(rooms, new[] { "204", "101", "999" }));
            Assert.Contains("'101' fits 2 rooms", ex.Message);
            Assert.Contains("no room '999'", ex.Message);
            Assert.Equal(2, ((JArray)ex.Details["candidates"]!).Count);
        }

        [Fact]
        public void Type_TellsMissingUnusableAndUsableLightFiles()
        {
            LuminaireTypeGroup Group(string path) => new LuminaireTypeGroup
            {
                TypeKey = "F : T", Mapping = new LuminaireTypeMapping { PhotometricFilePath = path }, Instances = { new LuminaireInstance { ElementId = 7 } }
            };
            LuminaireTypeGroup none = Group(""), lost = Group("/no/such.ldt"), good = Group(Path.Combine(AppContext.BaseDirectory, "Data", "LC-TEST-A.ldt"));

            Assert.Equal(JTokenType.Null, AutomationProtocol.TypeRow(none, false)["lightFile"]!.Type);
            JObject lostRow = (JObject)AutomationProtocol.TypeRow(lost, false)["lightFile"]!;
            Assert.False((bool)lostRow["usable"]!);
            Assert.NotNull(lostRow["problem"]);
            JObject row = AutomationProtocol.TypeRow(good, true);
            Assert.True((bool)row["lightFile"]!["usable"]!);
            Assert.True((double)row["lightFile"]!["fluxLm"]! > 0);
            Assert.Equal(7, (int)row["elementIds"]![0]!);
            Assert.Equal(new[] { false, false, true }, new[] { none, lost, good }.Select(AutomationProtocol.IsReady));
        }

        [Fact]
        public void Area_ListsBothLightings()
        {
            var area = new AnalysisArea { Name = "Class 204", MaintenanceFactor = 0.8 };
            area.SwitchTo(CalculationMode.Normal);
            JObject row = AutomationProtocol.AreaRow(area);
            Assert.Equal(new[] { "Emergency", "Normal" }, row["lightings"]!.Select(l => (string?)l["mode"]));
            Assert.Equal(0.8, (double)row["lightings"]![0]!["maintenanceFactor"]!);
            Assert.Equal("NotCalculated", (string?)row["lightings"]![1]!["results"]);
        }

        [Theory]
        [InlineData("Lighting Fixtures", "OST_LightingFixtures")]
        [InlineData("OST_DataDevices", "OST_DataDevices")]
        [InlineData("", "")]
        public void Category_TakesTheShownName(string given, string expected) => Assert.Equal(expected, AutomationProtocol.CategoryName(given));
    }
}
