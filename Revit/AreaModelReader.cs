using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using LightCalcs.Domain;
using LightCalcs.IO;

namespace LightCalcs.Revit
{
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
        /// are in none now are not, and the ones picked outside every room stay. <paramref name="sameProject"/>: whether the
        /// area's list was read from this model (else its element ids mean other elements here).
        /// </summary>
        public List<int> LuminairesOfRooms(AnalysisArea area, IReadOnlyCollection<RoomPolygon> before, bool sameProject)
        {
            string category = area.Settings.LuminaireCategoryName;
            var now = area.BoundaryRooms.Where(r => r.IsModelRoom).ToList();
            Dictionary<int, Vec3> positions = new RevitDataCollector(_doc).LuminairePositions(category);
            List<int> found = RoomLuminaires.In(now, positions, new RevitRoomReader(_doc).FloorBetween());
            var current = sameProject ? area.LuminaireGroups.SelectMany(g => g.Instances).ToList() : new List<LuminaireInstance>();
            List<int> wanted = RoomLuminaires.Follow(current, before, now, positions, found);
            FileLogger.Log($"Luminaires of the rooms: {found.Count} of {positions.Count} in {category}; list {current.Count} -> {wanted.Count}");
            return wanted;
        }

        /// <summary>
        /// The luminaires of a category in each of these rooms, by room key, found as <see cref="LuminairesOfRooms"/> finds an
        /// area's. A room without a usable outline is left out. One between two rooms (on their shared edge) can be in both.
        /// </summary>
        public Dictionary<string, List<int>> LuminairesByRoom(IEnumerable<string> keys, string category)
        {
            List<ModelRoom> rooms = ReadRooms(keys);
            Dictionary<int, Vec3> positions = new RevitDataCollector(_doc).LuminairePositions(category);
            var floorBetween = new RevitRoomReader(_doc).FloorBetween();
            return rooms.ToDictionary(r => r.Key, r => RoomLuminaires.In(new[] { r.ToPolygon() }, positions, floorBetween));
        }

        /// <summary>
        /// The luminaires <paramref name="wanted"/> as they are now, by type. Those in the area's list keep their settings and
        /// rotations; of a list from another project only the type settings carry over. <paramref name="known"/> gives new types
        /// their settings; <paramref name="unsavedAims"/> are the luminaires whose rotation in the list is newer than the model's.
        /// </summary>
        public LuminaireSyncResult ReadLuminaires(AnalysisArea area, List<int> wanted, bool sameProject,
            IEnumerable<LuminaireTypeMapping> known, ICollection<int> unsavedAims = null)
        {
            List<LuminaireTypeGroup> current = sameProject
                ? area.LuminaireGroups
                : area.LuminaireGroups.Select(g => new LuminaireTypeGroup { TypeKey = g.TypeKey, Mapping = g.Mapping }).ToList();
            List<LuminaireInstance> fresh = new RevitDataCollector(_doc).CollectLuminairesById(wanted, area.Settings.GroupParameterName);
            return ModelSync.MergeLuminaires(current, fresh, wanted, known, sameProject ? unsavedAims : null);
        }
    }
}
