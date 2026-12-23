using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;

namespace LightCalcs.Compute
{
    /// <summary>What a piece of a <see cref="SurfaceScene"/> belongs to.</summary>
    public enum ScenePart
    {
        Floor, Ceiling, Wall, Glazing, Luminaire, LuminousOpening,
        /// <summary>The surface the results are calculated on (<c>Visualization.ScenePlane</c>), only shown in false colours.</summary>
        CalculationSurface
    }

    /// <summary>
    /// A flat piece of a surface with the illuminance on it. It fills the parallelogram <see cref="At"/>, <see cref="U"/>,
    /// <see cref="V"/>, or the part of it inside <see cref="Rings"/>.
    /// </summary>
    public sealed class ScenePiece
    {
        public Vec3 At { get; internal set; }
        public Vec3 U { get; internal set; }
        public Vec3 V { get; internal set; }
        /// <summary>The side that is lit and seen: from behind a piece is not there.</summary>
        public Vec3 Normal { get; internal set; }

        /// <summary>Outlines in shares of <see cref="U"/> and <see cref="V"/> (even-odd); null = the whole parallelogram.</summary>
        public Vec2[][] Rings { get; internal set; }
        /// <summary>The ellipse that fills the parallelogram (round luminaires).</summary>
        public bool IsRound { get; internal set; }

        public ScenePart Part { get; internal set; }
        /// <summary>Index of the room in the job; -1 for a luminaire in none.</summary>
        public int Room { get; internal set; } = -1;
        /// <summary>The same for all pieces of one flat surface, so edges can be drawn between different ones.</summary>
        public int Face { get; internal set; }
        public double Reflectance { get; internal set; }
        /// <summary>The key of a luminaire's piece (<see cref="LuminaireInstance.Key"/>); empty when there is none.</summary>
        public string LuminaireKey { get; internal set; } = "";
        /// <summary>Openings cut for the model's doors and windows, each as from-U, from-V, to-U, to-V in shares; null = none.</summary>
        public List<double[]> Holes { get; internal set; }

        /// <summary>Points along each side of <see cref="Lux"/>.</summary>
        public int Steps { get; internal set; }
        /// <summary>Illuminance (lx) with the maintenance factor on <see cref="Steps"/> x <see cref="Steps"/> points, U fastest; null for luminaires.</summary>
        public float[] Lux { get; internal set; }

        /// <summary>The share of the parallelogram that is part of the surface (1 when nothing is cut off).</summary>
        public double AreaM2 { get; internal set; }

        /// <summary>Whether the point (shares of the sides) is part of the piece.</summary>
        public bool Contains(double s, double t)
        {
            if (s < -1e-4 || t < -1e-4 || s > 1 + 1e-4 || t > 1 + 1e-4) return false;
            if (Holes != null) foreach (double[] h in Holes) if (s > h[0] && t > h[1] && s < h[2] && t < h[3]) return false;
            if (IsRound) return (s - 0.5) * (s - 0.5) + (t - 0.5) * (t - 0.5) <= 0.25;
            if (Rings == null) return true;
            bool inside = false;
            foreach (Vec2[] r in Rings)
                for (int i = 0, j = r.Length - 1; i < r.Length; j = i++)
                    if ((r[i].Y > t) != (r[j].Y > t) && s < (r[j].X - r[i].X) * (t - r[i].Y) / (r[j].Y - r[i].Y) + r[i].X) inside = !inside;
            return inside;
        }

        internal ScenePiece Copy() => (ScenePiece)MemberwiseClone();

        /// <summary>Illuminance at a point of the piece, lx; NaN for a luminaire.</summary>
        public double LuxAt(double s, double t)
        {
            if (Lux == null) return double.NaN;
            int n = Steps - 1;
            double x = Math.Max(0, Math.Min(1, s)) * n, y = Math.Max(0, Math.Min(1, t)) * n;
            int i = Math.Min(n - 1, (int)x), k = Math.Min(n - 1, (int)y);
            double fx = x - i, fy = y - k;
            int at = k * Steps + i;
            return (Lux[at] * (1 - fx) + Lux[at + 1] * fx) * (1 - fy) + (Lux[at + Steps] * (1 - fx) + Lux[at + Steps + 1] * fx) * fy;
        }

        /// <summary>Mean illuminance of the piece, lx.</summary>
        public double MeanLux
        {
            get
            {
                if (Lux == null) return double.NaN;
                double sum = 0, weight = 0;
                for (int k = 0; k < Steps; k++)
                    for (int i = 0; i < Steps; i++)
                    {
                        double w = (i == 0 || i == Steps - 1 ? 0.5 : 1) * (k == 0 || k == Steps - 1 ? 0.5 : 1);
                        sum += w * Lux[k * Steps + i]; weight += w;
                    }
                return sum / weight;
            }
        }
    }

