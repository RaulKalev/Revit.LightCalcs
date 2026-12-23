using System;
using System.Collections.Generic;
using System.Linq;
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
        /// <summary>The body of a luminaire of the calculation: seen, but it does not stand in the way of its light. For the 3D view also one of the area that is not calculated.</summary>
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
        Structure,
        /// <summary>The empty space of an opening in a wall, which an IFC file has as a body of its own. Never seen.</summary>
        Void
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
        /// <summary>Its category says that it is furniture, a fitting or equipment and no part of the building.</summary>
        public bool IsThing { get; set; }
        /// <summary>A number of its own for each element of the model; 0 = not known.</summary>
        public int Element { get; set; }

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

        /// <summary>
        /// Takes away elements that stand twice in the same place: several linked models often have the same wall or slab, and one model may
        /// have it as two elements. Same as in Revit.IfcViewer: equal boxes (1 cm, less for thin things) and equal surface area (5 %).
        /// The one whose category says more stays, then the first one read. Returns how many elements went.
        /// </summary>
        public int RemoveDuplicates()
        {
            const double boxM = 0.01, share = 0.05, cellM = 0.25;
            int Rank(PhotoMesh m) => m.Kind == PhotoPartKind.Luminaire ? 0 : m.Role == PhotoRole.Opening ? 1 : m.Role == PhotoRole.Object ? 3 : 2;
            var kept = new Dictionary<(int, int, int), List<(Vec3 Min, Vec3 Max, double Area)>>();
            var gone = new HashSet<int>();
            foreach (IGrouping<int, PhotoMesh> element in Meshes.Where(m => m.Element != 0 && m.Role != PhotoRole.Void && m.Triangles.Count > 0).GroupBy(m => m.Element).OrderBy(g => g.Min(Rank)).ToList())
            {
                double x0 = double.MaxValue, y0 = x0, z0 = x0, x1 = double.MinValue, y1 = x1, z1 = x1, area = 0;
                foreach (PhotoMesh m in element)
                {
                    foreach (int i in m.Triangles)
                    {
                        Vec3 p = m.Points[i];
                        x0 = Math.Min(x0, p.X); y0 = Math.Min(y0, p.Y); z0 = Math.Min(z0, p.Z);
                        x1 = Math.Max(x1, p.X); y1 = Math.Max(y1, p.Y); z1 = Math.Max(z1, p.Z);
                    }
                    for (int t = 0; t + 2 < m.Triangles.Count; t += 3)
                        area += Vec3.Cross(m.Points[m.Triangles[t + 1]] - m.Points[m.Triangles[t]], m.Points[m.Triangles[t + 2]] - m.Points[m.Triangles[t]]).Length / 2;
                }
                Vec3 min = new Vec3(x0, y0, z0), max = new Vec3(x1, y1, z1), c = (min + max) / (2 * cellM);
                // Two sheets of plasterboard, one on the other, are not the same sheet
                double near = Math.Max(0.001, Math.Min(boxM, Math.Min(x1 - x0, Math.Min(y1 - y0, z1 - z0)) / 2));
                int cx = (int)Math.Floor(c.X), cy = (int)Math.Floor(c.Y), cz = (int)Math.Floor(c.Z);
                bool Same(Vec3 a, Vec3 b) => Math.Abs(a.X - b.X) <= near && Math.Abs(a.Y - b.Y) <= near && Math.Abs(a.Z - b.Z) <= near;
                bool twin = false;
                for (int k = 0; k < 27 && !twin; k++)
                    twin = kept.TryGetValue((cx + k % 3 - 1, cy + k / 3 % 3 - 1, cz + k / 9 - 1), out var there) &&
                           there.Any(o => Same(o.Min, min) && Same(o.Max, max) && Math.Abs(o.Area - area) <= share * Math.Max(o.Area, area));
                if (twin && element.All(m => m.Kind != PhotoPartKind.Luminaire)) { gone.Add(element.Key); continue; }
                if (!kept.TryGetValue((cx, cy, cz), out var cell)) kept[(cx, cy, cz)] = cell = new List<(Vec3, Vec3, double)>();
                cell.Add((min, max, area));
            }
            Meshes.RemoveAll(m => gone.Contains(m.Element));
            return gone.Count;
        }

        /// <summary>Joins the meshes that differ only by their element: a picture needs one per material.</summary>
        public void JoinElements()
        {
            List<PhotoMesh> all = Meshes.ToList();
            Meshes.Clear();
            foreach (var same in all.GroupBy(m => (m.Material, m.Kind, m.LuminaireKey, m.Role, m.Opening)))
            {
                PhotoMesh to = same.First();
                to.Element = 0;
                foreach (PhotoMesh m in same.Skip(1))
                {
                    int first = to.Points.Count;
                    to.Points.AddRange(m.Points); to.Uv.AddRange(m.Uv); to.Triangles.AddRange(m.Triangles.Select(i => i + first));
                }
                Meshes.Add(to);
            }
        }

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
