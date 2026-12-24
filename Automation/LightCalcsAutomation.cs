using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using LightCalcs.Commands;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Report;
using LightCalcs.Report.Pdf;
using LightCalcs.Revit;
using LightCalcs.Visualization;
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
        public static readonly int ApiVersion = 13;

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
                    case OpRun: return RunCalculation(app.ActiveUIDocument, request);
                    case OpJob: return JobState(doc, request);
                    case OpGetResults: return GetResults(doc, request);
                    case OpSetLightFile: return SetLightFile(doc, request);
                    case OpTryLayout: return TryLayout(app.ActiveUIDocument, request);
                    case OpReport: return WriteReport(doc, request);
                    case OpDraw: return Draw(app.ActiveUIDocument, request);
                    case OpSetZones: return SetZones(doc, request);
                    case OpListProfiles: return ListProfiles(request);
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
            JObject last = ReportIsLast ? AutomationReport.Last.Row() : TrialIsLast ? AutomationTrial.Last.Row(true) : AutomationJob.Last?.Row();
            if (last != null) data["lastJob"] = last;
            return Done(ApiVersion, project == null ? "LightCalcs has no areas for this project yet." : $"{project.Areas.Count} area(s).", data);
        }

        private static string ListProfiles(JObject request)
        {
            RefuseUnknown(request, new[] { "operation" });
            return Done(ApiVersion, $"{RoomProfiles.All.Count} room types of {RoomProfiles.Edition}, basic values: the user picks one. Rows {string.Join(", ", RoomProfiles.All.Where(p => p.OnFloor).Select(p => p.Key))} count on the floor (height 0).",
                new JObject { ["edition"] = RoomProfiles.Edition, ["profiles"] = AutomationTaskAreas.Profiles() });
        }

        private static string ListRooms(UIDocument ui, JObject request)
        {
            string find = Text(request, "find");
            string category = Category(ui.Document, request);
            RoomListResult floor = RoomsOf(ui, Text(request, "level"), out string level);
            var rooms = ModelRooms.InOrder(floor.Rooms, r => r).Where(r => r.Title.IndexOf(find, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();

            List<LuminaireLink> links = LinksOf(ui.Document, request);
            Dictionary<string, List<string>> luminaires = new AreaModelReader(ui.Document).LuminairesByRoom(rooms.Select(r => r.Key), category);
            var data = new JObject
            {
                ["level"] = level, ["luminaireCategory"] = category, ["notEnclosed"] = floor.NotEnclosed, ["unloadedLinks"] = floor.UnloadedLinks,
                ["rooms"] = new JArray(rooms.Select(r =>
                {
                    JObject row = RoomRow(r);
                    // A room without a usable outline has no count
                    bool known = luminaires.TryGetValue(r.Key, out List<string> ids);
                    row["luminaires"] = known ? RoomLuminaires.OfUsed(ids, links).Count : (int?)null;
                    if (known && LeftInLinks(ids, links) is JObject left) row["linkedLuminaires"] = left;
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
            List<LuminaireLink> links = LinksOf(doc, request);
            Dictionary<string, List<string>> inRooms = reader.LuminairesByRoom(rooms.Select(r => r.Key), category);
            Dictionary<string, List<string>> byRoom = inRooms.ToDictionary(r => r.Key, r => RoomLuminaires.OfUsed(r.Value, links));
            List<string> all = byRoom.Values.SelectMany(ids => ids).Distinct().ToList();
            List<LuminaireTypeMapping> library = SettingsStore.Load().LuminaireMappings;
            List<LuminaireTypeGroup> types = reader.ReadLuminaires(new AnalysisArea(), all, true,
                Known(doc, StoredProject(doc), library, category)).Groups;
            var typeOf = types.SelectMany(g => g.Instances).ToDictionary(i => i.Key, i => i.TypeKey);

            bool withIds = Flag(request, "includeElementIds");
            var data = new JObject
            {
                ["level"] = level, ["luminaireCategory"] = category,
                ["types"] = new JArray(types.Select(g => TypeRow(g, withIds))),
                ["typesWithoutUsableLightFile"] = new JArray(types.Where(g => !IsReady(g)).Select(g => g.TypeKey)),
                ["rooms"] = new JArray(rooms.Select(r =>
                {
                    JObject row = RoomRow(r);
                    if (!byRoom.TryGetValue(r.Key, out List<string> ids)) { row["luminaires"] = null; return row; }
                    row["luminaires"] = new JObject(ids.Where(typeOf.ContainsKey).GroupBy(id => typeOf[id]).OrderBy(g => g.Key)
                        .Select(g => new JProperty(g.Key, g.Count())));
                    if (LeftInLinks(inRooms[r.Key], links) is JObject left) row["linkedLuminaires"] = left;
                    return row;
                }))
            };
            return Done(ApiVersion, $"{typeOf.Count} luminaire(s) of {types.Count} type(s) in {rooms.Count} room(s).", data);
        }

        /// <summary>
        /// Starts the calculation of rooms (a new area) or of an area as the model is now. Everything is checked first: a
        /// refused request leaves LightCalcs' files as they were.
        /// </summary>
        private static string RunCalculation(UIDocument ui, JObject request)
        {
            Document doc = ui.Document;
            AutomationRunRequest run = AutomationRunRequest.Parse(request);
            RequireFreeToChange();

            string key = KeyOf(doc);
            List<LuminaireTypeMapping> library = SettingsStore.Load().LuminaireMappings;
            LightCalcsProject project = ProjectStore.LoadOrCreate(key, doc.Title, SettingsStore.Load().AnalysisSettings);
            bool isNew = run.Area.Length == 0;
            List<LuminaireTypeMapping> known = Known(doc, project, library,
                isNew ? Category(doc, request) : AutomationAreas.Find(project, run.Area).Settings.LuminaireCategoryName);
            var reader = new AreaModelReader(doc);
            var notes = new List<string>();

            AnalysisArea area;
            List<ModelRoom> rooms;
            if (isNew)
            {
                string category = Category(doc, request);
                List<ModelRoom> picked = PickRooms(RoomsOf(ui, run.Level.Length == 0 ? AllLevels : run.Level, out _).Rooms, run.Rooms);
                rooms = Read(reader, picked.Select(r => r.Key).ToList(), k => picked.First(r => r.Key == k).Title);
                var same = project.Areas.Where(a => a.BoundaryRooms.Count == rooms.Count && a.BoundaryRooms.All(b => rooms.Any(r => r.Key == b.ModelRoomKey))).ToList();
                if (same.Count > 0)
                    notes.Add($"The project already had an area of these rooms ({string.Join("; ", same.Select(a => a.Name))}). It was left as it is; give 'area' to calculate one again.");
                area = AutomationAreas.AddNew(project, run.AreaName.Length > 0 ? run.AreaName : AutomationAreas.NameOf(rooms));
                area.Settings.LuminaireCategoryName = category;
                area.Settings.GroupParameterName = project.ActiveArea.Settings.GroupParameterName;
            }
            else
            {
                area = AutomationAreas.Find(project, run.Area);
                foreach (string from in new[] { area.LayoutProjectKey, area.LuminairesProjectKey })
                    if (!string.IsNullOrEmpty(from) && !string.Equals(from, key, StringComparison.OrdinalIgnoreCase))
                        throw new AutomationRefusedException($"The area '{area.Name}' was read from another project ({from}). Give 'rooms' instead.");
                var own = area.BoundaryRooms.Where(r => r.IsModelRoom).ToList();
                rooms = Read(reader, own.Select(r => r.ModelRoomKey).ToList(), k => own.First(r => r.ModelRoomKey == k).Name);
            }

            var lightings = area.Lightings;
            List<MissingSetting> missing = run.ApplyTo(area, isNew);
            List<RoomPolygon> before = area.BoundaryRooms.Where(r => r.IsModelRoom).ToList();
            if (rooms.Count > 0) AutomationAreas.TakeRooms(area, rooms);
            run.Zones?.ApplyTo(area, LinesOf(doc), missing);
            if (area.Mode == CalculationMode.Emergency && project.SafetyFamilies.Count > 0)
            {
                SafetyFollowResult equipment = reader.SafetyZones(new[] { area }, project.SafetyFamilies)[area];
                area.Zones = equipment.Zones;
                if (equipment.NotLoaded > 0) notes.Add($"{equipment.NotLoaded} piece(s) of safety equipment are used as they were read last: their linked model is not loaded.");
            }
            if (area.Mode == CalculationMode.Emergency && area.Zones.Count == 0)
                notes.Add("The area has no escape route or open area, so nothing is judged by EN 1838. Give 'zones' to add them.");
            // An area drawn by hand has no rooms to follow: its luminaires are the ones picked
            if (run.LuminaireLinks != null && rooms.Count == 0)
                throw new AutomationRefusedException($"The area '{area.Name}' is not made of rooms: its luminaires are the ones picked in the window, so 'luminaireLinks' does not apply.");
            List<string> wanted;
            if (rooms.Count > 0)
            {
                List<string> dropped = TakeLinks(doc, area, run.LuminaireLinks);
                RoomLuminaireResult found = reader.LuminairesOfRooms(area, before, true, dropped);
                wanted = found.Wanted;
                area.LuminaireLinks = found.Links;
                notes.AddRange(LinkNotes(found.Links));
            }
            else wanted = area.LuminaireGroups.SelectMany(g => g.Instances).Select(i => i.Key).Distinct().ToList();
            LuminaireSyncResult read = reader.ReadLuminaires(area, wanted, true, known);
            area.LuminaireGroups = read.Groups;
            if (read.MissingIds.Count > 0) notes.Add($"{read.MissingIds.Count} luminaire(s) of the area are no longer in the model.");
            if (read.NotLoaded > 0) notes.Add($"{read.NotLoaded} luminaire(s) are used as they were read last: their linked model is not loaded.");
            area.LayoutProjectKey = area.LuminairesProjectKey = key;
            area.LayoutProjectName = area.LuminairesProjectName = doc.Title;

            var leftOutElsewhere = isNew && run.LeaveOutTypes == null
                ? area.LuminaireGroups.Where(g => g.Mapping?.IsLeftOut == true).Select(g => g.TypeKey).ToList() : new List<string>();
            run.LeaveOut(area, isNew);
            if (leftOutElsewhere.Count > 0)
                notes.Add($"These types take no part in another area but do in this one: {string.Join("; ", leftOutElsewhere)}. Give 'leaveOutTypes' to leave them out.");
            var ofOther = !isNew && !lightings.Contains(area.Mode) && run.LeaveOutTypes == null
                ? area.LuminaireGroups.Where(g => g.Mapping?.IsLeftOut == true).Select(g => g.TypeKey).ToList() : new List<string>();
            if (ofOther.Count > 0)
                notes.Add($"These types belong to the area's other lighting and take no part: {string.Join("; ", ofOther)}. Give 'leaveOutTypes' to choose.");
            AutomationRunRequest.RefuseIncomplete(missing, area);

            PreflightInput check = RunPreflight.InputFor(area, key);
            ICalculationEngine engine = JobRunner.DefaultEngine();
            check.EngineAvailable = engine.IsAvailable;
            check.EngineUnavailableReason = engine.UnavailableReason;
            List<PreflightItem> items = RunPreflight.Check(check);
            string blocked = RunPreflight.BlockReason(items);
            if (blocked != null) throw new AutomationRefusedException("Nothing was calculated. " + blocked);
            CalculationJobInput input = JobInputBuilder.FromArea(area, JobSerializer.NewJobId(), key, doc.Title, CalculationQuality.Full);
            if (input.Receivers.Count == 0)
                throw new AutomationRefusedException("No calculation points fit in the rooms. Use a smaller gridSpacingM or borderM.");

            ProjectStore.Save(project);
            JObject data = AutomationJob.Start(input, area, () => LightCalcsCommand.IsWindowOpen, engine).Row();
            data["newArea"] = isNew;
            data["settings"] = run.SettingsRow(area);
            data["types"] = new JArray(area.LuminaireGroups.Select(g =>
            {
                JObject row = TypeRow(g, false);
                row["leftOut"] = g.Mapping?.IsLeftOut == true;
                return row;
            }));
            data["notes"] = new JArray(notes.Concat(items.Where(i => i.IsWarning).Select(i => i.Title + ". " + i.Detail)));
            return Done(ApiVersion, $"Started '{area.Name}': {input.Sources.Count} luminaire(s), {input.Receivers.Count} calculation point(s).", data);
        }

        /// <summary>
        /// Adds escape routes and open areas to an area, changes or removes them, or only tells the ones it has. The area has to be
        /// calculated afterwards; its emergency results are outdated until then.
        /// </summary>
        private static string SetZones(Document doc, JObject request)
        {
            AutomationZones wanted = AutomationZones.Parse(request);
            if (wanted.Changes) RequireFreeToChange();
            LightCalcsProject project = StoredProject(doc);
            AnalysisArea area = AutomationAreas.Find(project, wanted.Area);
            var missing = new List<MissingSetting>();
            wanted.ApplyTo(area, LinesOf(doc), missing);
            if (missing.Count > 0)
                throw new AutomationRefusedException($"Nothing was changed. Ask the user for {string.Join("; ", missing.Select(m => m.Field))}.",
                    new JObject { ["missing"] = new JArray(missing.Select(m => new JObject { ["field"] = m.Field, ["why"] = m.Why })) });
            if (wanted.Changes) ProjectStore.Save(project);

            JObject data = AutomationZones.Row(area);
            data["areaId"] = area.Id;
            data["areaName"] = area.Name;
            if (wanted.Changes)
            {
                data["added"] = new JArray(wanted.Added);
                data["changed"] = new JArray(wanted.Changed);
                data["removed"] = new JArray(wanted.Remove);
            }
            AnalysisArea emergency = area.In(CalculationMode.Emergency);
            data["emergencyResults"] = emergency.ResultStatus.ToString();
            data["areasToCalculateAgain"] = new JArray(wanted.Changes && emergency.ResultStatus == AreaResultStatus.Outdated ? new[] { area.Name } : new string[0]);
            data["notes"] = new JArray(RunPreflight.Check(RunPreflight.InputFor(emergency, KeyOf(doc))).Where(i => i.IsWarning && i.FixPage == "Zones").Select(i => i.Title + ". " + i.Detail));
            data["windowOpen"] = LightCalcsCommand.IsWindowOpen;
            return Done(ApiVersion, $"'{area.Name}' has {area.Zones.Count} zone(s).", data);
        }

        /// <summary>Reads lines of the model by element id, as picking them on the Zones page does.</summary>
        private static Func<List<int>, List<WallSegment2D>> LinesOf(Document doc) => ids =>
        {
            List<WallSegment2D> lines = new RevitDataCollector(doc).ReadBoundaryLines(ids, out List<int> found, out _).SelectMany(g => g.Segments).ToList();
            var lost = ids.Except(found).ToList();
            return lost.Count == 0 ? lines : throw new AutomationRefusedException($"These elements are no lines of the open model: {string.Join(", ", lost)}.");
        };

        /// <summary>LightCalcs' files can be changed: no window holds its own copy of them and no job is about to write to them.</summary>
        private static void RequireFreeToChange()
        {
            if (LightCalcsCommand.IsWindowOpen)
                throw new AutomationRefusedException("The LightCalcs window is open and would write over the changes. Ask the user to close it.");
            RequireNothingRunning();
            AutomationJob.Last?.TrySave();
        }

        /// <summary>The model's links; used are those the request names, none when it names none.</summary>
        private static List<LuminaireLink> LinksOf(Document doc, JObject request) =>
            UseLinks(new RevitDataCollector(doc).Links(), AutomationRunRequest.LinkNames(request) ?? new List<string>());

        /// <summary>Gives the area the links a request names (null = it keeps its own) and returns the ones it used before and does not now.</summary>
        private static List<string> TakeLinks(Document doc, AnalysisArea area, List<string> names)
        {
            if (names == null) return new List<string>();
            var before = area.LuminaireLinks.Where(l => l.IsUsed).Select(l => l.Id).ToList();
            area.LuminaireLinks = UseLinks(new RevitDataCollector(doc).Links(), names);
            return before.Except(area.LuminaireLinks.Where(l => l.IsUsed).Select(l => l.Id)).ToList();
        }

        private static IEnumerable<string> LinkNotes(IEnumerable<LuminaireLink> links) => links.Where(l => !l.IsUsed && l.Count > 0)
            .Select(l => $"{l.Count} luminaire(s) in the rooms are in the linked model '{l.Name}' and take no part. Give 'luminaireLinks' to take them; ask the user, since the same luminaire can be in both models.");

        private static void RequireNothingRunning()
        {
            JObject running = AutomationTrial.Last?.IsRunning == true ? AutomationTrial.Last.Row(true) : AutomationJob.Last?.IsRunning == true ? AutomationJob.Last.Row() : null;
            if (running != null)
                throw new AutomationRefusedException($"Job {running["jobId"]} is still running. Wait for it or cancel it.", new JObject { ["lastJob"] = running });
        }

        /// <summary>Whether the last thing started was a trial of layouts.</summary>
        private static bool TrialIsLast => AutomationTrial.Last != null && !(AutomationJob.Last?.StartedUtc > AutomationTrial.Last.StartedUtc);

        /// <summary>Whether the last thing started was a report.</summary>
        private static bool ReportIsLast => AutomationReport.Last != null &&
            !(AutomationJob.Last?.StartedUtc > AutomationReport.Last.StartedUtc) && !(AutomationTrial.Last?.StartedUtc > AutomationReport.Last.StartedUtc);

        /// <summary>
        /// Starts calculating layouts of a luminaire type in a room without placing them. It writes nothing: no area, no
        /// element. The caller places the layout the user chose, and a run of the room then gives the results to keep.
        /// </summary>
        private static string TryLayout(UIDocument ui, JObject request)
        {
            Document doc = ui.Document;
            AutomationTrialRequest wanted = AutomationTrialRequest.Parse(request);
            RequireNothingRunning();

            string key = KeyOf(doc), category = Category(doc, request);
            PluginSettings settings = SettingsStore.Load();
            LightCalcsProject project = StoredProject(doc);
            List<LuminaireTypeMapping> known = Known(doc, project, settings.LuminaireMappings, category);
            var reader = new AreaModelReader(doc);
            var collector = new RevitDataCollector(doc);
            string levelText = wanted.Run.Level.Length == 0 ? AllLevels : wanted.Run.Level;
            ModelRoom picked = PickRooms(RoomsOf(ui, levelText, out _).Rooms, wanted.Run.Rooms).Single();
            ModelRoom room = Read(reader, new List<string> { picked.Key }, k => picked.Title).Single();

            var area = new AnalysisArea { Name = room.Title };
            area.Settings.LuminaireCategoryName = category;
            AutomationAreas.TakeRooms(area, new List<ModelRoom> { room });
            area.LayoutProjectKey = area.LuminairesProjectKey = key;
            area.LayoutProjectName = area.LuminairesProjectName = doc.Title;
            TakeLinks(doc, area, wanted.Run.LuminaireLinks);
            RoomLuminaireResult found = reader.LuminairesOfRooms(area, new List<RoomPolygon>(), true);
            area.LuminaireLinks = found.Links;
            area.LuminaireGroups = reader.ReadLuminaires(area, found.Wanted, true, known).Groups;
            var inRoom = area.LuminaireGroups.ToList();
            List<MissingSetting> missing = wanted.ApplyTo(area);
            var notes = LinkNotes(found.Links).ToList();
            if (LightCalcsCommand.IsWindowOpen) notes.Add("The LightCalcs window is open: its latest light file choices may not be in this trial.");
            var gone = wanted.KeepTypes == null ? new List<LuminaireTypeGroup>() : inRoom.Except(area.LuminaireGroups).ToList();
            if (gone.Count > 0)
                notes.Add($"Calculated without what is in the room now: {string.Join("; ", gone.Select(g => $"{g.Count} x {g.TypeKey}"))}. The run after placing gives the same only when these are removed or in 'leaveOutTypes'.");

            List<LoadedLuminaireType> loaded = collector.LoadedTypes(category);
            LoadedLuminaireType chosen = null;
            LuminaireTypeGroup type = null;
            if (wanted.Type.Length > 0)
            {
                chosen = loaded.FirstOrDefault(t => t.TypeKey == wanted.Type) ?? loaded.FirstOrDefault(t => string.Equals(t.TypeKey, wanted.Type, StringComparison.OrdinalIgnoreCase))
                    ?? throw new AutomationRefusedException($"The model has no luminaire type '{wanted.Type}'. See 'types'.", new JObject { ["types"] = new JArray(loaded.Select(t => t.TypeKey)) });
                type = chosen.ToGroup(known);
                type.Mapping.IsLeftOut = false;
                if (type.Mapping.Mounting == MountingType.WallMounted)
                    throw new AutomationRefusedException($"'{chosen.TypeKey}' is set as wall-mounted; trial layouts are for luminaires that shine down.");
                if (area.LuminaireGroups.All(g => g.TypeKey != type.TypeKey)) area.LuminaireGroups.Add(type.Clone());
            }
            AutomationRunRequest.RefuseIncomplete(missing, area, chosen == null ? new JObject { ["loadedTypes"] = new JArray(loaded.Select(t => t.TypeKey)) } : null);

            List<double> below = collector.BodiesBelowM(chosen.TypeId);
            double? drop = below.Count > 0 ? below[0] : (double?)null;
            if (drop == null) notes.Add("No luminaire of this type is in the model, so the light is taken at the mounting height. For a pendant, place one first.");
            else if (below.Max() - below.Min() > 0.05) notes.Add($"Luminaires of this type hang {Round(below.Min())} to {Round(below.Max())} m below their insertion points; {Round(below[0])} m was used.");

            RoomPolygon outline = area.BoundaryRooms.Single();
            TrialPlacing placing = collector.PlacingOn(outline.LevelElevationM ?? outline.FloorElevationM);
            placing.TypeId = chosen.TypeId;
            placing.PlacementType = chosen.PlacementType;
            ICalculationEngine engine = JobRunner.DefaultEngine();
            string jobId = JobSerializer.NewJobId();
            var cases = new List<TrialCase>();
            foreach (TrialLayout layout in wanted.Layouts)
            {
                LayoutPlaces places = layout.In(outline);
                AnalysisArea trial = wanted.Place(area, type, drop, room.LevelName, places);
                PreflightInput check = RunPreflight.InputFor(trial, key);
                check.EngineAvailable = engine.IsAvailable;
                check.EngineUnavailableReason = engine.UnavailableReason;
                List<PreflightItem> items = RunPreflight.Check(check);
                string blocked = RunPreflight.BlockReason(items);
                if (blocked != null) throw new AutomationRefusedException($"Nothing was calculated. Layout {cases.Count + 1}: {blocked}");
                notes.AddRange(items.Where(i => i.IsWarning).Select(i => i.Title + ". " + i.Detail).Where(n => !notes.Contains(n)));
                CalculationJobInput input = JobInputBuilder.FromArea(trial, jobId, key, doc.Title, CalculationQuality.Full);
                if (input.Receivers.Count == 0)
                    throw new AutomationRefusedException("No calculation points fit in the room. Use a smaller gridSpacingM or borderM.");
                cases.Add(new TrialCase
                {
                    Layout = layout, Places = places, Area = trial, Input = input,
                    Place = placing.Row(places, outline.FloorElevationM + wanted.MountingHeightM.Value, wanted.RotationDeg)
                });
            }

            JObject data = AutomationTrial.Start(jobId, key, room.Title, cases, engine).Row();
            data["settings"] = wanted.Run.SettingsRow(area);
            data["mountingHeightM"] = wanted.MountingHeightM;
            JObject typeRow = TypeRow(type, false);
            typeRow.Remove("count");
            data["type"] = typeRow;
            data["keptLuminaires"] = area.LuminaireGroups.Sum(g => g.Count);
            data["notes"] = new JArray(notes);
            return Done(ApiVersion, $"Started a trial of {cases.Count} layout(s) in '{room.Title}'. Nothing is placed in the model.", data);
        }

        /// <summary>Gives a luminaire type of the model the light file the user named, as choosing it in the window does.</summary>
        private static string SetLightFile(Document doc, JObject request)
        {
            AutomationLightFile chosen = AutomationLightFile.Parse(request);
            RequireFreeToChange();
            PluginSettings settings = SettingsStore.Load();
            settings.LuminaireMappings = settings.LuminaireMappings ?? new List<LuminaireTypeMapping>();
            LightCalcsProject project = StoredProject(doc);
            string category = Category(doc, request);
            List<LuminaireTypeMapping> known = Known(doc, project, settings.LuminaireMappings, category);
            List<string> all = new RevitDataCollector(doc).LuminairePositions(category).Keys.ToList();
            List<LuminaireTypeGroup> types = new AreaModelReader(doc).ReadLuminaires(new AnalysisArea(), all, true,
                known).Groups;
            // A type can get its file before the first one is placed, so that a layout of it can be tried
            types.AddRange(new RevitDataCollector(doc).LoadedTypes(category).Where(t => types.All(g => g.TypeKey != t.TypeKey))
                .Select(t => t.ToGroup(known)).ToList());

            JObject data = chosen.ApplyTo(project, settings.LuminaireMappings, types, KeyOf(doc));
            data["luminaireCategory"] = category;
            if (project != null) ProjectStore.Save(project);
            SettingsStore.Save(settings);
            // Saving the settings only logs a failure
            string type = (string)data["type"]["type"];
            if (SettingsStore.Load().LuminaireMappings?.Any(m => m.TypeKey == type && m.PhotometricFilePath == chosen.FilePath) != true)
                throw new InvalidOperationException("the light file could not be saved in the user's settings.");
            return Done(ApiVersion, $"'{type}' now uses {Photometry.LightFileParts.Names(chosen.FilePath)}.", data);
        }

        /// <summary>The rooms with these keys as they are now; refuses when one cannot be read, so no area is calculated in part.</summary>
        private static List<ModelRoom> Read(AreaModelReader reader, List<string> keys, Func<string, string> nameOf)
        {
            if (keys.Count == 0) return new List<ModelRoom>();
            List<ModelRoom> rooms = reader.ReadRooms(keys);
            var lost = keys.Where(k => rooms.All(r => r.Key != k)).Select(nameOf).ToList();
            if (lost.Count > 0)
                throw new AutomationRefusedException($"These rooms are no longer in the model or have no closed outline: {string.Join("; ", lost)}.");
            return rooms;
        }

        private static string JobState(Document doc, JObject request)
        {
            string id = JobId(request);
            AutomationJob job = AutomationJob.Last;
            bool cancel = Flag(request, "cancel");
            AutomationReport report = AutomationReport.Last;
            if (report != null && (id == report.JobId || id.Length == 0 && ReportIsLast))
            {
                RequireProject(doc, report.ProjectKey);
                if (cancel && report.IsRunning) report.Cancel();
                JObject state = report.Row();
                return Done(ApiVersion, $"Report {report.JobId} is {state["state"]}.", state);
            }
            AutomationTrial trial = AutomationTrial.Last;
            if (trial != null && (id == trial.JobId || id.Length == 0 && TrialIsLast))
            {
                RequireProject(doc, trial.ProjectKey);
                if (cancel && trial.IsRunning) trial.Cancel();
                JObject state = trial.Row();
                return Done(ApiVersion, $"Trial {trial.JobId} is {state["state"]}.", state);
            }
            if (job != null && (id.Length == 0 || id == job.Input.JobId))
            {
                RequireProject(doc, job.Input.ProjectKey);
                if (cancel && job.IsRunning) job.Cancel();
                job.TrySave();
                JObject row = job.Row();
                return Done(ApiVersion, $"Job {job.Input.JobId} is {row["state"]}.", row);
            }
            if (id.Length == 0) throw new AutomationRefusedException("No job was started in this Revit session.");
            CalculationJobOutput output = JobSerializer.TryLoad(id).Output ?? throw new AutomationRefusedException($"There is no job {id} with results.");
            RequireProject(doc, output.ProjectKey);
            return Done(ApiVersion, $"Job {id} is {AutomationJob.StateOf(output)}.", AutomationJob.FileRow(output));
        }

        private static string GetResults(Document doc, JObject request)
        {
            string id = JobId(request), areaText = Text(request, "area");
            CalculationMode? mode = AutomationRunRequest.ModeOf(request);
            if (id.Length > 0 && (areaText.Length > 0 || mode != null)) throw new AutomationRefusedException("Give either 'jobId' or 'area' (with 'mode').");
            AutomationJob last = AutomationJob.Last;
            LightCalcsProject project = StoredProject(doc);
            if (id.Length == 0)
            {
                id = AutomationAreas.Calculated(project, areaText, mode, "Give 'jobId' or 'area'.").LastJobId;
            }

            if (AutomationTrial.Last?.JobId == id)
                throw new AutomationRefusedException($"Job {id} is a trial of layouts: the 'job' operation gives its values. They are not saved as results.");
            if (AutomationReport.Last?.JobId == id) throw new AutomationRefusedException($"Job {id} is a report, not a calculation.");
            bool own = last != null && last.Input.JobId == id;
            if (own && !last.HasResults) throw new AutomationRefusedException($"Job {id} has no results: it is {last.State}.", new JObject { ["lastJob"] = last.Row() });
            (CalculationJobInput input, CalculationJobOutput output) = own ? (last.Input, last.Output) : JobSerializer.TryLoad(id);
            if (output == null) throw new AutomationRefusedException($"The results of job {id} are not on this computer. Calculate the area again.");
            RequireProject(doc, output.ProjectKey);

            AnalysisArea area = project?.Find(output.AreaId);
            area = area != null && area.Lightings.Contains(input.Mode) ? area.In(input.Mode) : null;
            // Not in the area yet (the window is open): the area as it was calculated is the one to judge by
            bool waiting = own && !last.IsSaved && last.NotSavedReason == null;
            if (waiting) area = last.Area;
            bool current = waiting || area != null && area.LastJobId == id && area.ResultStatus == AreaResultStatus.Current;
            JObject data = AutomationResults.Row(input, output, area, current);
            data["savedInArea"] = !waiting && area?.LastJobId == id;
            return Done(ApiVersion, $"{((JArray)data["rooms"]).Count} room(s) of '{output.AreaName}'{(current ? "" : ", outdated: the area changed or was calculated again after this job")}.", data);
        }

        /// <summary>
        /// Starts writing the PDF report the report dialog would write, of the areas wanted. It changes no area and none of the
        /// dialog's settings; the only thing written is the file.
        /// </summary>
        private static string WriteReport(Document doc, JObject request)
        {
            AutomationReportRequest wanted = AutomationReportRequest.Parse(request);
            if (AutomationReport.Last?.IsRunning == true)
                throw new AutomationRefusedException($"Report {AutomationReport.Last.JobId} is still being written. Wait for it.", new JObject { ["lastJob"] = AutomationReport.Last.Row() });
            if (AutomationJob.Last?.IsRunning == true)
                throw new AutomationRefusedException($"Job {AutomationJob.Last.Input.JobId} is still running. Wait for it, so that its results are in the report.", new JObject { ["lastJob"] = AutomationJob.Last.Row() });
            AutomationJob.Last?.TrySave();

            LightCalcsProject project = StoredProject(doc) ?? throw new AutomationRefusedException("LightCalcs has no areas for this project yet. Calculate one first.");
            ReportRequest report = wanted.Choose(project, ProjectReport.AreasOf(project));
            string path = wanted.FileFor(project, report.Options.Language);
            JObject contents = wanted.Contents(report);
            CultureInfo culture = CultureInfo.CurrentCulture;

            JObject data = AutomationReport.Start(JobSerializer.NewJobId(), KeyOf(doc), path, wanted.Csv, token => PdfReportWriter.Export(report, path, wanted.Csv, culture, token)).Row();
            data.Merge(contents);
            data["windowOpen"] = LightCalcsCommand.IsWindowOpen;
            return Done(ApiVersion, $"Writing the report of {((JArray)contents["areas"]).Count} calculation(s) to {path}.", data);
        }

        /// <summary>Draws an area's results into a plan view, as the window's "Draw in Revit view", or removes what was drawn there.</summary>
        private static string Draw(UIDocument ui, JObject request)
        {
            Document doc = ui.Document;
            AutomationDrawing wanted = AutomationDrawing.Parse(request);
            if (!wanted.Preview && (doc.IsReadOnly || doc.IsModifiable))
                throw new AutomationRefusedException(doc.IsReadOnly ? "The model is read-only." : "Something is being edited in Revit. Ask the user to finish it.");

            if (wanted.Remove)
            {
                ViewPlan from = PlanView(ui, wanted.View, null);
                int drawn = FilledRegionRenderer.DrawnIn(doc, from).Count;
                JObject gone = ViewRow(from);
                gone["elements"] = drawn;
                if (drawn == 0)
                    throw new AutomationRefusedException($"LightCalcs has drawn nothing in '{from.Name}'. See 'views' for where it has.",
                        new JObject { ["views"] = new JArray(FilledRegionRenderer.ViewsDrawnIn(doc).Select(ViewRow)) });
                if (wanted.Preview) return Done(ApiVersion, $"{drawn} element(s) of LightCalcs would be removed from '{from.Name}'.", gone);
                new FilledRegionRenderer().Clear(doc, from);
                // Clear only logs a failure
                int left = FilledRegionRenderer.DrawnIn(doc, from).Count;
                if (left > 0) throw new InvalidOperationException($"{left} of {drawn} element(s) could not be removed from '{from.Name}'.");
                return Done(ApiVersion, $"Removed the drawing from '{from.Name}' ({drawn} element(s)).", gone);
            }

            AutomationJob.Last?.TrySave();
            LightCalcsProject project = StoredProject(doc);
            AnalysisArea area = AutomationAreas.Calculated(project, wanted.Area, wanted.Mode, "Give 'area'.");
            CalculationJobOutput output = JobSerializer.TryLoad(area.LastJobId).Output
                ?? throw new AutomationRefusedException($"The results of '{area.Name}' are not on this computer. Calculate the area again.");
            DrawnResults results = wanted.Results(area, output);
            var floors = area.BoundaryRooms.Where(r => r.IsModelRoom).Select(r => r.LevelElevationM ?? r.FloorElevationM).ToList();
            ViewPlan view = PlanView(ui, wanted.View, floors);

            var notes = new List<string>();
            if (RevitDataCollector.TryGetPlanCut(view, out string level, out double levelM, out _) && floors.Count > 0 && !floors.Any(f => ModelRooms.IsOnFloor(f, levelM)))
                notes.Add($"'{view.Name}' is a plan of level '{level}', but the area's rooms are on another level.");
            JObject data = ViewRow(view);
            data["area"] = area.Name;
            data["mode"] = area.Mode.ToString();
            data.Merge(results.Row());
            data["replacedElements"] = FilledRegionRenderer.DrawnIn(doc, view).Count;
            data["notes"] = new JArray(notes);
            data["windowOpen"] = LightCalcsCommand.IsWindowOpen;
            if (wanted.Preview) return Done(ApiVersion, $"'{area.Name}' would be drawn in '{view.Name}'. Nothing is changed yet.", data);

            ZoneDrawingPlan zones = results.ZonesAt(view.Scale, new Vec2(view.RightDirection.X, view.RightDirection.Y), project.ReportOptions.Language);
            var renderer = new FilledRegionRenderer();
            if (results.Heatmap == null) renderer.RenderZones(doc, view, zones);
            else renderer.Render(doc, view, output, results.Heatmap.Quantity, results.Threshold, zones);
            int elements = FilledRegionRenderer.DrawnIn(doc, view).Count;
            data["elements"] = elements;
            if (elements == 0) { notes.Add("The drawing is in the view but not visible there: check its crop region and the visibility of detail items."); data["notes"] = new JArray(notes); }
            return Done(ApiVersion, $"Drew '{area.Name}' in '{view.Name}'.", data);
        }

        /// <summary>
        /// The plan view with this id or name, else the active one. A refusal lists the plans to choose from: those on the
        /// <paramref name="floorsM"/> of the area's rooms when these are known.
        /// </summary>
        private static ViewPlan PlanView(UIDocument ui, string wanted, List<double> floorsM)
        {
            if (wanted.Length == 0 && ui.ActiveView is ViewPlan active && !active.IsTemplate) return active;
            List<ViewPlan> plans;
            using (var views = new FilteredElementCollector(ui.Document))
                plans = views.OfClass(typeof(ViewPlan)).Cast<ViewPlan>().Where(v => !v.IsTemplate).OrderBy(v => v.Name).ToList();
            var found = wanted.Length == 0 ? new List<ViewPlan>() : plans.Where(v => RevitCompat.GetIdValue(v.Id).ToString(CultureInfo.InvariantCulture) == wanted).ToList();
            if (found.Count == 0 && wanted.Length > 0) found = plans.Where(v => string.Equals(v.Name, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count == 1) return found[0];

            List<ViewPlan> offered = found;
            if (offered.Count == 0 && floorsM?.Count > 0)
                offered = plans.Where(v => RevitDataCollector.TryGetPlanCut(v, out _, out double m, out _) && floorsM.Any(f => ModelRooms.IsOnFloor(f, m))).ToList();
            if (offered.Count == 0) offered = plans;
            const int most = 40;
            string why = found.Count > 1 ? $"{found.Count} views are called '{wanted}': give the id." : wanted.Length > 0 ? $"There is no plan view '{wanted}'."
                : "The active view is no plan view. Give 'view'.";
            throw new AutomationRefusedException($"{why} See 'views'{(offered.Count > most ? $" (the first {most} of {offered.Count})" : "")}.",
                new JObject { ["views"] = new JArray(offered.Take(most).Select(ViewRow)) });
        }

        private static JObject ViewRow(View view) => new JObject
        {
            ["view"] = view.Name, ["viewId"] = RevitCompat.GetIdValue(view.Id), ["viewType"] = view.ViewType.ToString(), ["level"] = view.GenLevel?.Name
        };

        private static void RequireProject(Document doc, string projectKey)
        {
            if (!string.IsNullOrEmpty(projectKey) && !string.Equals(projectKey, KeyOf(doc), StringComparison.OrdinalIgnoreCase))
                throw new AutomationRefusedException($"The job is of another project: {projectKey}.");
        }

        /// <summary>The settings luminaire types start from, with the light files on the types in the model where nothing was chosen.</summary>
        private static List<LuminaireTypeMapping> Known(Document doc, LightCalcsProject project, List<LuminaireTypeMapping> library, string category) =>
            LightCalcsProject.Known(project, library, KeyOf(doc), new TypeParameterStorage(doc, category).Read(SettingsStore.Load().LuminaireLibraryFolder));

        /// <summary>The areas the window stored for the document, or null when it has none.</summary>
        private static LightCalcsProject StoredProject(Document doc) =>
            ProjectStore.Load(KeyOf(doc));

        private static string KeyOf(Document doc) => string.IsNullOrEmpty(doc.PathName) ? doc.Title : doc.PathName;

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
