using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.IO;

namespace LightCalcs.Domain
{
    /// <summary>
    /// Revit-free steps used to turn picked luminaires, detail-line walls and the
    /// boundary polygon into an <see cref="CalculationJobInput"/>. Shared by
    /// <c>MainViewModel</c> and the headless harness so both build identical jobs.
    /// </summary>
    public static class JobInputBuilder
    {
        /// <summary>
        /// Detail-line walls are extended by this much at each end to bridge small
        /// gaps at corners and T-junctions where endpoints don't connect perfectly.
        /// </summary>
        public const double WallEndExtensionM = 0.10;

        /// <summary>
        /// Facing direction sent to the calculation engine. Wall-mounted elements aim
        /// horizontally along their per-instance drag line; ceiling elements always aim straight down. With a tilt
        /// (<see cref="LuminaireTypeMapping.TiltDeg"/>) both aim that far up from straight down, towards their front.
        /// </summary>
        public static Vec3 ResolveFacing(MountingType mounting, Vec3 instanceFacing, double? tiltDeg = null, double? frontDeg = null)
        {
            if (tiltDeg is double tilt)
            {
                double front = (IsAimAdjustable(mounting) ? LuminaireAim.HorizontalAngleDeg(instanceFacing) : frontDeg ?? LuminaireAim.HorizontalAngleDeg(instanceFacing)) ?? 0;
                double a = front * Math.PI / 180, up = tilt * Math.PI / 180;
                return new Vec3(Math.Cos(a) * Math.Sin(up), Math.Sin(a) * Math.Sin(up), -Math.Cos(up));
            }
            if (IsAimAdjustable(mounting))
            {
                double hx = instanceFacing.X;
                double hy = instanceFacing.Y;
                double hLen = Math.Sqrt(hx * hx + hy * hy);
                if (hLen < 1e-6) { hx = 1.0; hy = 0.0; hLen = 1.0; }
                return new Vec3(hx / hLen, hy / hLen, 0);
            }

            return new Vec3(0, 0, -1);
        }

        /// <summary>
        /// A luminaire that reaches further than this below its insertion point hangs from it (metres). One in or on the
        /// ceiling reaches less, and its light stays at the insertion point.
        /// </summary>
        public const double PendantFromM = 0.2;

        /// <summary>How far the light is below the insertion point: down to the lower edge of a pendant, else 0. On a wall the insertion point counts.</summary>
        public static double PendantDropM(LuminaireInstance instance, MountingType mounting) =>
            mounting != MountingType.WallMounted && instance.BodyBelowM is double below && below > PendantFromM ? below : 0;

        /// <summary>The same with the type's settings: the light of a type with a height above its insertion point does not hang.</summary>
        public static double PendantDropM(LuminaireInstance instance, LuminaireTypeMapping mapping) =>
            mapping?.LightAboveM != null ? 0 : PendantDropM(instance, mapping?.Mounting ?? MountingType.Ceiling);

        /// <summary>Where the light of a luminaire comes from.</summary>
        public static Vec3 LightPosition(LuminaireInstance instance, LuminaireTypeMapping mapping)
        {
            if (mapping?.LightAboveM is double above) return instance.Position + Vec3.UnitZ * above;
            double drop = PendantDropM(instance, mapping);
            return drop > 0 ? instance.Position - Vec3.UnitZ * drop : instance.Position;
        }

        /// <summary>
        /// A picked luminaire as the calculation engine sees it: position, facing (see <see cref="ResolveFacing"/>),
        /// horizontal rotation, level, group and its type's mapping (mounting, photometry reference). Shared by
        /// <see cref="FromArea"/> and the harness.
        /// </summary>
        public static ComputeSource BuildSource(LuminaireInstance instance, LuminaireTypeMapping mapping, string typeName)
        {
            mapping = mapping ?? new LuminaireTypeMapping();
            // A family that faces straight down has no front in plan: its right-hand side is a quarter turn before it
            double? front = LuminaireAim.HorizontalAngleDeg(instance.FacingDirection)
                            ?? (instance.ModelHandDeg is double hand ? LuminaireAim.Normalize(hand + 90) : (double?)null);
            return new ComputeSource
            {
                Position = LightPosition(instance, mapping),
                FacingDirection = ResolveFacing(mapping.Mounting, instance.FacingDirection, mapping.TiltDeg, front),
                RotationDeg = front,
                LuminousFaces = LuminousFaces.Of(instance, mapping),
                Mapping = mapping,
                ElementId = instance.ElementId,
                LinkId = instance.LinkId,
                TypeName = typeName ?? "",
                LevelName = instance.LevelName ?? "",
                LevelElevationM = instance.LevelElevationM,
                Group = instance.Group ?? ""
            };
        }

