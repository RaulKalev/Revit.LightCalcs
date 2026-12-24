using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Report;

namespace LightCalcs.Harness
{
    /// <summary>
    /// Rooms T4 and T5 of the project's test model, calculated by the plugin's own engine from computed test photometry
    /// (LC-TEST-A and LC-TEST-B, 100 lm; no real luminaire). The expected values come from a separate script that shares
    /// no code with the plugin. Light centre 2.8 m, values on the floor.
    /// </summary>
    public static class DirectScenarios
    {
        const double TolerancePercent = 0.5;

        static LuminaireTypeMapping Test(string file)
        {
            LuminaireTypeMapping m = ScenarioSpec.Ceiling();
            m.TypeKey = "Test : " + Path.GetFileNameWithoutExtension(file);
            m.PhotometricFilePath = Path.Combine(AppContext.BaseDirectory, "Data", file);
            return m;
        }

        static void Check(ScenarioRun run, CheckContext ctx, int points, double min, double max, params (double X, double Y, double Lux)[] expected)
        {
            ctx.Assert("the run completed with illuminance", run.Output.Status == CalculationStatus.Completed &&
                run.Output.Quantities.SequenceEqual(new[] { ResultQuantity.Illuminance }), run.Output.Error ?? run.Output.Status.ToString());
            FieldSummary s = run.Output.SummaryOf(ResultQuantity.Illuminance);
            ctx.Assert($"the grid has {points} points", s.Count == points, $"{s.Count}");
            void Lux(string name, double value, double want) =>
                ctx.Assert($"{name} is {want:0.000} lx (±{TolerancePercent} %)", Math.Abs(value / want - 1) * 100 <= TolerancePercent, $"{value:0.0000} lx");
            Lux("lowest value", s.Min, min);
            Lux("highest value", s.Max, max);
            foreach (var (x, y, lux) in expected)
            {
                ReceiverResult r = run.Nearest(x, y);
                bool there = Math.Abs(r.Position.X - x) < 1e-6 && Math.Abs(r.Position.Y - y) < 1e-6;
                Lux($"({x}, {y})", there ? r.Values[0] : double.NaN, lux);
            }
        }

        /// <summary>An L-shaped corridor: the corner shades each leg from the luminaire in the other.</summary>
        public static Scenario Corridor()
        {
            var pts = new[] { new Vec2(18, 8), new Vec2(26, 8), new Vec2(26, 10), new Vec2(20, 10), new Vec2(20, 14), new Vec2(18, 14) };
            return new Scenario
            {
                Spec = new ScenarioSpec
                {
                    Name = "direct_corridor",
                    Description = "The plugin's own calculation: direct light in an L-shaped corridor, 2 m wide, with two test " +
                                  "luminaires (100 lm). The inner corner throws a shadow.",
                    RealEngine = true,
                    Boundary = pts.ToList(),
                    Walls = pts.Select((p, i) => new WallSpec
                    {
                        X1 = p.X, Y1 = p.Y, X2 = pts[(i + 1) % pts.Length].X, Y2 = pts[(i + 1) % pts.Length].Y
                    }).ToList(),
                    Luminaires =
                    {
                        new LuminaireSpec { X = 24, Y = 9, HeightM = 2.8, FacingX = 0, FacingY = 1, Mapping = Test("LC-TEST-A.ldt") },
                        new LuminaireSpec { X = 19, Y = 12, HeightM = 2.8, FacingX = 0, FacingY = 1, Mapping = Test("LC-TEST-A.ldt") }
                    }
                },
                Checks = (run, ctx) => Check(run, ctx, 69, 0.603, 4.060, (24, 9, 4.060), (19, 9, 1.111), (21.5, 9.5, 1.214), (19, 12, 4.060))
            };
        }

