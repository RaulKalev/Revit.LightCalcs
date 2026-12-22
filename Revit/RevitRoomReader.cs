using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using LightCalcs.Domain;

namespace LightCalcs.Revit
{
    /// <summary>What <see cref="RevitRoomReader.ListFloor"/> found.</summary>
    public class RoomListResult
    {
        /// <summary>The floor's rooms, without their loops.</summary>
        public List<ModelRoom> Rooms { get; } = new List<ModelRoom>();

        /// <summary>Placed rooms on the floor whose walls do not close around them.</summary>
        public int NotEnclosed { get; set; }

        /// <summary>Links that are not loaded, so their rooms cannot be read.</summary>
        public int UnloadedLinks { get; set; }

        /// <summary>Levels that have rooms, when the plan's own has none.</summary>
        public List<string> OtherLevels { get; } = new List<string>();
    }

    /// <summary>
    /// Reads Revit Rooms of the open model and its loaded links. Call on the Revit API thread.
    /// </summary>
    public class RevitRoomReader
    {
        private readonly Document _doc;

        public RevitRoomReader(Document doc) { _doc = doc; }

        /// <summary>
        /// The enclosed rooms on the floor of a plan (its level's elevation in metres; null = every floor), in the plan's phase.
        /// Rooms of a secondary design option are left out: they overlap the primary ones.
        /// </summary>
        public RoomListResult ListFloor(double? planLevelM, string planPhase)
        {
            var result = new RoomListResult();
            var levels = new HashSet<string>();
            foreach (Source source in Sources(result))
            {
                List<Room> rooms = PlacedRooms(source);

                foreach (string name in rooms.Where(r => r.Area > 0).Select(r => r.Level.Name)) levels.Add(name);
                if (planLevelM is double floorM)
                    rooms = rooms.Where(r => ModelRooms.IsOnFloor(ElevationM(source, r.Level.ProjectElevation), floorM)).ToList();
                if (rooms.Count == 0) continue;

                var phases = rooms.GroupBy(PhaseName).ToDictionary(g => g.Key, g => g.ToList());
                string phase = ModelRooms.ChoosePhase(source.Doc.Phases.Cast<Phase>().Select(p => p.Name), phases.Keys, planPhase);
                foreach (Room room in phases[phase])
                {
                    if (room.Area > 0) result.Rooms.Add(Describe(source, room));
                    else result.NotEnclosed++;
                }
            }
            if (result.Rooms.Count == 0) result.OtherLevels.AddRange(levels.OrderBy(n => n));
            return result;
        }

        /// <summary>The storeys rooms can be listed for: the open model's levels and those of its loaded links, with their room counts.</summary>
        public List<ModelLevel> Levels()
        {
            var host = new List<ModelLevel>();
            var linked = new List<ModelLevel>();
            var roomLevelsM = new List<double>();
            foreach (Source source in Sources(null))
            {
                using (var collector = new FilteredElementCollector(source.Doc))
                    (source.LinkUniqueId.Length == 0 ? host : linked).AddRange(collector.OfClass(typeof(Level)).Cast<Level>()
                        .Select(l => new ModelLevel { Name = l.Name, ElevationM = ElevationM(source, l.ProjectElevation) }));
                roomLevelsM.AddRange(PlacedRooms(source).Where(r => r.Area > 0).Select(r => ElevationM(source, r.Level.ProjectElevation)));
            }
            return ModelRooms.Levels(host, linked, roomLevelsM);
        }

        private static List<Room> PlacedRooms(Source source)
        {
            using (var collector = new FilteredElementCollector(source.Doc))
                return collector.OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().OfType<Room>()
                    .Where(r => r.Location != null && r.Level != null && r.DesignOption?.IsPrimary != false).ToList();
        }

        /// <summary>
        /// The rooms with these keys as they are now, with their loops. Rooms that were deleted, are no longer enclosed or
        /// sit in an unloaded link are left out.
        /// </summary>
        public List<ModelRoom> Read(IEnumerable<string> keys)
        {
            var sources = Sources(null).ToDictionary(s => s.LinkUniqueId);
            var options = new SpatialElementBoundaryOptions { SpatialElementBoundaryLocation = SpatialElementBoundaryLocation.Finish };
            var result = new List<ModelRoom>();
            foreach (string key in keys.Distinct())
            {
                if (!ModelRooms.TryParseKey(key, out string link, out string id) || !sources.TryGetValue(link, out Source source)) continue;
                if (!(source.Doc.GetElement(id) is Room room) || room.Area <= 0 || room.Level == null) continue;

                ModelRoom r = Describe(source, room);
                foreach (IList<BoundarySegment> loop in room.GetBoundarySegments(options) ?? new List<IList<BoundarySegment>>())
                {
                    var edges = new List<ModelRoomEdge>();
                    foreach (BoundarySegment segment in loop)
                    {
                        ModelRoomEdge what = Bounding(source.Doc, segment);
                        IList<XYZ> points = segment.GetCurve().Tessellate();
                        for (int i = 0; i + 1 < points.Count; i++)
                            edges.Add(new ModelRoomEdge
                            {
                                A = PlanPoint(source, points[i]), B = PlanPoint(source, points[i + 1]),
                                ElementName = what.ElementName, Kind = what.Kind, IsObstacle = what.IsObstacle
                            });
                    }
                    r.Loops.Add(edges);
                }
                result.Add(r);
            }
            return result;
        }

