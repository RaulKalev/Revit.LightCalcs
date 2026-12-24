using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using Newtonsoft.Json.Linq;
using static LightCalcs.Automation.AutomationProtocol;

namespace LightCalcs.Automation
{
    /// <summary>The task areas of a run request and the list of room types with their required values. Revit-free.</summary>
    public static class AutomationTaskAreas
    {
        public const int MaxAreas = 200, MaxPoints = 200;
        private static readonly string[] Fields = { "name", "kind", "points", "heightM", "requiredAverageLx", "requiredUniformity" };

        /// <summary>The areas asked for, in the ranges of the window; null when not given.</summary>
        public static List<TaskArea> ParseList(JToken json)
        {
            if (json == null || json.Type == JTokenType.Null) return null;
            if (!(json is JArray items) || items.Count > MaxAreas) throw new AutomationRefusedException($"'taskAreas' must be a list of at most {MaxAreas} task areas.");
            List<TaskArea> areas = items.Select((t, i) => Parse(t, i + 1)).ToList();
            string twice = areas.GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1)?.Key;
            if (twice != null) throw new AutomationRefusedException($"Two task areas are called '{twice}'.");
            return areas;
        }

        private static TaskArea Parse(JToken json, int number)
        {
            AutomationRefusedException Wrong(string why) => new AutomationRefusedException($"Task area {number}: {why}");
            if (!(json is JObject o)) throw Wrong("give {\"name\": \"Desk 1\", \"points\": [{\"x\": 1, \"y\": 2}, …]}.");
            var unknown = o.Properties().Select(p => p.Name).Where(n => !Fields.Contains(n)).ToList();
            if (unknown.Count > 0) throw Wrong($"unknown field(s) {string.Join(", ", unknown)}. Fields: {string.Join(", ", Fields)}.");
            const string each = "each point needs 'x' and 'y' in metres.";
            double Metres(JToken t) => t != null && (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) && Math.Abs(t.Value<double>()) < 1e6 ? t.Value<double>() : throw Wrong(each);
            if (!(o["points"] is JArray points) || points.Count < 3 || points.Count > MaxPoints) throw Wrong($"'points' must be a list of 3 to {MaxPoints} points around it.");
            string kind = Text(o, "kind");
            if (kind.Length > 0 && !string.Equals(kind, nameof(TaskAreaKind.Task), StringComparison.OrdinalIgnoreCase) && !string.Equals(kind, nameof(TaskAreaKind.Surface), StringComparison.OrdinalIgnoreCase))
                throw Wrong($"unknown kind '{kind}'. Kinds: Task, Surface. Stairs are picked on the window's Zones page.");
            try
            {
                var area = new TaskArea
                {
                    Name = Text(o, "name"), Kind = string.Equals(kind, nameof(TaskAreaKind.Surface), StringComparison.OrdinalIgnoreCase) ? TaskAreaKind.Surface : TaskAreaKind.Task,
                    Outline = points.Select(p => p is JObject at ? new Vec2(Metres(at["x"]), Metres(at["y"])) : throw Wrong(each)).ToList(),
                    HeightM = AutomationRunRequest.Number(o, "heightM", 0, 10),
                    RequiredAverageLx = AutomationRunRequest.Number(o, "requiredAverageLx", 1, 100000),
                    RequiredUniformity = AutomationRunRequest.Number(o, "requiredUniformity", 0.01, 1)
                };
                if (area.Name.Length == 0) area.Name = (area.IsTask ? "Task area " : "Surface ") + number;
                return TaskAreaGeometry.AreaM2(area) > 0.01 ? area : throw Wrong("its points enclose no area.");
            }
            catch (AutomationRefusedException ex) when (!ex.Message.StartsWith("Task area ", StringComparison.Ordinal)) { throw Wrong(ex.Message); }
        }

        /// <summary>The areas of a request instead of the ones before. Stairs stay: they are picked in the window and a request cannot give them.</summary>
        public static List<TaskArea> Replace(List<TaskArea> before, List<TaskArea> wanted)
        {
            var stairs = (before ?? new List<TaskArea>()).Where(t => t.Kind == TaskAreaKind.Stairs).ToList();
            string twice = wanted.Select(t => t.Name).FirstOrDefault(n => stairs.Any(s => string.Equals(s.Name, n, StringComparison.OrdinalIgnoreCase)));
            if (twice != null) throw new AutomationRefusedException($"'{twice}' is a stair of the area. Use another name.");
            return wanted.Select(t => t.Clone()).Concat(stairs).ToList();
        }

        /// <summary>The task areas under the names a request uses.</summary>
        public static JArray Rows(IEnumerable<TaskArea> areas) => new JArray(areas.Select(a => new JObject
        {
            ["name"] = a.Name, ["kind"] = a.Kind.ToString(), ["treads"] = a.Treads?.Count(t => !t.IsLanding), ["landings"] = a.Treads?.Count(t => t.IsLanding), ["points"] = new JArray(a.Outline.Select(p => new JObject { ["x"] = Round(p.X, 3), ["y"] = Round(p.Y, 3) })), ["areaM2"] = Round(TaskAreaGeometry.AreaM2(a), 2),
            ["heightM"] = a.HeightM, ["requiredAverageLx"] = a.RequiredAverageLx, ["requiredUniformity"] = a.RequiredUniformity
        }));

        /// <summary>The room types a request's "profile" can name.</summary>
        public static JArray Profiles() => new JArray(RoomProfiles.All.Select(p => new JObject
        {
            ["profile"] = p.Key, ["name"] = p.Name, ["nameEt"] = p.NameEt, ["requiredAverageLx"] = p.AverageLx, ["requiredUniformity"] = p.Uniformity, ["highestUgr"] = p.HighestUgr,
            ["requiredCylindricalLx"] = p.CylindricalLx, ["requiredWallLx"] = p.WallLx, ["requiredCeilingLx"] = p.CeilingLx
        }));

        public static RoomProfile Profile(string key) => key.Length == 0 ? null : RoomProfiles.ByKey(key) ??
            throw new AutomationRefusedException($"There is no room type '{key}'. See 'profiles'.", new JObject { ["profiles"] = Profiles() });
    }
}
