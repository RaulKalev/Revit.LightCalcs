using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Report;
using Xunit;
using Xunit.Abstractions;

namespace LightCalcs.Tests
{
    /// <summary>Finding a layout for a room: the fewest luminaires that meet what is required, calculated as a run would.</summary>
    [Collection("ProjectStore")]
    public class LayoutSearchTests
    {
        readonly ITestOutputHelper _out;
        public LayoutSearchTests(ITestOutputHelper o) { _out = o; }

        static string LightFile(string name) => Path.Combine(AppContext.BaseDirectory, "Data", name);

        static LuminaireTypeGroup Type(string file = "LC-TEST-A.ldt", string name = "A") =>
            new LoadedLuminaireType { FamilyName = "F", TypeName = name }.ToGroup(new[] { new LuminaireTypeMapping { TypeKey = "F : " + name, PhotometricFilePath = LightFile(file) } });

        static ModelRoom Room(string number, double x, params (double X, double Y)[] corners) => new ModelRoom
        {
            Key = "|" + number, Number = number, Name = "Room", LevelName = "01", FloorElevationM = 3, LevelElevationM = 3,
            Loops = { corners.Select((c, i) => new ModelRoomEdge { A = new Vec2(x + c.X, c.Y), B = new Vec2(x + corners[(i + 1) % corners.Length].X, corners[(i + 1) % corners.Length].Y), ElementName = "Wall" }).ToList() }
        };
        static ModelRoom Room(double w, double d, double x = 0, string number = "1") => Room(number, x, (0, 0), (w, 0), (w, d), (0, d));

        static AnalysisArea Area(NormalLighting normal, params ModelRoom[] rooms)
        {
            var area = new AnalysisArea { Mode = CalculationMode.Normal, Normal = normal, MaintenanceFactor = 0.8 };
            area.Settings.GridSpacingM = 0.5;
            area.Settings.ReceiverHeightM = 0.8;
            Automation.AutomationAreas.TakeRooms(area, rooms.ToList());
            return area;
        }

        static LayoutRequest Request(AnalysisArea area, LuminaireTypeGroup? type = null, int room = 0, double turn = 0) =>
            new LayoutRequest { Area = area, RoomIndex = room, Type = type ?? Type(), MountingHeightM = 2.8, TurnDeg = turn, LevelName = "01" };

        LayoutSearchResult Find(LayoutRequest r)
        {
            var watch = Stopwatch.StartNew();
            LayoutSearchResult result = new LayoutSearch(r).Find(CancellationToken.None);
            _out.WriteLine($"{result.Calculated} layouts, {watch.Elapsed.TotalSeconds:0.0} s, {result.Error} enough={result.EnoughAlready} glare={result.GlareTooHigh}");
            foreach (LayoutOption o in result.Options) _out.WriteLine($"{o.Columns}x{o.Rows}={o.Count} meets={o.Meets} " + En12464.Line(o.Room, o.Input.Normal));
            return result;
        }

        [Theory]
        [InlineData(6, 4, 15, 0.6)]
        [InlineData(5, 4, 30, 0.7)]
        [InlineData(10, 2, 8, 0.4)]
        [InlineData(6, 6, 3, 0.7)]
        public void FewestLuminaires_AreTheSameAsWhenEveryLayoutIsCalculated(double w, double d, double lux, double u0)
        {
            LayoutRequest request = Request(Area(new NormalLighting { RequiredAverageLx = lux, RequiredUniformity = u0 }, Room(w, d)));
            LayoutSearchResult found = Find(request);
            Assert.True(found.Found);
            Assert.True(found.Calculated <= LayoutSearch.MaxCalculated);
            int fewest = found.Options[0].Count;
            var search = new LayoutSearch(request);
            foreach (var c in search.Candidates().Where(c => c.Count < fewest && c.Count > 0.7 * fewest))
                Assert.False(search.Calculate(c.Columns, c.Rows, CancellationToken.None).Meets, $"{c.Columns} x {c.Rows} meets it with fewer than {fewest}");
        }

        static NormalLighting Lux(double lux) => new NormalLighting { RequiredAverageLx = lux };

