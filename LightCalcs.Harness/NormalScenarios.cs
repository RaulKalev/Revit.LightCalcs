using System;
using System.IO;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Report;

namespace LightCalcs.Harness
{
    /// <summary>
    /// Normal lighting (EN 12464-1) by the plugin's own engine: reflected light and UGR, with LC-TEST-C (1000 cd x cos(gamma), no real
    /// luminaire). The expected values come from scripts/room_reference.py, a path tracer that shares no code with the plugin.
    /// </summary>
    public static class NormalScenarios
    {
        static LuminaireSpec Light(double x, double y, double height)
        {
            LuminaireTypeMapping m = ScenarioSpec.Ceiling();
            m.TypeKey = "Test : LC-TEST-C";
            m.PhotometricFilePath = Path.Combine(AppContext.BaseDirectory, "Data", "LC-TEST-C.ies");
            return new LuminaireSpec { X = x, Y = y, HeightM = height, FacingX = 0, FacingY = 1, Mapping = m };
        }

        static void Points(ScenarioRun run, CheckContext ctx, double factor, params (double X, double Y, double Lux, double Ugr)[] expected)
        {
            ctx.Assert("the run completed with illuminance and UGR", run.Output.Status == CalculationStatus.Completed && run.Output.Engine == RoomLightingEngine.EngineId &&
                run.Output.Quantities.SequenceEqual(new[] { ResultQuantity.Illuminance, ResultQuantity.Ugr }), run.Output.Error ?? string.Join("; ", run.Output.Warnings));
            foreach (var (x, y, lux, ugr) in expected)
            {
                ReceiverResult r = run.Nearest(x, y);
                bool there = Math.Abs(r.Position.X - x) < 1e-6 && Math.Abs(r.Position.Y - y) < 1e-6;
                double e = there ? r.Values[0] : double.NaN, g = there ? r.Values[1] : double.NaN;
                ctx.Assert($"({x}, {y}) is {lux * factor:0.00} lx (±1 %)", Math.Abs(e / (lux * factor) - 1) <= 0.01, $"{e:0.000} lx");
                ctx.Assert($"({x}, {y}): UGR is {ugr:0.0} (±0.1)", Math.Abs(g - ugr) <= 0.1, $"{g:0.00}");
            }
        }

        static RoomAssessment[] Assess(ScenarioRun run) => RoomStatisticsCalculator.Compute(run.Input, run.Output)
            .Select(r => En12464.Assess(r, run.Output, run.Input.Normal, false, new ReportText(ReportLanguage.English))).ToArray();

        /// <summary>A small office with two luminaires in the ceiling that meets everything required.</summary>
        public static Scenario Office() => new Scenario
        {
            Spec = new ScenarioSpec
            {
                Name = "normal_office",
                Description = "The plugin's own calculation: normal lighting of a 6×4 m room with two test luminaires in the ceiling, reflectances 70 / 50 / 20 %, " +
                              "maintenance factor 0.8. The required values are made up for the test.",
                RealEngine = true,
                Mode = CalculationMode.Normal,
                Normal = new NormalLighting { RequiredAverageLx = 150, RequiredUniformity = 0.6, HighestUgr = 19 },
                MaintenanceFactor = 0.8,
                ReceiverHeightM = 0.8,
                Walls = ScenarioSpec.RectangleWalls(0, 0, 6, 4),
                Luminaires = { Light(1.5, 2, 3), Light(4.5, 2, 3) }
            },
            Checks = (run, ctx) =>
            {
                Points(run, ctx, 0.8, (0.5, 0.5, 129.13, 17.51), (1.5, 2, 270.84, 17.92), (3, 2, 233.46, 15.13), (5.5, 3.5, 129.12, 17.51));
                RoomAssessment a = Assess(run).Single();
                ctx.Assert("the room meets all three required values", a.Outcome == RoomOutcome.Pass && a.Results.Count == 3, string.Join(", ", a.Results.Select(r => r.Value)));
                FieldSummary e = run.Output.SummaryOf(ResultQuantity.Illuminance);
                ctx.Assert("the uniformity is the lowest value divided by the average", a.Results[1].Value == En12464.Uniformity(e.Min / e.Avg), a.Results[1].Value);
            }
        };