        /// <summary>
        /// Tells whether another room's floor lies between a floor height and a point (metres), so that the point is in the
        /// storey above. Looks at the rooms of the open model and its loaded links.
        /// </summary>
        public Func<Vec3, double, bool> FloorBetween()
        {
            var rooms = new List<(Source Source, Room Room, double FloorM)>();
            foreach (Source source in Sources(null))
                using (var collector = new FilteredElementCollector(source.Doc))
                    rooms.AddRange(collector.OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().OfType<Room>()
                        .Where(r => r.Area > 0 && r.Level != null && r.DesignOption?.IsPrimary != false)
                        .Select(r => (source, r, ElevationM(source, r.Level.ProjectElevation + r.BaseOffset))));

            return (p, floorM) => rooms.Any(r => r.FloorM > floorM + ModelRooms.FloorToleranceM && r.FloorM <= p.Z + 0.05 &&
                // Also just beside the point: a luminaire on a wall sits on the room's edge
                new[] { (0.0, 0.0), (0.1, 0.0), (-0.1, 0.0), (0.0, 0.1), (0.0, -0.1) }.Any(d => r.Room.IsPointInRoom(r.Source.ToHost.Inverse.OfPoint(
                    new XYZ(UnitConversion.MToFt(p.X + d.Item1), UnitConversion.MToFt(p.Y + d.Item2), UnitConversion.MToFt(r.FloorM + 0.3))))));
        }

        /// <summary>Phase shown in a view; null when it has none.</summary>
        public static string PhaseOf(View view)
        {
            ElementId id = view?.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId();
            return id == null ? null : (view.Document.GetElement(id) as Phase)?.Name;
        }

        private class Source
        {
            public Document Doc;
            public Transform ToHost;
            public string LinkUniqueId = "", Name = "";
        }

        private IEnumerable<Source> Sources(RoomListResult report)
        {
            yield return new Source { Doc = _doc, ToHost = Transform.Identity };
            List<RevitLinkInstance> links;
            using (var collector = new FilteredElementCollector(_doc))
                links = collector.OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().ToList();
            foreach (RevitLinkInstance link in links)
            {
                Document doc = link.GetLinkDocument();
                if (doc != null)
                    yield return new Source { Doc = doc, ToHost = link.GetTotalTransform(), LinkUniqueId = link.UniqueId, Name = doc.Title };
                else if (report != null)
                    report.UnloadedLinks++;
            }
        }

        private static ModelRoom Describe(Source source, Room room) => new ModelRoom
        {
            Key = ModelRooms.Key(source.LinkUniqueId, room.UniqueId),
            Number = room.Number ?? "",
            // Room.Name ends with the number
            Name = room.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? "",
            LevelName = room.Level.Name,
            SourceName = source.Name,
            FloorElevationM = ElevationM(source, room.Level.ProjectElevation + room.BaseOffset),
            LevelElevationM = ElevationM(source, room.Level.ProjectElevation),
            AreaM2 = UnitConversion.FtToM(UnitConversion.FtToM(room.Area))
        };

        /// <summary>What bounds the room along a segment. A room in the open model can be bounded by a wall of a link.</summary>
        private static ModelRoomEdge Bounding(Document doc, BoundarySegment segment)
        {
            Element e = doc.GetElement(segment.ElementId);
            if (e is RevitLinkInstance link) e = link.GetLinkDocument()?.GetElement(segment.LinkElementId);

            if (e is Wall wall)
            {
                string type = wall.WallType?.Name ?? "Wall";
                return new ModelRoomEdge
                {
                    ElementName = type,
                    Kind = wall.WallType?.Kind == Autodesk.Revit.DB.WallKind.Curtain ? Domain.WallKind.Glazing : WallTypeEstimator.Estimate(type).Kind
                };
            }
            if (e is CurveElement) return new ModelRoomEdge { ElementName = ModelRooms.SeparationName, Kind = Domain.WallKind.Open };

            int category = e?.Category == null ? 0 : RevitCompat.GetIdValue(e.Category.Id);
            return new ModelRoomEdge
            {
                ElementName = e == null ? "Room boundary" : string.IsNullOrEmpty(e.Name) ? e.Category?.Name ?? "Room boundary" : e.Name,
                IsObstacle = category == (int)BuiltInCategory.OST_Columns || category == (int)BuiltInCategory.OST_StructuralColumns
            };
        }

        private static string PhaseName(Room room) =>
            (room.Document.GetElement(room.get_Parameter(BuiltInParameter.ROOM_PHASE)?.AsElementId() ?? ElementId.InvalidElementId) as Phase)?.Name ?? "";

        private static double ElevationM(Source source, double z) => UnitConversion.FtToM(source.ToHost.OfPoint(new XYZ(0, 0, z)).Z);

        private static Vec2 PlanPoint(Source source, XYZ p)
        {
            XYZ q = source.ToHost.OfPoint(p);
            return new Vec2(UnitConversion.FtToM(q.X), UnitConversion.FtToM(q.Y));
        }
    }
}
