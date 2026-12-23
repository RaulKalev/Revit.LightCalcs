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
    /// <summary>Giving a luminaire type its light file through the automation API, without Revit.</summary>
    public class AutomationLightFileTests
    {
        static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "Data", name);
        static readonly string FileA = Data("LC-TEST-A.ldt"), FileB = Data("LC-TEST-B.ldt");

        static AutomationLightFile Parse(string type, string path, object? turn = null) => AutomationLightFile.Parse(new JObject
        {
            ["operation"] = "setLightFile", ["type"] = type, ["path"] = path, ["turnDeg"] = turn == null ? null : JToken.FromObject(turn)
        });

        static LuminaireTypeGroup Group(string key, string file, int turn = 0, bool leftOut = false) => new LuminaireTypeGroup
        {
            TypeKey = key,
            Mapping = new LuminaireTypeMapping { TypeKey = key, PhotometricFilePath = file, PhotometryTurnDeg = turn, IsLeftOut = leftOut, Mounting = MountingType.WallMounted },
            Instances = { new LuminaireInstance { ElementId = 1, TypeKey = key } }
        };

        static LightCalcsProject Project(params LuminaireTypeGroup[] perArea)
        {
            var p = new LightCalcsProject { ProjectKey = "K", Areas = perArea.Select((g, i) => new AnalysisArea { Name = "Area " + (i + 1), LuminaireGroups = { g } }).ToList() };
            p.ActiveAreaId = p.Areas[0].Id;
            return p;
        }

        static List<string> Names(JObject row, string field) => row[field]!.Select(t => (string)t!).ToList();

        [Fact]
        public void WrongRequestsAndUnusableFiles_AreRefused()
        {
            string Why(Action a) => Assert.Throws<AutomationRefusedException>(a).Message;
            Assert.Contains("'type'", Why(() => Parse("", FileA)));
            Assert.Contains("None is assumed", Why(() => Parse("F : A", "")));
            Assert.Contains("no full path", Why(() => Parse("F : A", "a.ldt")));
            Assert.Contains("cannot be found", Why(() => Parse("F : A", Data("none.ldt"))));
            Assert.Contains("cannot be used", Why(() => Parse("F : A", typeof(AutomationLightFile).Assembly.Location)));
            Assert.Contains("0, 90, 180 or 270", Why(() => Parse("F : A", FileA, 45)));
            Assert.Contains("0, 90, 180 or 270", Why(() => Parse("F : A", FileA, "90")));
            Assert.Contains("Unknown field(s): file", Why(() => AutomationLightFile.Parse(JObject.Parse("{\"type\":\"F : A\",\"file\":\"x\"}"))));
            Assert.Equal(FileA, Parse("F : A", "\"" + FileA + "\"").FilePath);
        }

        [Fact]
        public void NewType_GetsItsFileInTheLibrary_SoTheNextAreaHasIt()
        {
            var library = new List<LuminaireTypeMapping>();
            JObject row = Parse("f : a", FileA).ApplyTo(null, library, new[] { Group("F : A", "", 0, true) }, "K");
            LuminaireTypeMapping kept = Assert.Single(library);
            Assert.Equal(("F : A", FileA, false, MountingType.WallMounted), (kept.TypeKey, kept.PhotometricFilePath, kept.IsLeftOut, kept.Mounting));
            Assert.True((bool)row["type"]!["lightFile"]!["usable"]!);
            Assert.Null((string?)row["replacedPath"]);
            Assert.NotEmpty(row["fileSays"]!);
            Assert.Empty(row["changedAreas"]!);
            LightCalcsProject empty = Project(Group("G : B", ""));
            Assert.Equal(FileA, empty.KnownMappings(library).Single(m => m.TypeKey == "F : A").PhotometricFilePath);
        }

        [Fact]
        public void KnownType_ChangesInEveryArea_AndTellsWhichResultsAreOutdated()
        {
            LightCalcsProject p = Project(Group("F : A", FileA, 90), Group("F : A", FileA, 90, true), Group("G : B", FileA));
            AnalysisArea first = p.Areas[0];
            first.LastJobId = "job_1";
            first.LastRunUtc = DateTime.UtcNow;
            first.ResultFingerprint = AreaFingerprint.Compute(first);
            Assert.Equal(AreaResultStatus.Current, first.ResultStatus);
            var library = new List<LuminaireTypeMapping> { new LuminaireTypeMapping { TypeKey = "F : A", PhotometricFilePath = "old.ies" } };

            JObject row = Parse("F : A", FileB).ApplyTo(p, library, new[] { p.Areas[0].LuminaireGroups[0], p.Areas[2].LuminaireGroups[0] }, "K");
            Assert.Equal(new[] { "Area 1", "Area 2" }, Names(row, "changedAreas"));
            Assert.Equal(new[] { "Area 1" }, Names(row, "areasToCalculateAgain"));
            Assert.Equal(FileA, (string?)row["replacedPath"]);
            Assert.All(p.Areas.Take(2), a => Assert.Equal((FileB, 90), (a.LuminaireGroups[0].Mapping.PhotometricFilePath, a.LuminaireGroups[0].Mapping.PhotometryTurnDeg)));
            Assert.True(p.Areas[1].LuminaireGroups[0].Mapping.IsLeftOut);
            Assert.Equal(FileA, p.Areas[2].LuminaireGroups[0].Mapping.PhotometricFilePath);
            Assert.Equal((FileB, 90), (library.Single().PhotometricFilePath, library.Single().PhotometryTurnDeg));

            // The same again changes nothing
            Assert.Empty(Parse("F : A", FileB, 90).ApplyTo(p, library, new[] { p.Areas[0].LuminaireGroups[0] }, "K")["changedAreas"]!);
        }

        [Fact]
        public void TypeThatIsNotInTheModel_IsRefused_WithTheOnesThatAre()
        {
            var library = new List<LuminaireTypeMapping>();
            var ex = Assert.Throws<AutomationRefusedException>(() => Parse("F : X", FileA).ApplyTo(null, library, new[] { Group("F : A", "") }, "K"));
            Assert.Equal("F : A", (string?)Assert.Single(ex.Details["types"]!));
            Assert.Empty(library);
        }

        [Fact]
        public void DirectionAndMounting_AreLeftToTheUserToCheck()
        {
            LuminaireTypeGroup g = Group("F : A", "");
            string Notes(string file, object? turn) => string.Join("\n", Names(Parse("F : A", file, turn).ApplyTo(null, new List<LuminaireTypeMapping>(), new[] { g }, "K"), "notes"));
            Assert.DoesNotContain("turnDeg", Notes(FileA, null));      // the same in all directions
            Assert.Contains("turnDeg", Notes(FileB, null));
            Assert.DoesNotContain("turnDeg", Notes(FileB, 90));
            Assert.DoesNotContain("ceiling-mounted", Notes(FileA, null));
            g.Mapping.Mounting = MountingType.Ceiling;
            Assert.Contains("ceiling-mounted", Notes(FileA, null));
        }
    }
}