        /// <summary>A meeting room with two luminaire groups, one luminaire in none, and three light scenes; one of them does not reach what it needs.</summary>
        public static Scenario LightScenes()
        {
            LightScene Scene(string name, double? lux, double table, double wall, double rest) =>
                new LightScene { Name = name, RequiredAverageLx = lux, Levels = { ["table"] = table, ["wall"] = wall, [Domain.LightScenes.RestId] = rest } };
            var spec = new ScenarioSpec
            {
                Name = "normal_light_scenes",
                Description = "The plugin's own calculation: an 8×5 m meeting room with a group of luminaires over the table, a group at the screen's wall and one luminaire in no " +
                              "group, in three light scenes. The levels and the required values are made up for the test.",
                RealEngine = true,
                Mode = CalculationMode.Normal,
                Normal = new NormalLighting
                {
                    RequiredAverageLx = 200,
                    LightScenes = { Scene("Meeting", 200, 1, 1, 1), Scene("Presentation", 60, 0.4, 0, 0.2), Scene("Cleaning", 150, 0.3, 0.3, 1) },
                    Energy = new EnergyUse
                    {
                        BuildingKey = "office", DaylightHours = 2250, NightHours = 250, Presence = PresenceControl.ManualOnAutoOff, AbsenceKey = "office-meeting", Absence = 0.5,
                        HasConstantLight = true, ControlStandbyW = 0.4, UsesDefaultBatteryCharging = true, TypePowers = { ["Harness element : Test : LC-TEST-C"] = 32 }
                    },
                    TaskAreas = { new TaskArea { Name = "Table", HeightM = 0.75, Outline = { new Vec2(3, 1.9), new Vec2(6, 1.9), new Vec2(6, 3.1), new Vec2(3, 3.1) } } }
                },
                MaintenanceFactor = 0.8,
                ReceiverHeightM = 0.8,
                Walls = ScenarioSpec.RectangleWalls(0, 0, 8, 5),
                Luminaires = { Light(3.5, 2.5, 3), Light(5.5, 2.5, 3), Light(1, 1.5, 3), Light(1, 3.5, 3), Light(7.3, 0.8, 3) }
            };
            string[] keys = spec.Instances().Select(i => i.Key).ToArray();
            spec.Normal.LightGroups.Add(new LightGroup { Id = "table", Name = "Over the table", Luminaires = { keys[0], keys[1] } });
            spec.Normal.LightScenes[1].TimeShare = 0.3;
            spec.Normal.LightScenes[2].TimeShare = 0.05;
            spec.Normal.LightGroups.Add(new LightGroup { Id = "wall", Name = "At the screen", Luminaires = { keys[2], keys[3] } });
            return new Scenario
            {
                Spec = spec,
                Checks = (run, ctx) =>
                {
                    NormalLighting n = run.Input.Normal;
                    foreach (LightScene s in n.LightScenes)
                    {
                        SceneAssessment a = SceneAssessment.Of(run.Output, n, s);
                        CalculationJobOutput again = JobRunner.Compute(Domain.LightScenes.Dimmed(run.Input, a.Output.SceneLevels), System.Threading.CancellationToken.None, null);
                        double Worst(ResultQuantity q) => again.ValuesOf(q).Zip(a.Output.ValuesOf(q), (x, y) => Math.Abs(x - y) / x).Max();
                        double lux = Worst(ResultQuantity.Illuminance), ugr = Worst(ResultQuantity.Ugr);
                        ctx.Assert($"{s.Name}: the added-up light is that of a calculation with dimmed luminaires (±0.01 %)", lux < 1e-4 && ugr < 1e-4, $"{lux:0.0e0}, UGR {ugr:0.0e0}");
                    }
                    bool?[] reached = n.LightScenes.Select(s => SceneAssessment.Of(run.Output, n, s).Rooms.Single().Reached).ToArray();
                    // By hand: 5 x 32 W over 40 m²; FC = (1 + 0.8) / 2 = 0.9, FO = 0.8 + 0.2 - 0.5 = 0.5, 2500 h; standby 5 x 0.4 W x 8760 h + 1 kWh/m²
                    RoomEnergy energy = EnergyAssessment.Of(run.Input, run.Output, n).Rooms.Single();
                    ctx.Assert("the year takes 180 kWh of light and 57.52 kWh of standby, LENI 5.94", Math.Abs(energy.LightingKWh - 180) < 1e-6 && Math.Abs(energy.StandbyKWh - 57.52) < 1e-6 &&
                        Math.Abs(energy.Leni - 5.938) < 1e-6, $"{energy.LightingKWh:0.00} + {energy.StandbyKWh:0.00} kWh, LENI {energy.Leni:0.000}");
                    // Presentation 30 %: 64 x 0.4 + 32 x 0.2 = 32 W; cleaning 5 %: 128 x 0.3 + 32 = 70.4 W; the rest 160 W: 117.12 W on average
                    ctx.Assert("with the scenes' times the light takes 131.76 kWh", Math.Abs(energy.SceneLightingKWh.Value - 131.76) < 1e-6, $"{energy.SceneLightingKWh:0.00} kWh");
                    ctx.Assert("the table has enough light in the first two scenes and not in the third", reached.SequenceEqual(new bool?[] { true, true, false }),
                        string.Join(", ", n.LightScenes.Select(s => $"{s.Name} {SceneAssessment.Of(run.Output, n, s).Rooms.Single().JudgedLx:0.0} lx")));
                }
            };
        }

