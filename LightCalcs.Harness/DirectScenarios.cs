using System;
using System.IO;
using System.Linq;
using LightCalcs.Domain;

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
