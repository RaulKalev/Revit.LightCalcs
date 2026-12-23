using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace LightCalcs.Domain
{
    /// <summary>One line of the window's list of areas: an area, or one of its rooms under it.</summary>
    public class AreaMenuEntry
    {
        public string AreaId { get; set; } = "";
        /// <summary><see cref="RoomPolygon.ModelRoomKey"/>; empty for the area itself.</summary>
        public string RoomKey { get; set; } = "";
        public string Title { get; set; } = "";
        public double AreaM2 { get; set; }

        public bool IsRoom => RoomKey.Length > 0;
    }

    /// <summary>The areas of a project with their rooms, to choose what the window shows. Revit- and WPF-free.</summary>
    public static class AreaMenu
    {
        /// <summary>
        /// Every area and under it its Revit rooms by number. With a <paramref name="filter"/> the rooms that match under their
        /// area, and an area that matches itself with all its rooms.
        /// </summary>
        /// <param name="roomsOf">The area's rooms as they are now: those of the shown area may not be stored yet.</param>
        public static List<AreaMenuEntry> Entries(IEnumerable<AnalysisArea> areas, Func<AnalysisArea, IEnumerable<RoomPolygon>> roomsOf, string filter = "")
        {
            string f = (filter ?? "").Trim();
            bool Matches(string text) => f.Length == 0 || (text ?? "").IndexOf(f, StringComparison.CurrentCultureIgnoreCase) >= 0;

            var entries = new List<AreaMenuEntry>();
            foreach (AnalysisArea a in areas)
            {
                List<RoomPolygon> rooms = Rooms(a.Name, roomsOf(a));
                if (!Matches(a.Name))
                {
                    rooms = rooms.Where(r => Matches(r.Name)).ToList();
                    if (rooms.Count == 0) continue;
                }
                entries.Add(new AreaMenuEntry { AreaId = a.Id, Title = a.Name });
                entries.AddRange(rooms.Select(r => new AreaMenuEntry { AreaId = a.Id, RoomKey = r.ModelRoomKey, Title = r.Name, AreaM2 = r.Area }));
            }
            return entries;
        }

        /// <summary>The place in <paramref name="entries"/> Enter chooses while a filter is typed: the first line that matches itself, not only by its rooms.</summary>
        public static int FirstMatch(IList<AreaMenuEntry> entries, string filter)
        {
            string f = (filter ?? "").Trim();
            for (int i = 0; i < entries.Count; i++)
                if (entries[i].Title.IndexOf(f, StringComparison.CurrentCultureIgnoreCase) >= 0) return i;
            return entries.Count > 0 ? 0 : -1;
        }

        // An area that is one room of the same name needs no second line
        private static List<RoomPolygon> Rooms(string areaName, IEnumerable<RoomPolygon> all)
        {
            var rooms = (all ?? Enumerable.Empty<RoomPolygon>()).Where(r => r.IsModelRoom)
                .OrderBy(r => Regex.Replace(r.Name ?? "", @"\d+", m => m.Value.PadLeft(12, '0')), StringComparer.OrdinalIgnoreCase).ToList();
            return rooms.Count == 1 && string.Equals(rooms[0].Name, areaName, StringComparison.CurrentCultureIgnoreCase) ? new List<RoomPolygon>() : rooms;
        }

        /// <summary>The place of a Revit room among a job's rooms, or -1 (it was not in the area when the job ran).</summary>
        public static int IndexOf(IList<RoomPolygon> rooms, RoomPolygon room)
        {
            if (rooms == null || room == null || !room.IsModelRoom) return -1;
            for (int i = 0; i < rooms.Count; i++)
                if (rooms[i].ModelRoomKey == room.ModelRoomKey) return i;
            return -1;
        }

        /// <summary>What the Results page sums up: the points of one room, or all of them without a room.</summary>
        public static CalculationJobOutput ResultsIn(CalculationJobOutput output, RoomPolygon room)
        {
            if (output == null || room == null) return output;
            int index = IndexOf(output.Rooms, room);
            var part = new CalculationJobOutput
            {
                Quantities = output.Quantities,
                Results = (output.Results ?? new List<ReceiverResult>()).Where(r => index >= 0 &&
                    (r.RoomIndex >= 0 ? r.RoomIndex == index : output.Rooms[index].ContainsPoint(new Vec2(r.Position.X, r.Position.Y)))).ToList()
            };
            part.ReceiverCount = part.Results.Count;
            part.ComputeSummaries();
            return part;
        }

        /// <summary>Whether any of the zone lies in the room: an escape route through several rooms belongs to each.</summary>
        public static bool IsIn(CalculationZone zone, RoomPolygon room)
        {
            if (zone.RoomKey.Length > 0) return zone.RoomKey == room.ModelRoomKey;
            const double step = 0.2;
            List<Vec2> line = zone.CentreLine ?? new List<Vec2>(), outline = zone.Outline ?? new List<Vec2>();
            if (line.Count > 0)
            {
                if (line.Any(room.ContainsPoint)) return true;
                for (int i = 1; i < line.Count; i++)
                {
                    int n = (int)Math.Ceiling(Vec2.Distance(line[i - 1], line[i]) / step);
                    for (int k = 1; k < n; k++)
                        if (room.ContainsPoint(line[i - 1] + (line[i] - line[i - 1]) * (k / (double)n))) return true;
                }
                return false;
            }
            if (outline.Count < 3) return false;
            // Points in the middle of small cells: a shared wall line alone does not make it the neighbour's
            var area = new RoomPolygon { Vertices = outline };
            Vec2 min = area.BoundsMin, size = area.BoundsMax - min;
            int nx = Math.Max(4, (int)Math.Ceiling(size.X / step)), ny = Math.Max(4, (int)Math.Ceiling(size.Y / step));
            for (int x = 0; x < nx; x++)
                for (int y = 0; y < ny; y++)
                {
                    var p = new Vec2(min.X + size.X * (x + 0.5) / nx, min.Y + size.Y * (y + 0.5) / ny);
                    if (room.ContainsPoint(p) && area.ContainsPoint(p)) return true;
                }
            return false;
        }
    }
}
