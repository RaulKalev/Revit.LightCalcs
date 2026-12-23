using System;
using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Domain
{
    /// <summary>
    /// A part of a room where the work is done, such as a desk (EN 12464-1): the average and the uniformity are judged there and
    /// on the strip around it instead of over the whole room. Belongs to normal lighting (<see cref="NormalLighting.TaskAreas"/>) or
    /// to an outdoor area (<see cref="ExteriorLighting.TaskAreas"/>);
    /// escape routes and open areas are <see cref="CalculationZone"/>s.
    /// </summary>
    public class TaskArea
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";

        /// <summary>Closed outline (the last vertex joins the first), metres in project coordinates.</summary>
        public List<Vec2> Outline { get; set; } = new List<Vec2>();

        /// <summary>Height above the floor, metres; null = the height of the area's calculation grid.</summary>
        public double? HeightM { get; set; }

        /// <summary>What this task needs; null = what is required of the area. They do not change the calculation.</summary>
        public double? RequiredAverageLx { get; set; }
        public double? RequiredUniformity { get; set; }

        public TaskArea Clone()
        {
            var c = (TaskArea)MemberwiseClone();
            c.Outline = new List<Vec2>(Outline ?? new List<Vec2>());
            return c;
        }

        internal void Normalise()
        {
            if (string.IsNullOrEmpty(Id)) Id = Guid.NewGuid().ToString("N");
            Name = Name ?? "";
            Outline = Outline ?? new List<Vec2>();
            if (!(HeightM >= 0 && HeightM <= 10)) HeightM = null;
            if (!(RequiredAverageLx > 0)) RequiredAverageLx = null;
            if (!(RequiredUniformity > 0 && RequiredUniformity <= 1)) RequiredUniformity = null;
        }
    }

    /// <summary>The calculation points of a task area and of the strip around it.</summary>
    public class TaskAreaPoints
    {
        /// <summary>The room most of the points are in; -1 when none is in a room.</summary>
        public int RoomIndex { get; set; } = -1;
        public List<Vec2> Task { get; } = new List<Vec2>();
        public List<Vec2> Surrounding { get; } = new List<Vec2>();

        /// <summary>Points of the task area itself that are in no room, or in another one; they are not calculated.</summary>
        public int OutsideCount { get; set; }
    }

    public static class TaskAreaGeometry
    {
        /// <summary>Width of the immediate surroundings (EN 12464-1: at least 0.5 m).</summary>
        public const double SurroundingM = 0.5;

        /// <summary>Largest distance between points; a small area gets closer ones by the standard's grid formula.</summary>
        public const double SpacingM = 0.25;

        public static double AreaM2(TaskArea a) => a?.Outline == null || a.Outline.Count < 3 ? 0 : new RoomPolygon { Vertices = a.Outline }.Area;

        /// <summary>
        /// Points in the middle of equal cells along the area's longest side. What belongs to one of <paramref name="all"/> is no
        /// surroundings of another, and light behind a wall is none either: both parts keep to the area's room.
        /// </summary>
        public static TaskAreaPoints Points(TaskArea area, IEnumerable<TaskArea> all, IList<RoomPolygon> rooms) => Points(area, all, rooms, SurroundingM, SpacingM);

        /// <summary>The same with a strip of <paramref name="stripM"/> and points at most <paramref name="spacingM"/> apart, as outdoors.</summary>
        public static TaskAreaPoints Points(TaskArea area, IEnumerable<TaskArea> all, IList<RoomPolygon> rooms, double stripM, double spacingM)
        {
            var set = new TaskAreaPoints();
            if (!(AreaM2(area) > 1e-4)) return set;
            var self = new RoomPolygon { Vertices = area.Outline };
            List<RoomPolygon> others = (all ?? new List<TaskArea>()).Where(o => o != null && o.Id != area.Id && AreaM2(o) > 1e-4)
                .Select(o => new RoomPolygon { Vertices = o.Outline }).ToList();
            var inRoom = new List<(Vec2 At, int Room, bool Task)>();
            foreach (Vec2 p in Grid(area.Outline, stripM, spacingM))
            {
                bool task = self.ContainsPoint(p);
                if (!task && (Distance(area.Outline, p) > stripM + 1e-9 || others.Any(o => o.ContainsPoint(p)))) continue;
                int room = -1;
                for (int r = 0; rooms != null && r < rooms.Count && room < 0; r++) if (rooms[r].ContainsPoint(p)) room = r;
                inRoom.Add((p, room, task));
            }
            set.RoomIndex = inRoom.Where(p => p.Task && p.Room >= 0).GroupBy(p => p.Room).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).DefaultIfEmpty(-1).First();
            foreach (var p in inRoom)
            {
                if (p.Room >= 0 && p.Room == set.RoomIndex) (p.Task ? set.Task : set.Surrounding).Add(p.At);
                else if (p.Task) set.OutsideCount++;
            }
            return set;
        }

        /// <summary>The middles of the cells that <see cref="Points"/> lays over an outline, without the strip around it.</summary>
        public static List<Vec2> Cells(List<Vec2> outline)
        {
            var area = new TaskArea { Outline = outline };
            return AreaM2(area) > 1e-4 ? Grid(area.Outline, 0, SpacingM).Where(new RoomPolygon { Vertices = outline }.ContainsPoint).ToList() : new List<Vec2>();
        }

        /// <summary>The middles of equal cells along the longest side of an outline's bounding rectangle, and of the strip around it.</summary>
        static IEnumerable<Vec2> Grid(List<Vec2> outline, double stripM, double spacingM)
        {
            Vec2 u = LongestSide(outline), v = new Vec2(-u.Y, u.X);
            double u0 = outline.Min(p => Vec2.Dot(p, u)), v0 = outline.Min(p => Vec2.Dot(p, v));
            double lu = outline.Max(p => Vec2.Dot(p, u)) - u0, lv = outline.Max(p => Vec2.Dot(p, v)) - v0;
            double spacing = Math.Min(spacingM, NormalLighting.LargestGridSpacingM(lu, lv));
            int nu = Math.Max(2, (int)Math.Ceiling(lu / spacing - 1e-6)), nv = Math.Max(2, (int)Math.Ceiling(lv / spacing - 1e-6));
            // The strip is divided on its own, so that whole cells fill it
            List<double> us = Middles(lu, nu, spacing, stripM), vs = Middles(lv, nv, spacing, stripM);
            foreach (double a in us)
                foreach (double b in vs) yield return u * (u0 + a) + v * (v0 + b);
        }

        /// <summary>
        /// The outlines that lines picked in any order enclose, one for each group of lines that join: several desks can be
        /// picked at once. <paramref name="open"/> counts the groups that enclose nothing.
        /// </summary>
        public static List<List<Vec2>> Outlines(IEnumerable<WallSegment2D> segments, out int open)
        {
            const double near = 0.02;
            List<WallSegment2D> left = (segments ?? new List<WallSegment2D>()).Where(s => Vec2.Distance(s.Start, s.End) > 1e-3).ToList();
            var outlines = new List<List<Vec2>>();
            open = 0;
            while (left.Count > 0)
            {
                var group = new List<WallSegment2D> { left[0] };
                left.RemoveAt(0);
                for (int i = 0; i < group.Count; i++)
                    foreach (WallSegment2D s in left.Where(s => new[] { s.Start, s.End }.Any(e => Vec2.Distance(e, group[i].Start) <= near || Vec2.Distance(e, group[i].End) <= near)).ToList())
                    {
                        group.Add(s);
                        left.Remove(s);
                    }
                // Every corner joins exactly two lines, or they do not run once around one area
                bool closed = group.Count >= 3 && group.SelectMany(s => new[] { s.Start, s.End }).All(p => group.Count(s => Vec2.Distance(s.Start, p) <= near) + group.Count(s => Vec2.Distance(s.End, p) <= near) == 2);
                if (!closed) { open++; continue; }
                var ring = new List<Vec2> { group[0].Start };
                Vec2 end = group[0].End;
                group.RemoveAt(0);
                while (group.Count > 0)
                {
                    ring.Add(end);
                    WallSegment2D next = group.First(s => Vec2.Distance(s.Start, end) <= near || Vec2.Distance(s.End, end) <= near);
                    end = Vec2.Distance(next.Start, end) <= near ? next.End : next.Start;
                    group.Remove(next);
                }
                outlines.Add(ring);
            }
            return outlines;
        }

        /// <summary>Middles of <paramref name="cells"/> cells over a length and of those of the strip before and after it.</summary>
        static List<double> Middles(double length, int cells, double spacing, double stripM)
        {
            int strip = (int)Math.Ceiling(stripM / spacing - 1e-6);
            double d = length / cells, s = strip > 0 ? stripM / strip : 0;
            return Enumerable.Range(0, strip).Select(i => -stripM + (i + 0.5) * s)
                .Concat(Enumerable.Range(0, cells).Select(i => (i + 0.5) * d))
                .Concat(Enumerable.Range(0, strip).Select(i => length + (i + 0.5) * s)).ToList();
        }

        static Vec2 LongestSide(List<Vec2> ring)
        {
            Vec2 best = new Vec2(1, 0);
            double longest = 1e-9;
            for (int i = 0; i < ring.Count; i++)
            {
                Vec2 d = ring[(i + 1) % ring.Count] - ring[i];
                if (d.Length > longest + 1e-9) { longest = d.Length; best = d.Normalized(); }
            }
            return best;
        }

        static double Distance(List<Vec2> ring, Vec2 p)
        {
            double best = double.MaxValue;
            for (int i = 0; i < ring.Count; i++)
            {
                Vec2 a = ring[i], ab = ring[(i + 1) % ring.Count] - a;
                double t = ab.LengthSquared > 1e-18 ? Math.Max(0, Math.Min(1, Vec2.Dot(p - a, ab) / ab.LengthSquared)) : 0;
                best = Math.Min(best, Vec2.Distance(p, a + ab * t));
            }
            return best;
        }
    }
}