    /// <summary>Triangles of one material of the building model, seen from both sides.</summary>
    public sealed class SceneObject
    {
        /// <summary>x, y, z of each corner, metres.</summary>
        public float[] Points { get; internal set; }
        /// <summary>Light on each corner, lx: how bright it is drawn, not a result.</summary>
        public float[] Light { get; internal set; }
        internal float[] Normals;                    // only while the light is calculated
        public int[] Triangles { get; internal set; }
        /// <summary>Colour as reflectances for red, green and blue.</summary>
        public double[] Colour { get; internal set; }
        /// <summary>0 = solid, 1 = not there.</summary>
        public double Transparency { get; internal set; }
        /// <summary>A luminaire of the area that is not in this calculation, such as one of the other lighting: drawn grey and see-through.</summary>
        public bool IsFaint { get; internal set; }
        /// <summary>Doors and windows: the walls they are in, as a point and the direction into the room. Seen when one of them is; empty = always.</summary>
        public List<(Vec3 At, Vec3 Normal)> Walls { get; internal set; } = new List<(Vec3, Vec3)>();

        /// <summary>Its number in the scene: of two things in exactly one place the first one is seen.</summary>
        internal int Order;

        float[] _boxes;

        /// <summary>The box around every <paramref name="chunk"/> triangle corners: lowest x, y, z, highest x, y, z.</summary>
        internal float[] Boxes(int chunk)
        {
            if (_boxes != null) return _boxes;
            var b = new float[(Triangles.Length + chunk - 1) / chunk * 6];
            for (int i = 0; i < b.Length; i++) b[i] = i % 6 < 3 ? float.MaxValue : float.MinValue;
            for (int i = 0; i < Triangles.Length; i++)
                for (int k = 0; k < 3; k++)
                {
                    int at = i / chunk * 6 + k;
                    float v = Points[Triangles[i] * 3 + k];
                    b[at] = Math.Min(b[at], v); b[at + 3] = Math.Max(b[at + 3], v);
                }
            return _boxes = b;
        }

        public bool IsSeenFrom(Vec3 eye)
        {
            if (Walls.Count == 0) return true;
            foreach ((Vec3 at, Vec3 normal) in Walls) if (Vec3.Dot(eye - at, normal) > 0) return true;
            return false;
        }
    }

    /// <summary>
    /// The rooms of a calculation in three dimensions: floors, walls and ceilings with the illuminance on them, and the
    /// luminaires. Made by <see cref="SurfaceSceneBuilder"/>, drawn by <c>Visualization.SceneRenderer</c>.
    /// </summary>
    public sealed class SurfaceScene
    {
        public List<ScenePiece> Pieces { get; internal set; } = new List<ScenePiece>();
        public List<RoomPolygon> Rooms { get; internal set; } = new List<RoomPolygon>();
        /// <summary>Height of each room's ceiling above its floor, metres.</summary>
        public double[] CeilingHeights { get; internal set; } = new double[0];

        /// <summary>Whether the light the surfaces reflect is included (normal lighting) or it is direct light only (emergency lighting).</summary>
        public bool HasReflections { get; internal set; }
        public double? MaintenanceFactor { get; internal set; }

        /// <summary>Furniture, doors and other things of the model, only to be seen: the calculation does not know them. Added by <c>Visualization.SceneFurnisher</c>.</summary>
        public List<SceneObject> Objects { get; internal set; } = new List<SceneObject>();

        /// <summary>Illuminance (lx, with the maintenance factor) at a place in a room on planes facing the given directions; null in a scene made by hand.</summary>
        internal Func<int, Vec3, Vec3[], double[]> LightAt { get; set; }

        /// <summary>One room of the scene with its luminaires; the pieces are shared.</summary>
        public SurfaceScene ForRoom(int room) => new SurfaceScene
        {
            Pieces = Pieces.Where(p => p.Room == room).ToList(), Rooms = Rooms, CeilingHeights = CeilingHeights,
            HasReflections = HasReflections, MaintenanceFactor = MaintenanceFactor, LightAt = LightAt
        };

        /// <summary>Mean illuminance on one kind of surface, by area; NaN when there is none.</summary>
        public double MeanLux(ScenePart part)
        {
            double sum = 0, area = 0;
            foreach (ScenePiece p in Pieces.Where(p => p.Part == part && p.Lux != null)) { sum += p.MeanLux * p.AreaM2; area += p.AreaM2; }
            return area > 0 ? sum / area : double.NaN;
        }

        /// <summary>The illuminance values on all surfaces, for a colour range.</summary>
        public double[] Values() => Pieces.Where(p => p.Lux != null).SelectMany(p => p.Lux).Select(v => (double)v).ToArray();
    }
}
