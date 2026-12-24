using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using Newtonsoft.Json.Linq;
using static LightCalcs.Automation.AutomationProtocol;

namespace LightCalcs.Automation
{
    /// <summary>
    /// The escape routes, open areas and high-risk task areas of a request ("setZones", and "zones" of a run): added to an area or changed in it. The
    /// shapes come from the same code as on the Zones page, the verdict from the same rules. Revit-free.
    /// </summary>
    public class AutomationZones
    {
        public const int MaxZones = 200, MaxPoints = 500;

        private static readonly string[] Fields = { "operation", "area", "zones", "remove" };

        private class Wanted
        {
            public string Name, Room;
            public ZoneKind? Kind;
            public List<Vec2> Points;
            public List<int> LineIds;
            public double? WidthM, HeightM, TaskLx;
        }

        private readonly List<Wanted> _zones = new List<Wanted>();

        /// <summary>The area to change or read, by id or name.</summary>
        public string Area { get; private set; } = "";

        /// <summary>Names of the zones to take away.</summary>
        public List<string> Remove { get; private set; } = new List<string>();

        /// <summary>Whether the request changes the area; else its zones are only read.</summary>
        public bool Changes => _zones.Count > 0 || Remove.Count > 0;

        /// <summary>What <see cref="ApplyTo"/> did, for the answer.</summary>
        public List<string> Added { get; } = new List<string>();
        public List<string> Changed { get; } = new List<string>();

        public static AutomationZones Parse(JObject json)
        {
            RefuseUnknown(json, Fields);
            AutomationZones z = ParseList(json["zones"]) ?? new AutomationZones();
            z.Area = Text(json, "area");
            z.Remove = Texts(json, "remove");
            if (z.Area.Length == 0) throw new AutomationRefusedException("Give 'area': the area's id or name.");
            return z;
        }

        /// <summary>The "zones" of a request; null when it has none.</summary>
        public static AutomationZones ParseList(JToken json)
        {
            if (json == null || json.Type == JTokenType.Null) return null;
            if (!(json is JArray items) || items.Count > MaxZones) throw new AutomationRefusedException($"'zones' must be a list of at most {MaxZones} zones.");
            var r = new AutomationZones();
            foreach (JToken item in items) r._zones.Add(ParseZone(item, r._zones.Count + 1));
            string twice = r._zones.Where(z => z.Name.Length > 0).GroupBy(z => z.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1)?.Key;
            if (twice != null) throw new AutomationRefusedException($"Two zones are called '{twice}'.");
            return r;
        }

        private static Wanted ParseZone(JToken json, int number)
        {
            AutomationRefusedException Wrong(string why) => new AutomationRefusedException($"Zone {number}: {why}");
            if (!(json is JObject o)) throw Wrong("give {\"kind\": \"EscapeRoute\", \"points\": [{\"x\": 1, \"y\": 2}, …], \"widthM\": …} or {\"kind\": \"OpenArea\", \"room\": \"T4\"}.");
            string[] fields = { "name", "kind", "room", "points", "lineIds", "widthM", "heightM", "taskLx" };
            var unknown = o.Properties().Select(p => p.Name).Where(n => !fields.Contains(n)).ToList();
            if (unknown.Count > 0) throw Wrong($"unknown field(s) {string.Join(", ", unknown)}. Fields: {string.Join(", ", fields)}.");

            var z = new Wanted { Name = Text(o, "name"), Room = Text(o, "room") };
            string kind = Text(o, "kind");
            if (kind.Length > 0)
                z.Kind = string.Equals(kind, nameof(ZoneKind.EscapeRoute), StringComparison.OrdinalIgnoreCase) ? ZoneKind.EscapeRoute
                    : string.Equals(kind, nameof(ZoneKind.OpenArea), StringComparison.OrdinalIgnoreCase) ? ZoneKind.OpenArea
                    : string.Equals(kind, nameof(ZoneKind.HighRiskTaskArea), StringComparison.OrdinalIgnoreCase) ? ZoneKind.HighRiskTaskArea
                    : string.Equals(kind, nameof(ZoneKind.General), StringComparison.OrdinalIgnoreCase) ? ZoneKind.General
                    : throw Wrong($"unknown kind '{kind}'. Kinds: EscapeRoute, OpenArea, HighRiskTaskArea, General (a calculation surface without a verdict). Stairs, places and equipment are added on the window's Zones page.");
            try
            {
                z.WidthM = AutomationRunRequest.Number(o, "widthM", 0.1, 100);
                z.HeightM = AutomationRunRequest.Number(o, "heightM", 0, 10);
                z.TaskLx = AutomationRunRequest.Number(o, "taskLx", 1, 100000);
            }
            catch (AutomationRefusedException ex) { throw Wrong(ex.Message); }

            if (o["points"] is JToken points && points.Type != JTokenType.Null)
            {
                const string each = "each point needs 'x' and 'y' in metres.";
                double Metres(JToken t) => t != null && (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) && Math.Abs(t.Value<double>()) < 1e6
                    ? t.Value<double>() : throw Wrong(each);
                if (!(points is JArray items) || items.Count < 2 || items.Count > MaxPoints) throw Wrong($"'points' must be a list of 2 to {MaxPoints} points.");
                z.Points = items.Select(p => p is JObject at ? new Vec2(Metres(at["x"]), Metres(at["y"])) : throw Wrong(each)).ToList();
            }
            if (o["lineIds"] is JToken ids && ids.Type != JTokenType.Null)
            {
                if (!(ids is JArray items) || items.Count == 0 || items.Any(i => i.Type != JTokenType.Integer || i.Value<long>() <= 0 || i.Value<long>() > int.MaxValue))
                    throw Wrong("'lineIds' must be a list of element ids of detail or model lines.");
                z.LineIds = items.Select(i => i.Value<int>()).Distinct().ToList();
            }
            int shapes = (z.Room.Length > 0 ? 1 : 0) + (z.Points != null ? 1 : 0) + (z.LineIds != null ? 1 : 0);
            if (shapes > 1) throw Wrong("give one of 'room', 'points' and 'lineIds'.");
            if (z.Name.Length == 0 && shapes == 0) throw Wrong("give the shape, or the 'name' of a zone to change.");
            return z;
        }