        /// <summary>
        /// Three rooms as read from Revit: the corridor, a lobby with a column and a niche open to it. The corridor has to
        /// give the same values as when it is drawn with lines.
        /// </summary>
        public static Scenario ModelRoomsScenario()
        {
            ModelRoom Room(string number, string name, double floor, string wall, int openEdge, params Vec2[] pts) => new ModelRoom
            {
                Key = "|" + number, Number = number, Name = name, FloorElevationM = floor,
                Loops = { pts.Select((p, i) => new ModelRoomEdge
                {
                    A = p, B = pts[(i + 1) % pts.Length], ElementName = i == openEdge ? ModelRooms.SeparationName : wall,
                    Kind = i == openEdge ? WallKind.Open : WallKind.Solid
                }).ToList() }
            };
            ModelRoom corridor = Room("101", "Corridor", 0, "Wall 200", -1,
                new Vec2(18, 8), new Vec2(26, 8), new Vec2(26, 10), new Vec2(20, 10), new Vec2(20, 14), new Vec2(18, 14));
            // Off the corridor's 0.5 m grid on purpose
            ModelRoom lobby = Room("102", "Lobby (hall)", 0, "Wall 200", 1,
                new Vec2(26.2, 8.1), new Vec2(31.2, 8.1), new Vec2(31.2, 14), new Vec2(26.2, 14));
            ModelRoom column = Room("", "", 0, "Column 600", -1, new Vec2(28, 11), new Vec2(28, 11.6), new Vec2(28.6, 11.6), new Vec2(28.6, 11));
            lobby.Loops.Insert(0, column.Loops[0]);       // Revit does not promise the outline first
            ModelRoom niche = Room("103", "Niche", 0, "Wall 200", 3,
                new Vec2(31.2, 8.1), new Vec2(34, 8.1), new Vec2(34, 14), new Vec2(31.2, 14));

            Scenario s = Corridor();
            s.Spec.Name = "direct_model_rooms";
            s.Spec.Description = "Three rooms read from Revit in one area: the L-shaped corridor, a lobby with a column and a niche " +
                                 "behind a room separation line. The niche has no luminaire and is lit from the lobby.";
            s.Spec.UseModelRooms(corridor, lobby, niche);
            s.Spec.Luminaires.Add(new LuminaireSpec { X = 30, Y = 9.5, HeightM = 2.8, FacingX = 0, FacingY = 1, Mapping = Test("LC-TEST-A.ldt") });
            s.Checks = (run, ctx) =>
            {
                var rooms = run.Output.Rooms;
                ctx.Assert("the rooms keep their Revit names", rooms.Select(r => r.Name).SequenceEqual(new[] { "101 Corridor", "102 Lobby (hall)", "103 Niche" }),
                    string.Join(", ", rooms.Select(r => r.Name)));
                ctx.Near("the column is cut out of the lobby (m²)", rooms[1].Area, 5 * 5.9 - 0.36, 1e-6);
                ctx.Assert("every point is inside its room", run.Output.Results.All(r =>
                    rooms[r.RoomIndex].ContainsPoint(new Vec2(r.Position.X, r.Position.Y))), $"{run.Output.Results.Count} points");
                ctx.Assert("no point between the rooms or in the column", !run.Output.Results.Any(r =>
                    (r.Position.X > 26 && r.Position.X < 26.2) || (r.Position.X > 28 && r.Position.X < 28.6 && r.Position.Y > 11 && r.Position.Y < 11.6)), "");
                ctx.Assert("the points of all rooms lie on one grid", run.Output.Results.All(r =>
                    Math.Abs(r.Position.X * 2 - Math.Round(r.Position.X * 2)) < 1e-6 && Math.Abs(r.Position.Y * 2 - Math.Round(r.Position.Y * 2)) < 1e-6), "");
                var own = run.Output.Results.Where(r => r.RoomIndex == 0).Select(r => r.Values[0]).ToList();
                ctx.Assert("the corridor has its 69 points", own.Count == 69, $"{own.Count}");
                ctx.Near("the corridor's lowest value (lx), as drawn with lines", own.Min(), 0.603, 0.603 * 0.005);
                ctx.Near("the corridor's highest value (lx), as drawn with lines", own.Max(), 4.060, 4.060 * 0.005);
                // By hand: 31.831 cd x cos(gamma), so E = 31.831 x h^2 / d^4
                double d2 = 2.8 * 2.8 + 2 * 2 + 0.5 * 0.5;
                ReceiverResult n = run.Nearest(32, 9);
                ctx.Near("light reaches the niche through the separation line (lx)", n.Values[0], 31.831 * 2.8 * 2.8 / (d2 * d2), 0.005);
            };
            return s;
        }

