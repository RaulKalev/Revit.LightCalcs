using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using Newtonsoft.Json.Linq;
using static LightCalcs.Automation.AutomationProtocol;

namespace LightCalcs.Automation
{
    /// <summary>
    /// The "run" operation's request: which rooms or area to calculate and with what settings. A setting that is not given
    /// stays null, so what the caller chose and what LightCalcs filled in can be told apart. Revit-free.
    /// </summary>
    public class AutomationRunRequest
    {
        private static readonly string[] NormalOnly =
        {
            "ceilingReflectance", "wallReflectance", "floorReflectance", "ceilingHeightM", "eyeHeightM",
            "requiredAverageLx", "requiredUniformity", "highestUgr", "utilisationProfile",
            "profile", "requiredCylindricalLx", "requiredWallLx", "requiredCeilingLx", "taskAreas"
        };

        private static readonly string[] Fields = new[]
        {
            "operation", "rooms", "level", "category", "areaName", "area", "mode", "gridSpacingM", "heightM", "borderM",
            "maintenanceFactor", "leaveOutTypes", "luminaireLinks", "withoutVerdict", "zones"
        }.Concat(NormalOnly).ToArray();

        /// <summary>Every field a run request can have.</summary>
        public static IReadOnlyList<string> FieldNames => Fields;

        public List<string> Rooms { get; private set; }
        public string Level { get; private set; }
        public string AreaName { get; private set; }
        public string Area { get; private set; }
        public CalculationMode? Mode { get; private set; }
        public double? GridSpacingM { get; private set; }
        public double? HeightM { get; private set; }
        public double? BorderM { get; private set; }
        public double? MaintenanceFactor { get; private set; }
        public double? CeilingReflectance { get; private set; }
        public double? WallReflectance { get; private set; }
        public double? FloorReflectance { get; private set; }
        public double? CeilingHeightM { get; private set; }
        public double? EyeHeightM { get; private set; }
        public double? RequiredAverageLx { get; private set; }
        public double? RequiredUniformity { get; private set; }
        public double? HighestUgr { get; private set; }
        public string UtilisationProfile { get; private set; }
        public double? RequiredCylindricalLx { get; private set; }
        public double? RequiredWallLx { get; private set; }
        public double? RequiredCeilingLx { get; private set; }

        /// <summary>The room type whose required values are taken; a value given beside it wins.</summary>
        public RoomProfile Profile { get; private set; }

        /// <summary>The area's task areas from now on; null = not given, so they stay.</summary>
        public List<TaskArea> TaskAreas { get; private set; }

        /// <summary>Luminaire types that take no part; null = not given.</summary>
        public List<string> LeaveOutTypes { get; private set; }

        /// <summary>Linked models whose luminaires in the rooms take part, by name; null = not given.</summary>
        public List<string> LuminaireLinks { get; private set; }

        /// <summary>Escape routes and open areas to add to the area or change in it; null = not given.</summary>
        public AutomationZones Zones { get; private set; }

        /// <summary>The user agreed to values without a pass or fail, so a missing factor or required value does not stop the run.</summary>
        public bool WithoutVerdict { get; private set; }

