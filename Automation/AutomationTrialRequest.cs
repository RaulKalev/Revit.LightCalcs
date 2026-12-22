using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using Newtonsoft.Json.Linq;
using static LightCalcs.Automation.AutomationProtocol;

namespace LightCalcs.Automation
{
    /// <summary>One way to place the luminaires: columns along the room's longest wall and rows across it, or the points themselves.</summary>
    public class TrialLayout
    {
        public const int MaxLuminaires = 500;

        public int Columns { get; private set; }
        public int Rows { get; private set; }

        /// <summary>The places asked for (project coordinates, m); null for columns and rows.</summary>
        public List<Vec2> Points { get; private set; }

        public static TrialLayout Parse(JToken json, int number)
        {
            AutomationRefusedException Wrong(string why) => new AutomationRefusedException($"Layout {number}: {why}");
            if (!(json is JObject o)) throw Wrong("give {\"columns\": 3, \"rows\": 2} or {\"points\": [{\"x\": 1.5, \"y\": 2}]}.");
            var unknown = o.Properties().Select(p => p.Name).Where(n => n != "columns" && n != "rows" && n != "points").ToList();
            if (unknown.Count > 0) throw Wrong($"unknown field(s) {string.Join(", ", unknown)}. Fields: columns, rows, points.");
            if (o["points"] is JToken given && given.Type != JTokenType.Null)
            {
                if (o["columns"] != null || o["rows"] != null) throw Wrong("give either 'columns' and 'rows' or 'points'.");
                if (!(given is JArray items) || items.Count == 0 || items.Count > MaxLuminaires) throw Wrong($"'points' must be a list of 1 to {MaxLuminaires} points.");
                double Metres(JToken t) => t != null && (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) && Math.Abs(t.Value<double>()) < 1e6
                    ? t.Value<double>() : throw Wrong("each point needs 'x' and 'y' in metres.");
                return new TrialLayout { Points = items.Select(p => p is JObject at ? new Vec2(Metres(at["x"]), Metres(at["y"])) : throw Wrong("each point needs 'x' and 'y' in metres.")).ToList() };
            }
            int Count(string name) => o[name]?.Type == JTokenType.Integer && o[name].Value<long>() is long v && v >= 1 && v <= 100
                ? (int)v : throw Wrong($"'{name}' must be a whole number from 1 to 100.");
            var l = new TrialLayout { Columns = Count("columns"), Rows = Count("rows") };
            return l.Columns * l.Rows <= MaxLuminaires ? l : throw Wrong($"at most {MaxLuminaires} luminaires.");
        }

        /// <summary>
        /// Where the luminaires come in the room. Columns and rows stand evenly over the room's extent along and across its
        /// longest wall, with half a step to the walls; places outside the room (an L-shape, a shaft) are left out.
        /// </summary>
        public TrialPlaces In(RoomPolygon room)
        {
            if (Points != null)
            {
                int outside = Points.Count(p => !room.ContainsPoint(p));
                if (outside > 0) throw new AutomationRefusedException($"{outside} of the points given are outside the room '{room.Name}'. Points are in metres, in the model's internal coordinates.");
                return new TrialPlaces { At = Points };
            }
            Vec2 along = LongestWall(room), across = new Vec2(-along.Y, along.X);
            double u0 = room.Vertices.Min(v => Vec2.Dot(v, along)), u1 = room.Vertices.Max(v => Vec2.Dot(v, along));
            double v0 = room.Vertices.Min(v => Vec2.Dot(v, across)), v1 = room.Vertices.Max(v => Vec2.Dot(v, across));
            var places = new TrialPlaces { ColumnStepM = (u1 - u0) / Columns, RowStepM = (v1 - v0) / Rows, DirectionDeg = LuminaireAim.HorizontalAngleDeg(new Vec3(along.X, along.Y, 0)) };
            for (int r = 0; r < Rows; r++)
                for (int c = 0; c < Columns; c++)
                {
                    Vec2 p = along * (u0 + (c + 0.5) * places.ColumnStepM) + across * (v0 + (r + 0.5) * places.RowStepM);
                    if (room.ContainsPoint(p)) places.At.Add(p);
                    else places.LeftOut++;
                }
            if (places.At.Count == 0) throw new AutomationRefusedException($"No luminaire of the layout {Columns} x {Rows} is inside the room '{room.Name}'. Give 'points'.");
            return places;
        }