        /// <summary>
        /// The same corridor judged by EN 1838: a short route that is bright enough but lit by one luminaire only, the whole route round the bend that fails and the
        /// floor as an open area that just passes. The expected values come from a separate script on a 0.05 m grid, with the edge of a shadow as shaded.
        /// </summary>
        public static Scenario EscapeRoute()
        {
            const double factor = 0.99;
            Scenario s = Corridor();
            s.Spec.Name = "direct_escape_route";
            s.Spec.Description = "The L-shaped corridor as escape routes and as an open area, judged by EN 1838, with a maintenance factor of 0.99.";
            s.Spec.MaintenanceFactor = factor;
            s.Spec.Zones.Add(new CalculationZone
            {
                Id = "short", Name = "Route at L1", Kind = ZoneKind.EscapeRoute, WidthM = 2,
                CentreLine = { new Vec2(23, 9), new Vec2(25, 9) }
            });
            s.Spec.Zones.Add(new CalculationZone
            {
                Id = "long", Name = "Whole route", Kind = ZoneKind.EscapeRoute, WidthM = 2,
                CentreLine = { new Vec2(26, 9), new Vec2(19, 9), new Vec2(19, 14) }
            });
            s.Spec.Zones.Add(new CalculationZone { Id = "open", Name = "Corridor floor", Kind = ZoneKind.OpenArea, Outline = s.Spec.Boundary.ToList() });
            CalculationZone Point(string id, string name, ZoneKind kind, double height, params Vec2[] at) =>
                new CalculationZone { Id = id, Name = name, Kind = kind, HeightM = height, CentreLine = at.ToList() };
            s.Spec.Zones.Add(Point("exit", "Exit", ZoneKind.Place, 0, new Vec2(25.9, 9)));
            s.Spec.Zones.Add(Point("turn", "Turn", ZoneKind.Place, 0, new Vec2(19, 9)));
            s.Spec.Zones.Add(Point("extinguisher", "Extinguisher", ZoneKind.Equipment, 1.5, new Vec2(24, 10), new Vec2(24, 9.5)));
            s.Spec.Zones.Add(Point("call", "Call point", ZoneKind.Equipment, 1.5, new Vec2(23, 10), new Vec2(23, 9.5)));
            s.Checks = (run, ctx) =>
            {
                // By hand: the test light gives 31.831 cd x cos(gamma), so E = 31.831 x h x (h or distance to the wall) / d^4
                void At(string id, double lux, double nearest, RoomOutcome outcome)
                {
                    ZoneAssessment a = En1838.Assess(run.Output).Single(z => z.Zone.ZoneId == id);
                    ctx.Assert($"'{id}': {lux * factor:0.000} lx (±0.5 %)", Math.Abs(a.Zone.Summary.Min / (lux * factor) - 1) <= 0.005, $"{a.Zone.Summary.Min:0.0000} lx");
                    ctx.Assert($"'{id}': the nearest luminaire that lights it is {nearest:0.00} m away", Math.Abs(a.Zone.NearestM - nearest) < 0.001, $"{a.Zone.NearestM:0.000} m");
                    ctx.Assert($"'{id}': the verdict is {outcome}", a.Outcome == outcome, $"{a.Outcome} ({a.Reason})");
                }
                At("exit", 1.9035, 1.9, RoomOutcome.Pass);
                At("turn", 1.111, 3, RoomOutcome.Fail);                      // bright enough, but no luminaire within 2 m
                At("extinguisher", 5.7187, 1, RoomOutcome.Pass);
                At("call", 3.0391, 1.4142, RoomOutcome.Fail);

                void Zone(string id, double min, double max, double centre, RoomOutcome outcome)
                {
                    ZoneAssessment a = En1838.Assess(run.Output).Single(z => z.Zone.ZoneId == id);
                    void Lux(string name, double value, double want) =>
                        ctx.Assert($"zone '{a.Zone.Name}': {name} is {want * factor:0.000} lx (±1 %)", Math.Abs(value / (want * factor) - 1) <= 0.01, $"{value:0.0000} lx");
                    Lux("lowest value", a.Zone.Summary.Min, min);
                    Lux("highest value", a.Zone.Summary.Max, max);
                    if (centre > 0) Lux("lowest value on the centre line", a.Zone.CentreLineMin, centre);
                    ctx.Assert($"zone '{a.Zone.Name}': the verdict is {outcome}", a.Outcome == outcome, $"{a.Outcome} ({a.Reason})");
                }
                void Ratio(string id, double want)
                {
                    ZoneCheck c = En1838.Assess(run.Output).Single(z => z.Zone.ZoneId == id).MaxToMin;
                    ctx.Assert($"zone '{id}': max : min is {want:0.00} (±1 %)", Math.Abs(c.Value / want - 1) <= 0.01, $"{c.Value:0.000}");
                }
                ctx.Assert("three zones and four points were calculated", run.Output.ZoneResults.Count == 7, $"{run.Output.ZoneResults.Count}");
                Zone("short", 3.0201, 4.0601, 0, RoomOutcome.Fail);         // one luminaire only
                Zone("long", 0.5085, 4.0601, 0.6184, RoomOutcome.Fail);
                Zone("open", 0.5085, 4.0601, 0, RoomOutcome.Pass);
                void Dark(string id, int points, int of)
                {
                    ZoneAssessment a = En1838.Assess(run.Output).Single(z => z.Zone.ZoneId == id);
                    int n = a.Zone.DarkWithoutStrongest.Count;
                    ctx.Assert($"zone '{id}': {points} of {of} points are dark without their strongest luminaire",
                        n == points && a.Zone.Values.Length == of && !a.SecondLuminaire.Passed, $"{n} of {a.Zone.Values.Length}");
                }
                Dark("short", 45, 45);
                Dark("long", 195, 245);        // 191 in the script and 4 exactly on the edge of a shadow, which count as shaded
                ctx.Assert("an open area needs no second luminaire", En1838.Assess(run.Output).Single(z => z.Zone.ZoneId == "open").SecondLuminaire == null, "");
                Ratio("long", 4.0601 / 0.6184);    // along the centre line
                Ratio("open", 4.0601 / 0.5085);    // over the whole evaluated part
            };
            return s;
        }