        /// <summary>
        /// The job that calculates <paramref name="area"/>: its ticked luminaires (after the group filter), rooms, points,
        /// walls, mode and zones. The only way the plugin makes a job, with or without its window. No points in it means
        /// there is nothing to calculate (no boundary, or a grid that fits no point). The area's rooms get their ceiling
        /// height and enclosure here; a null project key or name becomes empty.
        /// </summary>
        public static CalculationJobInput FromArea(AnalysisArea area, string jobId, string projectKey, string projectName, CalculationQuality quality)
        {
            var sources = new List<ComputeSource>();
            foreach (LuminaireTypeGroup g in area.LuminaireGroups.Where(IsUsed))
                foreach (LuminaireInstance inst in g.Instances.Where(i => IsIncluded(i, area.GroupFilter)))
                {
                    // Wall-mounted: horizontal direction from per-instance drag line. Ceiling: straight down.
                    sources.Add(BuildSource(inst, g.Mapping, g.DisplayName));
                    FileLogger.Log($"Source: Id={inst.Key}, Pos={inst.Position}, Level='{inst.LevelName}', " +
                        $"LevelElev={inst.LevelElevationM:F3}m, HeightAboveLevel={inst.ElevationFromLevelM:F3}m, LightZ={sources[sources.Count - 1].Position.Z:F3}m");
                }

            // Openings ("Open (No Wall)") and low screens don't enclose a room.
            List<WallSegment2D> enclosing = area.WallGroups.Where(IsEnclosing).SelectMany(g => g.Segments).ToList();

            // Split the boundary into the rooms its walls form (plus the open remainder); the points cover the boundary.
            // Outdoors the walls are those of buildings, which are cut out of the area.
            bool outdoors = area.Mode == CalculationMode.Exterior;
            var built = outdoors ? BuildRoomsAndReceivers(WithoutBuildings(area.BoundaryRooms, enclosing), null, area.Settings)
                : BuildRoomsAndReceivers(area.BoundaryRooms, enclosing, area.Settings);
            RoomDetector.ComputeEnclosureRatios(built.Rooms, enclosing);
            // Ceiling height per room from the tallest ceiling-mounted element in it
            if (!outdoors) ApplyCeilingHeights(built.Rooms, area.LuminaireGroups
                .Where(g => IsUsed(g) && g.Mapping?.Mounting != MountingType.WallMounted).SelectMany(g => g.Instances));
            if (outdoors) NameOutdoorArea(built.Rooms, area.Name);
            foreach (RoomPolygon room in built.Rooms)
                FileLogger.Log($"'{room.Name}': {built.Receivers.Count(r => built.Rooms.IndexOf(room) == r.RoomIndex)} grid pts, " +
                    $"area={room.EffectiveAreaM2:F1}m², ceiling={room.CeilingHeightM:F2}m, enclosure={room.EnclosureRatio:F2}");

            var walls = new List<ComputeWall>();
            foreach (WallLineGroup g in area.WallGroups)
            {
                FileLogger.Log($"  WallGroup '{g.LineStyleName}': {g.SegmentCount} segs, type='{g.WallType?.DisplayName}', kind={g.WallType?.Kind}");
                foreach (WallSegment2D seg in g.Segments)
                {
                    if (IsAreaOutline(area, g, seg)) continue;
                    ComputeWall w = ToComputeWall(seg, g.WallType, g.HeightM);
                    w.IsObstacle = g.IsObstacle;
                    walls.Add(w);
                }
            }
            FileLogger.Log($"Job {jobId}: {built.Rooms.Count} room(s), {sources.Count} luminaires, {built.Receivers.Count} calculation points, {walls.Count} wall segments");
            if (sources.Count > 0 && built.Receivers.Count > 0)
                FileLogger.Log($"Elevation summary: Source Z=[{sources.Min(s => s.Position.Z):F3}..{sources.Max(s => s.Position.Z):F3}]m, " +
                    $"Grid point Z=[{built.Receivers.Min(r => r.Position.Z):F3}..{built.Receivers.Max(r => r.Position.Z):F3}]m");

            var input = new CalculationJobInput
            {
                JobId = jobId,
                ProjectKey = projectKey ?? "",
                ProjectName = projectName ?? "",
                AreaId = area.Id ?? "",
                AreaName = area.Name ?? "",
                Settings = area.Settings.Clone(),
                GroupFilter = area.GroupFilter,
                Sources = sources,
                Receivers = built.Receivers,
                Rooms = built.Rooms,
                Walls = walls,
                Quality = quality
            };
            ApplyAreaState(input, area);
            return input;
        }