        /// <summary>Reads the request. The ranges are those of the window's fields. An unknown field is refused: ignored, it would calculate with another setting than meant.</summary>
        public static AutomationRunRequest Parse(JObject json)
        {
            RefuseUnknown(json, Fields);
            var r = new AutomationRunRequest
            {
                Rooms = Texts(json, "rooms"), Level = Text(json, "level"), AreaName = Text(json, "areaName"), Area = Text(json, "area"),
                Mode = ModeOf(json),
                GridSpacingM = Number(json, "gridSpacingM", 0.1, 10),
                HeightM = Number(json, "heightM", 0, 10),
                BorderM = Number(json, "borderM", 0, 10),
                MaintenanceFactor = Number(json, "maintenanceFactor", 0.01, 1),
                CeilingReflectance = Number(json, "ceilingReflectance", 0, NormalLighting.MaxReflectance),
                WallReflectance = Number(json, "wallReflectance", 0, NormalLighting.MaxReflectance),
                FloorReflectance = Number(json, "floorReflectance", 0, NormalLighting.MaxReflectance),
                CeilingHeightM = Number(json, "ceilingHeightM", 1, 50),
                EyeHeightM = Number(json, "eyeHeightM", 0.5, 3),
                RequiredAverageLx = Number(json, "requiredAverageLx", 1, 100000),
                RequiredUniformity = Number(json, "requiredUniformity", 0.01, 1),
                HighestUgr = Number(json, "highestUgr", 10, 40),
                UtilisationProfile = Text(json, "utilisationProfile"),
                RequiredCylindricalLx = Number(json, "requiredCylindricalLx", 1, 100000),
                RequiredWallLx = Number(json, "requiredWallLx", 1, 100000),
                RequiredCeilingLx = Number(json, "requiredCeilingLx", 1, 100000),
                Profile = AutomationTaskAreas.Profile(Text(json, "profile")),
                TaskAreas = AutomationTaskAreas.ParseList(json["taskAreas"]),
                LeaveOutTypes = IsGiven(json, "leaveOutTypes") ? Texts(json, "leaveOutTypes") : null,
                LuminaireLinks = LinkNames(json),
                WithoutVerdict = Flag(json, "withoutVerdict"),
                Zones = AutomationZones.ParseList(json["zones"])
            };
            if (r.Area.Length > 0 == r.Rooms.Count > 0)
                throw new AutomationRefusedException("Give either 'rooms' (a new area is made of them) or 'area' (an area to calculate again).");
            if (r.Area.Length > 0 && (r.AreaName.Length > 0 || r.Level.Length > 0 || Text(json, "category").Length > 0))
                throw new AutomationRefusedException("'areaName', 'level' and 'category' belong to a new area; an existing one keeps its own.");
            var normal = NormalOnly.Where(n => IsGiven(json, n)).ToList();
            if (r.Mode == CalculationMode.Exterior && normal.Count > 0) throw new AutomationRefusedException(OutdoorsInWindow);
            if (r.Mode == CalculationMode.Emergency && normal.Count > 0)
                throw new AutomationRefusedException($"Only Normal lighting uses {string.Join(", ", normal)}.");
            return r;
        }

        /// <summary>The "mode" of a request, or null when it is missing.</summary>
        public static CalculationMode? ModeOf(JObject json)
        {
            string text = Text(json, "mode");
            if (text.Length == 0) return null;
            foreach (CalculationMode m in new[] { CalculationMode.Emergency, CalculationMode.Normal, CalculationMode.Exterior })
                if (string.Equals(text, m.ToString(), StringComparison.OrdinalIgnoreCase)) return m;
            throw new AutomationRefusedException($"Unknown mode '{text}'. Modes: Emergency, Normal, Exterior.");
        }

        /// <summary>Whether the request has anything only normal lighting uses.</summary>
        private bool HasNormalSettings => Profile != null || TaskAreas != null || (RequiredCylindricalLx ?? RequiredWallLx ?? RequiredCeilingLx ?? RequiredAverageLx ?? RequiredUniformity ??
                                                      HighestUgr ?? CeilingReflectance ?? WallReflectance ?? FloorReflectance ?? CeilingHeightM ?? EyeHeightM) != null;

        private const string OutdoorsInWindow = "The required values, task areas and other settings of outdoor lighting (EN 12464-2) are entered in the LightCalcs window; " +
                                                "a run takes them as they are and changes only the grid, border, maintenance factor and luminaire types.";

        /// <summary>The "luminaireLinks" of a request; null when it is missing.</summary>
        public static List<string> LinkNames(JObject json) => IsGiven(json, "luminaireLinks") ? Texts(json, "luminaireLinks") : null;

        private static bool IsGiven(JObject json, string name) => json[name] != null && json[name].Type != JTokenType.Null;