        /// <summary>
        /// The corridor with an extinguisher and call points as families placed in the model: their points are made by <see cref="SafetyEquipment"/>,
        /// on the middle of each front, whichever way the family is drawn. One hangs round the corner in the dark leg's end, one is a storey up.
        /// </summary>
        public static Scenario EquipmentFromFamilies()
        {
            const double factor = 0.99;
            const string call = "EN_ATS-Käsiteadusti_v01 : Sise", extinguisher = "Tulekustuti : 6 kg";
            SafetyDevice Box(string key, string type, double x0, double y0, double x1, double y1, double z, Vec2 front) => new SafetyDevice
            {
                Key = key, TypeKey = type, Centre = new Vec3((x0 + x1) / 2, (y0 + y1) / 2, z), Front = front,
                Outline = { new Vec2(x0, y0), new Vec2(x1, y0), new Vec2(x1, y1), new Vec2(x0, y1) }
            };
            Scenario s = Corridor();
            s.Spec.Name = "direct_safety_equipment";
            s.Spec.Description = "The L-shaped corridor with an extinguisher and call points read from the model's families, judged by EN 1838, 4.2, with a maintenance factor of 0.99.";
            s.Spec.MaintenanceFactor = factor;
            s.Spec.Zones.AddRange(SafetyEquipment.Follow(new CalculationZone[0], new[] { new RoomPolygon { Name = "Corridor", Vertices = s.Spec.Boundary.ToList() } }, null,
                new[] { new SafetyFamily { TypeKey = call, Name = "Call point" }, new SafetyFamily { TypeKey = extinguisher, Name = "Extinguisher" } },
                new[]
                {
                    Box("1", extinguisher, 23.9, 9.85, 24.1, 10, 1.5, new Vec2(0, 1)),          // drawn facing the wall
                    Box("link|2", call, 22.95, 9.95, 23.05, 10, 1.4, new Vec2(1, 0)),           // drawn sideways, in a link
                    Box("link|3", call, 18, 13.45, 18.05, 13.55, 1.4, new Vec2(1, 0)),
                    Box("link|4", call, 22.95, 9.95, 23.05, 10, 4.9, new Vec2(0, -1))           // the storey above
                }).Zones);
            s.Checks = (run, ctx) =>
            {
                List<ZoneAssessment> zones = En1838.Assess(run.Output);
                ctx.Assert("the three pieces of this storey are judged", zones.Select(z => z.Zone.Name).OrderBy(n => n).SequenceEqual(new[] { "Call point 1", "Call point 2", "Extinguisher 1" }),
                    string.Join(", ", zones.Select(z => z.Zone.Name)));
                // By hand: E = 31.831 x h x (distance to the front's plane) / d^4 from the luminaire above (24, 9) or (19, 12) at 2.8 m
                void At(string name, double h, double off, double along, RoomOutcome outcome)
                {
                    ZoneAssessment a = zones.Single(z => z.Zone.Name == name);
                    double d2 = h * h + off * off + along * along, lux = 31.831 * h * off / (d2 * d2) * factor;
                    ctx.Assert($"'{name}': {lux:0.000} lx on its front (±0.5 %)", Math.Abs(a.Zone.Summary.Min / lux - 1) <= 0.005, $"{a.Zone.Summary.Min:0.0000} lx");
                    ctx.Assert($"'{name}': the verdict is {outcome}", a.Outcome == outcome, $"{a.Outcome} ({a.Reason})");
                }
                At("Extinguisher 1", 1.3, 0.85, 0, RoomOutcome.Pass);
                At("Call point 1", 1.4, 0.95, 1, RoomOutcome.Fail);
                At("Call point 2", 1.4, 0.95, 1.5, RoomOutcome.Fail);
            };
            return s;
        }

