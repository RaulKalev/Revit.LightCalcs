using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LightCalcs.Automation;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Report;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>Escape routes and open areas given through the automation API, without Revit.</summary>
    public class AutomationZonesTests
    {
        static readonly string LightFile = Path.Combine(AppContext.BaseDirectory, "Data", "LC-TEST-A.ldt");

        static AutomationRefusedException Refused(Action a) => Assert.Throws<AutomationRefusedException>(a);
        static AutomationZones Parse(string fields) => AutomationZones.Parse(JObject.Parse(("{'operation':'setZones','area':'A'," + fields + "}").Replace('\'', '"')));

        static List<Vec2> Corners(double x) => new List<Vec2> { new Vec2(x, 0), new Vec2(x + 8, 0), new Vec2(x + 8, 4), new Vec2(x, 4) };
        static AnalysisArea Area() => new AnalysisArea
        {
            Name = "A", MaintenanceFactor = 1,
            BoundaryRooms =
            {
                new RoomPolygon { Name = "1 Hall", ModelRoomKey = "|1", Vertices = Corners(0) }, new RoomPolygon { Name = "2 Class", ModelRoomKey = "|2", Vertices = Corners(8) },
                new RoomPolygon { Name = "3 Class", ModelRoomKey = "|3", Vertices = Corners(16) }
            }
        };

        static WallSegment2D Line(double x0, double y0, double x1, double y1) => new WallSegment2D { Start = new Vec2(x0, y0), End = new Vec2(x1, y1) };

        /// <summary>Applies a request; the lines of the "model" are the ones given. Returns what is missing.</summary>
        static List<string> Apply(AnalysisArea area, string fields, params WallSegment2D[] lines)
        {
            var missing = new List<MissingSetting>();
            Parse(fields).ApplyTo(area, ids => lines.ToList(), missing);
            return missing.Select(m => m.Field).ToList();
        }

        const string RouteZone = "{'kind':'EscapeRoute','points':[{'x':1,'y':2},{'x':7,'y':2}],'widthM':2}";

        [Fact]
        public void Equipment_tells_whether_it_is_from_the_model()
        {
            AnalysisArea area = Area();
            area.Zones.Add(new CalculationZone { Name = "Call point 1", Kind = ZoneKind.Equipment, HeightM = 1.4, ModelKey = "link|7", CentreLine = { new Vec2(2, 0.05), new Vec2(2, 1) } });
            area.Zones.Add(new CalculationZone { Name = "Clicked", Kind = ZoneKind.Equipment, HeightM = 1.4, CentreLine = { new Vec2(3, 0.05), new Vec2(3, 1) } });
            Assert.Equal(new[] { true, false }, AutomationZones.Row(area)["zones"].Select(z => (bool)z["fromModel"]));
        }

        [Theory]
        [InlineData("'zones':{}", "must be a list")]
        [InlineData("'zones':[5]", "Zone 1: give")]
        [InlineData("'zones':[{'kind':'Place','room':'1'}]", "unknown kind 'Place'")]
        [InlineData("'zones':[{'kind':'OpenArea','room':'1','width':2}]", "unknown field(s) width")]
        [InlineData("'zones':[{'kind':'OpenArea'}]", "give the shape")]
        [InlineData("'zones':[{'kind':'EscapeRoute','points':[{'x':1,'y':2}]}]", "2 to 500 points")]
        [InlineData("'zones':[{'kind':'EscapeRoute','points':[{'x':1,'y':2},{'x':1}]}]", "'x' and 'y' in metres")]
        [InlineData("'zones':[{'kind':'EscapeRoute','lineIds':['5']}]", "'lineIds' must be")]
        [InlineData("'zones':[{'kind':'OpenArea','room':'1','lineIds':[5]}]", "give one of")]
        [InlineData("'zones':[{'name':'R','widthM':0}]", "Zone 1: 'widthM' must be a number")]
        [InlineData("'zones':[{'name':'R','widthM':1},{'name':'r','widthM':2}]", "Two zones are called")]
        [InlineData("'zone':[]", "Unknown field(s): zone")]
        public void WrongRequests_AreRefused(string fields, string why) => Assert.Contains(why, Refused(() => Parse(fields)).Message);

        [Theory]
        [InlineData("'zones':[{'name':'R','widthM':2}]", "no zone of this name yet")]
        [InlineData("'zones':[{'name':'R','kind':'EscapeRoute','widthM':2}]", "give its shape")]
        [InlineData("'zones':[{'kind':'EscapeRoute','room':'1','widthM':2}]", "an escape route is a line")]
        [InlineData("'zones':[{'kind':'OpenArea','room':'1','widthM':2}]", "only an escape route has 'widthM'")]
        [InlineData("'zones':[{'kind':'OpenArea','room':'9'}]", "has no room '9'")]
        [InlineData("'zones':[{'kind':'OpenArea','room':'class'}]", "fits 2 rooms")]
        [InlineData("'zones':[{'kind':'EscapeRoute','points':[{'x':1000,'y':2000},{'x':7000,'y':2000}],'widthM':2}]", "wholly outside")]
        [InlineData("'zones':[{'kind':'OpenArea','points':[{'x':1,'y':1},{'x':3,'y':1}]}]", "do not enclose")]
        [InlineData("'zones':[{'kind':'OpenArea','points':[{'x':1,'y':1},{'x':3,'y':1},{'x':3,'y':1.5},{'x':1,'y':1.5}]}]", "no calculation points")]
        [InlineData("'remove':['R']", "has no zone 'R'")]
        public void ZonesThatDoNotFitTheArea_AreRefused(string fields, string why) => Assert.Contains(why, Refused(() => Apply(Area(), fields)).Message);

        [Fact]
        public void OpenAreaOfARoom_IsTheRoom_AndFollowsIt()
        {
            AnalysisArea area = Area();
            Assert.Empty(Apply(area, "'zones':[{'kind':'OpenArea','room':'1'},{'kind':'openarea','room':'|2'},{'kind':'OpenArea','room':'3 class','name':'Third'}]"));
            Assert.Equal(new[] { "1 Hall", "2 Class", "Third" }, area.Zones.Select(z => z.Name));
            Assert.Equal(("|1", "Room"), (area.Zones[0].RoomKey, area.Zones[0].Source));
            Assert.Equal(area.BoundaryRooms[0].Vertices, area.Zones[0].Outline);

            // The same room again is not a second open area
            AutomationZones again = Parse("'zones':[{'kind':'OpenArea','room':'3'}]");
            again.ApplyTo(area, null!, new List<MissingSetting>());
            Assert.Equal((3, "Third"), (area.Zones.Count, Assert.Single(again.Changed)));
            string refusal = Assert.Throws<AutomationRefusedException>(() => Apply(area, "'zones':[{'kind':'OpenArea','room':'3','name':'Second'}]")).Message;
            Assert.Contains("already the open area 'Third'", refusal);
            Assert.Equal(3, area.Zones.Count);
        }

        [Fact]
        public void WidthOfARoute_IsAskedFor_NotAssumed()
        {
            AnalysisArea area = Area();
            Assert.Empty(Apply(area, "'zones':[" + RouteZone + "]"));
            // Unlike in the window, the width of the route before is no answer
            Assert.Equal("widthM of 'Escape route 2'", Assert.Single(Apply(area, "'zones':[{'kind':'EscapeRoute','points':[{'x':1,'y':1},{'x':1,'y':3}]}]")));
        }

        [Fact]
        public void HighRiskArea_AsksForItsHeightAndItsTask()
        {
            AnalysisArea area = Area();
            const string at = "'points':[{'x':1,'y':1},{'x':2,'y':1},{'x':2,'y':2}]";
            Assert.Equal(new[] { "taskLx of 'High-risk area 1'", "heightM of 'High-risk area 1'" }, Apply(area, "'zones':[{'kind':'HighRiskTaskArea'," + at + "}]"));
            area = Area();
            Assert.Empty(Apply(area, "'zones':[{'kind':'HighRiskTaskArea','heightM':0.8,'taskLx':500," + at + "}]"));
            Assert.Equal((0.8, 500.0), (area.Zones[0].TaskHeightM!.Value, area.Zones[0].TaskLx!.Value));
            Assert.Equal(500.0, (double)AutomationZones.Row(area)["zones"]![0]!["taskLx"]!);
            Assert.Contains("place of the work", Refused(() => Apply(area, "'zones':[{'kind':'HighRiskTaskArea','room':'1'}]")).Message);
            Assert.Contains("only a high-risk", Refused(() => Apply(area, "'zones':[{'kind':'OpenArea','room':'1','taskLx':500}]")).Message);
        }

        [Fact]
        public void AZoneIsChangedByItsName_AndKeepsWhatIsNotGiven()
        {
            AnalysisArea area = Area();
            Apply(area, "'zones':[" + RouteZone + "]");
            string id = area.Zones[0].Id;
            string before = AreaFingerprint.Compute(area);
            Assert.Empty(Apply(area, "'zones':[{'name':'escape route 1','widthM':1.2}]"));
            CalculationZone z = Assert.Single(area.Zones);
            Assert.Equal((id, 1.2, 2), (z.Id, z.WidthM, z.CentreLine.Count));
            Assert.NotEqual(before, AreaFingerprint.Compute(area));                    // the results are outdated
            Assert.Contains("of kind EscapeRoute", Refused(() => Apply(area, "'zones':[{'name':'Escape route 1','kind':'OpenArea','room':'1'}]")).Message);

            Apply(area, "'remove':['Escape route 1'],'zones':[{'kind':'OpenArea','room':'1'}]");
            Assert.Equal("1 Hall", Assert.Single(area.Zones).Name);
            area.Zones.Add(new CalculationZone { Name = "Exit", Kind = ZoneKind.Place, CentreLine = { new Vec2(1, 1) } });
            Assert.Contains("Zones page", Refused(() => Apply(area, "'zones':[{'name':'Exit','widthM':1}]")).Message);
        }

        [Fact]
        public void Lines_MakeTheSameShapesAsPickingThemInTheWindow()
        {
            AnalysisArea area = Area();
            WallSegment2D[] bent = { Line(5, 2, 5, 3), Line(1, 2, 5, 2) };
            Assert.Empty(Apply(area, "'zones':[{'kind':'EscapeRoute','lineIds':[1,2],'widthM':1}]", bent));
            Assert.Equal(ZoneGeometry.Chain(bent), area.Zones[0].CentreLine);
            Assert.Contains("do not form one route", Refused(() => Apply(area, "'zones':[{'kind':'EscapeRoute','lineIds':[1,2],'widthM':1}]", Line(1, 2, 2, 2), Line(4, 2, 5, 2))).Message);

            WallSegment2D[] ring = { Line(1, 1, 4, 1), Line(4, 1, 4, 3), Line(4, 3, 1, 3), Line(1, 3, 1, 1) };
            Apply(area, "'zones':[{'kind':'OpenArea','lineIds':[1,2,3,4]}]", ring);
            Assert.Equal(JobInputBuilder.BoundaryFromWalls(ring.ToList()), area.Zones[1].Outline);
            Assert.Contains("do not close", Refused(() => Apply(area, "'zones':[{'kind':'OpenArea','lineIds':[1,2,3]}]", ring.Take(3).ToArray())).Message);
        }

        [Fact]
        public void Row_GivesShapesToReadAndToGiveBack()
        {
            AnalysisArea area = Area();
            Assert.False(Parse("'zones':[]").Changes);
            Apply(area, "'zones':[" + RouteZone + ",{'kind':'OpenArea','room':'1'}]");
            JObject row = AutomationZones.Row(area);
            Assert.Equal((3, 8.0), (row["rooms"]!.Count(), (double)row["rooms"]![0]!["outline"]![1]!["x"]!));
            JToken route = row["zones"]![0]!, open = row["zones"]![1]!;
            Assert.Equal((2.0, 6.0, 1.0, 0), ((double)route["widthM"]!, (double)route["lengthM"]!, (double)route["judgedWidthM"]!, (int)route["outsideTheRooms"]!));
            Assert.Equal((32.0, 4), ((double)open["areaM2"]!, open["points"]!.Count()));
            Assert.True((int)route["calculationPoints"]! > 0);
        }

        [Fact]
        public void Run_TakesZonesForEmergencyLightingOnly()
        {
            AutomationRunRequest Run(string mode) => AutomationRunRequest.Parse(JObject.Parse(
                ("{'area':'A','mode':'" + mode + "','gridSpacingM':0.5,'heightM':0,'maintenanceFactor':0.8,'withoutVerdict':true,'zones':[" + RouteZone + "]}").Replace('\'', '"')));
            Assert.Empty(Run("Emergency").ApplyTo(Area(), false));
            Assert.NotNull(Run("Emergency").Zones);
            Assert.Contains("Emergency lighting only", Refused(() => Run("Normal").ApplyTo(Area(), false)).Message);
            Assert.DoesNotContain("zones", Assert.Throws<AutomationRefusedException>(() => AutomationTrialRequest.Parse(JObject.Parse("{\"room\":\"1\",\"zones\":[]}"))).Message.Split("Fields:")[1]);
        }

        [Fact]
        public void Results_AreThoseOfTheSameZonesMadeInTheWindow()
        {
            AnalysisArea Lit()
            {
                AnalysisArea a = Area();
                a.LuminaireGroups.Add(new LuminaireTypeGroup
                {
                    TypeKey = "A : 1", Mapping = new LuminaireTypeMapping { TypeKey = "A : 1", PhotometricFilePath = LightFile },
                    Instances = { new LuminaireInstance { ElementId = 1, Position = new Vec3(2, 2, 2.8), FacingDirection = new Vec3(0, 0, -1) } }
                });
                return a;
            }
            string Zones(AnalysisArea a)
            {
                CalculationJobInput input = JobInputBuilder.FromArea(a, "job_1", "k", "k", CalculationQuality.Full);
                return AutomationResults.Row(input, JobRunner.Compute(input, CancellationToken.None, null), a, true)["zones"]!.ToString();
            }
            AnalysisArea given = Lit(), window = Lit();
            Apply(given, "'zones':[" + RouteZone + ",{'kind':'OpenArea','room':'1'}]");
            window.Zones.Add(new CalculationZone { Name = "Escape route 1", Kind = ZoneKind.EscapeRoute, CentreLine = { new Vec2(1, 2), new Vec2(7, 2) }, WidthM = 2 });
            window.Zones.Add(new CalculationZone { Name = "1 Hall", Kind = ZoneKind.OpenArea, Outline = Corners(0), RoomKey = "|1" });
            Assert.Equal(Zones(window), Zones(given));
            Assert.Contains("\"verdict\": \"", Zones(given));
        }
    }
}