        /// <summary>Direction of the longest wall, turned to point right (or up): 90 is up, never down.</summary>
        private static Vec2 LongestWall(RoomPolygon room)
        {
            var v = room.Vertices;
            Vec2 best = new Vec2(1, 0);
            double length = 0;
            for (int i = 0; i < v.Count; i++)
            {
                Vec2 d = v[(i + 1) % v.Count] - v[i];
                // The first of equally long walls, whatever the last digits say
                if (d.Length > length + 1e-3) { length = d.Length; best = d * (1.0 / d.Length); }
            }
            if (Math.Abs(best.Y) <= 1e-9) return new Vec2(1, 0);
            return best.X < -1e-9 || Math.Abs(best.X) <= 1e-9 && best.Y < 0 ? best * -1.0 : best;
        }
    }

    /// <summary>The luminaires' places of a layout in a room.</summary>
    public class TrialPlaces
    {
        public List<Vec2> At { get; set; } = new List<Vec2>();
        public int LeftOut { get; set; }
        public double ColumnStepM { get; set; }
        public double RowStepM { get; set; }

        /// <summary>Direction of the columns' step in plan (0 = East, counter-clockwise); null for given points.</summary>
        public double? DirectionDeg { get; set; }
    }

    /// <summary>
    /// The "tryLayout" operation's request: a room, a luminaire type and ways to place it, calculated without placing anything.
    /// The settings are those of a run (<see cref="AutomationRunRequest"/>), and nothing is assumed here either. Revit-free.
    /// </summary>
    public class AutomationTrialRequest
    {
        public const int MaxLayouts = 12;

        private static readonly string[] OwnFields = { "room", "type", "mountingHeightM", "rotationDeg", "keepTypes", "layouts" };
        private static readonly string[] NotForTrials = { "rooms", "area", "areaName", "leaveOutTypes" };

        /// <summary>The settings, as for a run of the room.</summary>
        public AutomationRunRequest Run { get; private set; }

        /// <summary>The luminaire type to place, "Family : Type"; "" = not given.</summary>
        public string Type { get; private set; }

        /// <summary>Height of the luminaires' insertion points above the room's floor.</summary>
        public double? MountingHeightM { get; private set; }

        /// <summary>Turn of every luminaire in plan, counter-clockwise from the way the family is drawn.</summary>
        public double RotationDeg { get; private set; }

        /// <summary>Types already in the room that stay and give light; null = not given.</summary>
        public List<string> KeepTypes { get; private set; }

        public List<TrialLayout> Layouts { get; private set; }

        public static AutomationTrialRequest Parse(JObject json)
        {
            var fields = OwnFields.Concat(AutomationRunRequest.FieldNames.Except(NotForTrials)).ToList();
            var unknown = json.Properties().Select(p => p.Name).Where(n => !fields.Contains(n)).ToList();
            if (unknown.Count > 0)
                throw new AutomationRefusedException($"Unknown field(s): {string.Join(", ", unknown)}. Fields: {string.Join(", ", fields.Where(f => f != "operation"))}.");
            string room = Text(json, "room");
            if (room.Length == 0) throw new AutomationRefusedException("Give 'room': one room by key, number, \"number name\" or name.");
            if (!(json["layouts"] is JArray layouts) || layouts.Count == 0 || layouts.Count > MaxLayouts)
                throw new AutomationRefusedException($"Give 'layouts': a list of 1 to {MaxLayouts} layouts such as {{\"columns\": 3, \"rows\": 2}}.");

            if (AutomationRunRequest.ModeOf(json) == CalculationMode.Emergency)
                throw new AutomationRefusedException("Trial layouts are for Normal lighting: emergency lighting is judged on zones, which a trial does not have.");
            // There is only one mode to choose, so a missing one is not asked for
            var settings = new JObject(json.Properties().Where(p => !OwnFields.Contains(p.Name))) { ["rooms"] = new JArray(room), ["mode"] = CalculationMode.Normal.ToString() };
            var r = new AutomationTrialRequest
            {
                Run = AutomationRunRequest.Parse(settings),
                Type = Text(json, "type"),
                MountingHeightM = AutomationRunRequest.Number(json, "mountingHeightM", 0.5, 50),
                RotationDeg = AutomationRunRequest.Number(json, "rotationDeg", -360, 360) ?? 0,
                KeepTypes = json["keepTypes"] == null || json["keepTypes"].Type == JTokenType.Null ? null : Texts(json, "keepTypes"),
                Layouts = layouts.Select((l, i) => TrialLayout.Parse(l, i + 1)).ToList()
            };
            return r;
        }