        /// <summary>Whether luminaires of this type take part in the calculation.</summary>
        public static bool IsUsed(LuminaireTypeGroup group) => group.Mapping?.IsLeftOut != true;

        /// <summary>"A" / "B" when only that group is calculated, else null.</summary>
        public static string GroupLetter(GroupFilterType filter) =>
            filter == GroupFilterType.GroupA ? "A" : filter == GroupFilterType.GroupB ? "B" : null;

        /// <summary>Whether the group filter lets the luminaire through.</summary>
        public static bool IsIncluded(LuminaireInstance luminaire, GroupFilterType filter) =>
            GroupLetter(filter) == null || IsInGroup(luminaire.Group, GroupLetter(filter));

        /// <summary>
        /// Copies the area's calculation mode, maintenance factor and zones into the job (deep copies: the job never
        /// shares lists with the area) and places the zones' points on the job's rooms, so set the rooms first. A null
        /// area leaves the defaults (emergency, no factor, no zones). Called wherever a job input is built (<see cref="FromArea"/>).
        /// </summary>
        public static void ApplyAreaState(CalculationJobInput input, AnalysisArea area)
        {
            if (input == null) return;
            input.Mode = area?.Mode ?? CalculationMode.Emergency;
            input.MaintenanceFactor = area?.MaintenanceFactor;
            input.Zones = (area?.Zones ?? new List<CalculationZone>()).Where(z => z != null).Select(z => z.Clone()).ToList();
            input.Normal = null;
            input.Exterior = null;
            if (input.Mode == CalculationMode.Exterior)
            {
                input.ZonePoints = new List<ZonePointSet>();
                input.Exterior = (area.Exterior ?? new ExteriorLighting()).Clone();
                return;
            }
            if (input.Mode == CalculationMode.Normal)
            {
                // Zones are for EN 1838, which counts direct light only: no points, so no values and no verdict
                input.ZonePoints = new List<ZonePointSet>();
                input.Normal = (area.Normal ?? new NormalLighting()).Clone();
                // As entered; a room without a ceiling luminaire is as high as the highest other room
                input.Rooms = (input.Rooms ?? new List<RoomPolygon>()).Select(r => r.Clone()).ToList();
                double highest = input.Rooms.Select(r => r.CeilingHeightM).DefaultIfEmpty(0).Max();
                foreach (RoomPolygon r in input.Rooms)
                    r.CeilingHeightM = input.Normal.CeilingHeightM ?? (r.CeilingHeightM > 0.5 ? r.CeilingHeightM : highest);
                return;
            }
            input.ZonePoints = input.Zones.Select(z => ZoneGeometry.Points(z, input.Rooms)).Where(s => s.Points.Count > 0).ToList();
        }

        /// <summary>
        /// Whether the user's horizontal aim (drag in the viewer, stored in Revit) affects
        /// the calculation. Only wall-mounted elements aim horizontally; ceiling elements always
        /// point straight down, so rotating them has no effect.
        /// </summary>
        public static bool IsAimAdjustable(MountingType mounting) =>
            mounting == MountingType.WallMounted;

        /// <summary>
        /// True for the "Open (No Wall)" type: it neither blocks nor encloses.
        /// </summary>
        public static bool IsOpening(WallTypeInfo wallType) =>
            wallType != null && wallType.IsOpening;

        /// <summary>
        /// Convert a detail-line wall segment into a compute wall of its assigned wall type's kind (null = no type:
        /// a solid wall).
        /// </summary>
        public static ComputeWall ToComputeWall(WallSegment2D seg, WallTypeInfo wallType, double heightM = 0)
        {
            ComputeWall w = ToComputeWall(seg);
            w.Kind = wallType?.Kind ?? WallKind.Solid;
            w.HeightM = Math.Max(0, heightM);
            return w;
        }