        /// <summary>
        /// Adds the zones to <paramref name="area"/>, or changes the ones with their names, and takes the named ones away. A
        /// width that is not known goes to <paramref name="missing"/>. The area may be changed in part when this refuses, so
        /// save it only afterwards. <paramref name="readLines"/> gives the segments of model lines by element id.
        /// </summary>
        public void ApplyTo(AnalysisArea area, Func<List<int>, List<WallSegment2D>> readLines, List<MissingSetting> missing)
        {
            foreach (string name in Remove)
            {
                CalculationZone gone = Named(area, name) ?? throw NoZone(area, name);
                if (_zones.Any(z => Is(z.Name, name))) throw new AutomationRefusedException($"'{name}' is both in 'zones' and in 'remove'.");
                area.Zones.Remove(gone);
            }
            foreach (Wanted w in _zones) Apply(w, area, readLines, missing);
        }

        private void Apply(Wanted w, AnalysisArea area, Func<List<int>, List<WallSegment2D>> readLines, List<MissingSetting> missing)
        {
            RoomPolygon room = w.Room.Length > 0 ? Room(area, w.Room) : null;
            // A room is one open area, whatever it is called
            CalculationZone ofRoom = room == null ? null
                : area.Zones.FirstOrDefault(z => z.Kind == ZoneKind.OpenArea && (room.IsModelRoom ? z.RoomKey == room.ModelRoomKey : z.Outline.SequenceEqual(room.Vertices)));
            CalculationZone zone = w.Name.Length > 0 ? Named(area, w.Name) : ofRoom;
            bool isNew = zone == null;
            string label = w.Name.Length > 0 ? $"'{w.Name}'" : "The zone";
            AutomationRefusedException Wrong(string why) => new AutomationRefusedException($"{label}: {why}", Rooms(area));

            ZoneKind kind = w.Kind ?? zone?.Kind ?? throw Wrong("there is no zone of this name yet; give its 'kind': EscapeRoute, OpenArea, HighRiskTaskArea or General.");
            bool risk = kind == ZoneKind.HighRiskTaskArea, surface = kind == ZoneKind.General;
            if (kind != ZoneKind.EscapeRoute && kind != ZoneKind.OpenArea && !risk && !surface) throw Wrong("stairs, places and equipment are changed on the window's Zones page.");
            if (!isNew && zone.Kind != kind) throw Wrong($"it is of kind {zone.Kind}. Remove it first, or use another name.");
            bool route = kind == ZoneKind.EscapeRoute;
            if (route && room != null) throw Wrong("an escape route is a line: give 'points' or 'lineIds' along its middle.");
            if (risk && room != null) throw Wrong("a high-risk task area is the place of the work: give 'points' or 'lineIds' around it.");
            if (surface && room != null) throw Wrong("a calculation surface is one place: give 'points' or 'lineIds' around it.");
            if (!risk && w.TaskLx != null || !risk && !surface && w.HeightM != null) throw Wrong("only a high-risk task area has 'heightM' and 'taskLx', and a calculation surface 'heightM'.");
            if (ofRoom != null && ofRoom != zone) throw Wrong($"the room is already the open area '{ofRoom.Name}'. Leave it as it is, or remove it first.");
            if (!route && w.WidthM != null) throw Wrong("only an escape route has 'widthM'.");
            if (isNew && room == null && w.Points == null && w.LineIds == null) throw Wrong("give its shape: " + (route ? "'points' or 'lineIds' along its middle." : risk || surface ? "'points' or 'lineIds' around it." : "'room', 'points' or 'lineIds' around it."));

            if (isNew) zone = new CalculationZone { Kind = kind };
            List<WallSegment2D> lines = null;
            if (w.LineIds != null)
            {
                lines = readLines(w.LineIds);
                if (lines.Count == 0) throw Wrong("none of 'lineIds' is a line.");
            }
            if (route && (w.Points != null || lines != null))
            {
                List<Vec2> centre = w.Points ?? ZoneGeometry.Chain(lines) ?? throw Wrong("the lines do not form one route. They must join end to end, without branches or gaps; a branch is its own route.");
                if (ZoneGeometry.Length(centre) < 0.01) throw Wrong("its points are all in one place.");
                zone.CentreLine = centre;
                zone.Source = lines != null ? "Detail lines" : "Points";
            }
            else if (!route && (room != null || w.Points != null || lines != null))
            {
                List<Vec2> outline = room != null ? new List<Vec2>(room.Vertices) : w.Points;
                if (lines != null) outline = RoomDetector.OuterOutline(lines) ?? throw Wrong("the lines do not close around an area.");
                if (new RoomPolygon { Vertices = outline }.Area < 0.01) throw Wrong("its points do not enclose an area; give at least 3 around it.");
                zone.Outline = outline;
                zone.RoomKey = room?.ModelRoomKey ?? "";
                zone.Source = room == null ? (lines != null ? "Detail lines" : "Points") : room.IsModelRoom ? "Room" : "Boundary";
            }
            zone.WidthM = w.WidthM ?? zone.WidthM;
            zone.TaskHeightM = w.HeightM ?? zone.TaskHeightM;
            zone.TaskLx = w.TaskLx ?? zone.TaskLx;

            if (isNew)
            {
                zone.Name = w.Name.Length > 0 ? w.Name : FreeName(area, room != null && room.IsModelRoom ? room.Name : "", route ? "Escape route" : risk ? "High-risk area" : surface ? "Surface" : "Open area");
                area.Zones.Add(zone);
            }
            (isNew ? Added : Changed).Add(zone.Name);
            label = $"'{zone.Name}'";

            if (route && !(zone.WidthM > 0))
            {
                missing.Add(new MissingSetting { Field = $"widthM of {label}", Why = "Width of the escape route, m. The part of it that is judged depends on the width." });
                return;
            }
            if (risk && zone.TaskLx == null)
                missing.Add(new MissingSetting { Field = $"taskLx of {label}", Why = "Average illuminance the task needs in normal lighting (EN 12464-1), lx. The limit is 10 % of it, at least 15 lx." });
            if (risk && zone.TaskHeightM == null)
            {
                missing.Add(new MissingSetting { Field = $"heightM of {label}", Why = "Height of the working surface above the floor, m. The illuminance is calculated there." });
                return;
            }
            ZonePointSet set = ZoneGeometry.Points(zone, area.BoundaryRooms);
            if (set.Points.Count > 0 && set.OutsideCount == set.Points.Count && area.BoundaryRooms.Count > 0)
                throw Wrong("it is wholly outside the area's rooms. Points are in metres, in the model's internal coordinates; 'rooms' has the outlines.");
            if (set.Points.Count == 0) throw Wrong(risk || surface ? "no calculation points are left in it." : FormattableString.Invariant($"no calculation points are left in it: an open area is judged without a {ZoneGeometry.BorderM:0.0} m border."));
        }

