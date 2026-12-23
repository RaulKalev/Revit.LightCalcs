using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Report;
using LightCalcs.Visualization;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>The light on the surfaces for the 3D view, the camera, the picture and the report's pictures.</summary>
    public class SurfaceSceneTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "lightcalcs-" + Guid.NewGuid().ToString("N"));

        public SurfaceSceneTests() => Directory.CreateDirectory(_dir);
        public void Dispose() => Directory.Delete(_dir, true);

        /// <summary>1000 cd x cos(gamma) downwards, so pi x 1000 lm, from a point-like opening.</summary>
        string Lambert()
        {
            string path = Path.Combine(_dir, "lambert.ies");
            double[] g = Enumerable.Range(0, 91).Select(i => (double)i).ToArray();
            string cd = string.Join(" ", g.Select(x => (1000 * Math.Max(0, Math.Cos(x * Math.PI / 180))).ToString("R", CultureInfo.InvariantCulture)));
            File.WriteAllText(path, $"IESNA:LM-63-2002\nTILT=NONE\n1 -1 1 91 1 1 2 0.05 0.05 0\n1 1 0\n{string.Join(" ", g)}\n0\n{cd}\n");
            return path;
        }

        CalculationJobInput Job(CalculationMode mode, double reflectance = 0.5, string file = null)
        {
            Vec2[] c = { new Vec2(0, 0), new Vec2(6, 0), new Vec2(6, 4), new Vec2(0, 4) };
            return new CalculationJobInput
            {
                JobId = Guid.NewGuid().ToString("N"), Mode = mode, Settings = new AnalysisSettings { ReceiverHeightM = 0 },
                Normal = new NormalLighting { CeilingReflectance = reflectance, WallReflectance = reflectance, FloorReflectance = reflectance },
                Rooms = { new RoomPolygon { Vertices = c.ToList(), CeilingHeightM = 3, Name = "Room" } },
                Walls = c.Select((p, i) => JobInputBuilder.ToComputeWall(new WallSegment2D { Start = p, End = c[(i + 1) % 4], ThicknessM = 0.2 })).ToList(),
                Sources =
                {
                    JobInputBuilder.BuildSource(new LuminaireInstance { Position = new Vec3(3, 2, 2.99), FacingDirection = new Vec3(0, 1, 0) },
                        new LuminaireTypeMapping { PhotometricFilePath = file ?? Lambert() }, "Test : Lambert")
                }
            };
        }

        static SurfaceScene Build(CalculationJobInput input) => SurfaceSceneBuilder.Build(input, CancellationToken.None);

        static double Lumens(SurfaceScene s, params ScenePart[] parts) => s.Pieces.Where(p => parts.Contains(p.Part)).Sum(p => p.MeanLux * p.AreaM2);

        [Fact]
        public void DirectLight_AllOfItLandsOnTheSurfaces()
        {
            SurfaceScene s = Build(Job(CalculationMode.Emergency));
            Assert.False(s.HasReflections);
            double flux = Math.PI * 1000;
            Assert.InRange(Lumens(s, ScenePart.Floor, ScenePart.Wall), 0.98 * flux, 1.02 * flux);
            // Straight below: I / h^2
            (ScenePiece p, double u, double v) = s.Pieces.Where(x => x.Part == ScenePart.Floor).Select(x =>
            {
                Vec3 d = new Vec3(3, 2, 0) - x.At;
                return (x, Vec3.Dot(d, x.U) / x.U.LengthSquared, Vec3.Dot(d, x.V) / x.V.LengthSquared);
            }).First(x => x.x.Contains(x.Item2, x.Item3));
            Assert.InRange(p.LuxAt(u, v), 0.995 * 1000 / (2.99 * 2.99), 1.005 * 1000 / (2.99 * 2.99));
        }

        [Fact]
        public void WithReflections_WhatIsAbsorbedIsWhatTheLuminaireGives()
        {
            SurfaceScene s = Build(Job(CalculationMode.Normal));
            Assert.True(s.HasReflections);
            double absorbed = 0.5 * Lumens(s, ScenePart.Floor, ScenePart.Wall, ScenePart.Ceiling), flux = Math.PI * 1000;
            Assert.InRange(absorbed, 0.97 * flux, 1.03 * flux);
        }

        [Fact]
        public void EmergencyScene_DoesNotDependOnReflectances() =>
            Assert.Equal(Build(Job(CalculationMode.Emergency, 0.1)).Values(), Build(Job(CalculationMode.Emergency, 0.9)).Values());

        [Fact]
        public void WithoutAPhotometricFile_ItSaysWhy()
        {
            CalculationJobInput job = Job(CalculationMode.Normal);
            job.Sources[0].Mapping.PhotometricFilePath = "";
            Assert.NotEmpty(Assert.Throws<InvalidOperationException>(() => Build(job)).Message);
            job.Rooms.Clear();
            Assert.Contains("no rooms", Assert.Throws<InvalidOperationException>(() => Build(job)).Message);
        }

        [Fact]
        public void Camera_TurnsAroundTheSamePoint_AndStandsStillInside()
        {
            SceneCamera c = SceneCamera.Overview(Build(Job(CalculationMode.Emergency)), 1.5);
            Vec3 centre = c.Eye + c.Forward * c.OrbitM;
            c.Turn(70, -20);
            Assert.True(Vec3.Distance(centre, c.Eye + c.Forward * c.OrbitM) < 1e-9);
            var inside = SceneCamera.Standing(new Vec3(1, 1, 1.6), 0);
            inside.Turn(45, 300);
            Assert.Equal(1, inside.Eye.X, 9);
            Assert.True(inside.PitchDeg <= 85);
        }

        /// <summary>Where a point is in a picture 300 x 200.</summary>
        static Vec2 Seen(SceneCamera c, Vec3 p)
        {
            Vec3 d = p - c.Eye;
            double k = 100 / Math.Tan(c.FieldOfViewDeg * Math.PI / 360) / Vec3.Dot(d, c.Forward);
            return new Vec2(150 + Vec3.Dot(d, c.Right) * k, 100 - Vec3.Dot(d, c.Up) * k);
        }

        [Fact]
        public void Camera_KeepsWhatIsUnderTheMouse_AsRevitDoes()
        {
            SurfaceScene s = Build(Job(CalculationMode.Emergency));
            SceneCamera c = SceneCamera.Overview(s, 1.5);
            Vec3 point = SceneRenderer.PointAt(s, c, 300, 200, 170, 90).Value;
            Assert.True(Vec2.Distance(new Vec2(170, 90), Seen(c, point)) < 1e-6);
            double far = Vec3.Distance(c.Eye, point);
            c.Zoom(0.5, point);
            Assert.True(Vec2.Distance(new Vec2(170, 90), Seen(c, point)) < 1e-6);
            Assert.Equal(far / 2, Vec3.Distance(c.Eye, point), 6);
            c.Turn(70, 30, point);
            Assert.True(Vec2.Distance(new Vec2(170, 90), Seen(c, point)) < 1e-6);
            c.Pan(-0.1, 0.05, Vec3.Dot(point - c.Eye, c.Forward));                   // the hand goes 20 pixels right and 10 down
            Assert.True(Vec2.Distance(new Vec2(190, 100), Seen(c, point)) < 1e-6);
            c.Turn(0, 300);
            Assert.Equal(89, c.PitchDeg);                                            // from below too, never over the top
        }

        [Fact]
        public void StandingInANarrowPlace_LooksAlongTheRoom()
        {
            SceneCamera c = SceneCamera.StandingOn(Build(Job(CalculationMode.Emergency)), 0, new Vec3(0.5, 2, 0));
            Assert.InRange(Math.Abs(c.YawDeg), 0, 25);         // towards x = 6, not the wall behind or beside
            Assert.Equal(SceneCamera.StandingEyeM, c.Eye.Z, 9);
        }

        [Fact]
        public void Pick_FromAbove_FindsTheFloorInTheMiddleOfThePicture()
        {
            SurfaceScene s = Build(Job(CalculationMode.Emergency));
            var camera = new SceneCamera { Eye = new Vec3(1, 1, 2.5), PitchDeg = -85, FieldOfViewDeg = 60 };
            SceneHit hit = SceneRenderer.Pick(s, camera, 300, 200, 150, 100);
            Assert.Equal(ScenePart.Floor, hit.Piece.Part);
            Assert.InRange(hit.Point.X, 1.1, 1.4);
            Assert.True(hit.Lux > 0);
        }

        [Fact]
        public void Report_ShowsTheRoomsIn3D_UnlessUnticked_AndNeverForTestData()
        {
            CalculationJobInput input = Job(CalculationMode.Normal);
            input.Receivers = new List<ReceiverPoint> { new ReceiverPoint(new Vec3(1, 1, 0), 0) { RoomIndex = 0 }, new ReceiverPoint(new Vec3(3, 2, 0), 1) { RoomIndex = 0 } };
            CalculationJobOutput output = JobRunner.Compute(input, CancellationToken.None, null);
            List<SceneBlock> Scenes(bool ticked, CalculationJobOutput o) => ReportBuilder.Build(new ReportRequest
            {
                Project = new ProjectInfo(), Options = new ReportOptions { IncludeScenes = ticked },
                Areas = { new ReportAreaData { AreaId = "1", AreaName = "Area", LevelName = "Ground", Input = input, Output = o } }
            }).Document.Blocks.OfType<SceneBlock>().ToList();

            Assert.Equal(new[] { SceneShading.Light, SceneShading.FalseColours }, Scenes(true, output).Select(b => b.Style.Shading).ToArray());
            Assert.Empty(Scenes(false, output));
            var points = input.Receivers.Select((r, i) => TestResults.Point(r.Position, 10 + i, index: i, room: 0)).ToList();
            Assert.Empty(Scenes(true, TestResults.Output(points, input.Rooms)));
        }
    }
}