        [Fact]
        public void ChosenLayout_GivesWhatARunOfTheAreaGives()
        {
            AnalysisArea area = Area(Lux(10), Room(4, 3), Room(5, 4, 4.2, "2"));
            Assert.Equal(new[] { "1 Room", "2 Room" }, LayoutSearch.RoomsOf(area).Select(r => r.Name));
            LayoutOption o = Find(Request(area, room: 1, turn: 90)).Options[0];
            Assert.All(o.Places.At, p => Assert.InRange(p.X, 4.2, 9.2));
            Assert.All(o.Area.LuminaireGroups.Single().Instances, l => Assert.Equal((90.0, 5.8), (l.ModelHandDeg!.Value, Math.Round(l.Position.Z, 6))));
            CalculationJobInput input = JobInputBuilder.FromArea(o.Area, "job", "", "", CalculationQuality.Full);
            RoomStatistics run = RoomStatisticsCalculator.Compute(input, JobRunner.Compute(input, CancellationToken.None, null)).Single(r => r.RoomIndex == 1);
            Assert.Equal(run.ReceiverCount, o.Room.ReceiverCount);
            foreach (ResultQuantity q in new[] { ResultQuantity.Illuminance, ResultQuantity.Ugr })
            {
                Assert.Equal(run[q].Mean, o.Room[q].Mean, 6);
                Assert.Equal(run[q].Min, o.Room[q].Min, 6);
            }
            Assert.Equal(run.TabularUgr, o.Room.TabularUgr);
            Assert.Empty(area.LuminaireGroups);
        }

        [Fact]
        public void LuminairesThatStay_CountForTheRoom()
        {
            LayoutRequest request = Request(Area(Lux(15), Room(6, 4)));
            int alone = Find(request).Options[0].Count;
            LuminaireTypeGroup old = Type(name: "Old");
            void Add(double x, double y) => old.Instances.Add(new LuminaireInstance { ElementId = 100 + old.Count, TypeKey = "F : Old", Position = new Vec3(x, y, 5.8), LevelName = "01", LevelElevationM = 3 });
            Add(1.5, 2); Add(4.5, 2);
            request.Area.LuminaireGroups.Add(old);
            LayoutSearchResult with = Find(request);
            Assert.True(with.Found && with.Options[0].Count < alone);
            Assert.False(with.EnoughAlready);

            foreach (double x in new[] { 1.0, 3, 5 }) foreach (double y in new[] { 0.8, 3.2 }) Add(x, y);
            LayoutSearchResult enough = Find(request);
            Assert.True(enough.EnoughAlready);
            Assert.Empty(enough.Options);
        }

        [Fact]
        public void WhenNothingMeetsTheValues_TheClosestAreShown()
        {
            LayoutSearchResult r = Find(Request(Area(new NormalLighting { RequiredAverageLx = 12, RequiredUniformity = 0.99 }, Room(4, 3))));
            Assert.False(r.Found);
            Assert.InRange(r.Options.Count, 1, 3);
            Assert.All(r.Options, o => Assert.True(o.Room[ResultQuantity.Illuminance].Mean >= 12));
            Assert.InRange(r.Calculated, 1, LayoutSearch.MaxCalculated);

            LayoutSearchResult dark = Find(Request(Area(Lux(1e6), Room(3, 3))));
            Assert.False(dark.Found);
            Assert.Equal(dark.Options.Max(o => o.Count), new LayoutSearch(Request(Area(Lux(1e6), Room(3, 3)))).Candidates().Last().Count);
        }

        [Fact]
        public void GlareOverTheLimit_IsToldAndDoesNotEndTheSearch()
        {
            LayoutSearchResult r = Find(Request(Area(new NormalLighting { RequiredAverageLx = 10, HighestUgr = 10 }, Room(6, 4))));
            Assert.True(r.Found && r.GlareTooHigh);
            Assert.Equal(RoomOutcome.Fail, r.Options[0].Assessment.Outcome);
        }

        [Fact]
        public void TaskArea_IsWhereTheAverageIsNeeded()
        {
            var normal = new NormalLighting();
            normal.TaskAreas.Add(new TaskArea { Name = "Desk", RequiredAverageLx = 12, Outline = { new Vec2(1, 1), new Vec2(2.6, 1), new Vec2(2.6, 1.8), new Vec2(1, 1.8) } });
            LayoutOption o = Find(Request(Area(normal, Room(6, 4)))).Options[0];
            Assert.True(o.Meets);
            Assert.True(o.Output.TaskAreas.Single().Task.AverageLx >= 12);
            Assert.Contains("No average", Find(Request(Area(new NormalLighting { RequiredUniformity = 0.4 }, Room(3, 3)))).Error);
        }

