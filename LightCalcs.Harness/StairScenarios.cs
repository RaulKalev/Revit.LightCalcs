using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Report;

namespace LightCalcs.Harness
{
    /// <summary>
    /// A stair with two flights and a landing, read from the faces a model would give, and a calculation surface beside it. The expected values
    /// come from scripts/stairs_reference.py, which shares no code with the plugin.
    /// </summary>
    public static class StairScenarios
    {
        const double Rise = 0.17, Going = 0.28;
        const int Steps = 9;

        static List<Vec2> Box(double x1, double y1, double x2, double y2) => ScenarioSpec.Rectangle(x1, y1, x2, y2).ToList();

        /// <summary>The level faces in no order, with the floors above and below and the structure under the landing's finish.</summary>
        static List<StairTread> Treads()
        {
            var faces = new List<(double, List<Vec2>)> { (10 * Rise, Box(0, 3.5, 2.6, 5)), (10 * Rise - 0.05, Box(0, 3.5, 2.6, 5)) };
            for (int i = 0; i < Steps; i++)
            {
                faces.Add(((11 + i) * Rise, Box(1.4, 3.5 - (i + 1) * Going, 2.6, 3.5 - i * Going)));
                faces.Add(((i + 1) * Rise, Box(0, 0.98 + i * Going, 1.2, 0.98 + (i + 1) * Going)));
            }
            return StairGeometry.Treads(faces);
        }

        static LuminaireSpec Light(double x, double y, double height, double level = 0)
        {
            LuminaireTypeMapping m = ScenarioSpec.Ceiling();
            m.TypeKey = "Test : LC-TEST-A";
            m.PhotometricFilePath = Path.Combine(AppContext.BaseDirectory, "Data", "LC-TEST-A.ldt");
            return new LuminaireSpec { X = x, Y = y, HeightM = height, LevelM = level, FacingX = 0, FacingY = 1, Mapping = m };
        }

        static ScenarioSpec Stairwell(string name, string description) => new ScenarioSpec
        {
            Name = name, Description = description, RealEngine = true, MaintenanceFactor = 1, Walls = ScenarioSpec.RectangleWalls(0, 0, 9, 7).ToList(),
            ReceiverHeightM = 0,
            // Over the landing, over the upper flight from the next level, under the upper flight, and one of the next level that is not over the stair
            Luminaires = { Light(1.3, 4.25, 4.5), Light(2, 2, 2.8, 3.4), Light(2, 1.5, 2.7), Light(6, 3.5, 2.8, 3.4), Light(6, 3.5, 2.8) }
        };

        public static Scenario Emergency()
        {
            ScenarioSpec spec = Stairwell("direct_stairs", "The plugin's own calculation: a stair of 18 treads and a landing judged by EN 1838 on its treads, and a drawn calculation surface at 0.75 m.");
            List<StairTread> treads = Treads();
            spec.Zones.Add(new CalculationZone { Id = "stairs", Name = "Stairs A", Kind = ZoneKind.Stairs, Treads = treads, Outline = StairGeometry.Around(treads) });
            spec.Zones.Add(new CalculationZone { Id = "desk", Name = "Reception desk", Kind = ZoneKind.General, TaskHeightM = 0.75, Outline = Box(1.4, 0.1, 2.4, 0.7) });
            return new Scenario
            {
                Spec = spec,
                Checks = (run, ctx) =>
                {
                    ctx.Assert("18 treads and one landing were found", treads.Count(t => !t.IsLanding) == 18 && treads.Count(t => t.IsLanding) == 1, $"{treads.Count}");
                    List<ZoneAssessment> all = En1838.Assess(run.Output);
                    ZoneAssessment a = all.Single(z => z.Zone.ZoneId == "stairs");
                    void Near(string what, double value, double want) => ctx.Assert($"{what} is {want:0.0000} (±0.5 %)", Math.Abs(value / want - 1) <= 0.005, $"{value:0.0000}");
                    ctx.Assert("the stair has 208 points", a.Zone.Values.Length == 208, $"{a.Zone.Values.Length}");
                    Near("the stair's lowest value", a.Zone.Summary.Min, 3.3266);
                    Near("its highest value", a.Zone.Summary.Max, 6.7925);
                    Near("the lowest on the middle line", a.Zone.CentreLineMin, 3.4122);
                    Near("the highest on the middle line", a.Zone.CentreLineMax, 5.6161);
                    Near("what is left without the strongest luminaire", a.SecondLuminaire.Value, 0.3334);
                    ctx.Assert("four luminaires light it, not the one of the next level beside it", a.Zone.Luminaires.Count == 4, $"{a.Zone.Luminaires.Count}");
                    ctx.Assert("it passes as an escape route", a.Outcome == RoomOutcome.Pass && a.Minimum.Limit == En1838.RouteMinimumLx, $"{a.Outcome} ({a.Reason})");
                    ZoneAssessment desk = all.Single(z => z.Zone.ZoneId == "desk");
                    ctx.Assert("the surface has values at 0.75 m and no verdict", desk.Outcome == RoomOutcome.NotAssessed && desk.Zone.Summary.Avg > 0 && desk.Zone.MinAt.Z == 0.75, $"{desk.Outcome}, {desk.Zone.Summary.Avg:0.00} lx");
                }
            };
        }

