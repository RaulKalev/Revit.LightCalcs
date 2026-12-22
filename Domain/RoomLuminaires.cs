using System;
using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Domain
{
    /// <summary>Which luminaires belong to the ticked Revit rooms.</summary>
    public static class RoomLuminaires
    {
        /// <summary>
        /// A luminaire this close to the outline is in the room: one on a wall sits on the wall face. Smaller than half a thin
        /// wall, so one on the other side of the wall is not taken.
        /// </summary>
        public const double WallToleranceM = 0.05;

        /// <summary>How far below the room's floor a luminaire may be (one recessed in the floor).</summary>
        public const double BelowFloorM = 0.1;

        /// <summary>Whether <paramref name="p"/> is over the room's floor area and not below its floor.</summary>
        public static bool IsOver(RoomPolygon room, Vec3 p)
        {
            if (p.Z < room.FloorElevationM - BelowFloorM) return false;
            var at = new Vec2(p.X, p.Y);
            return room.ContainsPoint(at) || room.Rings().Any(ring => IsNear(ring, at));
        }

        /// <summary>
        /// The luminaires in the rooms. <paramref name="floorBetween"/> tells whether the floor of another room lies between a
        /// room's floor (the height given) and the luminaire: then it hangs in the storey above.
        /// </summary>
        public static List<int> In(IReadOnlyCollection<RoomPolygon> rooms, IEnumerable<KeyValuePair<int, Vec3>> luminaires, Func<Vec3, double, bool> floorBetween) =>
            luminaires.Where(l => rooms.Any(r => IsOver(r, l.Value) && !floorBetween(l.Value, r.FloorElevationM))).Select(l => l.Key).ToList();

        /// <summary>
        /// The luminaire list after the area's rooms or the model changed: those found in the rooms now are added, those that
        /// were in a room and are in none any more go, and the ones picked outside every room stay. The current order is kept.
        /// </summary>
        /// <param name="current">The list, with the positions read last.</param>
        /// <param name="before">The rooms the list was made for.</param>
        /// <param name="now">The rooms the area has now.</param>
        /// <param name="positions">Where the model's luminaires are now, by element id.</param>
        /// <param name="found">The luminaires in the rooms now (<see cref="In"/>).</param>
        public static List<int> Follow(IEnumerable<LuminaireInstance> current, IReadOnlyCollection<RoomPolygon> before, IReadOnlyCollection<RoomPolygon> now,
            IReadOnlyDictionary<int, Vec3> positions, IReadOnlyCollection<int> found)
        {
            bool Stays(LuminaireInstance l) => !before.Any(r => IsOver(r, l.Position)) ||
                now.Any(r => IsOver(r, positions.TryGetValue(l.ElementId, out Vec3 p) ? p : l.Position));
            return current.Where(Stays).Select(l => l.ElementId).Concat(found).Distinct().ToList();
        }

        private static bool IsNear(List<Vec2> ring, Vec2 p)
        {
            for (int i = 0; i < ring.Count; i++)
            {
                Vec2 a = ring[i], d = ring[(i + 1) % ring.Count] - a;
                double t = d.LengthSquared < 1e-12 ? 0 : Math.Max(0, Math.Min(1, Vec2.Dot(p - a, d) / d.LengthSquared));
                if (Vec2.Distance(p, a + d * t) <= WallToleranceM) return true;
            }
            return false;
        }
    }
}
