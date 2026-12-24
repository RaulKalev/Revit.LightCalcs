using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Revit;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>One Revit room in the Model page's list; ticked = part of the area.</summary>
    public class RoomItem : INotifyPropertyChanged
    {
        private readonly Action _changed;
        private bool _isUsed;

        public RoomItem(ModelRoom room, Action changed)
        {
            Room = room;
            _changed = changed;
        }

        public ModelRoom Room { get; }
        public string Key => Room.Key;
        public string Title => Room.Title;
        public string AreaText => $"{Room.AreaM2:F1} m²";
        public string SourceName => Room.SourceName;

        /// <summary>Whether the area uses the room. Setting it reads the room from the model.</summary>
        public bool IsUsed
        {
            get => _isUsed;
            set
            {
                if (_isUsed == value) return;
                Show(value);
                _changed();
            }
        }

        /// <summary>Sets the tick without changing the area.</summary>
        internal void Show(bool used)
        {
            if (_isUsed == used) return;
            _isUsed = used;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsUsed)));
        }

        public override string ToString() => Title;

        public event PropertyChangedEventHandler PropertyChanged;
    }

    /// <summary>A linked model with luminaires in the area's rooms, on the Luminaires page; ticked = the area takes them.</summary>
    public class LuminaireLinkItem
    {
        private readonly Action<LuminaireLinkItem> _changed;

        public LuminaireLinkItem(LuminaireLink link, Action<LuminaireLinkItem> changed)
        {
            Link = link;
            _changed = changed;
        }

        public LuminaireLink Link { get; }
        public string Name => Link.Name;
        public string CountText => $"{Link.Count} in the rooms" + (Link.IsLoaded ? "" : ", not loaded");

        /// <summary>Whether the area takes the link's luminaires. Setting it reads them from the model.</summary>
        public bool IsUsed
        {
            get => Link.IsUsed;
            set
            {
                if (Link.IsUsed == value) return;
                Link.IsUsed = value;
                _changed(this);
            }
        }

        public override string ToString() => Name;
    }

    // Rooms read from Revit: the list on the Model page and the boundary and walls made from the ticked ones.
    public partial class MainViewModel
    {
        // The rooms of the floor read last, and the project they are from
        private List<ModelRoom> _floorRooms = new List<ModelRoom>();
        private string _floorRoomsProjectKey;
        private List<RoomItem> _roomItems = new List<RoomItem>();
        private bool _roomSyncPending;
        private string _roomFilter = "";

        /// <summary>The listed rooms that match <see cref="RoomFilter"/>.</summary>
        public ObservableCollection<RoomItem> VisibleRooms { get; } = new ObservableCollection<RoomItem>();

        public bool HasListedRooms => _roomItems.Count > 0;

        public string RoomsSummary => $"{_roomItems.Count(r => r.IsUsed)} of {_roomItems.Count} used";

        /// <summary>Part of a room's number or name; empty lists every room.</summary>
        public string RoomFilter
        {
            get => _roomFilter;
            set
            {
                _roomFilter = value ?? "";
                OnPropertyChanged(nameof(RoomFilter));
                ShowRoomItems();
            }
        }

        /// <summary>True when the area's boundary is made of Revit rooms.</summary>
        private bool BoundaryFromRooms => DetectedRooms.Any(r => r.IsModelRoom);

        /// <summary>Runs <paramref name="action"/> in Revit's API context and says so when it fails.</summary>
        private void InRevit(string what, Action<UIApplication> action) => _dispatcher.Enqueue(app =>
        {
            try { action(app); }
            catch (Exception ex)
            {
                FileLogger.Log($"{what} failed: {ex}");
                SetStatusFromRevitThread($"{what} failed: {ex.Message}");
            }
        });

        /// <summary>Lists the rooms of the active plan's floor, from the open model and its links.</summary>
        public void ReadRooms() => InRevit("Reading the rooms", app =>
        {
            UIDocument ui = app.ActiveUIDocument;
            if (ui?.Document == null) { StatusMessage = "No active document."; return; }
            if (!RevitDataCollector.TryGetPlanCut(ui.ActiveView, out string level, out double levelM, out _))
            {
                StatusMessage = "Open the floor plan of the rooms in Revit first.";
                return;
            }
            RoomListResult read = new RevitRoomReader(ui.Document).ListFloor(levelM, RevitRoomReader.PhaseOf(ui.ActiveView));
            _floorRooms = ModelRooms.InOrder(read.Rooms, r => r).ToList();
            CurrentProject(out _floorRoomsProjectKey, out _);
            _roomFilter = "";
            OnPropertyChanged(nameof(RoomFilter));
            SyncRoomItems();

            string unloaded = read.UnloadedLinks > 0 ? $" {read.UnloadedLinks} link(s) are not loaded." : "";
            string open = read.NotEnclosed > 0 ? $" {read.NotEnclosed} room(s) are left out: their walls do not close around them." : "";
            StatusMessage = _floorRooms.Count > 0
                ? $"{_floorRooms.Count} room(s) on {level}. Tick the ones to calculate.{open}{unloaded}"
                : $"No rooms on {level}." +
                  (read.OtherLevels.Count > 0 ? $" There are rooms on {string.Join(", ", read.OtherLevels.Take(4))}: open that plan." : open.Length > 0 ? "" : " Place Rooms in Revit, or select detail lines.") +
                  open + unloaded;
            FileLogger.Log($"ReadRooms: {_floorRooms.Count} on {level} ({levelM:F3} m), {read.NotEnclosed} not enclosed, {read.UnloadedLinks} link(s) not loaded");
        });

        /// <summary>Ticks every room in the list (as filtered), or unticks them when all are ticked.</summary>
        public void UseAllListedRooms()
        {
            if (VisibleRooms.Count == 0) return;
            bool use = VisibleRooms.Any(r => !r.IsUsed);
            foreach (RoomItem r in VisibleRooms) r.Show(use);
            ApplyTickedRooms();
        }

        /// <summary>Reads the ticked rooms from the model as they are now and makes them the area's boundary.</summary>
        private void ApplyTickedRooms()
        {
            OnPropertyChanged(nameof(RoomsSummary));
            string areaId = _project?.ActiveArea?.Id;
            InRevit("Reading the rooms", app =>
            {
                if (_project?.ActiveArea?.Id != areaId) return;
                Document doc = app.ActiveUIDocument?.Document;
                if (doc == null) { StatusMessage = "No active document."; SyncRoomItems(); return; }
                if (BoundaryFromRooms && !FromCurrentProject(_layoutProjectKey, _layoutProjectName, "boundary", out string why))
                {
                    StatusMessage = why;
                    SyncRoomItems();
                    return;
                }

                var keys = _roomItems.Where(r => r.IsUsed).Select(r => r.Key).ToList();
                List<ModelRoom> rooms = new AreaModelReader(doc).ReadRooms(keys);
                int lost = keys.Count - rooms.Count;
                if (lost > 0 && rooms.Count == 0)
                {
                    StatusMessage = "The room could not be read. Read the rooms again.";
                    SyncRoomItems();
                    return;
                }

                // The first room replaces a boundary made another way, with its walls
                bool replaces = DetectedRooms.Count > 0 && !BoundaryFromRooms;
                Action undo = replaces ? RestoreLayout("Boundary, walls and luminaires restored.", withLuminaires: true) : null;
                var before = DetectedRooms.Where(r => r.IsModelRoom).ToList();
                ShowModelRooms(rooms, replaceWalls: replaces || !_wallsDetected);
                if (replaces) _wallsDetected = false;
                MarkLayoutFromCurrentProject();
                FollowRoomLuminaires(doc, before);
                string equipment = FollowSafetyEquipment(doc);
                SaveSettingsCore();
                RefreshPreflight();

                string text = rooms.Count == 0 ? "No rooms used."
                    : $"{(rooms.Count == 1 ? rooms[0].Title : rooms.Count + " rooms")}: {DetectedRooms.Sum(r => r.Area):F1} m², {WallLineGroups.Count} wall type(s), {RoomLuminairesText()}." +
                      (lost > 0 ? $" {lost} room(s) could not be read." : "") + equipment;
                if (replaces) OfferUndo(text + " They replace the boundary and walls from before.", "Undo", undo);
                else StatusMessage = text;
            });
        }

        /// <summary>Makes <paramref name="rooms"/> the boundary, one polygon each, and with <paramref name="replaceWalls"/> their edges the walls.</summary>
        /// <returns>How many open areas got their room's new outline.</returns>
        private int ShowModelRooms(List<ModelRoom> rooms, bool replaceWalls)
        {
            var before = DetectedRooms.ToList();
            if (replaceWalls)
            {
                List<WallLineGroup> groups = ModelRooms.WallGroups(rooms);
                ModelSync.KeepWallSettings(WallLineGroups.Select(w => w.GetGroup()), groups);
                WallLineGroups.Clear();
                foreach (WallLineGroup g in groups) WallLineGroups.Add(new WallLineGroupViewModel(g));
            }
            DetectedRooms.Clear();
            foreach (ModelRoom r in rooms) DetectedRooms.Add(r.ToPolygon());
            _boundaryLineIds = new List<int>();
            // The list shows the rooms as they were read last
            _floorRooms = _floorRooms.Select(f => rooms.FirstOrDefault(r => r.Key == f.Key) ?? f).ToList();
            FileLogger.Log("Rooms: " + string.Join("; ", DetectedRooms.Select(r => $"'{r.Name}' {r.Area:F2} m², {r.Vertices.Count} pts, {r.Holes.Count} hole(s), floor {r.FloorElevationM:F3} m")));

            var outdated = ModelRooms.OutdatedOpenAreas(Zones.Select(z => z.GetZone()), before, DetectedRooms);
            foreach (var o in outdated) Zones.First(z => z.GetZone() == o.Key).SetOutline(new List<Vec2>(o.Value.Vertices));
            return outdated.Count;
        }

        /// <summary>
        /// Brings the luminaire list in step with the area's rooms and the model: the luminaires in the rooms are in it, those
        /// of the rooms <paramref name="before"/> that are in none now are not. Call in Revit's API context.
        /// </summary>
        private LuminaireSyncResult FollowRoomLuminaires(Document doc, IReadOnlyCollection<RoomPolygon> before, ICollection<string> droppedLinks = null)
        {
            bool sameProject = FromCurrentProject(_luminairesProjectKey, _luminairesProjectName, "luminaire list", out _);
            RoomLuminaireResult found = new AreaModelReader(doc).LuminairesOfRooms(ShownArea(), before, sameProject, droppedLinks);
            ShowLuminaireLinks(found.Links);
            return ReadLuminaires(doc, found.Wanted, sameProject);
        }

        /// <summary>The linked models with luminaires in the area's rooms.</summary>
        public ObservableCollection<LuminaireLinkItem> LuminaireLinks { get; } = new ObservableCollection<LuminaireLinkItem>();

        /// <summary>Whether the page lists the links: they belong to Revit rooms, and are kept but not shown for a boundary made another way.</summary>
        public bool HasLuminaireLinks => LuminaireLinks.Count > 0 && BoundaryFromRooms;

        private void ShowLuminaireLinks(IEnumerable<LuminaireLink> links)
        {
            LuminaireLinks.Clear();
            foreach (LuminaireLink l in links ?? Enumerable.Empty<LuminaireLink>()) LuminaireLinks.Add(new LuminaireLinkItem(l, UseLuminaireLink));
            OnPropertyChanged(nameof(HasLuminaireLinks));
        }

        /// <summary>Takes the luminaires a link has in the area's rooms, or takes them away, as its tick says now.</summary>
        private void UseLuminaireLink(LuminaireLinkItem item)
        {
            string areaId = _project?.ActiveArea?.Id;
            bool use = item.IsUsed;
            // Until it is done the tick is not the area's: a failure or a save in between must not keep it
            item.Link.IsUsed = !use;
            InRevit("Reading the linked luminaires", app =>
            {
                if (_project?.ActiveArea?.Id != areaId) return;
                Document doc = app.ActiveUIDocument?.Document;
                string why = "No active document.";
                if (doc == null || !FromCurrentProject(_luminairesProjectKey, _luminairesProjectName, "luminaire list", out why)
                    || !FromCurrentProject(_layoutProjectKey, _layoutProjectName, "boundary", out why))
                {
                    StatusMessage = why;
                    ShowLuminaireLinks(LuminaireLinks.Select(l => l.Link).ToList());
                    return;
                }

                Action restore = RestoreLuminaires();
                int before = _pickedLuminaireIds.Count;
                foreach (LuminaireLinkItem l in LuminaireLinks.Where(l => l.Link.Id == item.Link.Id)) l.Link.IsUsed = use;
                try { FollowRoomLuminaires(doc, DetectedRooms.Where(r => r.IsModelRoom).ToList(), use ? null : new[] { item.Link.Id }); }
                catch { restore(); throw; }
                SaveSettingsCore();
                RefreshPreflight();
                int change = _pickedLuminaireIds.Count - before;
                OfferUndo($"{item.Name}: {Math.Abs(change)} luminaire(s) {(use ? "added" : "removed")}. {PickedLuminaireSummary}.", "Undo", () =>
                {
                    restore();
                    SaveSettingsCore();
                    RefreshPreflight();
                    StatusMessage = "Luminaires restored.";
                });
            });
        }

        private string RoomLuminairesText()
        {
            int linked = LuminaireLinks.Where(l => !l.IsUsed).Sum(l => l.Link.Count);
            string more = linked > 0 ? $"{linked} in linked models (tick them on the Luminaires page)" : "";
            return _pickedLuminaireIds.Count > 0 ? $"{_pickedLuminaireIds.Count} luminaire(s)" + (linked > 0 ? " and " + more : "")
                : linked > 0 ? "no luminaires of this model, " + more
                : "no luminaires in them (see the luminaire category on the Luminaires page)";
        }

        /// <summary>
        /// An action that puts the current boundary, walls, open areas and equipment of the model back, and the luminaires when the change that follows
        /// also touches them.
        /// </summary>
        private Action RestoreLayout(string message, bool withLuminaires)
        {
            var outlines = Zones.Select(z => (Zone: z, z.GetZone().Outline)).ToList();
            var equipment = Zones.Select(z => z.GetZone()).Where(z => z.IsFromModel).Select(z => z.Clone()).ToList();
            Action luminaires = withLuminaires ? RestoreLuminaires() : null;
            var walls = WallLineGroups.ToList();
            var rooms = DetectedRooms.ToList();
            var lineIds = _boundaryLineIds.ToList();
            bool detected = _wallsDetected;
            string key = _layoutProjectKey, name = _layoutProjectName;
            return () =>
            {
                WallLineGroups.Clear();
                foreach (var w in walls) WallLineGroups.Add(w);
                DetectedRooms.Clear();
                foreach (var r in rooms) DetectedRooms.Add(r);
                _boundaryLineIds = lineIds;
                _wallsDetected = detected;
                _layoutProjectKey = key;
                _layoutProjectName = name;
                foreach (var (zone, outline) in outlines)
                    if (!ReferenceEquals(zone.GetZone().Outline, outline)) zone.SetOutline(outline);
                if (equipment.Count > 0 || Zones.Any(z => z.GetZone().IsFromModel)) ShowModelZones(equipment);
                luminaires?.Invoke();
                SaveSettingsCore();
                RefreshPreflight();
                StatusMessage = message;
            };
        }

        // The boundary changed (another area, Undo, Clear, picked lines): the ticks follow, once for a run of changes
        private void OnRoomsChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (_roomSyncPending) return;
            _roomSyncPending = true;
            _uiDispatcher.BeginInvoke(new Action(SyncRoomItems));
        }

        /// <summary>Lists the floor's rooms and the area's rooms that are not among them, ticking those the area uses.</summary>
        private void SyncRoomItems()
        {
            _roomSyncPending = false;
            FollowShownRoom();
            OnPropertyChanged(nameof(HasLuminaireLinks));
            CurrentProject(out string project, out _);
            var listed = string.Equals(_floorRoomsProjectKey, project, StringComparison.OrdinalIgnoreCase) ? _floorRooms : new List<ModelRoom>();
            var used = DetectedRooms.Where(r => r.IsModelRoom).ToList();
            var others = used.Where(u => listed.All(l => l.Key != u.ModelRoomKey))
                .Select(u => new ModelRoom { Key = u.ModelRoomKey, Name = u.Name, AreaM2 = u.Area });

            var old = _roomItems.ToDictionary(r => r.Key);
            _roomItems = others.Concat(listed).Select(r =>
                old.TryGetValue(r.Key, out RoomItem item) && item.Title == r.Title && Math.Abs(item.Room.AreaM2 - r.AreaM2) < 0.05 && item.SourceName == r.SourceName
                    ? item : new RoomItem(r, ApplyTickedRooms)).ToList();
            var keys = new HashSet<string>(used.Select(u => u.ModelRoomKey));
            foreach (RoomItem r in _roomItems) r.Show(keys.Contains(r.Key));
            ShowRoomItems();
        }

        private void ShowRoomItems()
        {
            string f = _roomFilter.Trim();
            var wanted = _roomItems.Where(r => r.Title.IndexOf(f, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            if (!wanted.SequenceEqual(VisibleRooms))
            {
                VisibleRooms.Clear();
                foreach (RoomItem r in wanted) VisibleRooms.Add(r);
            }
            OnPropertyChanged(nameof(HasListedRooms));
            OnPropertyChanged(nameof(RoomsSummary));
        }
    }
}