        /// <summary>
        /// Two corridors with two luminaires each. The first passes everything; in the second one luminaire has 60 times the
        /// flux, so its intensity towards 60° is over the glare limit for 2.8 m (table 3). The values come from the separate script.
        /// </summary>
        public static Scenario TwoLuminairesAndGlare()
        {
            CalculationZone Zone(string id, string name, double x) => new CalculationZone
            {
                Id = id, Name = name, Kind = ZoneKind.EscapeRoute, WidthM = 2, CentreLine = { new Vec2(x, 1), new Vec2(x + 8, 1) }
            };
            LuminaireSpec Light(double x, string file) => new LuminaireSpec { X = x, Y = 1, HeightM = 2.8, FacingX = 0, FacingY = 1, Mapping = Test(file) };
            return new Scenario
            {
                Spec = new ScenarioSpec
                {
                    Name = "direct_glare",
                    Description = "The plugin's own calculation: two 8 m corridors as escape routes with two test luminaires each. In the second " +
                                  "one luminaire is over the glare limit of EN 1838.",
                    RealEngine = true,
                    MaintenanceFactor = 1,
                    Walls = ScenarioSpec.RectangleWalls(0, 0, 8, 2).Concat(ScenarioSpec.RectangleWalls(10, 0, 18, 2)).ToList(),
                    Luminaires = { Light(2, "LC-TEST-A.ldt"), Light(6, "LC-TEST-A.ldt"), Light(12, "LC-TEST-A.ldt"), Light(16, "LC-TEST-A-6000.ldt") },
                    Zones = { Zone("good", "Corridor 1", 0), Zone("glare", "Corridor 2", 10) }
                },
                Checks = (run, ctx) =>
                {
                    void Zone1(string id, double min, double max, double left, double cd, RoomOutcome outcome)
                    {
                        ZoneAssessment a = En1838.Assess(run.Output).Single(z => z.Zone.ZoneId == id);
                        void Near(string name, double value, double want, double percent) =>
                            ctx.Assert($"zone '{id}': {name} is {want} (±{percent} %)", Math.Abs(value / want - 1) * 100 <= percent, $"{value:0.0000}");
                        Near("lowest value", a.Minimum.Value, min, 1);
                        Near("highest value", a.Zone.Summary.Max, max, 1);
                        Near("lowest value without the strongest luminaire", a.SecondLuminaire.Value, left, 1);
                        Near("highest intensity between 60° and 90°", a.Glare.Value, cd, 0.01);
                        ctx.Assert($"zone '{id}': two luminaires light it, limit 900 cd at 2.8 m", a.Zone.Luminaires.Count == 2 && a.Glare.Limit == 900, $"{a.Zone.Luminaires.Count}, {a.Glare.Limit}");
                        ctx.Assert($"zone '{id}': the verdict is {outcome}", a.Outcome == outcome && a.SecondLuminaire.Passed && a.Minimum.Passed && a.MaxToMin.Passed, $"{a.Outcome} ({a.Reason})");
                    }
                    Zone1("good", 1.8356, 4.5227, 0.1284, 15.9155, RoomOutcome.Pass);
                    Zone1("glare", 9.4098, 244.0436, 0.1284, 954.93, RoomOutcome.Fail);
                }
            };
        }