        /// <summary>
        /// The walls with every stretch covered twice on the same line removed from the later wall: collinear pieces
        /// (a wall traced in several lines, an arc's segments) overlap at their joints because each end is extended
        /// by <see cref="WallEndExtensionM"/>, and duplicated lines overlap entirely. A ray through such a stretch
        /// would cross the wall twice. Returns new wall objects; the input is not changed.
        /// </summary>
        public static List<ComputeWall> RemoveCollinearOverlaps(List<ComputeWall> walls)
        {
            const double lineTol = 0.01;
            double cosTol = Math.Cos(0.5 * Math.PI / 180);
            var result = new List<ComputeWall>();
            foreach (ComputeWall w in walls)
            {
                // Pieces of w still uncovered, as intervals along w
                Vec2 d = w.End - w.Start;
                double len = d.Length;
                if (len < 1e-9) { result.Add(w); continue; }
                Vec2 u = d * (1.0 / len);
                var free = new List<(double Lo, double Hi)> { (0, len) };
                foreach (ComputeWall a in result)
                {
                    Vec2 ad = a.End - a.Start;
                    double alen = ad.Length;
                    if (alen < 1e-9 || Math.Abs(Vec2.Dot(ad * (1.0 / alen), u)) < cosTol) continue;
                    if (Math.Abs(Vec2.Cross(u, a.Start - w.Start)) > lineTol || Math.Abs(Vec2.Cross(u, a.End - w.Start)) > lineTol) continue;
                    double a0 = Vec2.Dot(a.Start - w.Start, u), a1 = Vec2.Dot(a.End - w.Start, u);
                    double lo = Math.Min(a0, a1), hi = Math.Max(a0, a1);
                    var next = new List<(double, double)>();
                    foreach (var (fl, fh) in free)
                    {
                        if (hi <= fl || lo >= fh) { next.Add((fl, fh)); continue; }
                        if (lo > fl) next.Add((fl, lo));
                        if (hi < fh) next.Add((hi, fh));
                    }
                    free = next;
                }
                if (free.Count == 1 && free[0].Lo == 0 && free[0].Hi == len) { result.Add(w); continue; }
                foreach (var (fl, fh) in free)
                {
                    if (fh - fl < 0.01) continue;
                    result.Add(new ComputeWall
                    {
                        Start = w.Start + u * fl, End = w.Start + u * fh,
                        Kind = w.Kind, HalfThicknessM = w.HalfThicknessM, HeightM = w.HeightM,
                        BaseElevationM = w.BaseElevationM, IsObstacle = w.IsObstacle
                    });
                }
            }
            return result;
        }

        /// <summary>Partial walls at least this tall count as enclosing the room.</summary>
        public const double EnclosingHeightM = 2.4;

        /// <summary>
        /// Whether a wall line group closes off the room (room detection and the enclosure ratio):
        /// not an opening, and full height or at least <see cref="EnclosingHeightM"/>.
        /// </summary>
        public static bool IsEnclosing(WallTypeInfo wallType, double heightM) =>
            !IsOpening(wallType) && (heightM <= 0 || heightM >= EnclosingHeightM);

        /// <summary>
        /// Whether a wall group closes off rooms (<see cref="IsEnclosing(WallTypeInfo, double)"/>). Columns do: a
        /// partition that stops at a column is closed by it. A column's own outline is too small to be a room
        /// (<see cref="BuildRoomsAndReceivers"/> drops rooms under 1 m²).
        /// </summary>
        public static bool IsEnclosing(WallLineGroup group) => IsEnclosing(group.WallType, group.HeightM);

        /// <summary>
        /// Convert a detail-line wall segment into a solid compute wall,
        /// extending both ends by <see cref="WallEndExtensionM"/>.
        /// </summary>
        public static ComputeWall ToComputeWall(WallSegment2D seg)
        {
            Vec2 dir = (seg.End - seg.Start);
            double len = dir.Length;
            Vec2 norm = len > 1e-6 ? dir * (1.0 / len) : Vec2.Zero;
            Vec2 extStart = seg.Start - norm * WallEndExtensionM;
            Vec2 extEnd   = seg.End   + norm * WallEndExtensionM;

            return new ComputeWall
            {
                Start = extStart,
                End = extEnd,
                HalfThicknessM = Math.Max(seg.ThicknessM * 0.5, 0.05),
                BaseElevationM = seg.BaseElevationM
            };
        }