        /// <summary>
        /// Puts the settings in a new <paramref name="area"/> that has the room and its luminaires, and drops the luminaires that
        /// do not stay. Returns what the user has to decide first.
        /// </summary>
        public List<MissingSetting> ApplyTo(AnalysisArea area)
        {
            List<MissingSetting> missing = Run.ApplyTo(area, true);
            void Need(string field, string why) => missing.Add(new MissingSetting { Field = field, Why = why });
            if (Type.Length == 0) Need("type", "The luminaire type to place, \"Family : Type\"; see 'loadedTypes'.");
            if (MountingHeightM == null) Need("mountingHeightM", "Height of the luminaires' insertion points above the floor, m: the ceiling height for luminaires in or on the ceiling.");

            bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            if (KeepTypes == null)
            {
                // Which of them take part is not known yet, so their light files are not asked for
                foreach (LuminaireTypeGroup g in area.LuminaireGroups.Where(g => g.Mapping != null)) g.Mapping.IsLeftOut = !Is(g.TypeKey, Type);
                if (area.LuminaireGroups.Count > 0)
                    Need("keepTypes", $"The room already has {string.Join("; ", area.LuminaireGroups.Select(g => $"{g.Count} x {g.TypeKey}"))}. Which of these types stay and light the room with the new ones? [] = none.");
                return missing;
            }
            var unknown = KeepTypes.Where(k => !area.LuminaireGroups.Any(g => Is(g.TypeKey, k))).ToList();
            if (unknown.Count > 0)
                throw new AutomationRefusedException($"The room has no luminaire of type {string.Join(", ", unknown.Select(u => "'" + u + "'"))}. See 'types'.",
                    new JObject { ["types"] = new JArray(area.LuminaireGroups.Select(g => g.TypeKey)) });
            area.LuminaireGroups = area.LuminaireGroups.Where(g => KeepTypes.Any(k => Is(g.TypeKey, k))).ToList();
            foreach (LuminaireTypeGroup g in area.LuminaireGroups.Where(g => g.Mapping != null)) g.Mapping.IsLeftOut = false;
            return missing;
        }

        /// <summary>
        /// A copy of the area with the layout's luminaires in its only room, as they would be read from the model once placed.
        /// </summary>
        /// <param name="type">The type to place, without instances.</param>
        /// <param name="bodyBelowM">How far a luminaire of the type reaches below its insertion point; null when none was placed yet.</param>
        public AnalysisArea Place(AnalysisArea area, LuminaireTypeGroup type, double? bodyBelowM, string levelName, TrialPlaces places)
        {
            AnalysisArea trial = area.DeepCopy();
            RoomPolygon room = trial.BoundaryRooms.Single();
            LuminaireTypeGroup group = trial.LuminaireGroups.FirstOrDefault(g => g.TypeKey == type.TypeKey);
            if (group == null) trial.LuminaireGroups.Add(group = type.Clone());
            double levelM = room.LevelElevationM ?? room.FloorElevationM, z = room.FloorElevationM + MountingHeightM.Value;
            group.Instances.AddRange(places.At.Select((p, i) => new LuminaireInstance
            {
                // No element has these ids
                ElementId = -1 - i, TypeKey = type.TypeKey, Position = new Vec3(p.X, p.Y, z), BodyBelowM = bodyBelowM,
                ModelHandDeg = LuminaireAim.Normalize(RotationDeg), LevelName = levelName ?? "", LevelElevationM = levelM, ElevationFromLevelM = z - levelM
            }));
            return trial;
        }
    }

    /// <summary>How the caller places the luminaires of a trial in the model: the type and what its family is placed on.</summary>
    public class TrialPlacing
    {
        /// <summary>A ceiling face is looked for from this far below the luminaires, and not further than twice this.</summary>
        public const double BelowCeilingM = 0.1;

        public int TypeId { get; set; }

        /// <summary>Revit's FamilyPlacementType of the family.</summary>
        public string PlacementType { get; set; } = "";

        /// <summary>The level of the open model the luminaires belong to.</summary>
        public string LevelName { get; set; } = "";
        public double LevelElevationM { get; set; }

        /// <summary>The places in mm: heights above the level for a family placed on one, else in the model's coordinates.</summary>
        public JObject Row(TrialPlaces places, double elevationM, double rotationDeg)
        {
            bool onFace = PlacementType == "WorkPlaneBased", onLevel = PlacementType == "OneLevelBased";
            double z = onLevel ? elevationM - LevelElevationM : onFace ? elevationM - BelowCeilingM : elevationM;
            // On a ceiling face a turn is counted as seen from below
            double turn = LuminaireAim.Normalize(onFace ? -rotationDeg : rotationDeg);
            var row = new JObject
            {
                ["on"] = onFace ? "ceilingFace" : onLevel ? "level" : "other", ["typeId"] = TypeId, ["placementType"] = PlacementType,
                ["levelName"] = LevelName,
                ["placements"] = new JArray(places.At.Select(p => new JObject
                {
                    ["x"] = Round(p.X * 1000, 0), ["y"] = Round(p.Y * 1000, 0), ["z"] = Round(z * 1000, 0), ["rotationDegrees"] = Round(turn)
                }))
            };
            if (onFace) row["maxDistanceMm"] = 2 * BelowCeilingM * 1000;
            return row;
        }
    }
}