        /// <summary>
        /// Machines under one luminaire, judged as high-risk task areas (EN 1838, 5.3) at the height of the work. The luminaire is over the
        /// glare limit of an escape route and within the one of these areas.
        /// </summary>
        public static Scenario HighRiskTaskAreas()
        {
            const double factor = 0.9, height = 0.8;
            CalculationZone Zone(string id, string name, double from, double to, double? taskLx) => new CalculationZone
            {
                Id = id, Name = name, Kind = ZoneKind.HighRiskTaskArea, TaskHeightM = height, TaskLx = taskLx,
                Outline = { new Vec2(from, from), new Vec2(to, from), new Vec2(to, to), new Vec2(from, to) }
            };
            return new Scenario
            {
                Spec = new ScenarioSpec
                {
                    Name = "direct_high_risk",
                    Description = "The plugin's own calculation: places of dangerous work under one test luminaire of 6000 lm in a 6×6 m room, judged by EN 1838, 5.3.",
                    RealEngine = true,
                    MaintenanceFactor = factor,
                    Walls = ScenarioSpec.RectangleWalls(0, 0, 6, 6),
                    Luminaires = { new LuminaireSpec { X = 3, Y = 3, HeightM = 2.8, FacingX = 0, FacingY = 1, Mapping = Test("LC-TEST-A-6000.ldt") } },
                    Zones = { Zone("saw", "Saw", 2.5, 3.5, 500), Zone("press", "Press", 2.5, 3.5, 5000), Zone("line", "Line", 2.5, 5.9, 100), Zone("lathe", "Lathe", 2.6, 3.4, null) }
                },
                Checks = (run, ctx) =>
                {
                    // By hand: 1909.86 cd x cos(gamma), so E = 1909.86 x h^2 / d^4 at the middle of a cell dx, dy from the luminaire
                    double At(double dx, double dy) { double h = 2.8 - height, d2 = h * h + dx * dx + dy * dy; return factor * 1909.86 * h * h / (d2 * d2); }
                    void Check(string id, int points, double far, double near, double limit, bool enough, bool even, RoomOutcome outcome)
                    {
                        ZoneAssessment a = En1838.Assess(run.Output).Single(z => z.Zone.ZoneId == id);
                        void Near(string name, double value, double want) => ctx.Assert($"'{id}': {name} is {want:0.00} lx (±1 %)", Math.Abs(value / want - 1) <= 0.01, $"{value:0.000}");
                        ctx.Assert($"'{id}': {points} points at {height} m", a.Zone.Values.Length == points && Math.Abs(a.Zone.MinAt.Z - height) < 1e-9, $"{a.Zone.Values.Length}, {a.Zone.MinAt.Z}");
                        Near("lowest value", a.Zone.Summary.Min, At(far, far));
                        Near("highest value", a.Zone.Summary.Max, At(near, near));
                        ctx.Assert($"'{id}': the verdict is {outcome}", a.Outcome == outcome, $"{a.Outcome} ({a.Reason})");
                        if (outcome == RoomOutcome.NotAssessed) return;
                        ctx.Assert($"'{id}': the limit is {limit} lx", Math.Abs(a.Minimum.Limit - limit) < 1e-9 && a.Minimum.Passed == enough, $"{a.Minimum.Limit}");
                        ctx.Assert($"'{id}': max : min {(even ? "within" : "over")} 10", a.MaxToMin.Limit == 10 && a.MaxToMin.Passed == even, $"{a.MaxToMin.Value:0.00}");
                        ctx.Assert($"'{id}': 955 cd is within the 1800 cd of these areas at 2.8 m", a.Glare.Passed && a.Glare.Limit == 1800 && Math.Abs(a.Glare.Value - 954.93) < 0.1, $"{a.Glare.Value:0.0} / {a.Glare.Limit}");
                    }
                    Check("saw", 25, 0.4, 0, 50, true, true, RoomOutcome.Pass);
                    Check("press", 25, 0.4, 0, 500, false, true, RoomOutcome.Fail);
                    Check("line", 14 * 14, 2.9 - 3.4 / 28, 3.4 * 2.5 / 14 - 0.5, 15, true, false, RoomOutcome.Fail);
                    Check("lathe", 25, 0.32, 0, 0, false, false, RoomOutcome.NotAssessed);
                }
            };
        }

        /// <summary>An asymmetric luminaire: strongest to the family's right (C0), weakest to its left.</summary>
        public static Scenario Asymmetric() => new Scenario
        {
            Spec = new ScenarioSpec
            {
                Name = "direct_asymmetric",
                Description = "The plugin's own calculation: direct light of one asymmetric test luminaire (100 lm) in a 6×6 m room, " +
                              "brightest to the east (C0), then north, south and west.",
                RealEngine = true,
                Walls = ScenarioSpec.RectangleWalls(8, 0, 14, 6),
                Luminaires = { new LuminaireSpec { X = 11, Y = 3, HeightM = 2.8, FacingX = 0, FacingY = 1, Mapping = Test("LC-TEST-B.ldt") } }
            },
            Checks = (run, ctx) => Check(run, ctx, 121, 0.302, 4.215, (13, 3, 2.401), (11, 5, 2.091), (9, 3, 1.159), (11, 1, 1.470))
        };
    }
}