        internal static double? Number(JObject json, string name, double min, double max)
        {
            if (!IsGiven(json, name)) return null;
            JToken t = json[name];
            double v = t.Type == JTokenType.Integer || t.Type == JTokenType.Float ? t.Value<double>() : double.NaN;
            return v >= min && v <= max ? v
                : throw new AutomationRefusedException(FormattableString.Invariant($"'{name}' must be a number from {min} to {max}."));
        }

        /// <summary>
        /// Shows the asked lighting in <paramref name="area"/> and puts the given settings in it. What was not given stays as it
        /// is. Returns what the user has to decide before the run: nothing is filled in for them.
        /// </summary>
        public List<MissingSetting> ApplyTo(AnalysisArea area, bool isNewArea)
        {
            var missing = new List<MissingSetting>();
            void Need(string field, string why) => missing.Add(new MissingSetting { Field = field, Why = why });

            if (Mode == null && (isNewArea || area.Lightings.Count > 1))
            {
                Need("mode", isNewArea ? "Emergency (EN 1838, direct light) or Normal (EN 12464-1, with reflections)." : "The area has both Emergency and Normal lighting.");
                return missing;
            }
            CalculationMode mode = Mode ?? area.Mode;
            bool isNewLighting = isNewArea || !area.Lightings.Contains(mode);
            if (mode == CalculationMode.Exterior && isNewLighting)
                throw new AutomationRefusedException("Outdoor lighting (EN 12464-2) is set up in the LightCalcs window: Outdoor on the Grid page. Then it can be calculated here with 'area'.");
            if (!isNewArea && !area.CanSwitchTo(mode))
                throw new AutomationRefusedException($"The area '{area.Name}' has {string.Join(" and ", area.Lightings)} lighting, and an area holds two. Make another area for {mode}.");
            if (isNewArea) area.Mode = mode;
            else area.SwitchTo(mode);
            if (mode == CalculationMode.Exterior && HasNormalSettings) throw new AutomationRefusedException(OutdoorsInWindow);
            if (mode == CalculationMode.Emergency && HasNormalSettings)
                throw new AutomationRefusedException("The area has Emergency lighting; reflectances, ceiling and eye height required values and task areas belong to Normal lighting. Give mode Normal to calculate that.");
            if (mode != CalculationMode.Emergency && Zones?.Changes == true)
                throw new AutomationRefusedException("Escape routes and open areas are judged for Emergency lighting only. Give mode Emergency, or leave 'zones' out.");

            // Another lighting's grid is no choice for this one: emergency light is calculated on the floor
            if (isNewLighting && GridSpacingM == null) Need("gridSpacingM", "Distance between calculation points, m.");
            if (isNewLighting && HeightM == null) Need("heightM", "Height of the calculation points above the floor, m: 0 for escape routes, the height of the work for normal lighting.");
            area.Settings.GridSpacingM = GridSpacingM ?? area.Settings.GridSpacingM;
            area.Settings.ReceiverHeightM = HeightM ?? area.Settings.ReceiverHeightM;
            area.Settings.BoundaryOffsetM = BorderM ?? area.Settings.BoundaryOffsetM;

            area.MaintenanceFactor = MaintenanceFactor ?? area.MaintenanceFactor;
            if (area.MaintenanceFactor == null && !WithoutVerdict)
                Need("maintenanceFactor", "Share of the light left at the end of the maintenance interval, 0.01 to 1. The values are multiplied by it.");

            if (mode != CalculationMode.Normal) return missing;
            NormalLighting n = area.Normal;
            n.CeilingReflectance = CeilingReflectance ?? n.CeilingReflectance;
            n.WallReflectance = WallReflectance ?? n.WallReflectance;
            n.FloorReflectance = FloorReflectance ?? n.FloorReflectance;
            n.CeilingHeightM = CeilingHeightM ?? n.CeilingHeightM;
            n.EyeHeightM = EyeHeightM ?? n.EyeHeightM;
            Profile?.ApplyTo(n);
            n.RequiredAverageLx = RequiredAverageLx ?? n.RequiredAverageLx;
            n.RequiredUniformity = RequiredUniformity ?? n.RequiredUniformity;
            n.HighestUgr = HighestUgr ?? n.HighestUgr;
            n.RequiredCylindricalLx = RequiredCylindricalLx ?? n.RequiredCylindricalLx;
            n.RequiredWallLx = RequiredWallLx ?? n.RequiredWallLx;
            n.RequiredCeilingLx = RequiredCeilingLx ?? n.RequiredCeilingLx;
            if (TaskAreas != null) n.TaskAreas = AutomationTaskAreas.Replace(n.TaskAreas, TaskAreas);
            if (UtilisationProfile.Length > 0) n.UtilisationProfile = UtilisationProfile;
            if (!n.HasRequirements && !WithoutVerdict)
                Need("requiredAverageLx, requiredUniformity, highestUgr", "What the rooms have to reach (at least one), from EN 12464-1 or the brief. Or 'profile': the room type, see 'listProfiles'.");
            return missing;
        }

