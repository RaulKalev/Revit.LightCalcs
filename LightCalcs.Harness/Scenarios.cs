using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Visualization;

namespace LightCalcs.Harness
{
    /// <summary>A scene plus the checks of what the reusable pipeline must make of it.</summary>
    public class Scenario
    {
        public ScenarioSpec Spec { get; set; }

        /// <summary>Scenario-specific checks; the generic visual and report checks always run too.</summary>
        public Action<ScenarioRun, CheckContext> Checks { get; set; }

        /// <summary>Quantities of the viewer images; null = every quantity the run has.</summary>
        public ResultQuantity[] ViewerModes { get; set; }

        /// <summary>Quantities of the Revit images; null = every quantity the run has.</summary>
        public ResultQuantity[] RevitModes { get; set; }

        /// <summary>False for scenarios that only check code directly (no scene is run).</summary>
        public bool HasScene { get; set; } = true;
    }

    public class ScenarioRun
    {
        public ScenarioSpec Spec { get; set; }
        public CalculationJobInput Input { get; set; }
        public CalculationJobOutput Output { get; set; }

        /// <summary>
        /// Builds the job like the plugin and runs it through <see cref="JobRunner.Compute(ICalculationEngine, CalculationJobInput, CancellationToken, IProgress{double})"/>
        /// with the plugin's default engine (<see cref="ScenarioSpec.RealEngine"/>) or the harness-only
        /// <see cref="SyntheticFieldEngine"/>, whose values are made up, never a lighting result.
        /// </summary>
        public static ScenarioRun Execute(ScenarioSpec spec)
        {
            var input = spec.BuildInput();
            ICalculationEngine engine = spec.RealEngine ? JobRunner.DefaultEngine() : new SyntheticFieldEngine(spec.Field);
            var output = JobRunner.Compute(engine, input, CancellationToken.None, null);
            return new ScenarioRun { Spec = spec, Input = input, Output = output };
        }

        public ReceiverResult Nearest(double x, double y) =>
            Output.Results.OrderBy(r => Sq(r.Position.X - x) + Sq(r.Position.Y - y)).First();

        static double Sq(double v) => v * v;
    }

    public static class BuiltInScenarios
    {
        public static List<Scenario> All()
        {
            return new List<Scenario>
            {
                NoResults(),
                DirectScenarios.Corridor(),
                DirectScenarios.EscapeRoute(),
                DirectScenarios.EquipmentFromFamilies(),
                DirectScenarios.ModelRoomsScenario(),
                DirectScenarios.TwoLuminairesAndGlare(),
                DirectScenarios.HighRiskTaskAreas(),
                DirectScenarios.Asymmetric(),
                StairScenarios.Emergency(),
                StairScenarios.Normal(),
                NormalScenarios.Office(),
                NormalScenarios.JoinedRooms(),
                NormalScenarios.TaskAreas(),
                NormalScenarios.LightScenes(),
                ExteriorScenarios.CarPark(),
                TwoRooms(),
                AimedElements(),
                WallTypes(),
                LShape(),
                IfcScenarios.IfcWalls(),
            };
        }

        static double Area(List<RoomPolygon> rooms) => rooms.Sum(r => r.EffectiveAreaM2);

        static string RoomList(List<RoomPolygon> rooms) =>
            string.Join(", ", rooms.Select(r => $"{r.Name}: {CheckContext.F(r.EffectiveAreaM2)} m²"));

