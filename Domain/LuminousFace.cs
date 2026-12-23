using System;
using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Domain
{
    /// <summary>
    /// A surface of a luminaire's family that gives light, in plan. In EULE's families it is the lowest face of the body, or what
    /// the frame around it leaves open (<see cref="LuminousFaces.Find"/>).
    /// </summary>
    public sealed class LuminousFace
    {
        /// <summary>From the luminaire's insertion point to the middle of the surface, metres, in the model's directions.</summary>
        public Vec2 Offset { get; set; }

        /// <summary>The long side of the surface: its direction in the model and its length, metres.</summary>
        public Vec2 Along { get; set; }

        /// <summary>The short side, metres.</summary>
        public double WidthM { get; set; }
    }

    /// <summary>A flat face of a family that faces down: its outline and the outlines of its holes, metres.</summary>
    public sealed class DownwardFace
    {
        public double HeightM;
        public List<Vec2> Outline = new List<Vec2>();
        public List<List<Vec2>> Holes = new List<List<Vec2>>();
    }

    /// <summary>Finds the luminous surfaces of a luminaire's family and says where the light of its parts comes from.</summary>
    public static class LuminousFaces
    {
        /// <summary>Faces this close in height count as one level, metres.</summary>
        const double SameLevelM = 0.001;

        /// <summary>A body that reaches this much below its lowest flat face has a curved underside, which says nothing.</summary>
        const double CurvedFromM = 0.02;

        /// <summary>A hole or a face smaller than this share is a screw or a cable, not a luminous surface.</summary>
        const double LeastShare = 0.1;

        /// <summary>A middle this close to the insertion point is on it, metres.</summary>
        public const double OnPointM = 0.01;

        /// <summary>
        /// The luminous surfaces of a body in its own directions (X, Y): the lowest faces, or the openings of a frame. Empty when
        /// the underside is not flat. <paramref name="lowestM"/> is the lowest point of the body.
        /// </summary>
        public static List<LuminousFace> Find(IEnumerable<DownwardFace> faces, double lowestM)
        {
            var flat = faces.Where(f => f.Outline.Count > 2).ToList();
            if (flat.Count == 0) return new List<LuminousFace>();
            double level = flat.Min(f => f.HeightM);
            if (level > lowestM + CurvedFromM) return new List<LuminousFace>();

            var boxes = new List<Box>();
            foreach (DownwardFace f in flat.Where(f => f.HeightM <= level + SameLevelM))
            {
                var outer = new Box(f.Outline);
                List<Box> open = f.Holes.Where(h => h.Count > 2).Select(h => new Box(h)).Where(h => h.Area >= LeastShare * outer.Area).ToList();
                boxes.AddRange(open.Count > 0 ? open : new List<Box> { outer });
            }
            double largest = boxes.Max(b => b.Area);
            var kept = new List<Box>();
            // A panel level with its frame is found twice: as a face and as the frame's opening
            foreach (Box b in boxes.Where(b => b.Area >= LeastShare * largest).OrderByDescending(b => b.Area))
                if (!kept.Any(k => k.Overlap(b) > 0.5 * b.Area)) kept.Add(b);
            return kept.OrderBy(b => b.X0).ThenBy(b => b.Y0).Select(b => b.ToFace()).ToList();
        }

        /// <summary>The surfaces that say where a luminaire's light is; none for one on a wall, on a mast or tilted, whose underside is not what shines.</summary>
        public static List<LuminousFace> Of(LuminaireInstance luminaire, LuminaireTypeMapping mapping) =>
            mapping == null || mapping.Mounting != MountingType.Ceiling || mapping.TiltDeg != null || mapping.LightAboveM != null ||
            !(luminaire?.LuminousFaces?.Count > 0) ? null : luminaire.LuminousFaces;

        /// <summary>From the insertion point to the middle of the surfaces; zero when they are around it or not known.</summary>
        public static Vec2 Middle(IReadOnlyList<LuminousFace> faces)
        {
            if (faces == null || faces.Count == 0) return new Vec2(0, 0);
            Vec2 at = Around(faces).Offset;
            return at.Length < OnPointM ? new Vec2(0, 0) : at;
        }

        /// <summary>
        /// Where <paramref name="parts"/> equal light parts are, from the insertion point: each on its own surface when the family has as
        /// many, else side by side along the long one. <paramref name="housing"/> is the long side of the light file's luminaire, for a
        /// family without a known surface. All in the middle when nothing is long.
        /// </summary>
        public static List<Vec2> Places(IReadOnlyList<LuminousFace> faces, int parts, Vec2? housing)
        {
            Vec2 middle = Middle(faces);
            if (parts < 2) return new List<Vec2> { middle };
            if (faces?.Count == parts) return faces.Select(f => f.Offset).ToList();
            Vec2? along = housing;
            if (faces?.Count > 0)
            {
                LuminousFace all = Around(faces);
                along = all.Along.Length >= LightDirection.LongFrom * all.WidthM ? all.Along : (Vec2?)null;
            }
            if (!(along is Vec2 line)) return new List<Vec2> { middle };
            return Enumerable.Range(0, parts).Select(i => middle + line * ((i + 0.5) / parts - 0.5)).ToList();
        }

        /// <summary>One surface around all, along the longest one.</summary>
        public static LuminousFace Around(IReadOnlyList<LuminousFace> faces)
        {
            if (faces.Count == 1) return faces[0];
            Vec2 along = faces.OrderByDescending(f => f.Along.Length).First().Along;
            if (along.Length < 1e-9) return faces[0];
            Vec2 u = along * (1 / along.Length), v = new Vec2(-u.Y, u.X);
            var corners = new List<Vec2>();
            foreach (LuminousFace f in faces)
            {
                Vec2 a = f.Along * 0.5, w = f.Along.Length < 1e-9 ? new Vec2(0, 0) : new Vec2(-f.Along.Y, f.Along.X) * (f.WidthM / 2 / f.Along.Length);
                foreach (Vec2 c in new[] { a + w, a - w, w - a, new Vec2(0, 0) - a - w })
                    corners.Add(new Vec2(Vec2.Dot(f.Offset + c, u), Vec2.Dot(f.Offset + c, v)));
            }
            LuminousFace box = new Box(corners).ToFace();
            Vec2 Out(Vec2 p) => u * p.X + v * p.Y;
            return new LuminousFace { Offset = Out(box.Offset), Along = Out(box.Along), WidthM = box.WidthM };
        }

        sealed class Box
        {
            public readonly double X0, X1, Y0, Y1;
            public Box(List<Vec2> points)
            {
                X0 = points.Min(p => p.X); X1 = points.Max(p => p.X);
                Y0 = points.Min(p => p.Y); Y1 = points.Max(p => p.Y);
            }

            public double Area => (X1 - X0) * (Y1 - Y0);

            public double Overlap(Box o) =>
                Math.Max(0, Math.Min(X1, o.X1) - Math.Max(X0, o.X0)) * Math.Max(0, Math.Min(Y1, o.Y1) - Math.Max(Y0, o.Y0));

            public LuminousFace ToFace()
            {
                double x = X1 - X0, y = Y1 - Y0;
                return new LuminousFace
                {
                    Offset = new Vec2((X0 + X1) / 2, (Y0 + Y1) / 2), Along = x >= y ? new Vec2(x, 0) : new Vec2(0, y), WidthM = Math.Min(x, y)
                };
            }
        }
    }
}
