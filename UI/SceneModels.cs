using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Visualization;

namespace LightCalcs.UI
{
    /// <summary>A scene as WPF's 3D models, which the graphics card draws. Made once on any thread; after that only the camera changes.</summary>
    sealed class SceneModels
    {
        /// <summary>What one sees through comes last. An object is a door or a window, hidden with its walls.</summary>
        readonly List<(SceneObject InWall, GeometryModel3D Model)> _models = new List<(SceneObject, GeometryModel3D)>();
        readonly Vec3 _centre;
        readonly double _radius;
        string _shown;

        public int Triangles { get; }

        /// <summary>Goes into a <see cref="ModelVisual3D"/>; only on the window's thread.</summary>
        public Model3DGroup Group { get; private set; }

        public SceneModels(SurfaceScene scene, SceneStyle style)
        {
            foreach (SceneMesh m in SceneGeometry.Build(scene, style))
            {
                Triangles += m.Triangles.Length / 3;
                _models.Add((m.Object, Model(m)));
            }
            List<Vec3> corners = scene.Rooms.SelectMany((r, i) => r.Vertices.SelectMany(v => new[] { new Vec3(v.X, v.Y, r.FloorElevationM), new Vec3(v.X, v.Y, r.FloorElevationM + scene.CeilingHeights[i]) })).ToList();
            if (corners.Count == 0) return;
            _centre = corners.Aggregate(Vec3.Zero, (a, p) => a + p) / corners.Count;
            _radius = corners.Max(p => Vec3.Distance(p, _centre)) + 1;
        }

        static GeometryModel3D Model(SceneMesh m)
        {
            int n = m.Place.Length;
            var points = new Point3DCollection(n);
            var place = new PointCollection(n);
            // From the middle of the first colour to the middle of the last one
            const double shades = SceneGeometry.Shades;
            for (int i = 0; i < n; i++)
            {
                points.Add(new Point3D(m.Points[i * 3], m.Points[i * 3 + 1], m.Points[i * 3 + 2]));
                place.Add(new Point((m.Place[i] * (shades - 1) + 0.5) / shades, 0.5));
            }
            var geometry = new MeshGeometry3D { Positions = points, TextureCoordinates = place, TriangleIndices = new Int32Collection(m.Triangles) };
            geometry.Freeze();

            BitmapSource row = BitmapSource.Create(SceneGeometry.Shades, 1, 96, 96, PixelFormats.Bgra32, null, m.Colours, SceneGeometry.Shades * 4);
            row.Freeze();
            // Absolute: a place in the row, not a share of the part this mesh uses
            var brush = new ImageBrush(row) { ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 1, 1), Stretch = Stretch.Fill, TileMode = TileMode.None };
            RenderOptions.SetCachingHint(brush, CachingHint.Cache);
            brush.Freeze();
            // Seen in white light from everywhere, a matt material has the colours of its brush: the light is already in them
            var material = new DiffuseMaterial(brush);
            material.Freeze();
            var model = new GeometryModel3D(geometry, material);
            if (m.IsTwoSided) model.BackMaterial = material;
            model.Freeze();
            return model;
        }

        /// <summary>Sets the camera, and shows the doors and windows of the walls that are seen from it.</summary>
        public void Look(SceneCamera from, double aspect, PerspectiveCamera camera)
        {
            camera.Position = new Point3D(from.Eye.X, from.Eye.Y, from.Eye.Z);
            Vec3 f = from.Forward, up = from.Up;
            camera.LookDirection = new Vector3D(f.X, f.Y, f.Z);
            camera.UpDirection = new Vector3D(up.X, up.Y, up.Z);
            // WPF's angle is across the picture, ours is its height
            camera.FieldOfView = 2 * Math.Atan(Math.Tan(from.FieldOfViewDeg * Math.PI / 360) * Math.Max(0.05, aspect)) * 180 / Math.PI;
            double away = Vec3.Distance(from.Eye, _centre);
            // The nearer the near plane, the coarser the depths: from outside it goes up to the building
            camera.NearPlaneDistance = Math.Max(0.03, (away - _radius) * 0.9);
            camera.FarPlaneDistance = away + _radius + 1;

            string shown = string.Concat(_models.Select(m => m.InWall == null || m.InWall.IsSeenFrom(from.Eye) ? '1' : '0'));
            if (Group != null && shown == _shown) return;
            _shown = shown;
            var group = new Model3DGroup();
            group.Children.Add(new AmbientLight(Colors.White));
            for (int i = 0; i < _models.Count; i++) if (shown[i] == '1') group.Children.Add(_models[i].Model);
            Group = group;
        }
    }
}