        // -----------------------------------------------------------------
        // Without photometry or without an engine: never a number
        // -----------------------------------------------------------------
        static Scenario NoResults()
        {
            var spec = new ScenarioSpec
            {
                Name = "no_results",
                Description = "A luminaire without a photometric file, and an engine that is unavailable: the checklist must " +
                              "block the run with the reason, and running it anyway must give zero results.",
                Walls = ScenarioSpec.RectangleWalls(0, 0, 8, 6),
                Luminaires = { new LuminaireSpec { X = 4, Y = 3, HeightM = 3.0, Mapping = ScenarioSpec.Ceiling() } }
            };
            return new Scenario
            {
                Spec = spec,
                HasScene = false,
                Checks = (_, ctx) =>
                {
                    ICalculationEngine plugin = JobRunner.DefaultEngine();
                    ctx.Assert("the plugin's engine is the lighting engine",
                        plugin is LightingEngine && plugin.IsAvailable && new JobRunner().Engine is LightingEngine, plugin.Id);
                    ICalculationEngine engine = new UnavailableEngine();
                    ctx.Assert("the unavailable engine says why it is unavailable",
                        !engine.IsAvailable && !string.IsNullOrWhiteSpace(engine.UnavailableReason), engine.UnavailableReason ?? "(null)");

                    CalculationJobInput input = spec.BuildInput();
                    ctx.Assert("the scene builds a non-empty job (grid points and sources)",
                        input.Receivers.Count > 0 && input.Sources.Count == 1, $"{input.Receivers.Count} points");

                    CalculationJobOutput noFile = JobRunner.Compute(input, CancellationToken.None, null);
                    ctx.Assert("no photometric file: the run fails with the type's name and gives zero results",
                        noFile.Status == CalculationStatus.Failed && noFile.Results.Count == 0 && noFile.Quantities.Count == 0 &&
                        (noFile.Error ?? "").Contains(input.Sources[0].TypeName), noFile.Error ?? "(null)");

                    CalculationJobOutput viaRunner = JobRunner.Compute(engine, input, CancellationToken.None, null);
                    ctx.Assert("running the unavailable engine: EngineUnavailable, zero results, no quantities",
                        viaRunner.Status == CalculationStatus.EngineUnavailable && viaRunner.Results.Count == 0 &&
                        viaRunner.Quantities.Count == 0 && viaRunner.Summaries.Count == 0 && !viaRunner.IsCompleted(),
                        $"{viaRunner.Status}, {viaRunner.Results.Count} results, {viaRunner.Quantities.Count} quantities");
                    ctx.Assert("running the unavailable engine: the output carries the reason", viaRunner.Error == engine.UnavailableReason,
                        viaRunner.Error ?? "(null)");

                    CalculationJobOutput direct = engine.Compute(input, CancellationToken.None, null);
                    ctx.Assert("calling the unavailable engine directly also gives zero results",
                        direct.Status == CalculationStatus.EngineUnavailable && direct.Results.Count == 0 && direct.Quantities.Count == 0,
                        $"{direct.Status}, {direct.Results.Count} results");

                    var preflight = RunPreflight.Check(new PreflightInput
                    {
                        Boundary = input.Rooms,
                        WallLineStyleCount = 1,
                        Luminaires = spec.Instances(),
                        IncludedLuminaires = spec.Instances(),
                        EngineAvailable = engine.IsAvailable,
                        EngineUnavailableReason = engine.UnavailableReason
                    });
                    PreflightItem first = preflight.FirstOrDefault(i => i.IsBlocker);
                    ctx.Assert("checklist: the unavailable engine blocks the run, first and with its reason",
                        !RunPreflight.CanRun(preflight) && first != null && first.Title == RunPreflight.EngineUnavailableTitle &&
                        first.Detail == engine.UnavailableReason,
                        RunPreflight.BlockReason(preflight) ?? "(not blocked)");
                    var withEngine = RunPreflight.Check(new PreflightInput
                    {
                        Boundary = input.Rooms, WallLineStyleCount = 1,
                        Luminaires = spec.Instances(), IncludedLuminaires = spec.Instances()
                    });
                    ctx.Assert("checklist: with an available engine the same setup can run", RunPreflight.CanRun(withEngine),
                        RunPreflight.BlockReason(withEngine) ?? "");

                    var noPhotometry = RunPreflight.Check(new PreflightInput
                    {
                        Boundary = input.Rooms, WallLineStyleCount = 1,
                        Luminaires = spec.Instances(), IncludedLuminaires = spec.Instances(),
                        PhotometryProblems = { input.Sources[0].TypeName + ": " + Photometry.PhotometryLibrary.Load("").Problem }
                    });
                    ctx.Assert("checklist: a type without a photometric file blocks the run", !RunPreflight.CanRun(noPhotometry),
                        RunPreflight.BlockReason(noPhotometry) ?? "(not blocked)");

                    ctx.Assert("no plugin quantity is synthetic except SyntheticTest",
                        QuantityRegistry.All.All(q => q.IsSyntheticTestData == (q.Quantity == ResultQuantity.SyntheticTest)), "");
                }
            };
        }