        /// <summary>
        /// Derive ceiling height per room from the tallest ceiling-mounted element in it.
        /// Pass only ceiling elements: a wall-mounted one at 2.2 m says nothing about the
        /// ceiling. Rooms with none keep the default.
        /// </summary>
        public static void ApplyCeilingHeights(
            IEnumerable<RoomPolygon> rooms, IEnumerable<LuminaireInstance> ceilingLuminaires)
        {
            var luminaireList = ceilingLuminaires.ToList();
            foreach (RoomPolygon room in rooms)
            {
                double maxElevation = 0;
                foreach (LuminaireInstance inst in luminaireList)
                {
                    if (!room.ContainsLuminairePosition(inst.Position)) continue;
                    // Only luminaires on this room's level: one on the floor above stands over it in plan too
                    if (!string.IsNullOrEmpty(inst.LevelName) && !room.IsOfLevel(inst.LevelElevationM))
                        continue;
                    double h = inst.Position.Z - room.FloorElevationM;
                    if (h > maxElevation) maxElevation = h;
                }
                if (maxElevation > 0.5)
                    room.CeilingHeightM = maxElevation;
            }
        }

        /// <summary>
        /// Split each analysis boundary into the rooms its enclosing walls form, plus an
        /// "Open area" for whatever the rooms don't cover, and generate receivers over the whole
        /// boundary with each receiver assigned to the room it stands in. Rooms come before
        /// the open area so point-in-room lookups find the enclosed room first. A boundary that
        /// is one room (or has none) stays as it is, and so does a Revit room. The points of several Revit rooms lie on
        /// one common grid, as the viewer and the heatmap in Revit need.
        /// </summary>
        public static (List<RoomPolygon> Rooms, List<ReceiverPoint> Receivers) BuildRoomsAndReceivers(
            IList<RoomPolygon> boundaries, List<WallSegment2D> enclosingSegments, AnalysisSettings settings)
        {
            var rooms = new List<RoomPolygon>();
            var receivers = new List<ReceiverPoint>();
            int nextIndex = 0;

            var modelRooms = boundaries.Where(b => b.IsModelRoom && b.Vertices.Count >= 3).ToList();
            Vec2? gridOrigin = modelRooms.Count < 2 ? (Vec2?)null : new Vec2(
                modelRooms.Min(b => b.BoundsMin.X) + settings.BoundaryOffsetM, modelRooms.Min(b => b.BoundsMin.Y) + settings.BoundaryOffsetM);

            foreach (RoomPolygon boundary in boundaries)
            {
                var detected = (!boundary.IsModelRoom && enclosingSegments != null && enclosingSegments.Count >= 3
                        ? RoomDetector.DetectRooms(enclosingSegments, boundary.FloorElevationM)
                        : new List<RoomPolygon>())
                    .Where(r => r.Area >= 1.0 && boundary.ContainsPoint(VertexCentroid(r)))
                    .ToList();

                var group = new List<RoomPolygon>();
                bool single = detected.Count == 0 || (detected.Count == 1 && detected[0].Area > 0.9 * boundary.Area);
                if (single)
                {
                    group.Add(boundary);
                }
                else
                {
                    for (int i = 0; i < detected.Count; i++)
                        detected[i].Name = $"{boundary.Name} – Room {i + 1}";
                    group.AddRange(detected);
                    double remainder = boundary.Area - detected.Sum(r => r.Area);
                    if (remainder > 1.0)
                    {
                        // The boundary with the rooms cut out: its points, perimeter and ceiling luminaires are the
                        // open area's own, not the rooms'
                        group.Add(new RoomPolygon
                        {
                            Vertices = boundary.Vertices.ToList(),
                            Holes = detected.Select(r => r.Vertices.ToList()).ToList(),
                            FloorElevationM = boundary.FloorElevationM,
                            Name = $"{boundary.Name} – Open area",
                            AreaOverrideM2 = remainder
                        });
                    }
                }

                int first = rooms.Count;
                rooms.AddRange(group);

                List<ReceiverPoint> pts = ReceiverGrid.GenerateForPolygon(boundary, settings, nextIndex, first, boundary.IsModelRoom ? gridOrigin : null);
                nextIndex += pts.Count;
                foreach (ReceiverPoint pt in pts)
                    pt.RoomIndex = first + RoomOf(new Vec2(pt.Position.X, pt.Position.Y), group);
                receivers.AddRange(pts);
            }

            return (rooms, receivers);
        }

