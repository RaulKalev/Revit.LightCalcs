using System;
using System.IO;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Report;

namespace LightCalcs.Harness
{
    /// <summary>
    /// An outdoor area (EN 12464-2) by the plugin's own engine, with LC-TEST-C (1000 cd x cos(gamma), no real luminaire). The expected values
    /// come from scripts/exterior_reference.py, which shares no code with the plugin.
    /// </summary>
    public static class ExteriorScenarios
    {
        static LuminaireTypeMapping Type(string key, double tilt, double? above, MountingType mounting) => new LuminaireTypeMapping
        {
            TypeKey = "Test : " + key, Mounting = mounting, TiltDeg = tilt, LightAboveM = above,
            PhotometricFilePath = Path.Combine(AppContext.BaseDirectory, "Data", "LC-TEST-C.ies")
        };

        /// <summary>A lamp post inserted at its foot; its light is 6 m up and turned 20° towards the front.</summary>
        static LuminaireSpec Post(double x, double y, double front) =>
            new LuminaireSpec { X = x, Y = y, HeightM = 0, FacingX = 0, FacingY = front, Mapping = Type("Post", 20, 6, MountingType.Ceiling) };

        /// <summary>A car park around a building, with posts, a luminaire on the facade and a charging place.</summary>
        public static Scenario CarPark()
        {
            var spec = new ScenarioSpec
            {
                Name = "exterior_car_park",
                Description = "The plugin's own calculation: a 40×30 m car park with a building 4 m high in it, eight test luminaires on posts 6 m high and one on an arm on the facade, " +
                              "maintenance factor 0.8. The kind of use and the environmental zone are made up for the test.",
                RealEngine = true,
                Mode = CalculationMode.Exterior,
                Exterior = new ExteriorLighting
                {
                    Zone = EnvironmentalZone.E3,
                    TaskAreas = { new TaskArea { Name = "Charging place", RequiredAverageLx = 10, RequiredUniformity = 0.25, Outline = ScenarioSpec.Rectangle(5, 6, 10, 11) } }
                },
                MaintenanceFactor = 0.8,
                GridSpacingM = 2,
                Boundary = ScenarioSpec.Rectangle(0, 0, 40, 30),
                Walls = ScenarioSpec.RectangleWalls(15, 12, 25, 18),
                Luminaires =
                {
                    Post(8, 8.7, -1), Post(8, 9.3, 1), Post(32, 8.7, -1), Post(32, 9.3, 1), Post(8, 20.7, -1), Post(8, 21.3, 1), Post(32, 20.7, -1), Post(32, 21.3, 1),
                    new LuminaireSpec { X = 20, Y = 18.4, HeightM = 3.5, FacingX = 0, FacingY = 1, Mapping = Type("Facade", 45, null, MountingType.WallMounted) }
                }
            };
            foreach (WallSpec w in spec.Walls) w.HeightM = 4;
            ExteriorProfiles.ByKey("8.2").ApplyTo(spec.Exterior);
            return new Scenario
            {
                Spec = spec,
                Checks = (run, ctx) =>
                {
                    CalculationJobOutput o = run.Output;
                    ctx.Assert("the run completed with illuminance and RG", o.Status == CalculationStatus.Completed && o.Engine == ExteriorLightingEngine.EngineId &&
                        o.Quantities.SequenceEqual(new[] { ResultQuantity.Illuminance, ResultQuantity.OutdoorGlare }), o.Error ?? string.Join("; ", o.Warnings));
                    ctx.Assert("no points in the building", run.Input.Rooms.Count == 1 && !o.Results.Any(r => r.Position.X > 15 && r.Position.X < 25 && r.Position.Y > 12 && r.Position.Y < 18),
                        $"{o.Results.Count} points");
                    foreach (var (x, y, lux, rg) in Expected)
                    {
                        ReceiverResult r = run.Nearest(x, y);
                        bool there = Math.Abs(r.Position.X - x) < 1e-6 && Math.Abs(r.Position.Y - y) < 1e-6;
                        double e = there ? r.Values[0] : double.NaN, g = there ? r.Values[1] : double.NaN;
                        ctx.Assert($"({x}, {y}) is {lux:0.00} lx (±1 %)", Math.Abs(e / lux - 1) <= 0.01, $"{e:0.000} lx");
                        ctx.Assert($"({x}, {y}): RG is {rg:0.0} (±0.3)", Math.Abs(g - rg) <= 0.3, $"{g:0.00}");
                    }
                    // A cosine lobe tilted by t sends (1 - cos t) / 2 of its light above the horizontal; all lobes are the same
                    double Up(double deg) => (1 - Math.Cos(deg * Math.PI / 180)) / 2;
                    ctx.Assert("the light upwards is that of tilted cosine lobes (±0.1 %)", Math.Abs(o.UpwardShare.Value - (8 * Up(20) + Up(45)) / 9) < 0.001, $"{o.UpwardShare:P2}");
                    RoomAssessment a = RoomStatisticsCalculator.Compute(run.Input, o).Select(r => En12464Part2.Assess(r, o, run.Input.Exterior, false, new ReportText(ReportLanguage.English))).Single();
                    ctx.Assert("the area is judged on RG, the light upwards, the charging place and its surroundings", a.Results.Count == 4 && a.Outcome != RoomOutcome.NotAssessed,
                        string.Join(", ", a.Results.Select(r => r.Name + " " + r.Value + (r.Passed ? "" : " ✗"))));
                    FieldSummary s = o.SummaryOf(ResultQuantity.Illuminance);
                    ctx.Assert($"the average is {Average:0.00} lx (±1 %)", Math.Abs(s.Avg / Average - 1) < 0.01, $"{s.Avg:0.000} lx");
                }
            };
        }

        const double Average = 14.523;
        static readonly (double X, double Y, double Lux, double Rg)[] Expected =
        {
            (4.5, 4.5, 12.237, 36.94), (8.5, 8.5, 41.315, 33.49), (18.5, 6.5, 3.786, 31.71), (18.5, 20.5, 34.460, 49.91), (30.5, 14.5, 20.307, 34.28), (38.5, 28.5, 3.511, 38.05)
        };
    }
}
