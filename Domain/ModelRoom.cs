using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace LightCalcs.Domain
{
    /// <summary>One straight piece of a Revit room's boundary and what bounds the room there.</summary>
    public class ModelRoomEdge
    {
        public Vec2 A { get; set; }
        public Vec2 B { get; set; }

        /// <summary>Wall type name, column type name or <see cref="ModelRooms.SeparationName"/>: the row of the walls table.</summary>
        public string ElementName { get; set; } = "";

        /// <summary>First guess of the wall type; <see cref="WallKind.Open"/> for a room separation line.</summary>
        public WallKind Kind { get; set; } = WallKind.Solid;

        /// <summary>True for a column.</summary>
        public bool IsObstacle { get; set; }
    }

    /// <summary>A Revit Room (of the open model or a link) as plain data, in metres and project coordinates.</summary>
    public class ModelRoom
    {
        /// <summary>Identifies the room when it is read again (<see cref="ModelRooms.Key"/>).</summary>
        public string Key { get; set; } = "";

        public string Number { get; set; } = "";
        public string Name { get; set; } = "";
        public string LevelName { get; set; } = "";

        /// <summary>The linked model the room is in; empty for the open model.</summary>
        public string SourceName { get; set; } = "";

        public double FloorElevationM { get; set; }

        /// <summary>Elevation of the room's level; the floor differs from it by the room's base offset. Null when not known.</summary>
        public double? LevelElevationM { get; set; }

        /// <summary>Area Revit reports (m²).</summary>
        public double AreaM2 { get; set; }

        /// <summary>Closed loops at the wall faces: the outline and the free-standing walls, columns and shafts inside it.</summary>
        public List<List<ModelRoomEdge>> Loops { get; set; } = new List<List<ModelRoomEdge>>();

        /// <summary>"104 Corridor".</summary>
        public string Title => ModelRooms.Title(Number, Name);

        /// <summary>The room as an analysis boundary: its largest loop with the others cut out; null when it has no outline.</summary>
        public RoomPolygon ToPolygon()
        {
            var rings = Loops.Select(ModelRooms.Ring).Where(r => r.Count >= 3)
                .OrderByDescending(r => Math.Abs(ModelRooms.SignedArea(r))).ToList();
            if (rings.Count == 0 || Math.Abs(ModelRooms.SignedArea(rings[0])) < 1e-3) return null;
            if (ModelRooms.SignedArea(rings[0]) < 0) rings[0].Reverse();
            return new RoomPolygon
            {
                Vertices = rings[0],
                Holes = rings.Skip(1).Where(r => Math.Abs(ModelRooms.SignedArea(r)) > 1e-4).ToList(),
                FloorElevationM = FloorElevationM,
                LevelElevationM = LevelElevationM,
                Name = Title,
                ModelRoomKey = Key
            };
        }
    }

    /// <summary>A storey rooms can be listed for: a level of the open model, or one of a link that no level of it matches.</summary>
    public class ModelLevel
    {
        public string Name { get; set; } = "";
        public double ElevationM { get; set; }

        /// <summary>Enclosed rooms on it, links included.</summary>
        public int Rooms { get; set; }
    }

    /// <summary>Revit-free rules for rooms read from the model: walls from their boundaries, order, floor and phase.</summary>
    public static class ModelRooms
    {
        /// <summary>Walls table row of the room separation lines (a room bounded by no wall there).</summary>
        public const string SeparationName = "Room separation";

        /// <summary>
        /// Walls table row of the outline of rooms that only separation lines enclose. Such lines are drawn where the walls are in
        /// a linked model without room bounding (an IFC), so they count as solid walls until the user says otherwise.
        /// </summary>
        public const string OutlineName = "Room outline without walls";

        /// <summary>A room is on a plan's floor when its level is this close to the plan's (linked levels are rarely exactly equal).</summary>
        public const double FloorToleranceM = 1.0;

        /// <summary>Boundary pieces lie on the wall face, so their thickness only serves drawing (as for detail lines).</summary>
        private const double EdgeThicknessM = 0.1;

        /// <summary>Key of a room: the link instance's unique id (empty for the open model) and the room's.</summary>
        public static string Key(string linkUniqueId, string roomUniqueId) => (linkUniqueId ?? "") + "|" + roomUniqueId;

        /// <summary>Splits a <see cref="Key"/>; false when it is not one.</summary>
        public static bool TryParseKey(string key, out string linkUniqueId, out string roomUniqueId)
        {
            int k = (key ?? "").IndexOf('|');
            linkUniqueId = k > 0 ? key.Substring(0, k) : "";
            roomUniqueId = k >= 0 ? key.Substring(k + 1) : "";
            return roomUniqueId.Length > 0;
        }

        public static string Title(string number, string name)
        {
            // " – " separates a boundary's name from its room's in the report, which shows only the part after it
            string t = ((number ?? "").Trim() + " " + (name ?? "").Trim()).Trim().Replace(" – ", " - ");
            return t.Length > 0 ? t : "Room";
        }

        public static bool IsOnFloor(double roomLevelM, double planLevelM) => Math.Abs(roomLevelM - planLevelM) <= FloorToleranceM;

        /// <summary>
        /// The storeys to choose from: <paramref name="host"/> levels, then the <paramref name="linked"/> ones at a height no
        /// level before them has, with the rooms on each counted from the levels' heights in <paramref name="roomLevelsM"/>.
        /// </summary>
        public static List<ModelLevel> Levels(IEnumerable<ModelLevel> host, IEnumerable<ModelLevel> linked, IReadOnlyCollection<double> roomLevelsM)
        {
            var levels = host.ToList();
            foreach (ModelLevel l in linked)
                if (!levels.Any(x => IsOnFloor(l.ElevationM, x.ElevationM))) levels.Add(l);
            foreach (ModelLevel l in levels) l.Rooms = roomLevelsM.Count(z => IsOnFloor(z, l.ElevationM));
            return levels.OrderBy(l => l.ElevationM).ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// The phase to read a model's rooms from: the same place can hold a room in each phase. The plan's phase when
        /// the model has rooms in it (matched by name, since a link has its own phases), else its latest one with rooms.
        /// </summary>
        public static string ChoosePhase(IEnumerable<string> phasesInOrder, ICollection<string> phasesWithRooms, string planPhase)
        {
            if (planPhase != null && phasesWithRooms.Contains(planPhase)) return planPhase;
            return phasesInOrder.LastOrDefault(phasesWithRooms.Contains) ?? phasesWithRooms.FirstOrDefault();
        }

        /// <summary>By source model, then number with its digits compared as numbers ("9" before "10"), then name.</summary>
        public static IEnumerable<T> InOrder<T>(IEnumerable<T> rooms, Func<T, ModelRoom> of) =>
            rooms.OrderBy(r => of(r).SourceName ?? "", StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => Regex.Replace(of(r).Number ?? "", @"\d+", m => m.Value.PadLeft(12, '0')), StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => of(r).Name ?? "", StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The walls of the rooms, one group per wall type as detected walls have. A room separation line becomes an
        /// opening: light passes and it closes off nothing. Of a room that has no wall at all they are its walls
        /// (<see cref="OutlineName"/>), except where a room with walls is open to it across the same line.
        /// </summary>
        public static List<WallLineGroup> WallGroups(IEnumerable<ModelRoom> rooms)
        {
            var groups = new List<WallLineGroup>();
            var all = rooms.ToList();
            bool LinesOnly(ModelRoom r) => r.Loops.SelectMany(l => l).Any(IsSeparation) && r.Loops.SelectMany(l => l).All(e => IsSeparation(e) || e.IsObstacle);
            List<ModelRoomEdge> open = all.Where(r => !LinesOnly(r)).SelectMany(r => r.Loops).SelectMany(l => l).Where(IsSeparation).ToList();
            foreach (ModelRoom room in all)
            {
                List<ModelRoomEdge> edges = room.Loops.SelectMany(l => l).ToList();
                bool linesOnly = LinesOnly(room);
                foreach (ModelRoomEdge e in edges)
                {
                    bool outline = linesOnly && IsSeparation(e) && !open.Any(o => IsOn((e.A + e.B) * 0.5, o));
                    string name = outline ? OutlineName : e.ElementName;
                    var seg = new WallSegment2D
                    {
                        Start = e.A, End = e.B, BaseElevationM = room.FloorElevationM, HeightM = 3.0, ThicknessM = EdgeThicknessM
                    };
                    if (seg.Length < 1e-3) continue;
                    WallLineGroup g = groups.FirstOrDefault(x => x.LineStyleName == name);
                    if (g == null)
                        groups.Add(g = new WallLineGroup
                        {
                            LineStyleName = name, WallType = WallTypeCatalog.FindByKind(outline ? WallKind.Solid : e.Kind), IsObstacle = e.IsObstacle, UserEdited = false
                        });
                    g.Segments.Add(seg);
                    g.SegmentCount++;
                    g.TotalLengthM += seg.Length;
                }
            }
            return groups;
        }

        /// <summary>Points of a room this close to where they were count as not moved (metres).</summary>
        private const double SamePlaceM = 1e-4;

        /// <summary>
        /// Whether <paramref name="read"/> are the rooms the area has: names, outlines and floors, and with <paramref name="walls"/>
        /// (null = the area's walls are not from its rooms) also what stands on their edges.
        /// </summary>
        public static bool AreSame(IEnumerable<RoomPolygon> area, IEnumerable<WallLineGroup> walls, IReadOnlyCollection<ModelRoom> read)
        {
            bool Near(double a, double b) => Math.Abs(a - b) < SamePlaceM;
            bool Points(List<Vec2> a, List<Vec2> b) => a.Count == b.Count && a.Zip(b, (p, q) => Near(p.X, q.X) && Near(p.Y, q.Y)).All(same => same);
            bool Room(RoomPolygon a, RoomPolygon b) =>
                b != null && a.Name == b.Name && Near(a.FloorElevationM, b.FloorElevationM) && Near(a.LevelElevationM ?? a.FloorElevationM, b.LevelElevationM ?? b.FloorElevationM) &&
                Points(a.Vertices, b.Vertices) && a.Holes.Count == b.Holes.Count && a.Holes.Zip(b.Holes, Points).All(same => same);

            var rooms = area.ToList();
            if (rooms.Count != read.Count || !rooms.All(r => Room(r, read.FirstOrDefault(m => m.Key == r.ModelRoomKey)?.ToPolygon()))) return false;
            if (walls == null) return true;
            var now = WallGroups(read).ToDictionary(g => g.LineStyleName);
            var had = walls.ToList();
            return had.Count == now.Count && had.All(w => now.TryGetValue(w.LineStyleName ?? "", out WallLineGroup g) && w.IsObstacle == g.IsObstacle && w.Segments.Count == g.Segments.Count &&
                w.Segments.Zip(g.Segments, (a, b) => Points(new List<Vec2> { a.Start, a.End }, new List<Vec2> { b.Start, b.End })).All(same => same));
        }

        private static bool IsOn(Vec2 p, ModelRoomEdge e)
        {
            Vec2 d = e.B - e.A;
            double t = Vec2.Dot(d, d) < 1e-12 ? 0 : Math.Max(0, Math.Min(1, Vec2.Dot(p - e.A, d) / Vec2.Dot(d, d)));
            return Vec2.Distance(p, e.A + d * t) < 0.02;
        }

        private static bool IsSeparation(ModelRoomEdge e) => e.ElementName == SeparationName && e.Kind == WallKind.Open;

        /// <summary>
        /// The open areas made from a room whose outline is no longer the room's, with the room as it is now. Areas stored before
        /// zones knew their room are matched by the outline the room had (<paramref name="before"/>) and learn it here.
        /// </summary>
        public static List<KeyValuePair<CalculationZone, RoomPolygon>> OutdatedOpenAreas(IEnumerable<CalculationZone> zones, IEnumerable<RoomPolygon> before, IEnumerable<RoomPolygon> now)
        {
            var old = before.Where(r => r.IsModelRoom).ToList();
            var rooms = now.Where(r => r.IsModelRoom).ToList();
            var changed = new List<KeyValuePair<CalculationZone, RoomPolygon>>();
            foreach (CalculationZone z in zones.Where(z => z.Kind == ZoneKind.OpenArea))
            {
                if (string.IsNullOrEmpty(z.RoomKey) && z.Source == "Room")
                    z.RoomKey = old.FirstOrDefault(r => r.Vertices.SequenceEqual(z.Outline))?.ModelRoomKey ?? "";
                RoomPolygon room = string.IsNullOrEmpty(z.RoomKey) ? null : rooms.FirstOrDefault(r => r.ModelRoomKey == z.RoomKey);
                if (room != null && !room.Vertices.SequenceEqual(z.Outline)) changed.Add(new KeyValuePair<CalculationZone, RoomPolygon>(z, room));
            }
            return changed;
        }

        internal static List<Vec2> Ring(List<ModelRoomEdge> loop)
        {
            var ring = new List<Vec2>();
            foreach (ModelRoomEdge e in loop)
                if (ring.Count == 0 || Vec2.Distance(ring[ring.Count - 1], e.A) > 1e-3) ring.Add(e.A);
            while (ring.Count > 1 && Vec2.Distance(ring[ring.Count - 1], ring[0]) <= 1e-3) ring.RemoveAt(ring.Count - 1);
            return ring;
        }

        internal static double SignedArea(List<Vec2> ring)
        {
            double a = 0;
            for (int i = 0; i < ring.Count; i++) a += Vec2.Cross(ring[i], ring[(i + 1) % ring.Count]);
            return a / 2;
        }
    }
}