        /// <summary>
        /// The closed wall outlines inside an outdoor area: the rooms of the buildings that stand in it. Empty when they
        /// leave nothing of the area, because then the walls are its own (a yard with a fence).
        /// </summary>
        public static List<RoomPolygon> BuildingsIn(RoomPolygon boundary, List<WallSegment2D> enclosingSegments)
        {
            if (boundary.IsModelRoom || enclosingSegments == null || enclosingSegments.Count < 3) return new List<RoomPolygon>();
            List<RoomPolygon> inside = RoomDetector.DetectRooms(enclosingSegments, boundary.FloorElevationM)
                .Where(r => r.Area >= 1.0 && r.Area <= 0.9 * boundary.Area && boundary.ContainsPoint(VertexCentroid(r))).ToList();
            return inside.Sum(r => r.Area) > boundary.Area - 1.0 ? new List<RoomPolygon>() : inside;
        }

        /// <summary>
        /// Whether a line only says where an outdoor area ends: it was selected as the area's outline and has no height, so there
        /// is no wall or fence, and the luminaires outside it light the area. Walls read from the model are always walls.
        /// </summary>
        public static bool IsAreaOutline(AnalysisArea area, WallLineGroup group, WallSegment2D segment)
        {
            if (area.Mode != CalculationMode.Exterior || area.WallsDetected || group.HeightM > 0) return false;
            Vec2 middle = (segment.Start + segment.End) * 0.5;
            return area.BoundaryRooms.Any(b => !b.IsModelRoom && b.Vertices.Count >= 3 && Enumerable.Range(0, b.Vertices.Count).Any(i =>
                new[] { segment.Start, middle, segment.End }.All(p => PointSegmentDistance(p, b.Vertices[i], b.Vertices[(i + 1) % b.Vertices.Count]) < OutlineToleranceM)));
        }

        private const double OutlineToleranceM = 0.05;

        /// <summary>An outdoor area has no rooms to name: the part that is calculated is called as the area is now.</summary>
        public static void NameOutdoorArea(IList<RoomPolygon> parts, string areaName)
        {
            for (int i = 0; parts != null && i < parts.Count; i++)
                if (!parts[i].IsModelRoom) parts[i].Name = parts.Count == 1 ? areaName ?? "" : areaName + " " + (i + 1);
        }

        /// <summary>The outdoor areas with the buildings that stand in them cut out.</summary>
        private static List<RoomPolygon> WithoutBuildings(IList<RoomPolygon> boundaries, List<WallSegment2D> enclosingSegments) =>
            boundaries.Select(b =>
            {
                List<RoomPolygon> buildings = BuildingsIn(b, enclosingSegments);
                if (buildings.Count == 0) return b;
                RoomPolygon c = b.Clone();
                c.Holes.AddRange(buildings.Select(r => r.Vertices.ToList()));
                return c;
            }).ToList();

        /// <summary>Index in <paramref name="group"/> of the room containing p, else the nearest one.</summary>
        private static int RoomOf(Vec2 p, List<RoomPolygon> group)
        {
            for (int i = 0; i < group.Count; i++)
                if (group[i].ContainsPoint(p)) return i;

            int best = 0; double bestD = double.MaxValue;
            for (int i = 0; i < group.Count; i++)
            {
                var v = group[i].Vertices;
                for (int j = 0; j < v.Count; j++)
                {
                    double d = PointSegmentDistance(p, v[j], v[(j + 1) % v.Count]);
                    if (d < bestD) { bestD = d; best = i; }
                }
            }
            return best;
        }

        private static Vec2 VertexCentroid(RoomPolygon r) =>
            new Vec2(r.Vertices.Average(v => v.X), r.Vertices.Average(v => v.Y));

        private static double PointSegmentDistance(Vec2 p, Vec2 a, Vec2 b)
        {
            Vec2 ab = b - a;
            double len2 = ab.LengthSquared;
            double t = len2 > 1e-18 ? Math.Max(0, Math.Min(1, Vec2.Dot(p - a, ab) / len2)) : 0;
            return Vec2.Distance(p, a + ab * t);
        }