        /// <summary>Sets which luminaire types take no part. Not given, an area keeps its own choice and a new one uses every type.</summary>
        public void LeaveOut(AnalysisArea area, bool isNewArea)
        {
            if (LeaveOutTypes == null && !isNewArea) return;
            var wanted = LeaveOutTypes ?? new List<string>();
            bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            var unknown = wanted.Where(w => !area.LuminaireGroups.Any(g => Is(g.TypeKey, w))).ToList();
            if (unknown.Count > 0)
                throw new AutomationRefusedException($"The rooms have no luminaire type {string.Join(", ", unknown.Select(u => "'" + u + "'"))}. See 'types'.",
                    new JObject { ["types"] = new JArray(area.LuminaireGroups.Select(g => g.TypeKey)) });
            foreach (LuminaireTypeGroup g in area.LuminaireGroups)
            {
                if (g.Mapping == null) g.Mapping = new LuminaireTypeMapping { TypeKey = g.TypeKey };
                g.Mapping.IsLeftOut = wanted.Any(w => Is(g.TypeKey, w));
            }
        }

        /// <summary>Refuses a run that waits for the user: all that is missing at once, so they are asked once. <paramref name="more"/>: further fields for the answer.</summary>
        public static void RefuseIncomplete(IReadOnlyCollection<MissingSetting> missing, AnalysisArea area, JObject more = null)
        {
            var noFile = area.LuminaireGroups.Where(g => JobInputBuilder.IsUsed(g) && !IsReady(g)).ToList();
            if (missing.Count == 0 && noFile.Count == 0) return;
            var parts = new List<string>();
            if (missing.Count > 0) parts.Add("Ask the user for " + string.Join("; ", missing.Select(m => m.Field)) + " (see 'missing').");
            if (noFile.Count > 0)
                parts.Add($"{noFile.Count} luminaire type(s) have no usable light file: {string.Join("; ", noFile.Select(g => g.TypeKey))}. " +
                          "Ask the user for the IES or LDT file ('setLightFile' takes it), or which types to leave out.");
            var details = new JObject
            {
                ["missing"] = new JArray(missing.Select(m => new JObject { ["field"] = m.Field, ["why"] = m.Why })),
                ["types"] = new JArray(area.LuminaireGroups.Select(g => TypeRow(g, false))),
                ["typesWithoutUsableLightFile"] = new JArray(noFile.Select(g => g.TypeKey))
            };
            if (more != null) details.Merge(more);
            throw new AutomationRefusedException("Nothing was calculated. " + string.Join(" ", parts), details);
        }

