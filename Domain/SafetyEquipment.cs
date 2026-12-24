using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace LightCalcs.Domain
{
    /// <summary>A family type the user marked as safety equipment (first aid, fire fighting, a call point …). Stored with the project.</summary>
    public class SafetyFamily
    {
        /// <summary>"Family : Type".</summary>
        public string TypeKey { get; set; } = "";

        /// <summary>What its pieces are called in the results, before their number.</summary>
        public string Name { get; set; } = "";

        public SafetyFamily Clone() => (SafetyFamily)MemberwiseClone();
    }

    /// <summary>A family type placed in the open model or its links, for the user to choose from.</summary>
    public class PlacedType
    {
        public string TypeKey { get; set; } = "";
        public string Category { get; set; } = "";
        public int Count { get; set; }

        /// <summary>The linked models it is in; empty text for the open model.</summary>
        public List<string> Models { get; set; } = new List<string>();
    }

    /// <summary>One placed piece of a marked type as it is in the model, metres, in the open model's coordinates.</summary>
    public class SafetyDevice
    {
        /// <summary>Link and element id, as <see cref="LuminaireKeys"/>.</summary>
        public string Key { get; set; } = "";
        public string TypeKey { get; set; } = "";

        /// <summary>The middle of its body; the insertion point when the family draws none.</summary>
        public Vec3 Centre { get; set; }

        /// <summary>Its body seen in plan; empty when the family draws none.</summary>
        public List<Vec2> Outline { get; set; } = new List<Vec2>();

        /// <summary>The family's own front in plan. Only a hint: families are drawn both ways round.</summary>
        public Vec2 Front { get; set; }
    }

    /// <summary>What <see cref="SafetyEquipment.Follow"/> changed.</summary>
    public class SafetyFollowResult
    {
        public List<CalculationZone> Zones { get; set; } = new List<CalculationZone>();
        public int Count { get; set; }
        public int Added { get; set; }
        public int Moved { get; set; }
        public int Removed { get; set; }

        /// <summary>Pieces kept as they were because their linked model is not loaded.</summary>
        public int NotLoaded { get; set; }

        public bool HasChanges => Added > 0 || Moved > 0 || Removed > 0;
    }

    /// <summary>
    /// Turns the marked families' pieces in an area into its equipment zones (EN 1838, 4.2): one point in the middle of each one's front,
    /// facing into the room. Revit-free.
    /// </summary>
    public static class SafetyEquipment
    {
        /// <summary>
        /// The middle of a piece is at most this high above its room's floor. Nobody reaches higher, and it keeps out the pieces of
        /// the storey above where the model has no Revit rooms to tell the storeys apart.
        /// </summary>
        public const double HighestM = 2.5;

        /// <summary>A wall this close behind or beside the body is the one it hangs on.</summary>
        public const double WallGapM = 0.15;

        /// <summary>The point lies at least this far in front of the wall, so that the wall itself does not shade it.</summary>
        public const double InFrontM = 0.01;

        const double SamePlaceM = 0.1;

        /// <summary>Whether a type's name says that it may be safety equipment. Only sorts the list; the user marks the types.</summary>
        public static bool LooksLikeIt(string typeKey) => Likely.IsMatch(typeKey ?? "");

        static readonly Regex Likely = new Regex(
            "käsiteadusti|teatenupp|ATS-?_?nupp|kustuti|hüdrant|voolikukapp|tuletõrje|tulekustut|esmaabi|defibrill|call ?point|extinguisher|hydrant|hose|first ?aid|fire ?blanket|\\bAED\\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>A name to start from: "EN_ATS-Käsiteadusti_v01 : Sise" gives "Käsiteadusti".</summary>
        public static string NameFor(string typeKey)
        {
            string family = Regex.Split(typeKey ?? "", " : ")[0];
            string name = Regex.Replace(family, @"^(\p{Lu}{2,4}[_-])+(?=\p{L})", "");
            name = Regex.Replace(name, @"[_ -]?[vV]?\d+$", "").Replace('_', ' ').Trim();
            return name.Length > 0 ? name : family.Trim();
        }

        /// <summary>
        /// The area's zones after the model or the marked families changed: those that came from the model follow it, the user's own stay.
        /// The zones given are not changed. A zone keeps its id and its name, but takes a new number when its family was renamed.
        /// </summary>
        /// <param name="devices">The placed pieces of the marked types, of the open model and its loaded links.</param>
        /// <param name="floorBetween">As in <see cref="RoomLuminaires.In"/>.</param>
        /// <param name="notLoaded">Links that could not be read: their pieces stay.</param>
        /// <param name="before">The marked families with the names they had; null when they are the same.</param>
        public static SafetyFollowResult Follow(IEnumerable<CalculationZone> zones, IReadOnlyList<RoomPolygon> rooms, IEnumerable<WallSegment2D> walls,
            IReadOnlyCollection<SafetyFamily> families, IEnumerable<SafetyDevice> devices, Func<Vec3, double, bool> floorBetween = null,
            ICollection<string> notLoaded = null, IEnumerable<SafetyFamily> before = null)
        {
            var result = new SafetyFollowResult();
            var known = families.GroupBy(f => f.TypeKey).ToDictionary(g => g.Key, g => g.First().Name);
            var oldNames = (before ?? families).GroupBy(f => f.TypeKey).ToDictionary(g => g.Key, g => g.First().Name);
            var segments = (walls ?? Enumerable.Empty<WallSegment2D>()).ToList();
            var found = new Dictionary<string, CalculationZone>();
            foreach (SafetyDevice d in Single(devices.Where(d => known.ContainsKey(d.TypeKey))))
                if (Zone(d, rooms, segments, floorBetween) is CalculationZone z) found[d.Key] = z;

            foreach (CalculationZone old in zones)
            {
                CalculationZone zone = old.Clone();
                if (!zone.IsFromModel) { result.Zones.Add(zone); continue; }
                bool marked = known.ContainsKey(zone.ModelType);
                if (found.TryGetValue(zone.ModelKey, out CalculationZone now))
                {
                    found.Remove(zone.ModelKey);
                    if (Take(zone, now)) result.Moved++;
                }
                else if (marked && notLoaded?.Contains(LuminaireKeys.LinkOf(zone.ModelKey)) == true) result.NotLoaded++;
                else { result.Removed++; continue; }
                if (oldNames.TryGetValue(zone.ModelType, out string was) && known.TryGetValue(zone.ModelType, out string name) && was != name && IsNumbered(zone.Name, was)) zone.Name = "";
                result.Zones.Add(zone);
            }
            foreach (CalculationZone zone in found.Values)
            {
                result.Zones.Add(zone);
                result.Added++;
            }
            var taken = new HashSet<string>(result.Zones.Select(z => z.Name), StringComparer.OrdinalIgnoreCase);
            foreach (CalculationZone zone in result.Zones.Where(z => z.IsFromModel && z.Name.Length == 0))
            {
                string stem = known[zone.ModelType];
                if (string.IsNullOrWhiteSpace(stem)) stem = NameFor(zone.ModelType);
                int n = 1;
                while (!taken.Add(stem + " " + n.ToString(CultureInfo.InvariantCulture))) n++;
                zone.Name = stem + " " + n.ToString(CultureInfo.InvariantCulture);
            }
            result.Count = result.Zones.Count(z => z.IsFromModel);
            return result;
        }

        static bool IsNumbered(string name, string stem) =>
            name.StartsWith(stem + " ", StringComparison.OrdinalIgnoreCase) && name.Substring(stem.Length + 1).All(char.IsDigit);

        /// <summary>The same piece is often in the open model and in a link, or in two links: one of them is enough, the open model's first.</summary>
        static List<SafetyDevice> Single(IEnumerable<SafetyDevice> devices)
        {
            var list = new List<SafetyDevice>();
            foreach (SafetyDevice d in devices.OrderBy(d => LuminaireKeys.LinkOf(d.Key), StringComparer.Ordinal))
                if (!list.Any(o => LuminaireKeys.LinkOf(o.Key) != LuminaireKeys.LinkOf(d.Key) && Vec3.Distance(o.Centre, d.Centre) < SamePlaceM)) list.Add(d);
            return list;
        }

        /// <summary>Takes over where the piece is now; false when it has not moved.</summary>
        static bool Take(CalculationZone zone, CalculationZone now)
        {
            bool sameHeight = now.HeightFromModel ? zone.HeightFromModel && Math.Abs(zone.HeightM - now.HeightM) <= ModelSync.MoveToleranceM : !zone.HeightFromModel;
            bool same = sameHeight && zone.CentreLine.Count == now.CentreLine.Count &&
                zone.CentreLine.Zip(now.CentreLine, Vec2.Distance).All(d => d <= ModelSync.MoveToleranceM);
            zone.ModelType = now.ModelType;
            if (same) return false;
            zone.CentreLine = now.CentreLine;
            // A height the user typed stays while the model gives none
            if (now.HeightFromModel || zone.HeightFromModel) zone.HeightM = now.HeightM;
            zone.HeightFromModel = now.HeightFromModel;
            return true;
        }

        /// <summary>The zone of one piece; null when it is in none of the rooms.</summary>
        static CalculationZone Zone(SafetyDevice d, IReadOnlyList<RoomPolygon> rooms, List<WallSegment2D> walls, Func<Vec3, double, bool> floorBetween)
        {
            var centre = new Vec2(d.Centre.X, d.Centre.Y);
            var body = d.Outline.Count > 0 ? d.Outline : new List<Vec2> { centre };
            bool Holds(RoomPolygon r) => r.Vertices.Count >= 3 && d.Centre.Z >= r.FloorElevationM - RoomLuminaires.BelowFloorM && d.Centre.Z <= r.FloorElevationM + HighestM
                && floorBetween?.Invoke(d.Centre, r.FloorElevationM) != true;
            var storey = rooms.Where(Holds).ToList();
            // A cabinet set into the wall has its middle in the wall and its front in the room
            RoomPolygon room = storey.FirstOrDefault(r => r.ContainsPoint(centre)) ?? storey.FirstOrDefault(r => body.Any(r.ContainsPoint)) ?? storey.FirstOrDefault(r => RoomLuminaires.IsOver(r, d.Centre));
            if (room == null) return null;

            Vec2 front = Front(d, centre, body, storey, walls, out double inFront);
            if (front.LengthSquared < 0.5) return null;
            var side = new Vec2(-front.Y, front.X);
            double across = (body.Min(p => Vec2.Dot(p, side)) + body.Max(p => Vec2.Dot(p, side))) / 2;
            Vec2 at = front * Math.Max(inFront, body.Max(p => Vec2.Dot(p, front))) + side * across;
            double height = d.Centre.Z - (storey.FirstOrDefault(r => r.ContainsPoint(at)) ?? room).FloorElevationM;
            bool hasHeight = height > 0.05;                                 // on the floor: a family drawn in plan only
            return new CalculationZone
            {
                Name = "", Kind = ZoneKind.Equipment, CentreLine = { at, at + front * 0.5 }, HeightM = hasHeight ? height : 0, HeightFromModel = hasHeight,
                Source = "Family", ModelKey = d.Key, ModelType = d.TypeKey
            };
        }

        /// <summary>
        /// Where the front faces: squarely away from the wall it hangs on, into the room. Without a wall, where the family says.
        /// <paramref name="inFront"/> is how far along that direction the point must be to stand clear of the wall.
        /// </summary>
        static Vec2 Front(SafetyDevice d, Vec2 centre, List<Vec2> body, List<RoomPolygon> rooms, List<WallSegment2D> walls, out double inFront)
        {
            inFront = double.NegativeInfinity;
            Vec2 hint = d.Front.LengthSquared > 1e-9 ? d.Front.Normalized() : new Vec2(0, 0);
            var edges = rooms.SelectMany(r => r.Rings()).SelectMany(ring => ring.Select((p, i) => (A: p, B: ring[(i + 1) % ring.Count], Half: 0.0)))
                .Concat(walls.Select(w => (A: w.Start, B: w.End, Half: Math.Max(0, w.ThicknessM) / 2)));
            bool InRoom(Vec2 p) => rooms.Any(r => r.ContainsPoint(p));

            Vec2 best = hint;
            double nearest = double.MaxValue, squarest = 0;
            foreach (var e in edges)
            {
                Vec2 line = e.B - e.A;
                double length = line.Length;
                if (length < 1e-3) continue;
                Vec2 u = line * (1 / length), n = new Vec2(-u.Y, u.X);
                double along = Vec2.Dot(centre - e.A, u), off = Vec2.Dot(centre - e.A, n);
                if (along < -0.05 || along > length + 0.05) continue;
                double reach = body.Max(p => Math.Abs(Vec2.Dot(p - centre, n)));
                double gap = Math.Abs(off) - e.Half;
                if (gap - reach > WallGapM) continue;

                bool left = InRoom(centre + n * (e.Half + 0.1 - off)), right = InRoom(centre - n * (e.Half + 0.1 + off));
                if (!left && !right) continue;
                double turned = Vec2.Dot(n, hint);
                bool toLeft = left != right ? left : gap > 0.005 ? off > 0 : Math.Abs(turned) > 0.5 ? turned > 0 : off >= 0;
                Vec2 away = toLeft ? n : n * -1.0;
                // In a corner both walls can be as near: the family's own axis tells which one it hangs on
                double distance = Math.Max(0, gap), square = Math.Abs(turned);
                bool asNear = Math.Abs(distance - nearest) < 0.05;
                if (asNear ? square <= squarest + 0.1 : distance > nearest)
                {
                    if (asNear && Vec2.Dot(away, best) > 0.999) inFront = Math.Max(inFront, Vec2.Dot(e.A, away) + e.Half + InFrontM);     // the room's edge and the wall there
                    continue;
                }
                best = away;
                nearest = distance;
                squarest = square;
                inFront = Vec2.Dot(e.A, away) + e.Half + InFrontM;
            }
            return best;
        }
    }
}