        public static Scenario Normal()
        {
            ScenarioSpec spec = Stairwell("normal_stairs", "The plugin's own calculation: the same stair in normal lighting, judged beside the floor, with a calculation surface " +
                                          "and one with required values of its own. The required values are made up for the test.");
            spec.Mode = CalculationMode.Normal;
            List<StairTread> treads = Treads();
            spec.Normal = new NormalLighting
            {
                CeilingHeightM = 6.4, RequiredAverageLx = 3, RequiredUniformity = 0.3,
                TaskAreas =
                {
                    new TaskArea { Id = "stairs", Name = "Stairs A", Kind = TaskAreaKind.Stairs, Treads = treads, Outline = StairGeometry.Around(treads) },
                    new TaskArea { Id = "desk", Name = "Reception desk", Kind = TaskAreaKind.Surface, HeightM = 0.75, Outline = Box(1.4, 0.1, 2.4, 0.7) },
                    new TaskArea { Id = "sign", Name = "Fire panel shelf", Kind = TaskAreaKind.Surface, HeightM = 1.2, RequiredAverageLx = 100, Outline = Box(0.1, 0.1, 0.9, 0.5) }
                }
            };
            return new Scenario
            {
                Spec = spec,
                Checks = (run, ctx) =>
                {
                    TaskAreaResult stairs = run.Output.TaskAreas.Single(t => t.TaskAreaId == "stairs");
                    ctx.Assert("the stair has 156 points", stairs.PointCount == 156 && stairs.LeftOutCount == 0, $"{stairs.PointCount}");
                    // The direct light alone is 4.4959 lx on average and 3.2215 lx at the lowest; the reflected light comes on top
                    ctx.Assert("the average on the stair is the direct light and some reflected", stairs.Task.AverageLx > 4.4959 && stairs.Task.AverageLx < 4.4959 * 1.3, $"{stairs.Task.AverageLx:0.0000}");
                    ctx.Assert("so is the lowest", stairs.Task.LowestLx > 3.2215 && stairs.Task.LowestLx < 3.2215 * 1.3, $"{stairs.Task.LowestLx:0.0000}");
                    RoomAssessment a = RoomStatisticsCalculator.Compute(run.Input, run.Output).Select(r => En12464.Assess(r, run.Output, run.Input.Normal, false, new ReportText(ReportLanguage.English))).Single();
                    ctx.Assert("the floor, the stair and the shelf's own value are judged, the desk is not", a.Results.Count == 4 && !a.Results.Any(r => r.Name.Contains("desk")),
                        string.Join(" | ", a.Results.Select(r => r.Name + ": " + r.Value + (r.Passed ? "" : " (fails)"))));
                    ctx.Assert("the shelf fails", a.Results.Any(r => r.Name.Contains("shelf") && !r.Passed) && a.Outcome == RoomOutcome.Fail, a.Outcome.ToString());
                }
            };
        }
    }
}
