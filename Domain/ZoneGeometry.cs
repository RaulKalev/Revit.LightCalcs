using System;
using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Domain
{
    /// <summary>The calculation points of one zone, on the floor or at the height of the work. Kept apart from the room grid, which is uniform.</summary>
    public class ZonePointSet
    {
        public string ZoneId { get; set; } = "";
        public List<ReceiverPoint> Points { get; set; } = new List<ReceiverPoint>();

        /// <summary>Indices into <see cref="Points"/> of the points on an escape route's centre line; empty for areas.</summary>
        public List<int> CentreLine { get; set; } = new List<int>();

        /// <summary>Direction the points' surface faces; null for the floor.</summary>
        public Vec3? Normal { get; set; }

        /// <summary>How many points lie outside the area's boundary (they are calculated all the same).</summary>
        public int OutsideCount { get; set; }
    }

    /// <summary>
    /// The part of a zone that EN 1838:2024 evaluates, and the calculation points on it. An escape route up to 2 m wide is
    /// evaluated without a quarter of its width along each side, a wider one without 0.5 m along each side; an open area
    /// without a 0.5 m border. The points reach the edges of the evaluated part, where the lowest values are. A high-risk task
    /// area is evaluated whole, at the height of the work, with points in the middle of equal cells as on the task areas of normal
    /// lighting, and so is a calculation surface: a machine often stands against a wall, and a point on its edge would lie in the wall.
    /// </summary>
    public static class ZoneGeometry
    {
        /// <summary>Border of an open area, and of each side of a route wider than <see cref="WideRouteM"/>, that is not evaluated.</summary>
        public const double BorderM = 0.5;

        /// <summary>Widest route of which the middle half is evaluated.</summary>
        public const double WideRouteM = 2.0;

        /// <summary>
        /// Largest distance between points. At 0.5 m the lowest value of the test corridor, in the edge of a wall's shadow,
        /// was missed by 19 %.
        /// </summary>
        public const double SpacingM = 0.25;

        const double Same = 1e-3;

        /// <summary>Half the evaluated width of an escape route <paramref name="widthM"/> wide.</summary>
        public static double EvaluatedHalfWidth(double widthM) =>
            widthM <= 0 ? 0 : widthM <= WideRouteM ? widthM / 4 : widthM / 2 - BorderM;

        /// <summary>Whether the zone has what it needs to be evaluated (a route: a line and a width; an area: an outline; a high-risk one its height too).</summary>
        public static bool IsComplete(CalculationZone z) =>
            z != null && (z.Kind == ZoneKind.Place ? z.CentreLine?.Count > 0
                : z.Kind == ZoneKind.Equipment ? z.HeightM > 0 && Clean(z.CentreLine, false).Count >= 2
                : z.Kind == ZoneKind.EscapeRoute ? z.WidthM > 0 && Clean(z.CentreLine, false).Count >= 2
                : z.Kind == ZoneKind.Stairs ? z.Treads?.Count > 0
                : z.Kind == ZoneKind.HighRiskTaskArea && z.TaskHeightM == null ? false
                : Clean(z.Outline, true).Count >= 3);

        /// <summary>
        /// The point in front of equipment, moved so that it faces squarely away from the wall it hangs on: Revit's
        /// snapping can turn a short click by 30°, which changed a result by 38 %. The click only chooses the side, and in a corner the
        /// wall. A wall counts within 0.3 m; without one <paramref name="front"/> stays as it is.
        /// </summary>
        public static Vec2 SquareToWall(Vec2 at, Vec2 front, IEnumerable<WallSegment2D> walls)
        {
            const double nearM = 0.3;
            double length = Vec2.Distance(at, front), squarest = 0.1;                    // a click along the wall chooses no side
            Vec2 clicked = (front - at).Normalized(), best = front;
            foreach (WallSegment2D w in walls ?? new List<WallSegment2D>())
            {
                Vec2 line = w.End - w.Start;
                if (line.Length < Same) continue;
                double t = Math.Max(0, Math.Min(1, Vec2.Dot(at - w.Start, line) / line.LengthSquared));
                double d = Vec2.Distance(at, w.Start + line * t);
                if (d > nearM) continue;
                Vec2 across = new Vec2(-line.Y, line.X).Normalized();
                double along = Vec2.Dot(across, clicked);
                if (Math.Abs(along) <= squarest) continue;
                squarest = Math.Abs(along);
                best = at + across * (Math.Sign(along) * length);
            }
            return best;
        }

        /// <summary>Length of a route's centre line, metres.</summary>
        public static double Length(IList<Vec2> line)
        {
            double sum = 0;
            for (int i = 1; line != null && i < line.Count; i++) sum += Vec2.Distance(line[i - 1], line[i]);
            return sum;
        }

        /// <summary>The points of <paramref name="zone"/>, or none when it is not complete or too narrow.</summary>
        public static ZonePointSet Points(CalculationZone zone, IList<RoomPolygon> rooms)
        {
            var set = new ZonePointSet { ZoneId = zone?.Id ?? "" };
            if (!IsComplete(zone)) return set;
            rooms = rooms ?? new List<RoomPolygon>();
            if (zone.Kind == ZoneKind.Place || zone.Kind == ZoneKind.Equipment)
            {
                Vec2 at = zone.CentreLine[0];
                int under = RoomAt(rooms, at, out bool away);
                double z = (under >= 0 ? rooms[under].FloorElevationM : 0) + (zone.Kind == ZoneKind.Equipment ? zone.HeightM : 0);
                set.Points.Add(new ReceiverPoint(new Vec3(at.X, at.Y, z), 0) { RoomIndex = under });
                set.OutsideCount = away ? 1 : 0;
                if (zone.Kind == ZoneKind.Equipment)
                {
                    Vec2 front = (Clean(zone.CentreLine, false)[1] - at).Normalized();
                    set.Normal = new Vec3(front.X, front.Y, 0);
                }
                return set;
            }

            if (zone.Kind == ZoneKind.Stairs)
            {
                foreach (Vec3 p in StairGeometry.RoutePoints(zone.Treads, set.CentreLine))
                {
                    int under = RoomAt(rooms, new Vec2(p.X, p.Y), out bool away);
                    if (away) set.OutsideCount++;
                    set.Points.Add(new ReceiverPoint(p, set.Points.Count) { RoomIndex = under });
                }
                return set;
            }

            var plan = new List<Vec2>();
            var seen = new HashSet<(long, long)>();
            bool Add(Vec2 p)
            {
                // A column takes its floor out of the zone; its points would only be dark. An enclosed room is a hole too, in the
                // open area around it, but its floor counts
                if (!rooms.Any(r => r.ContainsPoint(p)) && rooms.Any(r => r.Holes != null && r.Holes.Any(h => InHole(h, p)))) return false;
                if (!seen.Add(((long)Math.Round(p.X / Same), (long)Math.Round(p.Y / Same)))) return false;
                plan.Add(p);
                return true;
            }

            if (zone.Kind == ZoneKind.EscapeRoute)
            {
                List<Vec2> line = Clean(zone.CentreLine, false);
                // The centre line first, so a point it shares with the band counts as one of its own
                for (int i = 1; i < line.Count; i++)
                    foreach (double s in Steps(0, Vec2.Distance(line[i - 1], line[i]), SpacingM))
                        if (Add(line[i - 1] + (line[i] - line[i - 1]).Normalized() * s)) set.CentreLine.Add(plan.Count - 1);
                double half = EvaluatedHalfWidth(zone.WidthM);
                for (int i = 1; i < line.Count; i++) foreach (Vec2 p in Band(line, i, half)) Add(p);
            }
            else if (zone.Kind == ZoneKind.HighRiskTaskArea || zone.Kind == ZoneKind.General)
            {
                foreach (Vec2 p in TaskAreaGeometry.Cells(Clean(zone.Outline, true))) Add(p);
            }
            else
            {
                foreach (Vec2 p in Core(Clean(zone.Outline, true))) Add(p);
            }

            double above = zone.Kind == ZoneKind.HighRiskTaskArea || zone.Kind == ZoneKind.General ? zone.TaskHeightM ?? 0 : 0;
            foreach (Vec2 p in plan)
            {
                int room = RoomAt(rooms, p, out bool outside);
                if (outside) set.OutsideCount++;
                double floor = room >= 0 ? rooms[room].FloorElevationM : 0;
                set.Points.Add(new ReceiverPoint(new Vec3(p.X, p.Y, floor + above), set.Points.Count) { RoomIndex = room });
            }
            return set;
        }

        /// <summary>
        /// The strip <paramref name="half"/> to each side of a centre line as one outline, corners mitred. For drawing.
        /// </summary>
        public static List<Vec2> Strip(IEnumerable<Vec2> centreLine, double half)
        {
            List<Vec2> line = Clean(centreLine, false);
            var left = new List<Vec2>();
            var right = new List<Vec2>();
            if (line.Count < 2 || half <= 0) return left;
            for (int i = 0; i < line.Count; i++)
            {
                Vec2 a = (line[Math.Max(1, i)] - line[Math.Max(1, i) - 1]).Normalized();
                int k = Math.Min(line.Count - 1, i + 1);
                Vec2 b = (line[k] - line[k - 1]).Normalized();
                Vec2 na = new Vec2(-a.Y, a.X), nb = new Vec2(-b.Y, b.X), n = na + nb;
                // Offset to the corner of the two edges, not further than 2 x the half width on a sharp turn
                double cos2 = n.LengthSquared / 4;
                Vec2 o = cos2 > 0.25 ? n * (half / (2 * cos2)) : (n.LengthSquared > 1e-9 ? n.Normalized() * (2 * half) : na * half);
                left.Add(line[i] + o);
                right.Add(line[i] - o);
            }
            right.Reverse();
            left.AddRange(right);
            return left;
        }

        /// <summary>
        /// The outline of an open area moved in by the border, corners mitred. For drawing: on a concave or very narrow
        /// outline it can differ a little from where the points are. Empty when nothing is left.
        /// </summary>
        public static List<Vec2> CoreOutline(IEnumerable<Vec2> outline)
        {
            List<Vec2> ring = Clean(outline, true);
            var result = new List<Vec2>();
            if (ring.Count < 3) return result;
            double area = new RoomPolygon { Vertices = ring }.SignedArea, turn = area >= 0 ? 1 : -1;
            for (int i = 0; i < ring.Count; i++)
            {
                Vec2 a = (ring[i] - ring[(i + ring.Count - 1) % ring.Count]).Normalized(), b = (ring[(i + 1) % ring.Count] - ring[i]).Normalized();
                Vec2 na = new Vec2(-a.Y, a.X) * turn, nb = new Vec2(-b.Y, b.X) * turn, n = na + nb;
                double k = n.LengthSquared / 2;
                result.Add(ring[i] + (k > 0.1 ? n * (BorderM / k) : na * BorderM));
            }
            double inner = new RoomPolygon { Vertices = result }.SignedArea;
            return inner * turn > 0 && Math.Abs(inner) < Math.Abs(area) ? result : new List<Vec2>();
        }

        /// <summary>
        /// The centre line through lines picked in any order and direction, end to end within
        /// <paramref name="toleranceM"/>; null when they do not form one line without branches.
        /// </summary>
        public static List<Vec2> Chain(IEnumerable<WallSegment2D> segments, double toleranceM = 0.05)
        {
            var left = segments.Where(s => Vec2.Distance(s.Start, s.End) > Same).Select(s => (A: s.Start, B: s.End)).ToList();
            if (left.Count == 0) return null;
            int Ends(Vec2 p) => left.Sum(s => (Near(s.A, p) ? 1 : 0) + (Near(s.B, p) ? 1 : 0));
            bool Near(Vec2 a, Vec2 b) => Vec2.Distance(a, b) <= toleranceM;

            var free = left.SelectMany(s => new[] { s.A, s.B }).Where(p => Ends(p) == 1).ToList();
            if (free.Count != 2 || left.Any(s => Ends(s.A) > 2 || Ends(s.B) > 2)) return null;
            var line = new List<Vec2> { free[0] };
            while (left.Count > 0)
            {
                Vec2 end = line[line.Count - 1];
                int i = left.FindIndex(s => Near(s.A, end) || Near(s.B, end));
                if (i < 0) return null;
                line.Add(Near(left[i].A, end) ? left[i].B : left[i].A);
                left.RemoveAt(i);
            }
            return Clean(line, false);
        }

        // ------------------------------------------------------------------ points

        /// <summary>Points of segment i of a route's evaluated band, reaching into the corner at each bend.</summary>
        static IEnumerable<Vec2> Band(List<Vec2> line, int i, double half)
        {
            Vec2 a = line[i - 1], u = (line[i] - a).Normalized(), n = new Vec2(-u.Y, u.X);
            double length = Vec2.Distance(a, line[i]);
            double before = i > 1 ? Reach(line[i - 1] - line[i - 2], u, half) : 0;
            double after = i < line.Count - 1 ? Reach(u, line[i + 1] - line[i], half) : 0;
            List<double> along = Steps(0, length, SpacingM), across = Steps(-half, half, SpacingM);
            if (before > Same) along.InsertRange(0, Steps(-before, 0, SpacingM));
            if (after > Same) along.AddRange(Steps(length, length + after, SpacingM));
            foreach (double s in along)
                foreach (double w in across)
                {
                    Vec2 p = a + u * s + n * w;
                    // Past a bend only what the neighbouring segment's band also covers
                    if (s < -Same && !InBand(line[i - 2], line[i - 1], p, half)) continue;
                    if (s > length + Same && !InBand(line[i], line[i + 1], p, half)) continue;
                    yield return p;
                }
        }

        /// <summary>How far a band runs on past a bend to fill its outer corner.</summary>
        static double Reach(Vec2 from, Vec2 to, double half)
        {
            from = from.Normalized();
            to = to.Normalized();
            double turn = Math.Abs(Math.Atan2(Vec2.Cross(from, to), Vec2.Dot(from, to)));
            return half * Math.Min(1, Math.Tan(Math.Min(turn, Math.PI * 0.75) / 2));
        }

        static bool InBand(Vec2 a, Vec2 b, Vec2 p, double half) =>
            Math.Abs(Vec2.Cross((b - a).Normalized(), p - a)) <= half + 1e-6;

        /// <summary>A grid over the area inside the border, and points along the border's inner edge.</summary>
        static IEnumerable<Vec2> Core(List<Vec2> outline)
        {
            var area = new RoomPolygon { Vertices = outline };
            Vec2 min = area.BoundsMin, max = area.BoundsMax;
            foreach (double x in Steps(min.X + BorderM, max.X - BorderM, SpacingM))
                foreach (double y in Steps(min.Y + BorderM, max.Y - BorderM, SpacingM))
                {
                    var p = new Vec2(x, y);
                    if (Inside(area, p)) yield return p;
                }
            double turn = area.SignedArea >= 0 ? 1 : -1;
            for (int i = 0; i < outline.Count; i++)
            {
                Vec2 a = outline[i], b = outline[(i + 1) % outline.Count], u = (b - a).Normalized();
                Vec2 inward = new Vec2(-u.Y, u.X) * (turn * BorderM);
                foreach (double s in Steps(0, Vec2.Distance(a, b), SpacingM))
                {
                    Vec2 p = a + u * s + inward;
                    if (Inside(area, p)) yield return p;
                }
            }
        }

        static bool Inside(RoomPolygon area, Vec2 p) =>
            area.ContainsPoint(p) && DistanceToRing(area.Vertices, p) >= BorderM - 1e-6;

        /// <summary>Values from <paramref name="from"/> to <paramref name="to"/>, both included, at most <paramref name="step"/> apart.</summary>
        static List<double> Steps(double from, double to, double step)
        {
            var list = new List<double>();
            if (to < from - 1e-9) return list;
            // An even number of steps, so the middle is always one of them
            int n = 2 * (int)Math.Ceiling((to - from) / (2 * step) - 1e-9);
            if (n < 1) { list.Add((from + to) / 2); return list; }
            for (int i = 0; i <= n; i++) list.Add(from + (to - from) * i / n);
            return list;
        }

        static bool InHole(List<Vec2> hole, Vec2 p) => new RoomPolygon { Vertices = hole }.ContainsPoint(p);

        /// <summary>The room under a point, else the nearest one; <paramref name="outside"/> when it is not in or at the edge of any.</summary>
        static int RoomAt(IList<RoomPolygon> rooms, Vec2 p, out bool outside)
        {
            outside = false;
            for (int i = 0; i < rooms.Count; i++) if (rooms[i].ContainsPoint(p)) return i;
            int best = -1;
            double nearest = double.MaxValue;
            for (int i = 0; i < rooms.Count; i++)
            {
                if (rooms[i].Vertices.Count < 2) continue;
                double d = DistanceToRing(rooms[i].Vertices, p);
                if (d < nearest) { nearest = d; best = i; }
            }
            outside = nearest > 0.05;
            return best;
        }

        static double DistanceToRing(List<Vec2> ring, Vec2 p)
        {
            double best = double.MaxValue;
            for (int i = 0; i < ring.Count; i++)
            {
                Vec2 a = ring[i], ab = ring[(i + 1) % ring.Count] - a;
                double len2 = ab.LengthSquared;
                double t = len2 > 1e-18 ? Math.Max(0, Math.Min(1, Vec2.Dot(p - a, ab) / len2)) : 0;
                best = Math.Min(best, Vec2.Distance(p, a + ab * t));
            }
            return best;
        }

        /// <summary>The points without repeats (and, for a closed ring, without a last point on the first).</summary>
        static List<Vec2> Clean(IEnumerable<Vec2> points, bool closed)
        {
            var list = new List<Vec2>();
            foreach (Vec2 p in points ?? Enumerable.Empty<Vec2>())
                if (list.Count == 0 || Vec2.Distance(list[list.Count - 1], p) > Same) list.Add(p);
            if (closed && list.Count > 1 && Vec2.Distance(list[0], list[list.Count - 1]) <= Same) list.RemoveAt(list.Count - 1);
            return list;
        }
    }
}