        /// <summary>
        /// Whether a group parameter value means group <paramref name="group"/> ("A" or "B"): "A", "a", " A ",
        /// "A-line", "A line", "Line A", "Group A" all mean A; "AB" or "Bar" mean neither.
        /// </summary>
        public static bool IsInGroup(string groupValue, string group)
        {
            if (string.IsNullOrWhiteSpace(groupValue) || string.IsNullOrEmpty(group)) return false;
            string v = groupValue.Trim();
            if (v.StartsWith("line", StringComparison.OrdinalIgnoreCase)) v = v.Substring(4).Trim(' ', '-', '_', ':');
            else if (v.StartsWith("group", StringComparison.OrdinalIgnoreCase)) v = v.Substring(5).Trim(' ', '-', '_', ':');
            if (v.Length == 0 || !string.Equals(v.Substring(0, 1), group, StringComparison.OrdinalIgnoreCase)) return false;
            return v.Length == 1 || !char.IsLetterOrDigit(v[1]);
        }

        /// <summary>
        /// The analysis boundary for a set of wall lines: their own outline when they close around all of
        /// themselves (so the notch of an L-shaped building stays outside), else the convex hull of their ends
        /// (open layouts, a few lines marking an area).
        /// </summary>
        public static List<Vec2> BoundaryFromWalls(List<WallSegment2D> walls)
        {
            List<Vec2> outline = RoomDetector.OuterOutline(walls);
            if (outline != null) return outline;
            var pts = new List<Vec2>();
            foreach (WallSegment2D w in walls) { pts.Add(w.Start); pts.Add(w.End); }
            return ConvexHull(pts);
        }

        /// <summary>
        /// True when a wall from <paramref name="baseM"/> to <paramref name="topM"/> passes through
        /// <paramref name="elevationM"/> (a plan's cut plane): the walls of that floor, not the ones above or below.
        /// </summary>
        public static bool StandsAt(double baseM, double topM, double elevationM) =>
            baseM <= elevationM + 1e-3 && topM >= elevationM - 1e-3;

        /// <summary>
        /// The analysis boundary traced by detected walls, at <paramref name="floorElevationM"/>; null when there
        /// are no walls. Openings ("Open (No Wall)") don't count.
        /// </summary>
        public static RoomPolygon BoundaryFromWallGroups(IEnumerable<WallLineGroup> groups, double floorElevationM)
        {
            var segs = groups.Where(g => !IsOpening(g.WallType) && !g.IsObstacle).SelectMany(g => g.Segments).ToList();
            if (segs.Count == 0) return null;
            List<Vec2> outline = BoundaryFromWalls(segs);
            if (outline.Count < 3) return null;
            return new RoomPolygon { Vertices = outline, FloorElevationM = floorElevationM, Name = "Boundary" };
        }

        /// <summary>
        /// Convex hull (Andrew's monotone chain) of the given points, CCW order.
        /// Used to build the analysis boundary from picked detail-line endpoints.
        /// </summary>
        public static List<Vec2> ConvexHull(List<Vec2> points)
        {
            if (points.Count < 3)
                return new List<Vec2>(points);

            // Sort by X, then Y
            var sorted = points.OrderBy(p => p.X).ThenBy(p => p.Y).ToList();

            // Remove duplicates
            var unique = new List<Vec2> { sorted[0] };
            for (int i = 1; i < sorted.Count; i++)
            {
                if (Vec2.Distance(sorted[i], sorted[i - 1]) > 1e-6)
                    unique.Add(sorted[i]);
            }
            if (unique.Count < 3)
                return unique;

            int n = unique.Count;
            var hull = new Vec2[2 * n];
            int k = 0;

            // Lower hull
            for (int i = 0; i < n; i++)
            {
                while (k >= 2 && Vec2.Cross(hull[k - 1] - hull[k - 2], unique[i] - hull[k - 2]) <= 0)
                    k--;
                hull[k++] = unique[i];
            }

            // Upper hull
            int lower = k + 1;
            for (int i = n - 2; i >= 0; i--)
            {
                while (k >= lower && Vec2.Cross(hull[k - 1] - hull[k - 2], unique[i] - hull[k - 2]) <= 0)
                    k--;
                hull[k++] = unique[i];
            }

            var result = new List<Vec2>(k - 1);
            for (int i = 0; i < k - 1; i++)
                result.Add(hull[i]);
            return result;
        }
    }
}