        /// <summary>The same office judged on two desks, and on its faces (cylindrical), walls and ceiling. One desk stands in a dark corner and fails.</summary>
        public static Scenario TaskAreas()
        {
            TaskArea Desk(string name, double x1, double y1, double x2, double y2, double? lux = null) => new TaskArea
            {
                Name = name, HeightM = 0.75, RequiredAverageLx = lux, Outline = { new Vec2(x1, y1), new Vec2(x2, y1), new Vec2(x2, y2), new Vec2(x1, y2) }
            };
            return new Scenario
            {
                Spec = new ScenarioSpec
                {
                    Name = "normal_task_areas",
                    Description = "The plugin's own calculation: the room of normal_office judged on two desks, the 0.5 m around them and the background area, on the cylindrical illuminance, the walls and " +
                                  "the ceiling. The second desk stands in a corner and needs more light than it gets. The required values are made up for the test.",
                    RealEngine = true,
                    Mode = CalculationMode.Normal,
                    Normal = new NormalLighting
                    {
                        RequiredAverageLx = 150, RequiredUniformity = 0.6, HighestUgr = 19, RequiredCylindricalLx = 50, RequiredWallLx = 75, RequiredCeilingLx = 30,
                        TaskAreas = { Desk("Desk 1", 2.2, 1.3, 3.8, 2.1), Desk("Desk 2", 0.1, 3.1, 1.7, 3.9, 200) }
                    },
                    MaintenanceFactor = 0.8,
                    ReceiverHeightM = 0.8,
                    Walls = ScenarioSpec.RectangleWalls(0, 0, 6, 4),
                    Luminaires = { Light(1.5, 2, 3), Light(4.5, 2, 3) }
                },
                Checks = (run, ctx) =>
                {
                    Points(run, ctx, 0.8, (1.5, 2, 270.84, 17.92), (3, 2, 233.46, 15.13));
                    void Near(string what, double lux, double expected) =>
                        ctx.Assert($"{what}: {expected * 0.8:0.00} lx (±1.5 %)", Math.Abs(lux / (expected * 0.8) - 1) <= 0.015, $"{lux:0.00} lx");
                    RoomLight l = run.Output.RoomLights.Single();
                    Near("average on the walls", l.Walls.AverageLx, 103.51);
                    Near("average on the ceiling", l.Ceiling.AverageLx, 44.34);
                    TaskAreaResult desk = run.Output.TaskAreas.First();
                    Near("average on desk 1", desk.Task.AverageLx, 230.84);
                    Near("average on the 0.5 m around it", desk.Surrounding.AverageLx, 227.10);
                    Near("average on its background area", desk.Background.AverageLx, 141.84);
                    RoomAssessment a = Assess(run).Single();
                    ctx.Assert("the room fails on desk 2 and its 0.5 m only, not on its background area", a.Outcome == RoomOutcome.Fail && a.Results.Count(r => !r.Passed) == 2 && a.Results.All(r => r.Passed != (r.Name.Contains("Desk 2") && !r.Name.StartsWith("Background"))),
                        string.Join(" | ", a.Results.Select(r => r.Name + ": " + r.Value + (r.Passed ? "" : " (fails)"))));
                    ctx.Assert("the average and the uniformity are judged on the desks, not over the room", a.Results.Count == 10, a.Results.Count.ToString());
                }
            };
        }

