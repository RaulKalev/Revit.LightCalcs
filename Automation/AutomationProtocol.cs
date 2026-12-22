using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using LightCalcs.Domain;
using LightCalcs.Photometry;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LightCalcs.Automation
{
    /// <summary>A request that cannot be carried out; its message tells the caller what to change.</summary>
    public class AutomationRefusedException : Exception
    {
        public AutomationRefusedException(string message, JObject details = null) : base(message) { Details = details; }

        /// <summary>Extra fields for the answer, such as the levels to choose from; may be null.</summary>
        public JObject Details { get; }
    }

    /// <summary>
    /// The JSON of <c>LightCalcsAutomation</c> (docs/ai-automation-api.md): reading a request, choosing the levels and rooms it
    /// names, and writing the answer. Revit-free, so the unit tests cover it.
    /// </summary>
    public static class AutomationProtocol
    {
        public const string OpStatus = "status", OpListRooms = "listRooms", OpListLuminaires = "listLuminaires",
            OpRun = "run", OpJob = "job", OpGetResults = "getResults", OpSetLightFile = "setLightFile", OpTryLayout = "tryLayout",
            OpReport = "report", OpDraw = "draw", OpSetZones = "setZones", OpListProfiles = "listProfiles";

        public static readonly string[] Operations = { OpStatus, OpListRooms, OpListLuminaires, OpRun, OpJob, OpGetResults, OpSetLightFile, OpTryLayout, OpReport, OpDraw, OpSetZones, OpListProfiles };

        /// <summary>The value of "level" that means every storey.</summary>
        public const string AllLevels = "*";

        // ---------------------------------------------------------------- request

        public static JObject ParseRequest(string json)
        {
            try { return JObject.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json); }
            catch (JsonException ex) { throw new AutomationRefusedException("The request is not a JSON object: " + ex.Message); }
        }

        /// <summary>The operation's name as this API spells it.</summary>
        public static string Operation(JObject request)
        {
            string given = Text(request, "operation");
            return Operations.FirstOrDefault(o => string.Equals(o, given, StringComparison.OrdinalIgnoreCase))
                ?? throw new AutomationRefusedException($"Unknown operation '{given}'. Operations: {string.Join(", ", Operations)}.");
        }

        /// <summary>A text field, trimmed; "" when it is missing.</summary>
        public static string Text(JObject request, string name)
        {
            JToken t = request[name];
            if (t == null || t.Type == JTokenType.Null) return "";
            if (t is JContainer) throw new AutomationRefusedException($"'{name}' must be a text.");
            return Convert.ToString(((JValue)t).Value, CultureInfo.InvariantCulture).Trim();
        }

        /// <summary>A list of texts (numbers are taken as text: a room can be numbered 104); empty when it is missing.</summary>
        public static List<string> Texts(JObject request, string name)
        {
            JToken t = request[name];
            if (t == null || t.Type == JTokenType.Null) return new List<string>();
            if (!(t is JArray items) || items.Any(i => i is JContainer || i.Type == JTokenType.Null))
                throw new AutomationRefusedException($"'{name}' must be a list of texts.");
            return items.Select(i => Convert.ToString(((JValue)i).Value, CultureInfo.InvariantCulture).Trim()).Where(s => s.Length > 0).Distinct().ToList();
        }

        /// <summary>A job's id; refused when it does not look like one, because it names a file.</summary>
        public static string JobId(JObject request)
        {
            string id = Text(request, "jobId");
            return id.Length == 0 || Regex.IsMatch(id, "^job_[0-9_]{1,40}$") ? id : throw new AutomationRefusedException($"'{id}' is no job id.");
        }

        /// <summary>Refuses a request with a field the operation does not know, so that a wrong one is not silently left out.</summary>
        public static void RefuseUnknown(JObject request, IReadOnlyCollection<string> fields)
        {
            var unknown = request.Properties().Select(p => p.Name).Where(n => !fields.Contains(n)).ToList();
            if (unknown.Count > 0)
                throw new AutomationRefusedException($"Unknown field(s): {string.Join(", ", unknown)}. Fields: {string.Join(", ", fields.Where(f => f != "operation"))}.");
        }

        public static bool Flag(JObject request, string name)
        {
            JToken t = request[name];
            if (t == null || t.Type == JTokenType.Null) return false;
            return t.Type == JTokenType.Boolean ? t.Value<bool>() : throw new AutomationRefusedException($"'{name}' must be true or false.");
        }

        // ---------------------------------------------------------------- answer

        /// <summary>The answer to a request that was carried out: status "done" and the fields of <paramref name="data"/>.</summary>
        public static string Done(int apiVersion, string message, JObject data) => Answer(true, "done", apiVersion, message, data);

        public static string Refused(int apiVersion, AutomationRefusedException why) => Answer(false, "refused", apiVersion, why.Message, why.Details);

        public static string Failed(int apiVersion, Exception ex) => Answer(false, "failed", apiVersion, "LightCalcs failed: " + ex.Message, null);

        private static string Answer(bool ok, string status, int apiVersion, string message, JObject data)
        {
            var answer = new JObject { ["ok"] = ok, ["status"] = status, ["message"] = message, ["apiVersion"] = apiVersion };
            if (data != null) answer.Merge(data);
            return answer.ToString(Formatting.None);
        }

        /// <summary>A length or area as it is worth reading: rounded to <paramref name="digits"/> decimals.</summary>
        public static double Round(double v, int digits = 2) => Math.Round(v, digits, MidpointRounding.AwayFromZero);

        // ---------------------------------------------------------------- levels and rooms

        /// <summary>
        /// The level called <paramref name="name"/> (without regard to case), else the only one with that in its name.
        /// Levels of one name at the same height are one.
        /// </summary>
        public static ModelLevel FindLevel(IReadOnlyCollection<ModelLevel> levels, string name)
        {
            var found = levels.Where(l => string.Equals(l.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count == 0) found = levels.Where(l => l.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (found.Count == 0) throw LevelProblem($"There is no level '{name}'.", levels);
            if (found.Any(l => !ModelRooms.IsOnFloor(l.ElevationM, found[0].ElevationM)))
                throw LevelProblem($"'{name}' fits several levels: {string.Join(", ", found.Select(l => l.Name))}. Give the whole name.", levels);
            return found[0];
        }

        public static AutomationRefusedException LevelProblem(string message, IEnumerable<ModelLevel> levels) =>
            new AutomationRefusedException(message + " See 'levels'.", new JObject { ["levels"] = LevelRows(levels) });

        public static JArray LevelRows(IEnumerable<ModelLevel> levels) => new JArray(levels.Select(l =>
            new JObject { ["name"] = l.Name, ["elevationM"] = Round(l.ElevationM), ["rooms"] = l.Rooms }));

        /// <summary>
        /// The rooms named in a request: by key, number, "number name" or name. Refuses names that fit no room or several, listing
        /// them all at once. Each room comes once, in the order asked for.
        /// </summary>
        public static List<ModelRoom> PickRooms(IReadOnlyCollection<ModelRoom> rooms, IEnumerable<string> wanted)
        {
            var picked = new List<ModelRoom>();
            var problems = new List<string>();
            var candidates = new JArray();
            foreach (string w in wanted)
            {
                var found = rooms.Where(r => r.Key == w).ToList();
                if (found.Count == 0) found = rooms.Where(r => string.Equals(r.Number.Trim(), w, StringComparison.OrdinalIgnoreCase)).ToList();
                if (found.Count == 0) found = rooms.Where(r => string.Equals(r.Title, w, StringComparison.OrdinalIgnoreCase)).ToList();
                if (found.Count == 0) found = rooms.Where(r => string.Equals(r.Name.Trim(), w, StringComparison.OrdinalIgnoreCase)).ToList();
                if (found.Count == 1)
                {
                    if (!picked.Contains(found[0])) picked.Add(found[0]);
                    continue;
                }
                problems.Add(found.Count == 0 ? $"there is no room '{w}'" : $"'{w}' fits {found.Count} rooms (give the level or the room's key)");
                foreach (ModelRoom r in found) candidates.Add(RoomRow(r));
            }
            if (problems.Count > 0)
                throw new AutomationRefusedException("Not all rooms could be told: " + string.Join("; ", problems) + ".",
                    candidates.Count > 0 ? new JObject { ["candidates"] = candidates } : null);
            return picked;
        }

        public static JObject RoomRow(ModelRoom r)
        {
            var row = new JObject
            {
                ["key"] = r.Key, ["number"] = r.Number, ["name"] = r.Name, ["level"] = r.LevelName, ["areaM2"] = Round(r.AreaM2, 1)
            };
            if (r.SourceName.Length > 0) row["link"] = r.SourceName;
            return row;
        }

        // ---------------------------------------------------------------- luminaires

        /// <summary>A luminaire category as Revit's enum spells it: "Lighting Fixtures" and "LightingFixtures" are OST_LightingFixtures.</summary>
        public static string CategoryName(string given)
        {
            string name = given.Replace(" ", "");
            return name.Length == 0 || name.StartsWith("OST_", StringComparison.OrdinalIgnoreCase) ? name : "OST_" + name;
        }

        /// <summary>
        /// A luminaire type with its light file. <c>lightFile</c> is null when none is chosen; <c>problem</c> says why a
        /// chosen one cannot be used. The values are the file's own.
        /// </summary>
        public static JObject TypeRow(LuminaireTypeGroup group, bool withIds)
        {
            var row = new JObject
            {
                ["type"] = group.TypeKey, ["count"] = group.Count, ["mounting"] = group.Mapping.Mounting.ToString(), ["lightFile"] = null
            };
            if (HasLightFile(group))
            {
                LoadedPhotometry loaded = PhotometryLibrary.Load(group.Mapping.PhotometricFilePath);
                var file = new JObject { ["path"] = group.Mapping.PhotometricFilePath, ["usable"] = loaded.Problem == null };
                if (loaded.Problem != null) file["problem"] = loaded.Problem;
                else
                {
                    file["format"] = loaded.Result.Data.SourceFormat.ToString();
                    file["fluxLm"] = Round(loaded.Distribution.FluxLm(), 0);
                }
                file["turnDeg"] = group.Mapping.PhotometryTurnDeg;
                row["lightFile"] = file;
            }
            if (withIds) row["elementIds"] = new JArray(group.Instances.Select(i => i.ElementId));
            return row;
        }

        private static bool HasLightFile(LuminaireTypeGroup g) => !string.IsNullOrWhiteSpace(g.Mapping?.PhotometricFilePath);

        /// <summary>Whether the type can be calculated: a light file is chosen and can be read.</summary>
        public static bool IsReady(LuminaireTypeGroup g) => HasLightFile(g) && PhotometryLibrary.Load(g.Mapping.PhotometricFilePath).Problem == null;

        // ---------------------------------------------------------------- areas

        /// <summary>One of the project's areas with the state of each lighting it is set up for.</summary>
        public static JObject AreaRow(AnalysisArea area)
        {
            var row = new JObject
            {
                ["id"] = area.Id, ["name"] = area.Name,
                ["rooms"] = new JArray(area.BoundaryRooms.Select(r => r.Name)),
                ["luminaires"] = area.LuminaireGroups.Sum(g => g.Count)
            };
            row["lightings"] = new JArray(area.Lightings.Select(mode =>
            {
                AnalysisArea a = area.In(mode);
                return new JObject
                {
                    ["mode"] = mode.ToString(), ["results"] = a.ResultStatus.ToString(),
                    ["lastRunUtc"] = a.LastRunUtc?.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                    ["maintenanceFactor"] = a.MaintenanceFactor
                };
            }));
            return row;
        }
    }
}
