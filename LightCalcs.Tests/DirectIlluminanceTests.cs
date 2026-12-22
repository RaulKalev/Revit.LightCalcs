using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Photometry;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>
    /// The direct illuminance engine against closed forms, against values worked out from the test photometry by a
    /// separate script (docs: the test model), and against DIALux evo 13.2 for a 1000 cd isotropic source.
    /// </summary>
    public class DirectIlluminanceTests : IDisposable
    {
        const double H = 2.8;
        readonly string _dir = Path.Combine(Path.GetTempPath(), "lightcalcs-" + Guid.NewGuid().ToString("N"));

        public DirectIlluminanceTests() { Directory.CreateDirectory(_dir); }
        public void Dispose() { Directory.Delete(_dir, true); }

        static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        static string TestFile(string name) => Path.Combine(AppContext.BaseDirectory, "Data", name);

        /// <summary>An IES file from an intensity function; C as in the file (C0 along the length).</summary>
        string Ies(Func<double, double, double> cd, bool turns = false, string size = "0 0 0")
        {
            double[] g = Enumerable.Range(0, 181).Select(i => (double)i).ToArray();
            double[] c = turns ? Enumerable.Range(0, 73).Select(i => i * 5.0).ToArray() : new[] { 0.0 };
            var sb = new StringBuilder("IESNA:LM-63-2002\nTILT=NONE\n");
            sb.Append($"1 -1 1 {g.Length} {c.Length} 1 2 {size}\n1 1 0\n{string.Join(" ", g)}\n{string.Join(" ", c.Select(N))}\n");
            foreach (double plane in c) sb.Append(string.Join(" ", g.Select(x => N(cd(plane, x))))).Append('\n');
            string path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".ies");
            File.WriteAllText(path, sb.ToString());
            return path;
        }

        /// <summary>A luminaire as the plugin builds it. <paramref name="turn"/>: rotation in plan; at 0 the front is +Y.</summary>
        static ComputeSource Source(string file, double x, double y, double turn = 0, double z = H, MountingType mounting = MountingType.Ceiling, int lightTurn = 0)
        {
            double front = (turn + 90) * Math.PI / 180;
            return JobInputBuilder.BuildSource(
                new LuminaireInstance { Position = new Vec3(x, y, z), FacingDirection = new Vec3(Math.Cos(front), Math.Sin(front), 0) },
                new LuminaireTypeMapping { PhotometricFilePath = file, Mounting = mounting, PhotometryTurnDeg = lightTurn }, "Test : Type");
        }

        static CalculationJobOutput Run(IEnumerable<ComputeSource> sources, IEnumerable<(double X, double Y)> points, IEnumerable<ComputeWall>? walls = null, double z = 0)
        {
            var input = new CalculationJobInput
            {
                Sources = sources.ToList(),
                Receivers = points.Select((p, i) => new ReceiverPoint(new Vec3(p.X, p.Y, z), i)).ToList(),
                Walls = (walls ?? Enumerable.Empty<ComputeWall>()).ToList(),
                Settings = new AnalysisSettings { ReceiverHeightM = z }
            };
            return JobRunner.Compute(input, CancellationToken.None, null);
        }

        static double[] Lux(CalculationJobOutput o)
        {
            Assert.True(o.Status == CalculationStatus.Completed, o.Error);
            Assert.Equal(new[] { ResultQuantity.Illuminance }, o.Quantities);
            return o.ValuesOf(ResultQuantity.Illuminance);
        }

        static ComputeWall Wall(double x1, double y1, double x2, double y2, double height = 0, WallKind kind = WallKind.Solid) =>
            new ComputeWall { Start = new Vec2(x1, y1), End = new Vec2(x2, y2), HeightM = height, Kind = kind };

        static List<ComputeWall> Walls(params (double X, double Y)[] corners) =>
            corners.Select((c, i) => Wall(c.X, c.Y, corners[(i + 1) % corners.Length].X, corners[(i + 1) % corners.Length].Y)).ToList();

        // ---- closed forms ----------------------------------------------------------------------------------------

        [Fact]
        public void PointSource_FollowsInverseSquareAndCosine()
        {
            string file = Ies((c, g) => 1000);
            foreach (double z in new[] { 0, 0.8 })
            {
                double h = H - z;
                double[] e = Lux(Run(new[] { Source(file, 0, 0) }, new[] { (0.0, 0.0), (1, 0), (3, 4), (-20, 0) }, z: z));
                double[] r = { 0, 1, 5, 20 };
                for (int i = 0; i < r.Length; i++)
                    Assert.Equal(1.0, e[i] / (1000 * h / Math.Pow(h * h + r[i] * r[i], 1.5)), 9);
            }
        }

        [Fact]
        public void Lambertian_AndSuperposition()
        {
            string file = Ies((c, g) => 100 * Math.Max(0, Math.Cos(g * Math.PI / 180)));
            var p = new[] { (0.0, 0.0), (2.0, 1.0) };
            double[] a = Lux(Run(new[] { Source(file, 0, 0) }, p)), b = Lux(Run(new[] { Source(file, 3, -1) }, p)), both =
                Lux(Run(new[] { Source(file, 0, 0), Source(file, 3, -1) }, p));
            // I0 cos^4 / h^2; the table's 1 degree steps cost less than 0.01 %
            Assert.InRange(a[1] / (100 * Math.Pow(H, 4) / Math.Pow(H * H + 5, 2) / (H * H)), 0.9999, 1.0001);
            for (int i = 0; i < p.Length; i++) Assert.Equal(a[i] + b[i], both[i], 12);
        }

        [Fact]
        public void LuminousOpening_IsCalculatedInParts()
        {
            // An isotropic line of length L along Y, seen from below: the mean of h/(h²+y²)^1.5 is 1/(h² sqrt(1+(L/2h)²))
            double[] e = Lux(Run(new[] { Source(Ies((c, g) => 1000, size: "0 2 0"), 0, 0) }, new[] { (0.0, 0.0), (1.0, 0.0), (0.0, 1.0) }));
            Assert.InRange(e[0] / (1000 / (H * H) / Math.Sqrt(1 + 1 / (H * H))), 0.9999, 1.0001);
            Assert.True(e[1] < e[2], "an IES luminaire's length runs along Y (front to back) when it is not turned");
        }

        [Fact]
        public void LightFromBelow_AndPointsAtTheLuminaire()
        {
            string file = Ies((c, g) => 1000);
            double[] e = Lux(Run(new[] { Source(file, 0, 0, z: 0.5) }, new[] { (1.0, 0.0), (0.0, 0.0) }, z: 0.5));
            Assert.Equal(new[] { 0.0, 0.0 }, e);
        }

        // ---- direction of the light ------------------------------------------------------------------------------

        /// <summary>An IES file with light only around its own plane C = <paramref name="plane"/>.</summary>
        string Beam(double plane) => Ies((c, g) => Math.Max(0, Math.Cos((c - plane) * Math.PI / 180)) * 1000, turns: true);

        [Fact]
        public void LightTurn_AndPlanRotation_TurnCounterClockwise()
        {
            string b = TestFile("LC-TEST-B.ldt");
            var around = new[] { (2.0, 0.0), (0.0, 2.0), (-2.0, 0.0), (0.0, -2.0) };
            double[] plain = Lux(Run(new[] { Source(b, 0, 0) }, around));
            double[] turned = Lux(Run(new[] { Source(b, 0, 0, lightTurn: 90) }, around));
            double[] rotated = Lux(Run(new[] { Source(b, 0, 0, turn: 90) }, around));
            for (int i = 0; i < 4; i++)
            {
                Assert.Equal(plain[i], turned[(i + 1) % 4], 9);
                Assert.Equal(plain[i], rotated[(i + 1) % 4], 9);
            }
        }

        [Fact]
        public void WallMounted_ShinesIntoTheRoom_NotThroughItsWall()
        {
            // C90 of an LDT points up on a wall; an IES is a quarter turn further, so its C180 plane points down
            // The insertion point is on the wall's line, or 3 cm behind it
            foreach (double y in new[] { 0.0, -0.03 })
            {
                ComputeSource s = Source(Ies((c, g) => 1000 * Math.Max(0, Math.Cos(g * Math.PI / 180))), 0, y, mounting: MountingType.WallMounted, z: 2.0);
                double[] e = Lux(Run(new[] { s }, new[] { (0.0, 2.0), (0.0, -2.0), (0.5, 1.0) }, new[] { Wall(-5, 0, 5, 0) }));
                double d = Math.Sqrt(4 + (2 - y) * (2 - y));
                Assert.InRange(e[0] / (1000 * (2 - y) / d * 2 / Math.Pow(d, 3)), 0.999, 1.001);
                Assert.Equal(0, e[1]);
                Assert.True(e[2] > 0);
            }
            double Below(double plane, int turn = 0) =>
                Lux(Run(new[] { Source(Beam(plane), 0, 0, mounting: MountingType.WallMounted, z: 2.0, lightTurn: turn) }, new[] { (0.0, 0.5) }))[0];
            Assert.True(Below(180) > 100 && Below(0) == 0);
            Assert.True(Below(0, 180) > 100);
        }

        [Fact]
        public void FamilyFacingDown_TakesItsRotationFromTheHand()
        {
            var i = new LuminaireInstance { FacingDirection = new Vec3(0, 0, -1), ModelHandDeg = 0 };
            Assert.Equal(90, JobInputBuilder.BuildSource(i, null, "").RotationDeg);
            i.ModelHandDeg = null;
            Assert.Null(JobInputBuilder.BuildSource(i, null, "").RotationDeg);

            i.Position = new Vec3(0, 0, H);
            ComputeSource S(string file) => JobInputBuilder.BuildSource(i, new LuminaireTypeMapping { PhotometricFilePath = file }, "Exit : 3W");
            CalculationJobOutput o = Run(new[] { S(TestFile("LC-TEST-B.ldt")) }, new[] { (0.0, 0.0) });
            Assert.Equal(CalculationStatus.Failed, o.Status);
            Assert.Contains("Exit : 3W: its rotation in plan is not known", o.Error);
            Assert.Equal(CalculationStatus.Completed, Run(new[] { S(TestFile("LC-TEST-A.ldt")) }, new[] { (0.0, 0.0) }).Status);
        }

        // ---- the test model --------------------------------------------------------------------------------------

        static readonly (double X, double Y)[] T1 = { (3, 3), (4, 3), (5, 3), (5, 5) }, T2 = { (4, 9), (8, 9), (8, 8.5), (0.5, 9) },
            T3 = { (2.5, 14), (5, 14), (5, 16), (0.5, 12.5) }, T4 = { (24, 9), (19, 9), (21.5, 9.5), (19, 12) };
        static readonly List<ComputeWall> T4Walls = Walls((18, 8), (26, 8), (26, 10), (20, 10), (20, 14), (18, 14));

        static void Near(double[] expected, double[] actual, double relative)
        {
            Assert.Equal(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++) Assert.InRange(actual[i] / expected[i], 1 - relative, 1 + relative);
        }

        /// <summary>1000 cd in every direction: what DIALux evo 13.2 shows at 16 points, direct light only, to its three digits.</summary>
        [Fact]
        public void TestModel_IsotropicSource_MatchesDialux()
        {
            string f = Ies((c, g) => 1000);
            Near(new[] { 128, 107, 68.7, 44.4 }, Lux(Run(new[] { Source(f, 3, 3) }, T1)), 0.005);
            Near(new[] { 132, 48.1, 47.4, 32.8 }, Lux(Run(new[] { Source(f, 4, 9), Source(f, 12, 9) }, T2)), 0.005);
            Near(new[] { 175, 140, 146, 72.8 }, Lux(Run(new[] { Source(f, 2.5, 14), Source(f, 7.5, 14), Source(f, 2.5, 18), Source(f, 7.5, 18) }, T3)), 0.005);
            // The third point is in the shadow of the corner for one luminaire: 82.1 lx without the walls
            Near(new[] { 128, 55.4, 51.6, 128 }, Lux(Run(new[] { Source(f, 24, 9), Source(f, 19, 12) }, T4, T4Walls)), 0.005);
            Assert.InRange(Lux(Run(new[] { Source(f, 24, 9), Source(f, 19, 12) }, T4))[2], 82.0, 82.2);
        }

        /// <summary>The reference values of the test model's table, for its computed test photometry.</summary>
        [Fact]
        public void TestModel_TestPhotometry_MatchesTheReferenceValues()
        {
            string a = TestFile("LC-TEST-A.ldt"), b = TestFile("LC-TEST-B.ldt");
            Near(new[] { 4.060, 3.193, 1.780, 0.995 }, Lux(Run(new[] { Source(a, 3, 3) }, T1)), 0.005);
            Near(new[] { 4.060, 1.111, 1.214, 4.060 }, Lux(Run(new[] { Source(a, 24, 9), Source(a, 19, 12) }, T4, T4Walls)), 0.005);
            // Asymmetric, east / north / west / south; not turned and turned 90 degrees counter-clockwise
            var around = new[] { (13.0, 3.0), (11.0, 5.0), (9.0, 3.0), (11.0, 1.0) };
            Near(new[] { 2.401, 2.091, 1.159, 1.470 }, Lux(Run(new[] { Source(b, 11, 3) }, around)), 0.005);
            Near(new[] { 1.470, 2.401, 2.091, 1.159 }, Lux(Run(new[] { Source(b, 11, 3, turn: 90) }, around)), 0.005);
        }

        // ---- walls and levels ------------------------------------------------------------------------------------

        [Fact]
        public void Walls_BlockByHeightAndKind()
        {
            string f = Ies((c, g) => 1000);
            double E(ComputeWall w) => Lux(Run(new[] { Source(f, 0, 0) }, new[] { (4.0, 0.0) }, new[] { w }))[0];
            double open = E(Wall(2, -1, 2, 1, kind: WallKind.Open));
            Assert.True(open > 0);
            // Halfway, the ray is 1.4 m above the floor
            Assert.Equal(open, E(Wall(2, -1, 2, 1, height: 1.3)), 12);
            Assert.Equal(0, E(Wall(2, -1, 2, 1, height: 1.5)));
            Assert.Equal(open, E(Wall(2, 1, 2, 3)), 12);
            foreach (WallKind k in new[] { WallKind.Solid, WallKind.Glazing, WallKind.Door, WallKind.Partition })
                Assert.Equal(0, E(Wall(2, -1, 2, 1, kind: k)));
            CalculationJobOutput glass = Run(new[] { Source(f, 0, 0) }, new[] { (4.0, 0.0) }, new[] { Wall(2, -1, 2, 1, kind: WallKind.Glazing) });
            Assert.Contains(glass.Warnings, w => w.Contains("glazing"));
        }

        [Fact]
        public void LuminairesOnAnotherLevel_AreLeftOut()
        {
            string f = Ies((c, g) => 1000);
            ComputeSource here = Source(f, 0, 0), above = Source(f, 0, 0, z: H + 3.5);
            here.LevelName = "1"; above.LevelName = "2"; above.LevelElevationM = 3.5;
            CalculationJobOutput both = Run(new[] { here, above }, new[] { (0.0, 0.0) });
            Assert.Equal(1000 / (H * H), Lux(both)[0], 9);
            Assert.Contains(both.Warnings, w => w.Contains("1 luminaire is on another level"));
            CalculationJobOutput none = Run(new[] { above }, new[] { (0.0, 0.0) });
            Assert.Equal(CalculationStatus.Failed, none.Status);
            Assert.Contains("another level", none.Error);
        }

        // ---- no photometry, no value -----------------------------------------------------------------------------

        [Fact]
        public void MissingOrBrokenPhotometry_GivesNoValues()
        {
            string broken = Path.Combine(_dir, "broken.ldt");
            File.WriteAllText(broken, "nothing");
            foreach (string path in new[] { "", Path.Combine(_dir, "gone.ies"), broken })
            {
                CalculationJobOutput o = Run(new[] { Source(path, 0, 0), Source(Ies((c, g) => 1000), 1, 0) }, new[] { (0.0, 0.0) });
                Assert.Equal(CalculationStatus.Failed, o.Status);
                Assert.Empty(o.Results);
                Assert.Contains("Test : Type", o.Error);
                Assert.NotNull(PhotometryLibrary.Load(path).Problem);
            }
        }

        [Fact]
        public void Library_ReadsAnEditedFileAgain()
        {
            string path = Ies((c, g) => 1000);
            Assert.Same(PhotometryLibrary.Load(path), PhotometryLibrary.Load(path));
            File.WriteAllText(path, File.ReadAllText(path).Replace("1000", "500"));
            Assert.Equal(500, PhotometryLibrary.Load(path).Distribution.IntensityAt(0, 0), 9);
        }

        [Fact]
        public void Cancellation_Throws()
        {
            var input = new CalculationJobInput
            {
                Sources = { Source(Ies((c, g) => 1000), 0, 0) }, Receivers = { new ReceiverPoint(new Vec3(0, 0, 0), 0) }
            };
            Assert.ThrowsAny<OperationCanceledException>(() => new DirectIlluminanceEngine().Compute(input, new CancellationToken(true), null));
        }

        [Fact]
        public void Fingerprint_FollowsLightTurnAndHand()
        {
            var area = new AnalysisArea();
            var inst = new LuminaireInstance { TypeKey = "T" };
            area.LuminaireGroups.Add(new LuminaireTypeGroup { TypeKey = "T", Instances = { inst } });
            string f = AreaFingerprint.Compute(area);
            area.LuminaireGroups[0].Mapping.PhotometryTurnDeg = 90;
            string turned = AreaFingerprint.Compute(area);
            inst.ModelHandDeg = 30;
            Assert.Equal(3, new[] { f, turned, AreaFingerprint.Compute(area) }.Distinct().Count());
        }
    }
}
