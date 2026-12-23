#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Photometry;
using LightCalcs.Rendering;
using LightCalcs.Visualization;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>The model's furniture, doors and windows in the 3D view, and the triangles the graphics card gets.</summary>
    public class SceneFurnitureTests
    {
        static SurfaceScene Room(int elementId = 7)
        {
            Vec2[] c = { new Vec2(0, 0), new Vec2(6, 0), new Vec2(6, 4), new Vec2(0, 4) };
            return SurfaceSceneBuilder.Build(new CalculationJobInput
            {
                JobId = "", Mode = CalculationMode.Normal, Normal = new NormalLighting(), Settings = new AnalysisSettings(),
                Rooms = { new RoomPolygon { Vertices = c.ToList(), CeilingHeightM = 3, Name = "Room" } },
                Walls = c.Select((p, i) => JobInputBuilder.ToComputeWall(new WallSegment2D { Start = p, End = c[(i + 1) % 4], ThicknessM = 0.2 })).ToList(),
                Sources =
                {
                    JobInputBuilder.BuildSource(new LuminaireInstance { ElementId = elementId, Position = new Vec3(3, 2, 2.99), FacingDirection = new Vec3(0, 1, 0) },
                        new LuminaireTypeMapping { PhotometricFilePath = Path.Combine(AppContext.BaseDirectory, "Data", "LC-TEST-A.ldt") }, "Test : A")
                }
            }, CancellationToken.None);
        }

        static PhotoMesh Box(Vec3 lo, Vec3 hi, PhotoRole role = PhotoRole.Object, int opening = 0)
        {
            var m = new PhotoMesh { Material = "oak", Role = role, Opening = opening };
            Vec3 c = (lo + hi) * 0.5, x = new Vec3((hi.X - lo.X) / 2, 0, 0), y = new Vec3(0, (hi.Y - lo.Y) / 2, 0), z = new Vec3(0, 0, (hi.Z - lo.Z) / 2);
            foreach (var (n, p, q) in new[] { (x, y, z), (-x, z, y), (y, z, x), (-y, x, z), (z, x, y), (-z, y, x) })
            {
                int i = m.Points.Count;
                m.Points.AddRange(new[] { c + n - p - q, c + n + p - q, c + n + p + q, c + n - p + q });
                m.Triangles.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3 });
            }
            return m;
        }

        static PhotoModel Model(params PhotoMesh[] meshes)
        {
            var m = new PhotoModel();
            m.Materials["oak"] = new PhotoMaterial { Color = new[] { 200, 150, 100 } };
            m.Meshes.AddRange(meshes);
            return m;
        }

        static double Area(IEnumerable<SceneObject> objects) => objects.Sum(o => Enumerable.Range(0, o.Triangles.Length / 3).Sum(t =>
        {
            Vec3 P(int k) { int i = o.Triangles[t * 3 + k] * 3; return new Vec3(o.Points[i], o.Points[i + 1], o.Points[i + 2]); }
            return Vec3.Cross(P(1) - P(0), P(2) - P(0)).Length / 2;
        }));

        [Fact]
        public void OnlyWhatIsInTheRoom_IsShown_AndNoValueChanges()
        {
            SurfaceScene bare = Room();
            double[] before = bare.Values();
            SurfaceScene s = SceneFurnisher.Furnish(bare, Model(
                Box(new Vec3(1, 1, 0), new Vec3(2, 2, 1)),                                     // a cupboard
                Box(new Vec3(8, 1, 0), new Vec3(9, 2, 1)),                                     // next door
                Box(new Vec3(1, 1, 3.2), new Vec3(5, 2, 3.5)),                                 // a duct above the ceiling
                Box(new Vec3(-1, -1, -0.2), new Vec3(7, 5, 0), PhotoRole.Slab), Box(new Vec3(-0.2, 0, 0), new Vec3(0, 4, 3), PhotoRole.Wall)));
            Assert.Equal(6, Area(s.Objects), 3);
            Assert.Equal(before, s.Values());
            Assert.Empty(bare.Objects);
        }

        [Fact]
        public void LightOnFurniture_IsTheLightThere()
        {
            SurfaceScene s = SceneFurnisher.Furnish(Room(), Model(Box(new Vec3(2.8, 1.8, 0.7), new Vec3(3.2, 2.2, 0.8))));
            SceneObject o = Assert.Single(s.Objects);
            // The top, below the luminaire: between the light calculated at the floor and at the height of the table's top
            double top = Enumerable.Range(0, o.Light.Length).Where(i => o.Points[i * 3 + 2] > 0.79).Max(i => o.Light[i]), exact = s.LightAt(0, new Vec3(3, 2, 0.8), new[] { Vec3.UnitZ })[0];
            Assert.InRange(top, 0.8 * exact, 1.1 * exact);
            Assert.True(o.Light.Min() < 0.5 * top);
        }

        [Fact]
        public void ADoor_OpensTheWallsOnBothSides_AndIsHiddenWithThem()
        {
            SurfaceScene bare = Room();
            // In the wall y < 0, whose face is y = 0; the handle stands into the room
            SurfaceScene s = SceneFurnisher.Furnish(bare, Model(Box(new Vec3(2, -0.15, 0), new Vec3(3, -0.05, 2), PhotoRole.Opening, 1), Box(new Vec3(2.1, -0.05, 1), new Vec3(2.2, 0.06, 1.1), PhotoRole.Opening, 1)));
            SceneHit At(SurfaceScene scene, double x, double z) => SceneRenderer.Pick(scene, new SceneCamera { Eye = new Vec3(x, 2, z), YawDeg = -90, FieldOfViewDeg = 40 }, 100, 100, 50, 50);
            Assert.Equal(ScenePart.Wall, At(bare, 2.5, 1).Piece.Part);
            Assert.Null(At(s, 2.5, 1));                                                       // through the wall; the door itself is no surface
            Assert.Equal(ScenePart.Wall, At(s, 3.1, 1).Piece.Part);
            Assert.Equal(ScenePart.Wall, At(s, 2.5, 2.1).Piece.Part);
            double wall = SceneGeometryArea(s, ScenePart.Wall), whole = SceneGeometryArea(bare, ScenePart.Wall);
            Assert.Equal(whole - 2, wall, 3);
            Assert.All(s.Objects, o => Assert.True(o.IsSeenFrom(new Vec3(3, 2, 1)) && !o.IsSeenFrom(new Vec3(3, -5, 4))));
        }

        static double SceneGeometryArea(SurfaceScene s, ScenePart part) => s.Pieces.Where(p => p.Part == part).Sum(p => SceneGeometry.Cells(p).Sum(CellArea) * p.U.Length * p.V.Length);

        static double CellArea(Vec2[] c) => Enumerable.Range(0, c.Length).Sum(i => Vec2.Cross(c[i], c[(i + 1) % c.Length])) / 2;

        [Fact]
        public void ADoorInAWallAcross_CutsNothing()
        {
            // In the wall that goes on behind the face y = 0
            SurfaceScene s = SceneFurnisher.Furnish(Room(), Model(Box(new Vec3(2.9, -1.2, 0), new Vec3(3, -0.2, 2), PhotoRole.Opening, 1)));
            Assert.All(s.Pieces, p => Assert.Null(p.Holes));
            Assert.Empty(s.Objects);
        }

        [Fact]
        public void TheModelsLuminaire_ReplacesTheBox_AndShinesBelowItsBody()
        {
            PhotoMesh body = Box(new Vec3(2.8, 1.8, 2.8), new Vec3(3.2, 2.2, 3));
            body.Kind = PhotoPartKind.Luminaire;
            body.LuminaireKey = "7";
            SurfaceScene s = SceneFurnisher.Furnish(Room(), Model(body));
            Assert.DoesNotContain(s.Pieces, p => p.Part == ScenePart.Luminaire);
            Assert.Equal(2.797, s.Pieces.Single(p => p.Part == ScenePart.LuminousOpening).At.Z, 3);
        }

        [Fact]
        public void Cells_CoverAnLShapeAndACircle_Once()
        {
            var l = new ScenePiece { U = new Vec3(1, 0, 0), V = new Vec3(0, 1, 0), Normal = Vec3.UnitZ, Steps = 5, Lux = new float[25],
                Rings = new[] { new[] { new Vec2(0, 0), new Vec2(1, 0), new Vec2(1, 0.33), new Vec2(0.4, 0.5), new Vec2(0.4, 1), new Vec2(0, 1) } } };
            double area = CellArea(l.Rings[0]);
            Assert.Equal(area, SceneGeometry.Cells(l).Sum(CellArea), 6);
            l.Holes = new List<double[]> { new[] { 0.1, -1.0, 0.3, 0.2 }, new[] { 0.2, 0.1, 0.35, 0.2 } };      // overlap
            Assert.Equal(area - 0.2 * 0.2 - 0.05 * 0.1, SceneGeometry.Cells(l).Sum(CellArea), 6);
            Assert.All(SceneGeometry.Cells(l), c => Assert.True(CellArea(c) > 0));
            Assert.InRange(SceneGeometry.Cells(new ScenePiece { IsRound = true }).Sum(CellArea), 0.99 * Math.PI / 4, Math.PI / 4);
        }

        [Fact]
        public void PlainColour_ComesFromTheAppearance_OrTheModelsShading()
        {
            var m = new PhotoMaterial { Color = new[] { 255, 0, 0 }, Schema = "PrismOpaqueSchema" };
            m.Properties["opaque_albedo"] = new[] { 0.0, 0.0, 1.0, 1.0 };
            Assert.Equal(new[] { 0, 0, 0.9 }, PhotoMaterials.Plain(m).Colour);
            m.Properties["opaque_albedo>unifiedbitmap_Bitmap"] = "wood.png";
            Assert.Equal(new[] { 0.9, 0, 0 }, PhotoMaterials.Plain(m).Colour);
            Assert.True(PhotoMaterials.Plain(new PhotoMaterial { Schema = "GlazingSchema" }).Transparency > 0.5);
            Assert.Equal(0, PhotoMaterials.Plain(null).Transparency);
        }
    }
}
