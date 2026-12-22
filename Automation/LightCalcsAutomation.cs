using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using LightCalcs.Commands;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Revit;
using Newtonsoft.Json.Linq;
using static LightCalcs.Automation.AutomationProtocol;

namespace LightCalcs.Automation
{
    /// <summary>
    /// Drives LightCalcs without its window, for the revit_mcp connector (docs/ai-automation-api.md). The connector is another
    /// add-in and finds this class by name, so only Revit's own <see cref="UIApplication"/> and JSON text cross.
    /// The namespace, the class name, <see cref="ApiVersion"/> and <see cref="Run"/> are a contract: do not rename them.
    /// </summary>
    public static class LightCalcsAutomation
    {
        /// <summary>Raised when an operation or field is added; what an older version accepted keeps working.</summary>
        public static readonly int ApiVersion = 1;

        /// <summary>
        /// Carries out one request on the active document and returns the answer. Call on the Revit API thread. Never throws:
        /// a problem comes back as status "refused" (the request) or "failed" (an error).
        /// </summary>
        public static string Run(UIApplication app, string requestJson)
        {
            try
            {
                JObject request = ParseRequest(requestJson);
                string operation = Operation(request);
                Document doc = app?.ActiveUIDocument?.Document;
                if (doc == null) throw new AutomationRefusedException("No project is open in Revit.");
                if (doc.IsFamilyDocument) throw new AutomationRefusedException("The active document is a family. Open the project.");

                switch (operation)
                {
                    case OpListRooms: return ListRooms(app.ActiveUIDocument, request);
                    case OpListLuminaires: return ListLuminaires(app.ActiveUIDocument, request);
                    default: return Status(doc);
                }
            }
            catch (AutomationRefusedException ex) { return Refused(ApiVersion, ex); }
            catch (Exception ex)
            {
                FileLogger.Log($"Automation request failed: {ex}");
                return Failed(ApiVersion, ex);
            }
        }

        private static string Status(Document doc)
        {
            LightCalcsProject project = StoredProject(doc);
            var data = new JObject
            {
                ["document"] = doc.Title,
                ["version"] = typeof(LightCalcsAutomation).Assembly.GetName().Version.ToString(),
                ["operations"] = new JArray(Operations),
                ["windowOpen"] = LightCalcsCommand.IsWindowOpen,
                ["areas"] = new JArray((project?.Areas ?? new List<AnalysisArea>()).Select(AreaRow))
            };
            return Done(ApiVersion, project == null ? "LightCalcs has no areas for this project yet." : $"{project.Areas.Count} area(s).", data);
        }

