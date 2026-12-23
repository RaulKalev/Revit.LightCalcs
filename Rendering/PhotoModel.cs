using System;
using System.Collections.Generic;
using LightCalcs.Domain;

namespace LightCalcs.Rendering
{
    /// <summary>
    /// A material as Revit gives it: the graphics colour and, when the material has an appearance, its raw properties by
    /// name. Lengths among them are already metres. <see cref="PhotoMaterials"/> turns it into a surface.
    /// </summary>
    public sealed class PhotoMaterial
    {
        public string Name { get; set; } = "";
        /// <summary>sRGB, 0..255; null when Revit has none.</summary>
        public int[] Color { get; set; }
        /// <summary>0..1.</summary>
        public double Transparency { get; set; }
        /// <summary>0..1.</summary>
        public double Smoothness { get; set; }
        /// <summary>Kind of appearance ("Generic", "PrismOpaque", …); empty = the material has no appearance.</summary>
        public string Schema { get; set; } = "";
        /// <summary>string, double, bool or double[] values; a picture linked to property P has the names "P&gt;…".</summary>
        public Dictionary<string, object> Properties { get; set; } = new Dictionary<string, object>();
    }

    /// <summary>What a piece of the model is, as far as the picture treats it differently.</summary>
    public enum PhotoPartKind
    {
        Other,
        /// <summary>A wall, floor or ceiling: without a look of its own it gets the area's reflectance.</summary>
        RoomSurface,
        /// <summary>The body of a luminaire of the calculation: seen, but it does not stand in the way of its light.</summary>
        Luminaire
    }

    /// <summary>What a piece of the model is for the 3D view, which draws the calculated floors, walls and ceilings itself.</summary>
    public enum PhotoRole
    {
        /// <summary>Furniture, fittings and everything else.</summary>
        Object,
        /// <summary>A door, a window or a part of a curtain wall: stands in a wall.</summary>
        Opening,
        Wall,
        /// <summary>A floor, a ceiling or a roof.</summary>
        Slab,
        /// <summary>A column, a beam or a stair.</summary>
        Structure
    }

    /// <summary>Triangles of one material, metres.</summary>
    public sealed class PhotoMesh
    {
        /// <summary>Key in <see cref="PhotoModel.Materials"/>.</summary>
        public string Material { get; set; } = "";
        public PhotoPartKind Kind { get; set; }
        /// <summary>The <see cref="LuminaireInstance.Key"/> of a <see cref="PhotoPartKind.Luminaire"/>, otherwise empty.</summary>
        public string LuminaireKey { get; set; } = "";
        public PhotoRole Role { get; set; }
        /// <summary>A number of its own for each <see cref="PhotoRole.Opening"/>, otherwise 0.</summary>
        public int Opening { get; set; }

        public List<Vec3> Points { get; } = new List<Vec3>();
        /// <summary>Texture coordinates of each point, feet along the surface; empty when there are none.</summary>
        public List<Vec2> Uv { get; } = new List<Vec2>();
        /// <summary>Three point numbers per triangle, counter-clockwise seen from outside.</summary>
        public List<int> Triangles { get; } = new List<int>();

        public Vec3 NormalOf(int triangle) =>
            Vec3.Cross(Points[Triangles[triangle * 3 + 1]] - Points[Triangles[triangle * 3]], Points[Triangles[triangle * 3 + 2]] - Points[Triangles[triangle * 3]]).Normalized();
    }

    /// <summary>The building around the camera, read from Revit by <c>Revit.ModelGeometryReader</c>. Revit-free.</summary>
    public sealed class PhotoModel
    {
        public Dictionary<string, PhotoMaterial> Materials { get; } = new Dictionary<string, PhotoMaterial>();
        public List<PhotoMesh> Meshes { get; } = new List<PhotoMesh>();

        /// <summary>Distance along a ray to the first surface, luminaires of the calculation left out; infinity when there is none.</summary>
        public double Hit(Vec3 from, Vec3 direction, double farthest)
        {
            double nearest = double.PositiveInfinity;
            foreach (PhotoMesh m in Meshes)
            {
                if (m.Kind == PhotoPartKind.Luminaire) continue;
                for (int i = 0; i + 2 < m.Triangles.Count; i += 3)
                {
                    Vec3 a = m.Points[m.Triangles[i]], e1 = m.Points[m.Triangles[i + 1]] - a, e2 = m.Points[m.Triangles[i + 2]] - a;
                    Vec3 p = Vec3.Cross(direction, e2);
                    double det = Vec3.Dot(e1, p);
                    if (Math.Abs(det) < 1e-12) continue;
                    Vec3 s = from - a;
                    double u = Vec3.Dot(s, p) / det;
                    if (u < -1e-6 || u > 1 + 1e-6) continue;
                    Vec3 q = Vec3.Cross(s, e1);
                    double v = Vec3.Dot(direction, q) / det;
                    if (v < -1e-6 || u + v > 1 + 1e-6) continue;
                    double t = Vec3.Dot(e2, q) / det;
                    if (t > 0 && t <= farthest && t < nearest) nearest = t;
                }
            }
            return nearest;
        }
    }
}