        [Fact]
        public void Places_KeepTheLuminaireInsideTheRoom()
        {
            AnalysisArea l = Area(Lux(10), Room("1", 0, (0, 0), (6, 0), (6, 2), (2, 2), (2, 4), (0, 4)));
            var search = new LayoutSearch(Request(l));
            LayoutOption o = search.Calculate(3, 2, CancellationToken.None);
            Assert.Equal((4, 2), (o.Count, o.Places.LeftOut));
            Assert.Contains(search.Candidates(), c => c.Columns == 3 && c.Rows == 2 && c.Count == 4);
            Assert.Contains("do not fit", search.Problem(400, 1));
            Assert.Contains("at most 500", search.Problem(100, 6));
            Assert.Null(search.Problem(3, 2));
            // Even spacing, but a corridor's few luminaires stand in one row
            Assert.DoesNotContain(new LayoutSearch(Request(Area(Lux(10), Room(6, 6)))).Candidates(), c => c.Columns == 6 && c.Rows == 1);
            Assert.Contains(new LayoutSearch(Request(Area(Lux(10), Room(12, 2)))).Candidates(), c => c.Columns == 2 && c.Rows == 1);
        }

        [Fact]
        public void StoppedSearch_KeepsWhatItFound()
        {
            var stop = new CancellationTokenSource();
            var seen = new Counter { Do = n => { if (n == 2) stop.Cancel(); } };
            LayoutSearchResult r = new LayoutSearch(Request(Area(Lux(15), Room(4, 3)))).Find(stop.Token, seen);
            Assert.True(r.Stopped);
            Assert.Equal(2, r.Calculated);
            Assert.NotEmpty(r.Options);
        }

        [Fact]
        public void LuminairesInTheRoom_CanBeLeftOutForTheNewOnes()
        {
            AnalysisArea area = Area(Lux(10), Room(4, 3), Room(4, 3, 6, "2"));
            LuminaireTypeGroup old = Type(name: "Old"), unticked = Type(name: "Emergency");
            LuminaireInstance At(int id, double x, string link = "", double level = 3) => new LuminaireInstance
                { ElementId = id, LinkId = link, TypeKey = "F : Old", Position = new Vec3(x, 1.5, level + 2.8), LevelName = "01", LevelElevationM = level };
            old.Instances.AddRange(new[] { At(1, 1), At(2, 3), At(3, 8), At(1, 2, "L"), At(4, 2, "", 7) });
            unticked.Instances.Add(At(5, 2));
            unticked.Mapping.IsLeftOut = true;
            area.LuminaireGroups.AddRange(new[] { old, unticked });

            RoomPolygon room = LayoutSearch.RoomsOf(area)[0];
            List<LuminaireInstance> used = RoomLayout.UsedIn(area, room);
            // Not the other room's, the storey's above, or the type that is not ticked
            Assert.Equal(new[] { "1", "2", "L:1" }.OrderBy(k => k), used.Select(l => l.LinkId.Length > 0 ? l.LinkId + ":" + l.ElementId : l.ElementId.ToString()).OrderBy(k => k));

            AnalysisArea rest = RoomLayout.Without(area, used.Where(l => l.LinkId.Length == 0).Select(l => l.Key).ToList());
            Assert.Equal(3, rest.LuminaireGroups[0].Count);
            Assert.Equal(5, area.LuminaireGroups[0].Count);
            Assert.Contains(rest.LuminaireGroups[0].Instances, l => l.LinkId == "L" && l.ElementId == 1);
        }

        [Fact]
        public void PlacedType_IsCalculatedAlsoWhenItWasNotTicked()
        {
            AnalysisArea area = Area(Lux(1), Room(4, 3));
            LuminaireTypeGroup type = Type();
            type.Mapping.IsLeftOut = true;
            area.LuminaireGroups.Add(type);
            LayoutOption o = new LayoutSearch(Request(area, Type())).Calculate(1, 1, CancellationToken.None);
            Assert.True(o.Meets);
            Assert.True(area.LuminaireGroups[0].Mapping.IsLeftOut);
        }

        class Counter : IProgress<int>
        {
            public Action<int> Do = _ => { };
            public void Report(int value) => Do(value);
        }
    }
}