        /// <summary>The settings the area's shown lighting is calculated with, and the names of those the request did not give.</summary>
        public JObject SettingsRow(AnalysisArea area)
        {
            var row = SettingsOf(area);
            var given = new Dictionary<string, bool>
            {
                ["gridSpacingM"] = GridSpacingM != null, ["heightM"] = HeightM != null, ["borderM"] = BorderM != null, ["maintenanceFactor"] = MaintenanceFactor != null,
                ["ceilingReflectance"] = CeilingReflectance != null, ["wallReflectance"] = WallReflectance != null, ["floorReflectance"] = FloorReflectance != null,
                ["ceilingHeightM"] = CeilingHeightM != null, ["eyeHeightM"] = EyeHeightM != null, ["requiredAverageLx"] = (RequiredAverageLx ?? Profile?.AverageLx) != null,
                ["requiredUniformity"] = (RequiredUniformity ?? Profile?.Uniformity) != null, ["highestUgr"] = (HighestUgr ?? Profile?.HighestUgr) != null,
                ["requiredCylindricalLx"] = (RequiredCylindricalLx ?? Profile?.CylindricalLx) != null, ["requiredWallLx"] = (RequiredWallLx ?? Profile?.WallLx) != null,
                ["requiredCeilingLx"] = (RequiredCeilingLx ?? Profile?.CeilingLx) != null, ["taskAreas"] = TaskAreas != null
            };
            row["notGiven"] = new JArray(row.Properties().Select(p => p.Name).Where(n => given.TryGetValue(n, out bool g) && !g).ToList());
            return row;
        }

        /// <summary>The settings of the area's shown lighting under the names a request uses.</summary>
        public static JObject SettingsOf(AnalysisArea area)
        {
            var row = new JObject
            {
                ["mode"] = area.Mode.ToString(), ["gridSpacingM"] = area.Settings.GridSpacingM, ["heightM"] = area.Settings.ReceiverHeightM,
                ["borderM"] = area.Settings.BoundaryOffsetM, ["maintenanceFactor"] = area.MaintenanceFactor
            };
            if (area.Mode == CalculationMode.Exterior)
            {
                ExteriorLighting x = area.Exterior ?? new ExteriorLighting();
                row["eyeHeightM"] = x.EyeHeightM;
                row["groundReflectance"] = x.GroundReflectance;
                row["requiredAverageLx"] = x.RequiredAverageLx;
                row["requiredUniformity"] = x.RequiredUniformity;
                row["highestRg"] = x.HighestGlare;
                row["environmentalZone"] = x.Zone?.ToString();
                row["utilisationProfile"] = x.UtilisationProfile;
                row["taskAreas"] = AutomationTaskAreas.Rows(x.TaskAreas);
            }
            if (area.Mode != CalculationMode.Normal) return row;
            NormalLighting n = area.Normal;
            row["ceilingReflectance"] = n.CeilingReflectance;
            row["wallReflectance"] = n.WallReflectance;
            row["floorReflectance"] = n.FloorReflectance;
            row["ceilingHeightM"] = n.CeilingHeightM;
            row["eyeHeightM"] = n.EyeHeightM;
            row["requiredAverageLx"] = n.RequiredAverageLx;
            row["requiredUniformity"] = n.RequiredUniformity;
            row["highestUgr"] = n.HighestUgr;
            row["utilisationProfile"] = n.UtilisationProfile;
            row["requiredCylindricalLx"] = n.RequiredCylindricalLx;
            row["requiredWallLx"] = n.RequiredWallLx;
            row["requiredCeilingLx"] = n.RequiredCeilingLx;
            row["taskAreas"] = AutomationTaskAreas.Rows(n.TaskAreas);
            return row;
        }
    }

    /// <summary>Something only the user can decide.</summary>
    public class MissingSetting
    {
        public string Field { get; set; }
        public string Why { get; set; }
    }

