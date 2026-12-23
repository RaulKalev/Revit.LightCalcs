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
        public static List<string> In(IReadOnlyCollection<RoomPolygon> rooms, IEnumerable<KeyValuePair<string, Vec3>> luminaires, Func<Vec3, double, bool> floorBetween) =>
            luminaires.Where(l => rooms.Any(r => IsOver(r, l.Value) && !floorBetween(l.Value, r.FloorElevationM))).Select(l => l.Key).ToList();

        /// <summary>
        /// The luminaire list after the area's rooms or the model changed: those found in the rooms now are added, those that
        /// were in a room and are in none any more go, and the ones picked outside every room stay. The current order is kept.
        /// </summary>
        /// <param name="current">The list, with the positions read last.</param>
        /// <param name="before">The rooms the list was made for.</param>
        /// <param name="now">The rooms the area has now.</param>
        /// <param name="positions">Where the model's luminaires are now, by <see cref="LuminaireInstance.Key"/>, linked ones included.</param>
        /// <param name="found">The luminaires in the rooms now (<see cref="In"/>), of the open model and the links the area uses.</param>
        /// <param name="droppedLinks">Links the area uses no more: their luminaires in the rooms go.</param>
        public static List<string> Follow(IEnumerable<LuminaireInstance> current, IReadOnlyCollection<RoomPolygon> before, IReadOnlyCollection<RoomPolygon> now,
            IReadOnlyDictionary<string, Vec3> positions, IReadOnlyCollection<string> found, ICollection<string> droppedLinks = null)
        {
            bool Stays(LuminaireInstance l) => !before.Any(r => IsOver(r, l.Position)) ||
                droppedLinks?.Contains(l.LinkId ?? "") != true && now.Any(r => IsOver(r, positions.TryGetValue(l.Key, out Vec3 p) ? p : l.Position));
            return current.Where(Stays).Select(l => l.Key).Concat(found).Distinct().ToList();
        }

        /// <summary>
        /// The links with luminaires in the rooms, and the ones the area uses, with their counts. One that is not loaded keeps
        /// the count read last; one deleted from the model goes.
        /// </summary>
        /// <param name="links">The model's links now.</param>
        /// <param name="known">The area's list, which says what is used.</param>
        /// <param name="found">The luminaires in the rooms, of every model.</param>
        public static List<LuminaireLink> Links(IEnumerable<LuminaireLink> links, IEnumerable<LuminaireLink> known, IEnumerable<string> found)
        {
            ILookup<string, string> inRooms = found.ToLookup(LuminaireKeys.LinkOf);
            var result = new List<LuminaireLink>();
            foreach (LuminaireLink link in links)
            {
                LuminaireLink old = known?.FirstOrDefault(l => l.Id == link.Id);
                int count = link.IsLoaded ? inRooms[link.Id].Count() : old?.Count ?? 0;
                if (count > 0 || old?.IsUsed == true)
                    result.Add(new LuminaireLink { Id = link.Id, Name = link.Name, IsUsed = old?.IsUsed == true, Count = count, IsLoaded = link.IsLoaded });
            }
            return result;
        }

        /// <summary>Those of the open model and of the used links.</summary>
        public static List<string> OfUsed(IEnumerable<string> keys, IEnumerable<LuminaireLink> links)
        {
            var used = new HashSet<string>(links.Where(l => l.IsUsed).Select(l => l.Id)) { "" };
            return keys.Where(k => used.Contains(LuminaireKeys.LinkOf(k))).ToList();
        }

        /// <summary>
        /// Luminaires of a linked model that stand where one of another model does: probably the same luminaire in both, which
        /// would light twice. Each pair gives one of them, never the open model's.
        /// </summary>
        public static List<LuminaireInstance> Doubled(IReadOnlyCollection<LuminaireInstance> luminaires) =>
            luminaires.Where(l => !string.IsNullOrEmpty(l.LinkId) && luminaires.Any(o => string.CompareOrdinal(o.LinkId ?? "", l.LinkId) < 0 &&
                Math.Abs(o.Position.Z - l.Position.Z) < 0.5 && Vec2.Distance(new Vec2(o.Position.X, o.Position.Y), new Vec2(l.Position.X, l.Position.Y)) < SamePlaceM)).ToList();

        /// <summary>Two luminaires this close to each other in plan are in the same place.</summary>
        public const double SamePlaceM = 0.1;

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