        /// <summary>The area's zones with their shapes, and the outlines of its rooms to give points in.</summary>
        public static JObject Row(AnalysisArea area)
        {
            JObject row = Rooms(area);
            row["zones"] = new JArray(area.Zones.Select(z =>
            {
                bool route = z.Kind == ZoneKind.EscapeRoute, line = route || ZoneResult.IsPoint(z.Kind);
                ZonePointSet set = ZoneGeometry.Points(z, area.BoundaryRooms);
                var zone = new JObject { ["name"] = z.Name, ["kind"] = z.Kind.ToString(), ["source"] = z.Source, ["points"] = Points(line ? z.CentreLine : z.Outline) };
                if (route)
                {
                    zone["widthM"] = z.WidthM > 0 ? z.WidthM : (double?)null;
                    zone["lengthM"] = Round(ZoneGeometry.Length(z.CentreLine));
                    zone["judgedWidthM"] = z.WidthM > 0 ? Round(2 * ZoneGeometry.EvaluatedHalfWidth(z.WidthM), 3) : (double?)null;
                }
                else if (!line) zone["areaM2"] = Round(new RoomPolygon { Vertices = z.Outline }.Area, 1);
                if (z.Kind == ZoneKind.Equipment)
                {
                    zone["heightM"] = z.HeightM > 0 ? z.HeightM : (double?)null;
                    zone["fromModel"] = z.IsFromModel;
                }
                if (z.Kind == ZoneKind.General) zone["heightM"] = z.TaskHeightM ?? 0;
                if (z.Kind == ZoneKind.Stairs)
                {
                    zone["treads"] = z.Treads?.Count(t => !t.IsLanding) ?? 0;
                    zone["landings"] = z.Treads?.Count(t => t.IsLanding) ?? 0;
                }
                if (z.Kind == ZoneKind.HighRiskTaskArea)
                {
                    zone["heightM"] = z.TaskHeightM;
                    zone["taskLx"] = z.TaskLx;
                }
                zone["calculationPoints"] = set.Points.Count;
                zone["outsideTheRooms"] = set.OutsideCount;
                return zone;
            }));
            return row;
        }