        // -----------------------------------------------------------------
        // Room detection: a partition splits the boundary; door gaps and rotation
        // -----------------------------------------------------------------
        static Scenario TwoRooms()
        {
            var walls = ScenarioSpec.RectangleWalls(0, 0, 16, 8);
            walls.Add(new WallSpec { X1 = 10, Y1 = 0, X2 = 10, Y2 = 8 });
            var spec = new ScenarioSpec
            {
                Name = "two_rooms",
                Description = "16×8 m boundary split by a full-height wall into an 80 m² and a 48 m² room, one ceiling " +
                              "element in the large room. Each grid point must belong to the room it stands in; door gaps " +
                              "(1.2 m and 0.7 m) merge the rooms; the plan rotated 30° gives the same rooms. Synthetic field.",
                Walls = walls,
                Luminaires = { new LuminaireSpec { X = 5, Y = 4, HeightM = 3.0, Mapping = ScenarioSpec.Ceiling() } }
            };

            return new Scenario
            {
                Spec = spec,
                Checks = (run, ctx) =>
                {
                    var rooms = run.Input.Rooms;
                    var areas = rooms.Select(r => r.EffectiveAreaM2).OrderByDescending(a => a).ToList();
                    ctx.Assert("boundary split into the two walled rooms (80 m² and 48 m², no open remainder)",
                        rooms.Count == 2 && Math.Abs(areas[0] - 80) < 1 && Math.Abs(areas[1] - 48) < 1, RoomList(rooms));
                    int big = rooms.FindIndex(r => r.EffectiveAreaM2 > 60);
                    int wrong = run.Input.Receivers.Count(r => (r.Position.X < 10) != (r.RoomIndex == big));
                    ctx.Assert("every grid point assigned to the room it stands in", wrong == 0, $"{wrong} misassigned");
                    ctx.Assert("both rooms fully enclosed by walls", rooms.All(r => r.EnclosureRatio > 0.95),
                        string.Join(", ", rooms.Select(r => CheckContext.F(r.EnclosureRatio))));
                    ctx.Near("the ceiling element sets its room's ceiling height", rooms[big].CeilingHeightM, 3.0, 1e-9, " m");
                    ctx.Near("the room without elements keeps the default ceiling height (none set)",
                        rooms[1 - big].CeilingHeightM, 0, 1e-9, " m");

                    var mergedSpec = run.Spec.Clone("_doorgap");
                    mergedSpec.Walls[4] = new WallSpec { X1 = 10, Y1 = 0, X2 = 10, Y2 = 3 };
                    mergedSpec.Walls.Add(new WallSpec { X1 = 10, Y1 = 4.2, X2 = 10, Y2 = 8 });
                    var merged = ScenarioRun.Execute(mergedSpec);
                    ctx.Assert("a 1.2 m door gap merges the two rooms into one", merged.Input.Rooms.Count == 1,
                        $"{merged.Input.Rooms.Count} rooms");

                    var doorSpec = run.Spec.Clone("_door07");
                    doorSpec.Walls[4] = new WallSpec { X1 = 10, Y1 = 0, X2 = 10, Y2 = 3.65 };
                    doorSpec.Walls.Add(new WallSpec { X1 = 10, Y1 = 4.35, X2 = 10, Y2 = 8 });
                    var door = ScenarioRun.Execute(doorSpec);
                    ctx.Assert("a 0.7 m door gap also merges the rooms (door gaps are never closed)",
                        door.Input.Rooms.Count == 1, $"{door.Input.Rooms.Count} rooms");

                    // The same plan rotated 30° and moved (walls in any direction, project coordinates)
                    var rotSpec = run.Spec.Clone("_rot30");
                    double ra = 30 * Math.PI / 180;
                    (double X, double Y) R(double x, double y) => (Math.Cos(ra) * x - Math.Sin(ra) * y + 1000, Math.Sin(ra) * x + Math.Cos(ra) * y - 500);
                    foreach (var w in rotSpec.Walls) { (w.X1, w.Y1) = R(w.X1, w.Y1); (w.X2, w.Y2) = R(w.X2, w.Y2); }
                    foreach (var sp in rotSpec.Luminaires) (sp.X, sp.Y) = R(sp.X, sp.Y);
                    var rot = ScenarioRun.Execute(rotSpec);
                    var rotAreas = rot.Input.Rooms.Select(r => r.EffectiveAreaM2).OrderByDescending(a => a).ToList();
                    ctx.Assert("rotated 30°: same two rooms (80 m² and 48 m²)",
                        rot.Input.Rooms.Count == 2 && Math.Abs(rotAreas[0] - 80) < 1 && Math.Abs(rotAreas[1] - 48) < 1,
                        RoomList(rot.Input.Rooms));
                    int rotBig = rot.Input.Rooms.FindIndex(r => r.EffectiveAreaM2 > 60);
                    int bigCount = run.Input.Receivers.Count(r => r.RoomIndex == big);
                    int rotBigCount = rot.Input.Receivers.Count(r => r.RoomIndex == rotBig);
                    ctx.Assert("rotated 30°: about as many grid points per room (the grid stays axis-aligned)",
                        Math.Abs(rotBigCount - bigCount) <= 0.1 * bigCount, $"{bigCount} → {rotBigCount} points in the large room");
                }
            };
        }

