using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Report;
using Newtonsoft.Json;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>Light scenes: what the groups give adds up to what a calculation with dimmed luminaires gives.</summary>
    public class LightSceneTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "lightcalcs-" + Guid.NewGuid().ToString("N"));
        public LightSceneTests() { Directory.CreateDirectory(_dir); }
        public void Dispose() { Directory.Delete(_dir, true); }

        string Lambert()
        {
            double[] g = Enumerable.Range(0, 91).Select(i => (double)i).ToArray();
            string cd = string.Join(" ", g.Select(x => (1000 * Math.Max(0, Math.Cos(x * Math.PI / 180))).ToString("R", CultureInfo.InvariantCulture)));
            string path = Path.Combine(_dir, "lambert.ies");
            File.WriteAllText(path, new StringBuilder("IESNA:LM-63-2002\nTILT=NONE\n").Append($"1 -1 1 91 1 1 2 0.6 0.6 0\n1 1 0\n{string.Join(" ", g)}\n0\n{cd}\n").ToString());
            return path;
        }

        /// <summary>An 8 x 5 m room with four luminaires, two in group A, one in B and one in no group, and a desk.</summary>
        CalculationJobInput Job(bool groups = true)
        {
            var c = new[] { new Vec2(0, 0), new Vec2(8, 0), new Vec2(8, 5), new Vec2(0, 5) };
            string file = Lambert();
            var spots = new[] { (1.5, 1.5), (1.5, 3.5), (5.0, 2.5), (7.0, 2.5) };
            var input = new CalculationJobInput
            {
                JobId = "job", Mode = CalculationMode.Normal, MaintenanceFactor = 0.8, Settings = new AnalysisSettings { ReceiverHeightM = 0.8 },
                Rooms = { new RoomPolygon { Vertices = c.ToList(), CeilingHeightM = 3, Name = "Room" } },
                Walls = c.Select((p, i) => JobInputBuilder.ToComputeWall(new WallSegment2D { Start = p, End = c[(i + 1) % 4], ThicknessM = 0.2 })).ToList(),
                Normal = new NormalLighting
                {
                    TaskAreas = { new TaskArea { Id = "desk", Name = "Desk", Outline = { new Vec2(1, 1), new Vec2(2.6, 1), new Vec2(2.6, 1.8), new Vec2(1, 1.8) } } }
                }
            };
            int id = 100;
            foreach ((double x, double y) in spots)
                input.Sources.Add(JobInputBuilder.BuildSource(new LuminaireInstance { ElementId = id++, Position = new Vec3(x, y, 3), FacingDirection = new Vec3(0, 1, 0) },
                    new LuminaireTypeMapping { PhotometricFilePath = file }, "Test : Lambert"));
            for (double x = 0.5; x < 8; x += 1)
                for (double y = 0.5; y < 5; y += 1)
                    input.Receivers.Add(new ReceiverPoint(new Vec3(x, y, 0.8), input.Receivers.Count) { RoomIndex = 0 });
            List<string> k = input.Sources.Select(s => s.LuminaireKey).ToList();
            Assert.Equal(4, k.Distinct().Count());
            if (groups) input.Normal.LightGroups = new List<LightGroup> { new LightGroup { Id = "A", Luminaires = { k[0], k[1] } }, new LightGroup { Id = "B", Luminaires = { k[2] } } };
            return input;
        }

        static CalculationJobOutput Run(CalculationJobInput input)
        {
            CalculationJobOutput o = JobRunner.Compute(input, CancellationToken.None, null);
            Assert.True(o.Status == CalculationStatus.Completed, o.Error);
            return o;
        }

        static LightScene Scene(double a, double b, double rest) => new LightScene { Name = "S", Levels = { ["A"] = a, ["B"] = b, [LightScenes.RestId] = rest } };

        [Fact]
        public void Groups_DoNotChangeTheResults()
        {
            CalculationJobOutput without = Run(Job(false)), with = Run(Job());
            Assert.Empty(without.GroupLights);
            Assert.Null(without.TaskAreas[0].Points);
            Assert.Equal(without.ValuesOf(ResultQuantity.Illuminance), with.ValuesOf(ResultQuantity.Illuminance));
            Assert.Equal(without.ValuesOf(ResultQuantity.Ugr), with.ValuesOf(ResultQuantity.Ugr));
            Assert.Equal(without.TaskAreas[0].Task.AverageLx, with.TaskAreas[0].Task.AverageLx);
            Assert.Equal(new[] { "A", "B", "" }, with.GroupLights.Select(g => g.GroupId));
        }

        [Theory]
        [InlineData(1, 1, 1)]
        [InlineData(0.5, 0.5, 0.5)]
        [InlineData(0.2, 0.75, 1)]
        [InlineData(0, 1, 0)]
        public void Mix_IsWhatACalculationWithDimmedLuminairesGives(double a, double b, double rest)
        {
            CalculationJobInput input = Job();
            CalculationJobOutput mixed = SceneMixer.Mix(Run(input), input.Normal, Scene(a, b, rest));
            CalculationJobOutput direct = Run(LightScenes.Dimmed(input, mixed.SceneLevels));
            foreach (ResultQuantity q in new[] { ResultQuantity.Illuminance, ResultQuantity.Ugr })
            {
                double[] want = direct.ValuesOf(q), have = mixed.ValuesOf(q);
                for (int i = 0; i < want.Length; i++) Assert.InRange(have[i], want[i] * 0.9999 - 1e-6, want[i] * 1.0001 + 1e-6);
            }
            Assert.Equal(direct.TaskAreas[0].Task.AverageLx, mixed.TaskAreas[0].Task.AverageLx, 2);
            Assert.Equal(direct.TaskAreas[0].Task.LowestLx, mixed.TaskAreas[0].Task.LowestLx, 2);
            Assert.Equal(direct.TaskAreas[0].Surrounding.AverageLx, mixed.TaskAreas[0].Surrounding.AverageLx, 2);
            Assert.Equal(direct.TaskAreas[0].Background.AverageLx, mixed.TaskAreas[0].Background.AverageLx, 2);
            Assert.Equal(direct.TaskAreas[0].Background.LowestLx, mixed.TaskAreas[0].Background.LowestLx, 2);
        }

        [Fact]
        public void DimmingEverything_LowersUgrByEightLogarithms()
        {
            CalculationJobInput input = Job();
            CalculationJobOutput full = Run(input), half = SceneMixer.Mix(full, input.Normal, Scene(0.5, 0.5, 0.5));
            double before = full.ValuesOf(ResultQuantity.Ugr).Max(), after = half.ValuesOf(ResultQuantity.Ugr).Max();
            Assert.True(before > 13);
            Assert.Equal(before + 8 * Math.Log10(0.5), after, 3);
        }

        [Fact]
        public void EverythingOff_IsDark()
        {
            CalculationJobInput input = Job();
            SceneAssessment a = SceneAssessment.Of(Run(input), input.Normal, Scene(0, 0, 0));
            Assert.All(a.Output.ValuesOf(ResultQuantity.Illuminance), v => Assert.Equal(0, v));
            Assert.Null(a.LevelsToRequired(new[] { "A", "B", "" }));
        }

        [Fact]
        public void ChangedGroups_NeedANewCalculationOnlyWhenTheyMatter()
        {
            CalculationJobInput input = Job();
            CalculationJobOutput full = Run(input);
            // The two of A are apart now, but the scene gives both the same
            NormalLighting n = input.Normal.Clone();
            string moved = n.LightGroups[0].Luminaires[1];
            n.LightGroups[0].Luminaires.RemoveAt(1);
            n.LightGroups[1].Luminaires.Add(moved);
            Assert.NotNull(SceneMixer.Mix(full, n, Scene(0.4, 0.4, 1)));
            Assert.Null(SceneMixer.Mix(full, n, Scene(0.4, 0.6, 1)));
            Assert.Null(SceneMixer.Mix(Run(Job(false)), n, Scene(1, 1, 1)));
            Assert.Equal(2, input.Normal.LightGroups[0].Luminaires.Count);           // the clone was its own
        }

        [Fact]
        public void SavedResults_KeepTheGroups()
        {
            CalculationJobInput input = Job();
            CalculationJobOutput full = Run(input);
            var read = JsonConvert.DeserializeObject<CalculationJobOutput>(JsonConvert.SerializeObject(full));
            CalculationJobOutput a = SceneMixer.Mix(full, input.Normal, Scene(0.3, 0.6, 1)), b = SceneMixer.Mix(read, input.Normal, Scene(0.3, 0.6, 1));
            Assert.Equal(a.ValuesOf(ResultQuantity.Illuminance), b.ValuesOf(ResultQuantity.Illuminance));
            Assert.Equal(a.TaskAreas[0].Task.LowestLx, b.TaskAreas[0].Task.LowestLx);
            // The level is written only for dimmed luminaires, and read back as full light when missing
            Assert.DoesNotContain("\"Level\"", JsonConvert.SerializeObject(input));
            Assert.Equal(1, JsonConvert.DeserializeObject<CalculationJobInput>(JsonConvert.SerializeObject(input)).Sources[0].Level);
        }

        [Fact]
        public void Required_IsJudgedOnTheTaskArea_AndOnlyWithAMaintenanceFactor()
        {
            CalculationJobInput input = Job();
            CalculationJobOutput full = Run(input);
            LightScene s = Scene(1, 1, 1);
            Assert.Null(SceneAssessment.Of(full, input.Normal, s).Rooms[0].Reached);
            double desk = full.TaskAreas[0].Task.AverageLx;
            s.RequiredAverageLx = desk * 0.6;
            SceneAssessment a = SceneAssessment.Of(full, input.Normal, s);
            Assert.Equal(desk, a.Rooms[0].JudgedLx, 2);
            Assert.True(a.Rooms[0].Reached);
            Dictionary<string, double> levels = a.LevelsToRequired(new[] { "A", "B", "" });
            Assert.All(levels.Values, v => Assert.InRange(v, 0.6, 0.61));
            s.Levels = levels;
            Assert.True(SceneAssessment.Of(full, input.Normal, s).Rooms[0].Reached);

            s.Levels["B"] = 0;                                                       // off stays off, not "-0"
            Assert.Equal("0", SceneAssessment.Of(full, input.Normal, s).LevelsToRequired(new[] { "A", "B", "" })["B"].ToString(System.Globalization.CultureInfo.InvariantCulture));
            s.Levels["B"] = levels["A"];

            s.RequiredAverageLx = desk * 3;                                          // cannot be reached: full light and no more
            a = SceneAssessment.Of(full, input.Normal, s);
            Assert.False(a.Rooms[0].Reached);
            Assert.All(a.LevelsToRequired(new[] { "A", "B", "" }).Values, v => Assert.Equal(1, v));

            full.MaintenanceFactor = null;
            a = SceneAssessment.Of(full, input.Normal, s);
            Assert.Null(a.Rooms[0].Reached);
            Assert.Null(a.LevelsToRequired(new[] { "A", "B", "" }));
        }

        [Fact]
        public void Groups_ByTypeAndByParameter()
        {
            var area = new AnalysisArea { Mode = CalculationMode.Normal };
            LuminaireInstance L(int id, string group) => new LuminaireInstance { ElementId = id, Group = group };
            area.LuminaireGroups = new List<LuminaireTypeGroup>
            {
                new LuminaireTypeGroup { TypeName = "Panel", Instances = { L(1, "G1"), L(2, "g1 ") } },
                new LuminaireTypeGroup { TypeName = "Spot", Instances = { L(3, "G2"), L(4, "") } }
            };
            Assert.Equal(new[] { "Panel:2", "Spot:2" }, LightScenes.ByType(area).Select(g => g.Name + ":" + g.Luminaires.Count));
            Assert.Equal(new[] { "G1:2", "G2:1" }, LightScenes.ByParameter(area).Select(g => g.Name + ":" + g.Luminaires.Count));
        }

        [Fact]
        public void Normalise_DropsWhatMakesNoSense()
        {
            var n = new NormalLighting { LightGroups = null, LightScenes = new List<LightScene> { null, new LightScene { Id = "", RequiredAverageLx = -1, Levels = new Dictionary<string, double> { ["a"] = 2, ["b"] = 0.5 } } } };
            n.Normalise();
            Assert.Empty(n.LightGroups);
            LightScene s = Assert.Single(n.LightScenes);
            Assert.NotEqual("", s.Id);
            Assert.Null(s.RequiredAverageLx);
            Assert.Equal(1, s.LevelOf("a"));
            Assert.Equal(0.5, s.LevelOf("b"));
        }

        [Fact]
        public void Scene3D_ShowsTheDimmedLight()
        {
            CalculationJobInput input = Job();
            CalculationJobInput off = LightScenes.Dimmed(input, input.Sources.ToDictionary(s => s.LuminaireKey, s => 0.0));
            Assert.NotEqual(input.JobId, off.JobId);
            Assert.Equal(1, input.Sources[0].Level);
            SurfaceScene scene = SurfaceSceneBuilder.Build(off, CancellationToken.None);
            Assert.DoesNotContain(scene.Pieces, p => p.Part == ScenePart.LuminousOpening);
        }
    }
}
