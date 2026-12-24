using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using LightCalcs.Compute;
using LightCalcs.Domain;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>
    /// Reflected light and UGR against closed forms, the balance of the light, and a path tracing script that shares no code
    /// with the plugin (scripts/room_reference.py).
    /// </summary>
    public class RoomLightingTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "lightcalcs-" + Guid.NewGuid().ToString("N"));

        readonly Xunit.Abstractions.ITestOutputHelper _output;

        public RoomLightingTests(Xunit.Abstractions.ITestOutputHelper output) { _output = output; Directory.CreateDirectory(_dir); }
        public void Dispose() { Directory.Delete(_dir, true); }

        /// <summary>A luminaire that sends 1000 cd x cos(gamma) downwards, so pi x 1000 lm. The size is width, length, height in metres.</summary>
        string Lambert(string size = "0.6 0.6 0")
        {
            double[] g = Enumerable.Range(0, 91).Select(i => (double)i).ToArray();
            string cd = string.Join(" ", g.Select(x => (1000 * Math.Max(0, Math.Cos(x * Math.PI / 180))).ToString("R", CultureInfo.InvariantCulture)));
            string path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".ies");
            File.WriteAllText(path, new StringBuilder("IESNA:LM-63-2002\nTILT=NONE\n")
                .Append($"1 -1 1 91 1 1 2 {size}\n1 1 0\n{string.Join(" ", g)}\n0\n{cd}\n").ToString());
            return path;
        }

        static readonly Vec2[] Rectangle = { new Vec2(0, 0), new Vec2(6, 0), new Vec2(6, 4), new Vec2(0, 4) };
        static readonly Vec2[] LShape = { new Vec2(0, 0), new Vec2(8, 0), new Vec2(8, 3), new Vec2(3, 3), new Vec2(3, 7), new Vec2(0, 7) };

        static RoomPolygon Room(double height, params Vec2[] corners) =>
            new RoomPolygon { Vertices = corners.ToList(), CeilingHeightM = height, Name = "Room" };

        static List<ComputeWall> Walls(params Vec2[] c) => c.Select((p, i) =>
            JobInputBuilder.ToComputeWall(new WallSegment2D { Start = p, End = c[(i + 1) % c.Length], ThicknessM = 0.2 })).ToList();

        static ComputeSource Source(string file, double x, double y, double z) => JobInputBuilder.BuildSource(
            new LuminaireInstance { Position = new Vec3(x, y, z), FacingDirection = new Vec3(0, 1, 0) },
            new LuminaireTypeMapping { PhotometricFilePath = file }, "Test : Lambert");

        static CalculationJobInput Job(RoomPolygon room, List<ComputeWall> walls, IEnumerable<ComputeSource> sources, double z, params (double X, double Y)[] points) => new CalculationJobInput
        {
            Mode = CalculationMode.Normal, Normal = new NormalLighting(), Rooms = { room }, Walls = walls, Sources = sources.ToList(),
            Settings = new AnalysisSettings { ReceiverHeightM = z },
            Receivers = points.Select((p, i) => new ReceiverPoint(new Vec3(p.X, p.Y, z), i) { RoomIndex = 0 }).ToList()
        };

        static CalculationJobOutput Run(CalculationJobInput input)
        {
            CalculationJobOutput o = JobRunner.Compute(input, CancellationToken.None, null);
            Assert.True(o.Status == CalculationStatus.Completed, o.Error);
            Assert.Equal(RoomLightingEngine.EngineId, o.Engine);
            return o;
        }

        static RoomRadiosity Radiosity(NormalLighting r, double height, Vec2[] corners, double patch = 0.5)
        {
            var rooms = new List<RoomPolygon> { Room(height, corners) };
            return new RoomRadiosity(rooms, RoomRadiosity.AtCorners(Walls(corners), rooms), r, i => height, patch);
        }

        static NormalLighting Grey(double r) => new NormalLighting { CeilingReflectance = r, WallReflectance = r, FloorReflectance = r };

        // ---- closed forms ----------------------------------------------------------------------------------------

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void EvenlyLitRoom_ReachesOneOverOneMinusReflectance(bool lShape)
        {
            // Every surface of a closed room gets 1 lx directly: then each gets 1 / (1 - r), whatever the room's shape
            RoomRadiosity r = Radiosity(Grey(0.5), 3, lShape ? LShape : Rectangle);
            Assert.Equal(0, r.OpenEdgeM, 6);
            RoomRadiosity.Group g = Assert.Single(r.Groups);
            Assert.Equal(!lShape, g.Screens.Count == 0);
            foreach (RoomRadiosity.Patch p in g.Patches) p.Direct = 1;
            r.Solve(CancellationToken.None, null);
            // Hidden parts of patches at the inner corner are counted in quarters
            double tolerance = lShape ? 0.03 : 0.0005;
            Assert.All(g.Patches, p => Assert.InRange(p.Total, 2 - 2 * tolerance, 2 + 2 * tolerance));
            foreach (Vec3 n in new[] { new Vec3(0, 0, 1), new Vec3(1, 0, 0), new Vec3(0, -1, 0) })
                Assert.InRange(r.Gather(0, new Vec3(1.3, 1.1, 0.8), n)[0], 1 - tolerance, 1 + tolerance);
        }

        [Fact]
        public void PatchShare_MatchesTheParallelRectangleFormula()
        {
            // Point facing a corner of an a x b rectangle at distance c (configuration factor from the literature)
            double a = 2, b = 3, c = 1.5, x = a / c, y = b / c;
            double want = 1 / (2 * Math.PI) * (x / Math.Sqrt(1 + x * x) * Math.Atan(y / Math.Sqrt(1 + x * x)) + y / Math.Sqrt(1 + y * y) * Math.Atan(x / Math.Sqrt(1 + y * y)));
            var p = new RoomRadiosity.Patch
            {
                Rings = new[] { new[] { new Vec3(0, 0, c), new Vec3(a, 0, c), new Vec3(a, b, c), new Vec3(0, b, c) } }, Signs = new[] { 1.0 }, Normal = new Vec3(0, 0, -1)
            };
            Assert.Equal(want, RoomRadiosity.Share(Vec3.Zero, Vec3.UnitZ, p), 9);
            Assert.Equal(0, RoomRadiosity.Share(new Vec3(0, 0, 2 * c), -Vec3.UnitZ, p), 9);      // seen from behind
            // At a right angle to the rectangle, with its near edge on the horizon
            double perpendicular = 1 / (2 * Math.PI) * (Math.Atan(b / c) - c / Math.Sqrt(a * a + c * c) * Math.Atan(b / Math.Sqrt(a * a + c * c)));
            Assert.Equal(perpendicular, RoomRadiosity.Share(Vec3.Zero, new Vec3(1, 0, 0), p), 9);
        }

        [Fact]
        public void NoReflection_GivesTheDirectLight_AndEmergencyIgnoresReflectance()
        {
            var points = new[] { (1.0, 1.0), (3.0, 2.0), (5.5, 3.5) };
            CalculationJobInput input = Job(Room(3, Rectangle), Walls(Rectangle), new[] { Source(Lambert(), 2, 2, 3) }, 0.8, points);
            input.MaintenanceFactor = 0.8;
            double[] normal = Run(input).ValuesOf(ResultQuantity.Illuminance);
            input.Normal = Grey(0);
            double[] black = Run(input).ValuesOf(ResultQuantity.Illuminance);
            input.Mode = CalculationMode.Emergency;
            input.Normal = Grey(0.9);
            CalculationJobOutput direct = JobRunner.Compute(input, CancellationToken.None, null);
            Assert.Equal(DirectIlluminanceEngine.EngineId, direct.Engine);
            Assert.Equal(new[] { ResultQuantity.Illuminance }, direct.Quantities);
            Assert.Equal(direct.ValuesOf(ResultQuantity.Illuminance), black);
            for (int i = 0; i < points.Length; i++) Assert.True(normal[i] > 1.1 * black[i]);
        }

        // ---- the balance of the light ------------------------------------------------------------------------------

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheSurfacesTakeUpAllTheLight(bool lShape)
        {
            Vec2[] shape = lShape ? LShape : Rectangle;
            CalculationJobInput input = Job(Room(3, shape), Walls(shape), new[] { Source(Lambert(), 1.5, 2, 2.6) }, 0, (1, 1));
            var o = new RoomLightingEngine().Balance(input, out double direct, out double absorbed);
            Assert.Equal(CalculationStatus.Completed, o.Status);
            double flux = Math.PI * 1000;
            Assert.InRange(direct / flux, 0.99, 1.01);
            Assert.InRange(absorbed / flux, 0.98, 1.02);
        }

        // ---- against scripts/room_reference.py -----------------------------------------------------------------------

        static readonly Vec2 ScreenA = new Vec2(3, 0), ScreenB = new Vec2(3, 4);

        /// <summary>Total and reflected illuminance (lx) and UGR; the script's random error is below 0.3 %, or 0.02 lx.</summary>
        [Theory]
        [InlineData("rectangle", 0.5, 0.5, 129.13, 45.81, 17.51)]
        [InlineData("rectangle", 1.5, 2, 270.84, 43.75, 17.92)]
        [InlineData("rectangle", 3, 2, 233.46, 41.11, 15.13)]
        [InlineData("rectangle", 5.5, 3.5, 129.12, 45.83, 17.51)]
        [InlineData("suspended", 0.5, 0.5, 158.34, 42.06, 17.89)]
        [InlineData("suspended", 3, 2, 91.97, 20.94, 19.87)]
        [InlineData("suspended", 5.5, 3.5, 19.13, 11.75, 19.50)]
        [InlineData("lshape", 1.5, 1.5, 13.99, 7.14, 21.39)]
        [InlineData("lshape", 6, 1.5, 277.79, 35.06, 10)]
        [InlineData("lshape", 1.5, 6.5, 1.16, 1.16, 10)]
        [InlineData("lshape", 2.5, 3.5, 3.81, 3.81, 10)]
        [InlineData("screen", 1.5, 2, 236.09, 34.48, 10)]
        [InlineData("screen", 3.5, 2, 8.30, 8.30, 10)]
        [InlineData("screen", 5.5, 3.5, 17.54, 8.40, 23.17)]
        public void MatchesThePathTracer(string scene, double x, double y, double total, double reflected, double ugr)
        {
            CalculationJobInput input = Scene(scene, x, y);
            CalculationJobOutput o = Run(input);
            Assert.Equal(new[] { ResultQuantity.Illuminance, ResultQuantity.Ugr }, o.Quantities);
            double e = o.Results[0].Values[0], direct = Direct(input);
            _output.WriteLine($"{scene} ({x}, {y}): {e:0.000} lx ({(e / total - 1) * 100:+0.00;-0.00} %), reflected {(( e - direct) / reflected - 1) * 100:+0.00;-0.00} %, UGR {o.Results[0].Values[1]:0.00} ({o.Results[0].Values[1] - ugr:+0.00;-0.00}); {string.Join("; ", o.Warnings)}");
            Assert.InRange(e / total, 0.99, 1.01);
            Assert.InRange((e - direct) / reflected, 0.98, 1.02);
            Assert.InRange(o.Results[0].Values[1], ugr - 0.1, ugr + 0.1);
        }

        static TaskArea Desk(string name, double x1, double y1, double x2, double y2, double? height = null) =>
            new TaskArea { Name = name, Outline = { new Vec2(x1, y1), new Vec2(x2, y1), new Vec2(x2, y2), new Vec2(x1, y2) }, HeightM = height };

        /// <summary>Averages on the walls and the ceiling and the cylindrical illuminance at a point (lx), by "room_reference.py areas"; its random error is below 0.3 %.</summary>
        [Theory]
        [InlineData("rectangle", 1.5, 2, 103.51, 44.34, 70.27)]
        [InlineData("rectangle", 3, 2, 103.51, 44.34, 102.06)]
        [InlineData("suspended", 3, 2, 48.34, 20.05, 53.97)]
        [InlineData("suspended", 5.5, 3.5, 48.34, 20.05, 15.21)]
        [InlineData("lshape", 6, 1.5, 37.06, 15.11, 53.06)]
        [InlineData("lshape", 1.5, 6.5, 37.06, 15.11, 1.30)]
        public void WallsCeilingAndCylindrical_MatchThePathTracer(string scene, double x, double y, double walls, double ceiling, double cylindrical)
        {
            RoomLight l = Assert.Single(Run(Scene(scene, x, y)).RoomLights);
            _output.WriteLine($"{scene} ({x}, {y}): walls {l.Walls.AverageLx:0.00} ({(l.Walls.AverageLx / walls - 1) * 100:+0.00;-0.00} %), ceiling {l.Ceiling.AverageLx:0.00} ({(l.Ceiling.AverageLx / ceiling - 1) * 100:+0.00;-0.00} %), " +
                              $"cylindrical {l.Cylindrical.AverageLx:0.00} ({(l.Cylindrical.AverageLx / cylindrical - 1) * 100:+0.00;-0.00} %)");
            Assert.InRange(l.Walls.AverageLx / walls, 0.985, 1.015);
            Assert.InRange(l.Ceiling.AverageLx / ceiling, 0.98, 1.02);
            Assert.InRange(l.Cylindrical.AverageLx / cylindrical, 0.98, 1.02);
            Assert.InRange(l.Walls.LowestLx, 0, l.Walls.AverageLx);
        }

        [Fact]
        public void TaskArea_MatchesThePathTracer_AndTheGridAtTheSamePlaces()
        {
            CalculationJobInput input = Scene("rectangle", 3, 2);
            input.MaintenanceFactor = 0.8;
            input.Normal.TaskAreas.Add(Desk("Desk", 2.2, 1.3, 3.8, 2.1, 0.75));
            CalculationJobOutput o = Run(input);
            TaskAreaResult r = Assert.Single(o.TaskAreas);
            _output.WriteLine($"task {r.Task.AverageLx / 0.8:0.00} lx ({r.PointCount} points), around {r.Surrounding.AverageLx / 0.8:0.00} lx ({r.SurroundingPointCount} points)");
            Assert.Equal((0, 0.75), (r.RoomIndex, r.HeightM));
            Assert.InRange(r.Task.AverageLx / (0.8 * 230.84), 0.99, 1.01);
            Assert.InRange(r.Surrounding.AverageLx / (0.8 * 227.10), 0.99, 1.01);
            Assert.InRange(r.Background.AverageLx / (0.8 * 141.84), 0.99, 1.01);

            // The background area is on the floor, whatever the height of the desk
            List<Vec2> floor = TaskAreaGeometry.FloorPoints(input.Rooms[0]);
            List<Vec2> back = TaskAreaGeometry.Background(input.Normal.TaskAreas[0], input.Normal.TaskAreas, floor).Select(i => floor[i]).ToList();
            CalculationJobInput onFloor = Job(input.Rooms[0], input.Walls, input.Sources, 0, back.Select(p => (p.X, p.Y)).ToArray());
            onFloor.MaintenanceFactor = 0.8;
            Assert.Equal(back.Count, r.BackgroundPointCount);
            Assert.Equal(Run(onFloor).ValuesOf(ResultQuantity.Illuminance).Average(), r.Background.AverageLx, 6);

            // The same points as an ordinary grid get the same values
            List<Vec2> at = TaskAreaGeometry.Points(input.Normal.TaskAreas[0], input.Normal.TaskAreas, input.Rooms).Task;
            CalculationJobInput grid = Job(input.Rooms[0], input.Walls, input.Sources, 0.75, at.Select(p => (p.X, p.Y)).ToArray());
            grid.MaintenanceFactor = 0.8;
            double[] lux = Run(grid).ValuesOf(ResultQuantity.Illuminance);
            Assert.Equal(lux.Average(), r.Task.AverageLx, 6);
            Assert.Equal(lux.Min(), r.Task.LowestLx, 6);
            Assert.Equal(1.38, r.LowestAt.Y, 6);          // farthest from the luminaires; the room is symmetric, so x can be either of two

            input.Mode = CalculationMode.Emergency;
            CalculationJobOutput emergency = JobRunner.Compute(input, CancellationToken.None, null);
            Assert.Empty(emergency.TaskAreas);
            Assert.Empty(emergency.RoomLights);
        }

        [Fact]
        public void Cylindrical_OfABlackRoomIsTheIntensityTowardsThePoint()
        {
            // I sin(gamma) / (pi d²) with I = 1000 cos(gamma), 1.5 m beside a small luminaire 1.8 m higher
            CalculationJobInput input = Job(Room(3, Rectangle), Walls(Rectangle), new[] { Source(Lambert("0.01 0.01 0"), 2, 2, 3) }, 0.8, (3.5, 2));
            input.Normal = Grey(0);
            double d = Math.Sqrt(1.5 * 1.5 + 1.8 * 1.8);
            Assert.Equal(1000 * (1.8 / d) * (1.5 / d) / (Math.PI * d * d), Run(input).RoomLights[0].Cylindrical.AverageLx, 2);
        }

        CalculationJobInput Scene(string scene, params double[] at)
        {
            string f = Lambert();
            var points = (at[0], at[1]);
            switch (scene)
            {
                case "rectangle": return Job(Room(3, Rectangle), Walls(Rectangle), new[] { Source(f, 1.5, 2, 3), Source(f, 4.5, 2, 3) }, 0.8, points);
                case "suspended": return Job(Room(3, Rectangle), Walls(Rectangle), new[] { Source(f, 1.5, 1, 2.4) }, 0, points);
                case "lshape": return Job(Room(2.8, LShape), Walls(LShape), new[] { Source(f, 6, 1.5, 2.8) }, 0.8, points);
                default:
                    var walls = Walls(Rectangle);
                    walls.Add(new ComputeWall { Start = ScreenA, End = ScreenB, HeightM = 1.8 });
                    return Job(Room(3, Rectangle), walls, new[] { Source(f, 1.5, 2, 3) }, 0.8, points);
            }
        }

        /// <summary>The walls table's height 0 ("Full height") is a wall up to the ceiling: shadow, reflections and glare are those of the typed ceiling height.</summary>
        [Theory]
        [InlineData(CalculationMode.Normal)]
        [InlineData(CalculationMode.Emergency)]
        public void WallHeightZero_IsAWallUpToTheCeiling(CalculationMode mode)
        {
            double[] With(double height)
            {
                CalculationJobInput input = Scene("lshape", 1.5, 6);   // round the corner, out of the luminaire's sight
                input.Receivers.Add(new ReceiverPoint(new Vec3(6, 2, 0.8), 1) { RoomIndex = 0 });
                input.Mode = mode;
                foreach (ComputeWall w in input.Walls) w.HeightM = height;
                CalculationJobOutput o = JobRunner.Compute(input, CancellationToken.None, null);
                Assert.True(o.Status == CalculationStatus.Completed, o.Error);
                return o.Results.SelectMany(r => r.Values).ToArray();
            }
            double[] full = With(0), typed = With(2.8), low = With(1);
            Assert.Equal(typed.Length, full.Length);
            for (int i = 0; i < full.Length; i++) Assert.Equal(typed[i], full[i], 6);
            Assert.True(low[0] > full[0], "a low wall lets light over it");
            Assert.Equal(mode == CalculationMode.Emergency, full[0] == 0);
        }

        /// <summary>As DIALux evo 13.2: a small luminaire is rated by its luminance, not by CIE 147's rule for areas under 0.005 m².</summary>
        [Fact]
        public void Glare_OfASmallLuminaireFollowsItsLuminance()
        {
            Vec3 toLuminaire = new Vec3(3, 1, 1.6), view = new Vec3(1, 0, 0);
            double p = GlareRating.PositionIndex(toLuminaire, view);
            Assert.Equal(50.0 * 50 / (0.002 * toLuminaire.LengthSquared * p * p), GlareRating.Source(50, 0.002, toLuminaire, view), 6);
            Assert.True(GlareRating.Source(50, 0, toLuminaire, view) < double.PositiveInfinity);
        }

        static double Direct(CalculationJobInput input)
        {
            CalculationMode mode = input.Mode;
            input.Mode = CalculationMode.Emergency;
            double e = JobRunner.Compute(input, CancellationToken.None, null).Results[0].Values[0];
            input.Mode = mode;
            return e;
        }
    }
}