        // -----------------------------------------------------------------
        // Aim and mounting: wall-mounted elements aim along the drag line, ceiling ones straight down
        // -----------------------------------------------------------------
        static Scenario AimedElements()
        {
            var spec = new ScenarioSpec
            {
                Name = "aimed_elements",
                Description = "12×12 m room with a wall-mounted element aimed +X and a ceiling element. Rotating the " +
                              "wall-mounted one (the viewer drag) turns its facing in the job; rotating the ceiling one " +
                              "changes nothing; only ceiling elements set the ceiling height. Synthetic field.",
                Walls = ScenarioSpec.RectangleWalls(-6.3, -6.3, 6.3, 6.3),
                Luminaires =
                {
                    new LuminaireSpec { X = -6.2, Y = 0, HeightM = 2.2, FacingX = 1, FacingY = 0, Mapping = ScenarioSpec.WallMount() },
                    new LuminaireSpec { X = 2, Y = 2, HeightM = 2.8, FacingX = 1, FacingY = 0, Mapping = ScenarioSpec.Ceiling() }
                }
            };

            return new Scenario
            {
                Spec = spec,
                Checks = (run, ctx) =>
                {
                    ctx.Assert("aim is adjustable only for wall-mounted elements",
                        JobInputBuilder.IsAimAdjustable(MountingType.WallMounted) && !JobInputBuilder.IsAimAdjustable(MountingType.Ceiling), "");

                    Vec3 wall = run.Input.Sources[0].FacingDirection, ceiling = run.Input.Sources[1].FacingDirection;
                    ctx.Assert("wall-mounted element faces horizontally along its aim (+X)",
                        Math.Abs(wall.X - 1) < 1e-9 && Math.Abs(wall.Y) < 1e-9 && Math.Abs(wall.Z) < 1e-9, wall.ToString());
                    ctx.Assert("ceiling element faces straight down", Math.Abs(ceiling.Z + 1) < 1e-9, ceiling.ToString());

                    var rotatedSpec = run.Spec.Clone("_rotated");
                    foreach (var s in rotatedSpec.Luminaires) { s.FacingX = 0; s.FacingY = 1; }
                    var rotated = ScenarioRun.Execute(rotatedSpec);
                    Vec3 wall2 = rotated.Input.Sources[0].FacingDirection, ceiling2 = rotated.Input.Sources[1].FacingDirection;
                    ctx.Assert("rotated to +Y: the wall-mounted element's facing follows", Math.Abs(wall2.Y - 1) < 1e-9 && Math.Abs(wall2.X) < 1e-9,
                        wall2.ToString());
                    ctx.Assert("rotated: the ceiling element still faces straight down", (ceiling2 - ceiling).Length < 1e-12, ceiling2.ToString());

                    var diagonal = run.Spec.Clone("_diagonal");
                    diagonal.Luminaires[0].FacingX = 3; diagonal.Luminaires[0].FacingY = 4; diagonal.Luminaires[0].HeightM = 2.2;
                    Vec3 d = diagonal.BuildInput().Sources[0].FacingDirection;
                    ctx.Assert("a wall-mounted aim is normalised and kept horizontal",
                        Math.Abs(d.X - 0.6) < 1e-9 && Math.Abs(d.Y - 0.8) < 1e-9 && d.Z == 0, d.ToString());

                    ctx.Near("only the ceiling element sets the ceiling height", run.Input.Rooms[0].CeilingHeightM, 2.8, 1e-9, " m");
                    var wallOnly = run.Spec.Clone("_wallonly");
                    wallOnly.Luminaires.RemoveAt(1);
                    ctx.Near("a wall-mounted element alone does not set the ceiling height (default used)",
                        wallOnly.BuildInput().Rooms[0].CeilingHeightM, 0, 1e-9, " m");
                }
            };
        }