        private static JObject Rooms(AnalysisArea area) => new JObject
        {
            ["rooms"] = new JArray(area.BoundaryRooms.Select(r => new JObject { ["room"] = r.Name, ["key"] = r.ModelRoomKey, ["outline"] = Points(r.Vertices) }))
        };

        private static JArray Points(IEnumerable<Vec2> points) => new JArray(points.Select(p => new JObject { ["x"] = Round(p.X, 3), ["y"] = Round(p.Y, 3) }));

        private static bool Is(string a, string b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

        private static CalculationZone Named(AnalysisArea area, string name)
        {
            var found = area.Zones.Where(z => Is(z.Name, name)).ToList();
            return found.Count <= 1 ? found.FirstOrDefault()
                : throw new AutomationRefusedException($"{found.Count} zones are called '{name}'. The user can rename them on the window's Zones page.");
        }

        private static AutomationRefusedException NoZone(AnalysisArea area, string name) =>
            new AutomationRefusedException($"The area has no zone '{name}'. See 'zones'.", new JObject { ["zones"] = new JArray(area.Zones.Select(z => z.Name)) });

        /// <summary>One of the area's rooms by key, "number name", number or name.</summary>
        private static RoomPolygon Room(AnalysisArea area, string wanted)
        {
            var found = area.BoundaryRooms.Where(r => r.IsModelRoom && r.ModelRoomKey == wanted).ToList();
            if (found.Count == 0) found = area.BoundaryRooms.Where(r => Is(r.Name, wanted)).ToList();
            if (found.Count == 0) found = area.BoundaryRooms.Where(r => r.Name.StartsWith(wanted + " ", StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count == 0) found = area.BoundaryRooms.Where(r => r.Name.EndsWith(" " + wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count == 1) return found[0];
            throw new AutomationRefusedException((found.Count == 0 ? $"The area has no room '{wanted}'." : $"'{wanted}' fits {found.Count} rooms: give the key.") + " See 'rooms'.", Rooms(area));
        }

        private static string FreeName(AnalysisArea area, string name, string stem)
        {
            bool Taken(string n) => area.Zones.Any(z => Is(z.Name, n));
            if (name.Length > 0 && !Taken(name)) return name;
            int i = 1;
            while (Taken(stem + " " + i)) i++;
            return stem + " " + i;
        }
    }
}