        private static string ListRooms(UIDocument ui, JObject request)
        {
            string find = Text(request, "find");
            string category = Category(ui.Document, request);
            RoomListResult floor = RoomsOf(ui, Text(request, "level"), out string level);
            var rooms = ModelRooms.InOrder(floor.Rooms, r => r).Where(r => r.Title.IndexOf(find, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();

            Dictionary<string, List<int>> luminaires = new AreaModelReader(ui.Document).LuminairesByRoom(rooms.Select(r => r.Key), category);
            var data = new JObject
            {
                ["level"] = level, ["luminaireCategory"] = category, ["notEnclosed"] = floor.NotEnclosed, ["unloadedLinks"] = floor.UnloadedLinks,
                ["rooms"] = new JArray(rooms.Select(r =>
                {
                    JObject row = RoomRow(r);
                    // A room without a usable outline has no count
                    row["luminaires"] = luminaires.TryGetValue(r.Key, out List<int> ids) ? ids.Count : (int?)null;
                    return row;
                }))
            };
            return Done(ApiVersion, $"{rooms.Count} room(s).", data);
        }

        private static string ListLuminaires(UIDocument ui, JObject request)
        {
            Document doc = ui.Document;
            List<string> wanted = Texts(request, "rooms");
            string levelName = Text(request, "level");
            string category = Category(doc, request);
            // Rooms named without a level can be on any
            RoomListResult floor = RoomsOf(ui, wanted.Count > 0 && levelName.Length == 0 ? AllLevels : levelName, out string level);
            List<ModelRoom> rooms = wanted.Count > 0 ? PickRooms(floor.Rooms, wanted) : ModelRooms.InOrder(floor.Rooms, r => r).ToList();

            var reader = new AreaModelReader(doc);
            Dictionary<string, List<int>> byRoom = reader.LuminairesByRoom(rooms.Select(r => r.Key), category);
            List<int> all = byRoom.Values.SelectMany(ids => ids).Distinct().ToList();
            List<LuminaireTypeMapping> library = SettingsStore.Load().LuminaireMappings;
            List<LuminaireTypeGroup> types = reader.ReadLuminaires(new AnalysisArea(), all, true,
                StoredProject(doc)?.KnownMappings(library) ?? library).Groups;
            var typeOf = types.SelectMany(g => g.Instances).ToDictionary(i => i.ElementId, i => i.TypeKey);

            bool withIds = Flag(request, "includeElementIds");
            var data = new JObject
            {
                ["level"] = level, ["luminaireCategory"] = category,
                ["types"] = new JArray(types.Select(g => TypeRow(g, withIds))),
                ["typesWithoutUsableLightFile"] = new JArray(types.Where(g => !IsReady(g)).Select(g => g.TypeKey)),
                ["rooms"] = new JArray(rooms.Select(r =>
                {
                    JObject row = RoomRow(r);
                    if (!byRoom.TryGetValue(r.Key, out List<int> ids)) { row["luminaires"] = null; return row; }
                    row["luminaires"] = new JObject(ids.Where(typeOf.ContainsKey).GroupBy(id => typeOf[id]).OrderBy(g => g.Key)
                        .Select(g => new JProperty(g.Key, g.Count())));
                    return row;
                }))
            };
            return Done(ApiVersion, $"{typeOf.Count} luminaire(s) of {types.Count} type(s) in {rooms.Count} room(s).", data);
        }

        /// <summary>The areas the window stored for the document, or null when it has none.</summary>
        private static LightCalcsProject StoredProject(Document doc) =>
            ProjectStore.Load(string.IsNullOrEmpty(doc.PathName) ? doc.Title : doc.PathName);

        /// <summary>The luminaire category asked for, else the one the window would use: the active area's, else the user's last.</summary>
        private static string Category(Document doc, JObject request)
        {
            string name = CategoryName(Text(request, "category"));
            if (name.Length == 0) name = (StoredProject(doc)?.ActiveArea.Settings ?? SettingsStore.Load().AnalysisSettings).LuminaireCategoryName;
            if (!Enum.TryParse(name, true, out BuiltInCategory category) || !Enum.IsDefined(typeof(BuiltInCategory), category))
                throw new AutomationRefusedException($"'{name}' is no Revit category. Use a name such as OST_LightingFixtures.");
            return category.ToString();
        }

        /// <summary>
        /// The rooms on a level, on every one (<see cref="AllLevels"/>), or on the active plan's when none is named, in the
        /// active view's phase as in the window.
        /// </summary>
        private static RoomListResult RoomsOf(UIDocument ui, string levelName, out string level)
        {
            var reader = new RevitRoomReader(ui.Document);
            string phase = RevitRoomReader.PhaseOf(ui.ActiveView);
            level = levelName;
            if (levelName == AllLevels) return reader.ListFloor(null, phase);
            if (levelName.Length > 0)
            {
                ModelLevel l = FindLevel(reader.Levels(), levelName);
                level = l.Name;
                return reader.ListFloor(l.ElevationM, phase);
            }
            if (!RevitDataCollector.TryGetPlanCut(ui.ActiveView, out level, out double levelM, out _))
                throw LevelProblem("Name a level: the active view is not a floor plan.", reader.Levels());
            return reader.ListFloor(levelM, phase);
        }
    }
}