        // -----------------------------------------------------------------
        // Wall types: openings, low partitions, glazing and doors; a flat field
        // -----------------------------------------------------------------
        static Scenario WallTypes()
        {
            var walls = ScenarioSpec.RectangleWalls(0, 0, 10, 8);
            walls.Add(new WallSpec { X1 = 6, Y1 = 0, X2 = 6, Y2 = 8, WallType = "partition", HeightM = 1.2 });
            var spec = new ScenarioSpec
            {
                Name = "wall_types",
                Description = "10×8 m room with a 1.2 m high partition. Lines typed 'Open (No Wall)' must neither enclose " +
                              "nor bound the area; a low partition must not split the room, a full-height one (any type but " +
                              "open) must. The synthetic field is constant, so the colour range is widened around it.",
                Walls = walls,
                Field = SyntheticField.Constant,
                Luminaires = { new LuminaireSpec { X = 3, Y = 4, HeightM = 2.8, Mapping = ScenarioSpec.Ceiling() } }
            };

            return new Scenario
            {
                Spec = spec,
                Checks = (run, ctx) =>
                {
                    ctx.Assert("catalog: neutral types only (solid, glazing, door, partition, open), open is the only opening",
                        WallTypeCatalog.All.Select(t => t.Key).SequenceEqual(new[] { "solid", "glazing", "door", "partition", "open" }) &&
                        WallTypeCatalog.All.Count(t => t.IsOpening) == 1 && WallTypeCatalog.FindByKey("open").IsOpening,
                        string.Join(", ", WallTypeCatalog.All.Select(t => t.DisplayName)));
                    ctx.Assert("a 1.2 m partition does not split the room", run.Input.Rooms.Count == 1, RoomList(run.Input.Rooms));
                    ctx.Assert("wall kinds reach the job walls", run.Input.Walls.Count(w => w.Kind == WallKind.Partition) == 1 &&
                        run.Input.Walls.Count(w => w.Kind == WallKind.Solid) == 4, "");

                    foreach (string key in new[] { "solid", "glazing", "door", "partition" })
                    {
                        var full = run.Spec.Clone("_" + key);
                        full.Walls[4].WallType = key; full.Walls[4].HeightM = 0;
                        var fullInput = full.BuildInput();
                        ctx.Assert($"a full-height '{WallTypeCatalog.FindByKey(key).DisplayName}' line splits the room",
                            fullInput.Rooms.Count == 2 && Math.Abs(Area(fullInput.Rooms) - 80) < 1, RoomList(fullInput.Rooms));
                    }

                    // "Open (No Wall)" lines: same rooms and points as no lines at all over the same boundary
                    var openSpec = run.Spec.Clone("_open");
                    foreach (var w in openSpec.Walls) { w.WallType = "open"; w.HeightM = 0; }
                    openSpec.Boundary = ScenarioSpec.Rectangle(0, 0, 10, 8);
                    var open = openSpec.BuildInput();
                    var bareSpec = openSpec.Clone("_bare");
                    bareSpec.Walls.Clear();
                    var bare = bareSpec.BuildInput();
                    ctx.Near("'Open (No Wall)' lines don't enclose the room", open.Rooms[0].EnclosureRatio, 0, 1e-9);
                    ctx.Assert("'Open (No Wall)' lines give the same rooms and points as no lines",
                        open.Rooms.Count == 1 && open.Receivers.Count == bare.Receivers.Count, $"{open.Receivers.Count} vs {bare.Receivers.Count} points");
                    var groups = openSpec.WallGroups();
                    ctx.Assert("'Open (No Wall)' lines don't trace an analysis boundary",
                        JobInputBuilder.BoundaryFromWallGroups(groups, 0) == null, "");
                    ctx.Assert("an opening line in the job is marked as one", open.Walls.All(w => w.IsOpening), "");

                    // Flat field: the viewer range is widened around the value (QuantityInfo.HalfSpanWhenFlat)
                    QuantityInfo info = QuantityRegistry.Get(ResultQuantity.SyntheticTest);
                    var (lo, hi) = HeatmapMath.ComputeViewerRange(run.Output.ValuesOf(ResultQuantity.SyntheticTest), info);
                    ctx.Assert("flat field: the colour range is widened to value ± HalfSpanWhenFlat",
                        Math.Abs(lo - (SyntheticFieldEngine.ConstantValue - info.HalfSpanWhenFlat)) < 1e-9 &&
                        Math.Abs(hi - (SyntheticFieldEngine.ConstantValue + info.HalfSpanWhenFlat)) < 1e-9,
                        $"{CheckContext.F(lo)} – {CheckContext.F(hi)}");
                    FieldSummary s = run.Output.SummaryOf(ResultQuantity.SyntheticTest);
                    ctx.Assert("flat field: summary min = avg = max", s != null && s.Min == s.Max && Math.Abs(s.Avg - s.Min) < 1e-9 &&
                        s.Count == run.Output.Results.Count, s == null ? "no summary" : $"{s.Min} / {s.Avg} / {s.Max}");
                }
            };
        }

