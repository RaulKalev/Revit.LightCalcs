using System;
using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Domain
{
    /// <summary>A tread or a landing of a stair: a level surface at its own height. Stored with the stair.</summary>
    public class StairTread
    {
        /// <summary>Closed outline (the last vertex joins the first), metres in project coordinates.</summary>
        public List<Vec2> Outline { get; set; } = new List<Vec2>();

        /// <summary>Height of the surface in the model, metres (not above the floor).</summary>
        public double ElevationM { get; set; }

        /// <summary>Height of the riser under its front edge, metres; 0 = not known.</summary>
        public double RiseM { get; set; }

        /// <summary>The way up in plan (unit vector); zero for a landing, which has none.</summary>
        public Vec2 Up { get; set; }

        [Newtonsoft.Json.JsonIgnore]
        public bool IsLanding => Up.LengthSquared < 0.25;

        public StairTread Clone()
        {
            var c = (StairTread)MemberwiseClone();
            c.Outline = new List<Vec2>(Outline ?? new List<Vec2>());
            return c;
        }

        /// <summary>The usable ones of a loaded list, never null.</summary>
        internal static List<StairTread> Usable(IEnumerable<StairTread> treads) =>
            (treads ?? new List<StairTread>()).Where(t => t?.Outline != null && t.Outline.Count >= 3 && !double.IsNaN(t.ElevationM) && !double.IsInfinity(t.ElevationM)).ToList();
    }

    /// <summary>
    /// Finds the treads and landings of a stair in the level faces of its model, places calculation points on them and tells whether
    /// the stair stands between a luminaire and a point.
    /// </summary>
    public static class StairGeometry
    {
        /// <summary>Riser heights that make one tread follow another, metres.</summary>
        public const double LowestRiseM = 0.08, HighestRiseM = 0.30;

        /// <summary>A surface at least this deep both ways is a landing.</summary>
        public const double LandingM = 0.6;

        /// <summary>Largest distance between points across a tread and on a landing, metres.</summary>
        public const double SpacingM = 0.25;

        /// <summary>How far from the front edge of a tread its first points are, metres.</summary>
        public const double EdgeM = 0.01;

        /// <summary>Under a step lower than this above the floor nobody walks, metres (LightCalcs' own choice).</summary>
        public const double HeadroomM = 2.0;

        /// <summary>How far a click in the plan may be from what it means, metres: a linked drawing and the model are not drawn alike.</summary>
        public const double ClickM = 0.05;

        const double SmallestM2 = 0.02, NarrowestM = 0.1, JoinM = 0.06;

        // ------------------------------------------------------------------ reading

        /// <summary>
        /// The treads and landings among level, upward faces (height in the model, outline), lowest first. A face right under another
        /// one is the structure under a finish and is left out, and so is one that no step leads to or from.
        /// </summary>
        public static List<StairTread> Treads(IEnumerable<(double Z, List<Vec2> Outline)> faces)
        {
            List<(double Z, List<Vec2> Ring, Vec2 Middle, WallPiece Box)> all = (faces ?? new List<(double, List<Vec2>)>())
                .Where(f => f.Outline != null && f.Outline.Count >= 3 && Area(f.Outline) >= SmallestM2)
                .Select(f => (Z: f.Z, Ring: f.Outline, Middle: Middle(f.Outline), Box: WallFootprint.FromPoints(f.Outline)))
                .Where(f => f.Box != null && f.Box.ThicknessM >= NarrowestM).OrderBy(f => f.Z).ToList();
            // The same face twice, and what lies under a finish
            var open = all.Where((f, i) => !all.Where((g, k) => k != i && (g.Z > f.Z + 1e-4 || k > i) && g.Z < f.Z + LowestRiseM - 1e-6).Any(g => Contains(g.Ring, f.Middle))).ToList();

            int n = open.Count;
            int[] below = Enumerable.Range(0, n).Select(i => Next(open[i].Z, i, -1)).ToArray(), above = Enumerable.Range(0, n).Select(i => Next(open[i].Z, i, 1)).ToArray();
            int Next(double z, int i, int way)
            {
                int best = -1;
                double nearest = double.MaxValue;
                for (int k = 0; k < n; k++)
                {
                    double rise = (open[k].Z - z) * way;
                    if (k == i || rise < LowestRiseM || rise > HighestRiseM || rise >= nearest || Gap(open[i].Ring, open[k].Ring) > JoinM) continue;
                    nearest = rise;
                    best = k;
                }
                return best;
            }

            var treads = new List<StairTread>();
            for (int i = 0; i < n; i++)
            {
                var (z, ring, middle, box) = open[i];
                int down = below[i], up = above[i];
                if (down < 0 && up < 0 && !below.Contains(i) && !above.Contains(i)) continue;
                var t = new StairTread { Outline = new List<Vec2>(ring), ElevationM = z, RiseM = down >= 0 ? z - open[down].Z : up >= 0 ? open[up].Z - z : 0 };
                if (box.ThicknessM < LandingM)
                {
                    // Across the longer side, from the tread below towards the one above
                    Vec2 along = (box.End - box.Start).Normalized(), way = new Vec2(-along.Y, along.X);
                    Vec2 climb = (up >= 0 ? open[up].Middle - middle : Vec2.Zero) + (down >= 0 ? middle - open[down].Middle : Vec2.Zero);
                    t.Up = Vec2.Dot(way, climb) < 0 ? way * -1 : way;
                }
                treads.Add(t);
            }
            return treads;
        }

        /// <summary>The treads of one storey: from its floor up to the next one.</summary>
        public static List<StairTread> OnStorey(IEnumerable<StairTread> treads, double floorM, double? nextFloorM) =>
            treads.Where(t => t.ElevationM > floorM - 0.05 && !(t.ElevationM > nextFloorM + 0.05)).ToList();

        /// <summary>
        /// Of several stairs in one place, each given by its faces, the one with the most treads on the storey, and of equals the highest:
        /// the architect's model has the finished stair, the structural one its concrete, often in parts. Null when none has a tread there.
        /// </summary>
        public static List<(double Z, List<Vec2> Outline)> Fullest(IEnumerable<List<(double Z, List<Vec2> Outline)>> stairs, double floorM, double? nextFloorM) =>
            stairs.Select(faces => (Faces: faces, Steps: OnStorey(Treads(faces), floorM, nextFloorM).Where(t => !t.IsLanding).ToList())).Where(s => s.Steps.Count > 0)
                .OrderByDescending(s => s.Steps.Count).ThenByDescending(s => s.Steps.Average(t => t.ElevationM)).Select(s => s.Faces).FirstOrDefault();

        /// <summary>Of the furniture in one place, each given by its faces, the largest top there that is not higher than <see cref="HeadroomM"/>; null when there is none.</summary>
        public static (double Z, List<Vec2> Outline)? TopAt(IEnumerable<List<(double Z, List<Vec2> Outline)>> furniture, Vec2 at, double floorM) =>
            furniture.Select(Top).Where(t => t != null && t.Value.Z > floorM && t.Value.Z <= floorM + HeadroomM && (Contains(t.Value.Outline, at) || TaskAreaGeometry.Distance(t.Value.Outline, at) <= ClickM))
                .OrderByDescending(t => Area(t.Value.Outline)).FirstOrDefault();

        /// <summary>The outline around the whole stair in plan.</summary>
        public static List<Vec2> Around(IEnumerable<StairTread> treads) => JobInputBuilder.ConvexHull(treads.SelectMany(t => t.Outline).ToList());

        /// <summary>The highest face that is at least half as large as the largest one: the top of a table, not of a lamp on it.</summary>
        public static (double Z, List<Vec2> Outline)? Top(IEnumerable<(double Z, List<Vec2> Outline)> faces)
        {
            var all = (faces ?? new List<(double, List<Vec2>)>()).Where(f => f.Outline != null && f.Outline.Count >= 3 && Area(f.Outline) >= SmallestM2).ToList();
            if (all.Count == 0) return null;
            double largest = all.Max(f => Area(f.Outline));
            return all.Where(f => Area(f.Outline) >= largest / 2).OrderByDescending(f => f.Z).First();
        }

        /// <summary>
        /// The surface that clicked corners make: two are the opposite corners of a rectangle along <paramref name="right"/>, more go around it.
        /// Null when they enclose nothing or the sides cross.
        /// </summary>
        public static List<Vec2> Drawn(IList<Vec2> corners, Vec2 right)
        {
            var ring = new List<Vec2>();
            foreach (Vec2 p in corners) if (ring.Count == 0 || Vec2.Distance(ring[ring.Count - 1], p) > 1e-3) ring.Add(p);
            if (ring.Count > 2 && Vec2.Distance(ring[0], ring[ring.Count - 1]) <= 1e-3) ring.RemoveAt(ring.Count - 1);
            if (ring.Count == 2)
            {
                Vec2 u = right.LengthSquared > 0.25 ? right.Normalized() : new Vec2(1, 0), d = ring[1] - ring[0];
                Vec2 along = u * Vec2.Dot(d, u);
                ring = new List<Vec2> { ring[0], ring[0] + along, ring[1], ring[1] - along };
            }
            if (ring.Count < 3 || Area(ring) < 0.01) return null;
            for (int i = 0; i < ring.Count; i++)
                for (int k = i + 2; k < ring.Count; k++)
                    if (!(i == 0 && k == ring.Count - 1) && Cross(ring[i], ring[i + 1], ring[k], ring[(k + 1) % ring.Count])) return null;
            return ring;
        }

        // ------------------------------------------------------------------ points

        /// <summary>
        /// Points for an escape route on the stair: on each tread along its front edge, where EN 1838 (annex B) has a stair measured, and along its
        /// middle; without the borders that a route of the tread's width has. <paramref name="centre"/> gets the indices of the points halfway across.
        /// </summary>
        public static List<Vec3> RoutePoints(IEnumerable<StairTread> treads, List<int> centre)
        {
            var points = new List<Vec3>();
            foreach (StairTread t in treads)
            {
                if (t.IsLanding) { points.AddRange(Landing(t, true)); continue; }
                Across(t, out double from, out double to);
                double half = ZoneGeometry.EvaluatedHalfWidth(to - from), middle = (from + to) / 2;
                int n = 2 * (int)Math.Ceiling(half / SpacingM - 1e-9);
                for (int row = 0; row < 2; row++)
                    for (int i = 0; i <= n; i++)
                    {
                        if (!Depth(t, middle - half + 2 * half * i / Math.Max(1, n), out Vec2 front, out Vec2 back)) continue;
                        if (i * 2 == n) centre?.Add(points.Count);
                        points.Add(At(t, row == 0 ? front + (back - front).Normalized() * Math.Min(EdgeM, Vec2.Distance(front, back) / 2) : (front + back) * 0.5));
                    }
            }
            return points;
        }

        /// <summary>Points over the whole stair for an average: a row along the middle of each tread, and the middles of equal cells on the landings.</summary>
        public static List<Vec3> AveragePoints(IEnumerable<StairTread> treads)
        {
            var points = new List<Vec3>();
            foreach (StairTread t in treads)
            {
                if (t.IsLanding) { points.AddRange(Landing(t, false)); continue; }
                Across(t, out double from, out double to);
                int n = Math.Max(2, (int)Math.Ceiling((to - from) / SpacingM - 1e-6));
                for (int i = 0; i < n; i++)
                    if (Depth(t, from + (to - from) * (i + 0.5) / n, out Vec2 front, out Vec2 back)) points.Add(At(t, (front + back) * 0.5));
            }
            return points;
        }

        static IEnumerable<Vec3> Landing(StairTread t, bool withoutBorder)
        {
            List<Vec2> cells = TaskAreaGeometry.Cells(t.Outline);
            if (withoutBorder)
            {
                double width = WallFootprint.FromPoints(t.Outline)?.ThicknessM ?? 0, border = width / 2 - ZoneGeometry.EvaluatedHalfWidth(width);
                cells = cells.Where(p => TaskAreaGeometry.Distance(t.Outline, p) >= border - 1e-6).ToList();
            }
            return cells.Select(p => At(t, p));
        }

        static Vec3 At(StairTread t, Vec2 p) => new Vec3(p.X, p.Y, t.ElevationM);

        /// <summary>From where to where a tread reaches across the way up.</summary>
        static void Across(StairTread t, out double from, out double to)
        {
            var v = new Vec2(-t.Up.Y, t.Up.X);
            from = t.Outline.Min(p => Vec2.Dot(p, v));
            to = t.Outline.Max(p => Vec2.Dot(p, v));
        }

        /// <summary>The front and back edge of a tread at <paramref name="at"/> across the way up; false where it has no depth.</summary>
        static bool Depth(StairTread t, double at, out Vec2 front, out Vec2 back)
        {
            Vec2 u = t.Up, v = new Vec2(-u.Y, u.X);
            double low = double.MaxValue, high = double.MinValue;
            for (int i = 0; i < t.Outline.Count; i++)
            {
                Vec2 a = t.Outline[i], b = t.Outline[(i + 1) % t.Outline.Count];
                double va = Vec2.Dot(a, v) - at, vb = Vec2.Dot(b, v) - at;
                if (va > 0 == vb > 0) continue;
                double s = Vec2.Dot(a + (b - a) * (va / (va - vb)), u);
                low = Math.Min(low, s);
                high = Math.Max(high, s);
            }
            front = u * low + v * at;
            back = u * high + v * at;
            return high - low > 0.02;
        }

        // ------------------------------------------------------------------ light

        /// <summary>
        /// Whether a luminaire that belongs to the level the stair leads to lights it: it hangs over the stair itself, where the slab between
        /// the levels is open.
        /// </summary>
        public static bool IsLitFrom(ICollection<StairTread> treads, Vec3 luminaire, double levelM)
        {
            const double near = 0.3;
            var p = new Vec2(luminaire.X, luminaire.Y);
            return treads.Count > 0 && levelM > treads.Min(t => t.ElevationM) - 0.5 && levelM <= treads.Max(t => t.ElevationM) + HighestRiseM + 0.05 &&
                   treads.Any(t => Contains(t.Outline, p) || TaskAreaGeometry.Distance(t.Outline, p) <= near);
        }

        /// <summary>The height of the tread nearest to a place in plan, metres in the model.</summary>
        public static double ElevationUnder(IEnumerable<StairTread> treads, Vec2 p) =>
            treads.OrderBy(t => Contains(t.Outline, p) ? 0 : TaskAreaGeometry.Distance(t.Outline, p)).ThenByDescending(t => t.ElevationM).First().ElevationM;

        /// <summary>
        /// The height of the step that stands on a place of the floor, metres in the model; null where there is none or where one can walk
        /// under it.
        /// </summary>
        public static double? StepOver(IEnumerable<StairTread> treads, Vec2 p, double floorM) =>
            treads.Where(t => t.ElevationM > floorM && t.ElevationM < floorM + HeadroomM && Contains(t.Outline, p)).Select(t => (double?)t.ElevationM).Max();

        internal static bool Contains(List<Vec2> ring, Vec2 p)
        {
            bool inside = false;
            for (int i = 0, k = ring.Count - 1; i < ring.Count; k = i++)
            {
                Vec2 a = ring[i], b = ring[k];
                if (a.Y > p.Y != b.Y > p.Y && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
            }
            return inside;
        }

        // ------------------------------------------------------------------ plane geometry

        static double Area(List<Vec2> ring) => new RoomPolygon { Vertices = ring }.Area;

        /// <summary>The middle of a face's smallest box: a point on it also when its corners are uneven.</summary>
        static Vec2 Middle(List<Vec2> ring)
        {
            WallPiece box = WallFootprint.FromPoints(ring);
            return box == null ? ring[0] : (box.Start + box.End) * 0.5;
        }

        static double Gap(List<Vec2> a, List<Vec2> b)
        {
            for (int i = 0; i < a.Count; i++)
                for (int k = 0; k < b.Count; k++)
                    if (Cross(a[i], a[(i + 1) % a.Count], b[k], b[(k + 1) % b.Count])) return 0;
            if (b.Any(p => Contains(a, p)) || a.Any(p => Contains(b, p))) return 0;
            return Math.Min(a.Min(p => TaskAreaGeometry.Distance(b, p)), b.Min(p => TaskAreaGeometry.Distance(a, p)));
        }

        internal static bool Cross(Vec2 a, Vec2 b, Vec2 c, Vec2 d)
        {
            double Side(Vec2 p, Vec2 q, Vec2 r) => Vec2.Cross(q - p, r - p);
            return Side(a, b, c) * Side(a, b, d) < -1e-12 && Side(c, d, a) * Side(c, d, b) < -1e-12;
        }
    }

    /// <summary>
    /// What a stair keeps in the shade: light does not go through its treads, landings and risers. Steps without risers are taken as closed,
    /// which never gives too high a value.
    /// </summary>
    public class StairShade
    {
        readonly List<Vec2> _ring;
        readonly double _x1, _y1, _x2, _y2, _bottom, _top;

        StairShade(StairTread t)
        {
            _ring = t.Outline;
            _x1 = _ring.Min(p => p.X); _x2 = _ring.Max(p => p.X);
            _y1 = _ring.Min(p => p.Y); _y2 = _ring.Max(p => p.Y);
            // A step is a block as high as its riser, so that no light gets in between it and the tread below
            _top = t.ElevationM - 1e-6;
            _bottom = t.ElevationM - Math.Max(0.01, t.RiseM) + 1e-6;
        }

        public static List<StairShade> Of(IEnumerable<StairTread> treads) => (treads ?? new List<StairTread>()).Select(t => new StairShade(t)).ToList();

        /// <summary>Whether one of them is between the light and a point below it. A step does not shade what is on it.</summary>
        public static bool IsBlocked(Vec3 light, Vec3 point, List<StairShade> shades)
        {
            if (shades == null) return false;
            double drop = light.Z - point.Z;
            if (drop <= 1e-6) return false;
            foreach (StairShade s in shades)
            {
                // The part of the way that is at the step's height
                double low = Math.Max(0, (s._bottom - point.Z) / drop), high = Math.Min(1, (s._top - point.Z) / drop);
                if (low >= high) continue;
                Vec2 At(double t) => new Vec2(point.X + (light.X - point.X) * t, point.Y + (light.Y - point.Y) * t);
                Vec2 a = At(low), b = At(high);
                if (Math.Max(a.X, b.X) <= s._x1 || Math.Min(a.X, b.X) >= s._x2 || Math.Max(a.Y, b.Y) <= s._y1 || Math.Min(a.Y, b.Y) >= s._y2) continue;
                if (StairGeometry.Contains(s._ring, a) || StairGeometry.Contains(s._ring, b)) return true;
                for (int i = 0; i < s._ring.Count; i++)
                    if (StairGeometry.Cross(a, b, s._ring[i], s._ring[(i + 1) % s._ring.Count])) return true;
            }
            return false;
        }
    }
}