    /// <summary>Finding, naming and filling the area a run belongs to. Revit-free.</summary>
    public static class AutomationAreas
    {
        /// <summary>The area with this id or name.</summary>
        public static AnalysisArea Find(LightCalcsProject project, string idOrName)
        {
            var areas = project?.Areas ?? new List<AnalysisArea>();
            AnalysisArea byId = areas.FirstOrDefault(a => a.Id == idOrName);
            if (byId != null) return byId;
            var found = areas.Where(a => string.Equals(a.Name.Trim(), idOrName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count == 1) return found[0];
            throw new AutomationRefusedException((found.Count == 0 ? $"There is no area '{idOrName}'." : $"{found.Count} areas are called '{idOrName}': give the id.") + " See 'areas'.",
                new JObject { ["areas"] = new JArray(areas.Select(AreaRow)) });
        }

        /// <summary>
        /// The area with this id or name as it is with its calculated lighting shown; refuses when it has no results or two and
        /// no <paramref name="mode"/> chooses. <paramref name="noName"/> is the answer when none is named.
        /// </summary>
        public static AnalysisArea Calculated(LightCalcsProject project, string idOrName, CalculationMode? mode, string noName)
        {
            if (idOrName.Length == 0)
                throw new AutomationRefusedException(noName + " See 'areas'.", new JObject { ["areas"] = new JArray((project?.Areas ?? new List<AnalysisArea>()).Select(AreaRow)) });
            AnalysisArea area = Find(project, idOrName);
            var calculated = area.Lightings.Where(m => (mode == null || m == mode) && area.In(m).HasResults).ToList();
            if (calculated.Count == 0) throw new AutomationRefusedException($"The area '{area.Name}' has no {(mode == null ? "" : mode + " ")}results. Calculate it first.");
            if (calculated.Count > 1) throw new AutomationRefusedException($"The area '{area.Name}' has {string.Join(" and ", calculated)} results. Give 'mode'.");
            return area.In(calculated[0]);
        }

        /// <summary>
        /// The area new rooms go to: the untouched one a new project starts with, else one added at the end. The area the
        /// window shows does not change.
        /// </summary>
        public static AnalysisArea AddNew(LightCalcsProject project, string name)
        {
            AnalysisArea only = project.Areas.Count == 1 ? project.Areas[0] : null;
            bool untouched = only != null && only.Lightings.All(m => !only.In(m).HasResults) && only.BoundaryRooms.Count == 0 && only.WallGroups.Count == 0 &&
                             only.LuminaireGroups.Count == 0 && only.Zones.Count == 0;
            if (untouched) project.Areas.Clear();
            var area = new AnalysisArea { Name = FreeName(project, name) };
            if (untouched) { area.Id = only.Id; area.Notes = only.Notes; }
            project.Areas.Add(area);
            return area;
        }

        /// <summary>A name for an area of these rooms.</summary>
        public static string NameOf(IReadOnlyList<ModelRoom> rooms) =>
            string.Join(", ", rooms.Take(3).Select(r => r.Title)) + (rooms.Count > 3 ? $" + {rooms.Count - 3}" : "");

        private static string FreeName(LightCalcsProject project, string name)
        {
            bool Taken(string n) => project.Areas.Any(a => string.Equals(a.Name.Trim(), n, StringComparison.OrdinalIgnoreCase));
            string free = name;
            for (int i = 2; Taken(free); i++) free = name + " (" + i + ")";
            return free;
        }

        /// <summary>
        /// Makes the rooms the area's boundary and their edges its walls, as ticking them in the window does. Walls that were
        /// detected otherwise stay, and an open area made of a room follows its outline.
        /// </summary>
        public static void TakeRooms(AnalysisArea area, List<ModelRoom> rooms)
        {
            List<RoomPolygon> before = area.BoundaryRooms, now = rooms.Select(r => r.ToPolygon()).ToList();
            if (!area.WallsDetected)
            {
                List<WallLineGroup> walls = ModelRooms.WallGroups(rooms);
                ModelSync.KeepWallSettings(area.WallGroups, walls);
                area.WallGroups = walls;
            }
            area.BoundaryRooms = now;
            area.BoundaryLineIds = new List<int>();
            foreach (var o in ModelRooms.OutdatedOpenAreas(area.Zones, before, now)) o.Key.Outline = new List<Vec2>(o.Value.Vertices);
        }
    }
}