        // -----------------------------------------------------------------
        // L-shaped walls: the outline keeps the notch outside; a field with gaps
        // -----------------------------------------------------------------
        static Scenario LShape()
        {
            var pts = new[] { new Vec2(0, 0), new Vec2(16, 0), new Vec2(16, 6), new Vec2(8, 6), new Vec2(8, 14), new Vec2(0, 14) };
            var spec = new ScenarioSpec
            {
                Name = "l_shape",
                Description = "L-shaped walls (16×6 m + 8×8 m): the analysis boundary is their outline, so the notch stays " +
                              "outside and has no grid points. The synthetic field leaves every seventh point without a " +
                              "value (NaN): those points are left out of the colours, the range and the statistics.",
                Walls = pts.Select((p, i) => new WallSpec
                {
                    X1 = p.X, Y1 = p.Y, X2 = pts[(i + 1) % pts.Length].X, Y2 = pts[(i + 1) % pts.Length].Y
                }).ToList(),
                Field = SyntheticField.GradientWithGaps,
                Luminaires =
                {
                    new LuminaireSpec { X = 4, Y = 3, HeightM = 3.0, Mapping = ScenarioSpec.Ceiling() },
                    new LuminaireSpec { X = 12, Y = 3, HeightM = 3.0, Mapping = ScenarioSpec.Ceiling() },
                    new LuminaireSpec { X = 4, Y = 10, HeightM = 3.0, Mapping = ScenarioSpec.Ceiling() }
                }
            };

            return new Scenario
            {
                Spec = spec,
                Checks = (run, ctx) =>
                {
                    ctx.Near("boundary is the L outline (160 m²)", Area(run.Input.Rooms), 160, 0.5, " m²");
                    int inNotch = run.Input.Receivers.Count(r => r.Position.X > 8.01 && r.Position.Y > 6.01);
                    ctx.Assert("no grid points in the notch", inNotch == 0, $"{inNotch} points");
                    double offset = run.Spec.BoundaryOffsetM;
                    int tooClose = run.Input.Receivers.Count(r => r.Position.X < offset - 1e-9 || r.Position.Y < offset - 1e-9);
                    ctx.Assert("grid points keep the boundary offset", tooClose == 0, $"{tooClose} closer than {offset} m");

                    double[] vals = run.Output.ValuesOf(ResultQuantity.SyntheticTest);
                    int gaps = vals.Count(double.IsNaN);
                    ctx.Assert("the field has gaps (NaN points) to exercise", gaps > 0 && gaps < vals.Length / 4, $"{gaps} of {vals.Length}");
                    FieldSummary s = run.Output.SummaryOf(ResultQuantity.SyntheticTest);
                    ctx.Assert("summary counts only the points with a value", s != null && s.Count == vals.Length - gaps &&
                        !double.IsNaN(s.Min) && !double.IsNaN(s.Max), s == null ? "no summary" : $"{s.Count} values");
                    var (lo, hi) = HeatmapMath.ComputeViewerRange(vals, ResultQuantity.SyntheticTest);
                    ctx.Assert("viewer range is finite despite the gaps", !double.IsNaN(lo) && !double.IsNaN(hi) && hi > lo,
                        $"{CheckContext.F(lo)} – {CheckContext.F(hi)}");
                    HeatmapGrid grid = HeatmapMath.BuildViewerGrid(run.Output.Results, vals, lo, hi - lo, run.Spec.GridSpacingM);
                    ctx.Assert("points without a value leave their viewer pixel empty", grid.Filled.Count(f => f) == vals.Length - gaps,
                        $"{grid.Filled.Count(f => f)} pixels for {vals.Length - gaps} values");
                    FilledRegionPlan plan = HeatmapMath.PlanFilledRegions(run.Output, ResultQuantity.SyntheticTest, null);
                    ctx.Assert("points without a value are not drawn in Revit", plan != null && plan.Results.Count == vals.Length - gaps,
                        plan == null ? "nothing planned" : $"{plan.Results.Count} drawn");
                    var stats = LightCalcs.Report.RoomStatisticsCalculator.Compute(run.Input, run.Output);
                    ctx.Assert("room statistics count only the points with a value",
                        stats.Sum(r => r[ResultQuantity.SyntheticTest].Count) == vals.Length - gaps, "");
                }
            };
        }
    }
}
