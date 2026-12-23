using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;

namespace LightCalcs.Report
{
    /// <summary>
    /// A room's UGR by the tabular method, the one the limits of EN 12464-1 are meant for: each luminaire type of the room by itself in
    /// the room's bounding rectangle, at its height above the eyes; the highest counts.
    /// </summary>
    public static class TabularGlare
    {
        /// <summary>
        /// The job's luminaires that stand in the room. Outdoors poles and facades beside an area belong to it too, so every
        /// luminaire is of the area nearest to it.
        /// </summary>
        public static List<int> SourcesIn(CalculationJobInput input, RoomPolygon room) =>
            room == null || input?.Sources == null ? new List<int>()
                : input.Mode == CalculationMode.Exterior ? Enumerable.Range(0, input.Sources.Count).Where(i => IsNearest(input.Rooms, room, input.Sources[i].Position)).ToList()
                : Enumerable.Range(0, input.Sources.Count).Where(i => room.ContainsLuminairePosition(input.Sources[i].Position)).ToList();

        static bool IsNearest(List<RoomPolygon> areas, RoomPolygon area, Vec3 at)
        {
            if (areas == null || areas.Count < 2) return true;
            double From(RoomPolygon r) => r.Vertices.Count >= 3 && r.ContainsPoint(new Vec2(at.X, at.Y)) ? 0 : RunPreflight.DistanceToOutline(r.Vertices, new Vec2(at.X, at.Y));
            RoomPolygon nearest = areas.OrderBy(From).First();
            return ReferenceEquals(nearest, area) || nearest.Vertices.SequenceEqual(area.Vertices);
        }

        /// <summary>
        /// UGR of the room; null when it has no luminaire of its own, or when one of them cannot be rated: it is wall-mounted, not above
        /// the eyes, or its file gives no size of the luminous opening.
        /// </summary>
        public static double? OfRoom(CalculationJobInput input, RoomPolygon room)
        {
            List<ComputeSource> own = SourcesIn(input, room).Select(i => input.Sources[i]).ToList();
            double? max = null;
            foreach (IGrouping<string, ComputeSource> type in own.GroupBy(LuminaireArticle.KeyOf))
            {
                double? u = OfType(LuminaireArticle.Of(type.First()), own, input.Normal, room);
                if (u == null) return null;
                if (max == null || u > max) max = u;
            }
            return max;
        }

        /// <summary>UGR of one of the room's luminaire types; <paramref name="own"/> are the luminaires in the room.</summary>
        public static double? OfType(LuminaireArticle type, IEnumerable<ComputeSource> own, NormalLighting settings, RoomPolygon room)
        {
            if (room == null) return null;
            NormalLighting n = settings ?? new NormalLighting();
            double? max = null;
            foreach (double h in own.Where(s => LuminaireArticle.KeyOf(s) == type.TypeName + "\n" + type.FilePath)
                         .Select(s => s.Position.Z - room.FloorElevationM - n.EyeHeightM).Distinct())
            {
                double? u = type.RoomGlare(room.BoundsMax.X - room.BoundsMin.X, room.BoundsMax.Y - room.BoundsMin.Y, h, n);
                if (u == null) return null;
                if (max == null || u > max) max = u;
            }
            return max;
        }
    }
}
