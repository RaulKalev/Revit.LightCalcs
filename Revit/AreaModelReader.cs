using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using LightCalcs.Domain;
using LightCalcs.IO;

namespace LightCalcs.Revit
{
    /// <summary>What <see cref="AreaModelReader.LuminairesOfRooms"/> found.</summary>
    public class RoomLuminaireResult
    {
        /// <summary>The luminaires the area should have (<see cref="LuminaireInstance.Key"/>).</summary>
        public List<string> Wanted { get; set; } = new List<string>();

        /// <summary>The links with luminaires in the rooms, and those the area uses.</summary>
        public List<LuminaireLink> Links { get; set; } = new List<LuminaireLink>();
    }

    /// <summary>
    /// Reads what an area needs from the model: its Revit rooms and the luminaires in them. Knows nothing of the window, so
    /// a caller without one gets the same rooms and luminaires. It changes neither the area nor the model. Call on the Revit API thread.
    /// </summary>
    public class AreaModelReader
    {
        private readonly Document _doc;

        public AreaModelReader(Document doc) { _doc = doc; }

        /// <summary>The rooms with these keys as they are now; those that are gone or have no usable outline are left out.</summary>
        public List<ModelRoom> ReadRooms(IEnumerable<string> keys) =>
            new RevitRoomReader(_doc).Read(keys).Where(r => r.ToPolygon() != null).ToList();

        /// <summary>
        /// The luminaires the area should have: those in its rooms are in it, those of the rooms <paramref name="before"/> that
        /// are in none now are not, and the ones picked outside every room stay. Those of a linked model are taken only when the
        /// area uses it (<see cref="AnalysisArea.LuminaireLinks"/>); the result says what the others hold. The luminaires of
        /// <paramref name="droppedLinks"/> in the rooms go. <paramref name="sameProject"/>: whether the
        /// area's list was read from this model (else its element ids mean other elements here).
        /// </summary>
        public RoomLuminaireResult LuminairesOfRooms(AnalysisArea area, IReadOnlyCollection<RoomPolygon> before, bool sameProject, ICollection<string> droppedLinks = null)
        {
            string category = area.Settings.LuminaireCategoryName;
            var now = area.BoundaryRooms.Where(r => r.IsModelRoom).ToList();
            var collector = new RevitDataCollector(_doc);
            Dictionary<string, Vec3> positions = collector.LuminairePositions(category);
            List<string> all = RoomLuminaires.In(now, positions, new RevitRoomReader(_doc).FloorBetween());
            List<LuminaireLink> links = RoomLuminaires.Links(collector.Links(), sameProject ? area.LuminaireLinks : null, all);
            List<string> found = RoomLuminaires.OfUsed(all, links);
            var current = sameProject ? area.LuminaireGroups.SelectMany(g => g.Instances).ToList() : new List<LuminaireInstance>();
            List<string> wanted = RoomLuminaires.Follow(current, before, now, positions, found, droppedLinks);
            FileLogger.Log($"Luminaires of the rooms: {found.Count} of {positions.Count} in {category}; list {current.Count} -> {wanted.Count}" +
                string.Concat(links.Select(l => $"; link '{l.Name}' {l.Count}{(l.IsUsed ? "" : " (not used)")}")));
            return new RoomLuminaireResult { Wanted = wanted, Links = links };
        }

        /// <summary>
        /// The zones each area should have, by area: the pieces of the marked <paramref name="families"/> in its rooms, and the zones the
        /// user made (<see cref="SafetyEquipment.Follow"/>). <paramref name="before"/>: the families with the names they had.
        /// </summary>
        public Dictionary<AnalysisArea, SafetyFollowResult> SafetyZones(IEnumerable<AnalysisArea> areas, IReadOnlyCollection<SafetyFamily> families, IEnumerable<SafetyFamily> before = null)
        {
            List<SafetyDevice> devices = new RevitDataCollector(_doc).SafetyDevices(families.Select(f => f.TypeKey), out List<string> notLoaded);
            var floorBetween = new RevitRoomReader(_doc).FloorBetween();
            var results = areas.ToDictionary(a => a, a => SafetyEquipment.Follow(a.Zones, a.BoundaryRooms, a.WallGroups.Where(g => !JobInputBuilder.IsOpening(g.WallType)).SelectMany(g => g.Segments),
                families, devices, floorBetween, notLoaded, before));
            FileLogger.Log($"Safety equipment: {families.Count} type(s), {devices.Count} placed; " + string.Join("; ", results.Select(r => $"'{r.Key.Name}' {r.Value.Count} (+{r.Value.Added}, -{r.Value.Removed}, moved {r.Value.Moved})")));
            return results;
        }

        /// <summary>
        /// The luminaires of a category in each of these rooms, by room key, found as <see cref="LuminairesOfRooms"/> finds an
        /// area's, those of every link included. A room without a usable outline is left out. One between two rooms (on their
        /// shared edge) can be in both.
        /// </summary>
        public Dictionary<string, List<string>> LuminairesByRoom(IEnumerable<string> keys, string category)
        {
            List<ModelRoom> rooms = ReadRooms(keys);
            Dictionary<string, Vec3> positions = new RevitDataCollector(_doc).LuminairePositions(category);
            var floorBetween = new RevitRoomReader(_doc).FloorBetween();
            return rooms.ToDictionary(r => r.Key, r => RoomLuminaires.In(new[] { r.ToPolygon() }, positions, floorBetween));
        }

        /// <summary>
        /// The luminaires <paramref name="wanted"/> as they are now, by type. Those in the area's list keep their settings and
        /// rotations; of a list from another project only the type settings carry over. <paramref name="known"/> gives new types
        /// their settings; <paramref name="unsavedAims"/> are the luminaires whose rotation in the list is newer than the model's.
        /// </summary>
        public LuminaireSyncResult ReadLuminaires(AnalysisArea area, List<string> wanted, bool sameProject,
            IEnumerable<LuminaireTypeMapping> known, ICollection<string> unsavedAims = null)
        {
            List<LuminaireTypeGroup> current = sameProject
                ? area.LuminaireGroups
                : area.LuminaireGroups.Select(g => new LuminaireTypeGroup { TypeKey = g.TypeKey, Mapping = g.Mapping }).ToList();
            List<LuminaireInstance> fresh = new RevitDataCollector(_doc).CollectLuminairesById(wanted, area.Settings.GroupParameterName, out List<string> notLoaded);
            return ModelSync.MergeLuminaires(current, fresh, wanted, known, sameProject ? unsavedAims : null, notLoaded);
        }
    }
}