        /// <summary>
        /// Two Revit rooms joined by a room separation line: light passes and is reflected between them as in the L-shaped room they form together.
        /// </summary>
        public static Scenario JoinedRooms()
        {
            ModelRoom Room(string number, string name, int openEdge, params Vec2[] pts) => new ModelRoom
            {
                Key = "|" + number, Number = number, Name = name,
                Loops = { pts.Select((p, i) => new ModelRoomEdge
                {
                    A = p, B = pts[(i + 1) % pts.Length], ElementName = i == openEdge ? ModelRooms.SeparationName : "Wall 200",
                    Kind = i == openEdge ? WallKind.Open : WallKind.Solid
                }).ToList() }
            };
            var spec = new ScenarioSpec
            {
                Name = "normal_joined_rooms",
                Description = "The plugin's own calculation: normal lighting of two rooms read from Revit, joined by a room separation line. The " +
                              "luminaire is in the first room and reaches the second mostly by reflection. The required values are made up for the test.",
                RealEngine = true,
                Mode = CalculationMode.Normal,
                Normal = new NormalLighting
                {
                    RequiredAverageLx = 80, HighestUgr = 25,
                    Energy = new EnergyUse { DaylightHours = 1000, NightHours = 1000, UsesDefaultControlStandby = true, TypePowers = { ["Harness element : Test : LC-TEST-C"] = 32 } }
                },
                MaintenanceFactor = 1,
                ReceiverHeightM = 0.8,
                Luminaires = { Light(6, 1.5, 2.8) }
            };
            spec.UseModelRooms(
                Room("201", "Hall", 3, new Vec2(0, 0), new Vec2(8, 0), new Vec2(8, 3), new Vec2(3, 3), new Vec2(0, 3)),
                Room("202", "Alcove", 0, new Vec2(0, 3), new Vec2(3, 3), new Vec2(3, 7), new Vec2(0, 7)));
            return new Scenario
            {
                Spec = spec,
                Checks = (run, ctx) =>
                {
                    Points(run, ctx, 1, (1.5, 1.5, 13.99, 21.39), (6, 1.5, 277.79, 10), (1.5, 6.5, 1.16, 10), (2.5, 3.5, 3.81, 10));
                    RoomAssessment[] a = Assess(run);
                    ctx.Assert("the hall passes and the alcove fails on its average", a.Length == 2 && a[0].Outcome == RoomOutcome.Pass && a[1].Outcome == RoomOutcome.Fail &&
                        !a[1].Results[0].Passed && a[1].Results.Count == 1 && a[1].Reason == RoomNotAssessedReason.NoGlare, string.Join(" | ", a.Select(x => x.Outcome + ": " + string.Join(", ", x.Results.Select(r => r.Value)))));
                }
            };
        }
    }
}
