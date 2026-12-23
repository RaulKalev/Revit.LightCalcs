using System;
using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Domain
{
    public enum PreflightSeverity { Ok, Warning, Blocker }

    /// <summary>One line of the Run page checklist.</summary>
    public class PreflightItem
    {
        public PreflightSeverity Severity { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }

        /// <summary>Page that fixes it ("Model", "Luminaires", "Zones", "Grid"; names of <c>LightCalcsPage</c> members), or null when it is fixed where it is shown.</summary>
        public string FixPage { get; set; }

        public bool IsOk => Severity == PreflightSeverity.Ok;
        public bool IsWarning => Severity == PreflightSeverity.Warning;
        public bool IsBlocker => Severity == PreflightSeverity.Blocker;
    }

    /// <summary>What the checklist looks at. Project keys identify a Revit document (its path, else its title).</summary>
    public class PreflightInput
    {
        public List<RoomPolygon> Boundary { get; set; } = new List<RoomPolygon>();
        public int WallLineStyleCount { get; set; }

        /// <summary>All picked luminaires.</summary>
        public List<LuminaireInstance> Luminaires { get; set; } = new List<LuminaireInstance>();

        /// <summary>The linked models with luminaires in the rooms (<see cref="AnalysisArea.LuminaireLinks"/>).</summary>
        public List<LuminaireLink> LuminaireLinks { get; set; } = new List<LuminaireLink>();

        /// <summary>How many of <see cref="Luminaires"/> are of a type that is not ticked.</summary>
        public int LeftOutCount { get; set; }

        /// <summary>The luminaires the run will use (ticked types, after the group filter).</summary>
        public List<LuminaireInstance> IncludedLuminaires { get; set; } = new List<LuminaireInstance>();

        /// <summary>How many of <see cref="IncludedLuminaires"/> hang below their insertion point, and the longest drop in metres.</summary>
        public int PendantCount { get; set; }
        public double LongestDropM { get; set; }

        /// <summary>How many of <see cref="IncludedLuminaires"/> were read before pendants were recognised.</summary>
        public int HeightNotReadCount { get; set; }

        /// <summary>"group A" / "group B" when the group filter is on, else null.</summary>
        public string GroupFilterName { get; set; }

        public string ProjectKey { get; set; }
        public string LayoutProjectKey { get; set; }
        public string LayoutProjectName { get; set; }
        public string LuminairesProjectKey { get; set; }
        public string LuminairesProjectName { get; set; }

        /// <summary>
        /// Luminaire types in the run whose photometric file is missing or cannot be used, each as "type: why".
        /// </summary>
        public List<string> PhotometryProblems { get; set; } = new List<string>();

        /// <summary>Types whose body is long the other way than their light file's luminaire, with the turn that corrects it.</summary>
        public List<(string Type, int TurnDeg)> CrosswiseTypes { get; set; } = new List<(string, int)>();

        /// <summary>Types whose folder holds another light file of the same product, which may be the luminaire's second light part.</summary>
        public List<(string Type, string File)> OtherLightParts { get; set; } = new List<(string, string)>();

        /// <summary>Length of the room outlines taken as walls only because nothing else encloses the rooms (<see cref="ModelRooms.OutlineName"/>), metres.</summary>
        public double AssumedWallM { get; set; }

        /// <summary>The area's escape routes and open areas, and its maintenance factor (null = not entered).</summary>
        public List<CalculationZone> Zones { get; set; } = new List<CalculationZone>();
        public double? MaintenanceFactor { get; set; }

        /// <summary>What the run calculates, with the settings of normal lighting and of the grid.</summary>
        public CalculationMode Mode { get; set; }

        /// <summary>Whether the area keeps its other lighting too, so what this run leaves out is calculated there.</summary>
        public bool HasOtherLighting { get; set; }
        public NormalLighting Normal { get; set; } = new NormalLighting();
        public ExteriorLighting Exterior { get; set; } = new ExteriorLighting();

        /// <summary>Outdoors: closed wall outlines in the area, which are cut out as buildings, and walls without a height.</summary>
        public int BuildingCount { get; set; }
        public int WallsWithoutHeightCount { get; set; }

        /// <summary>Outdoors: luminaires of the run whose light is on or below the ground.</summary>
        public int LightOnGroundCount { get; set; }
        public double GridSpacingM { get; set; }
        public double ReceiverHeightM { get; set; }

        /// <summary>Fields of the Grid page that currently hold a value out of range.</summary>
        public int InvalidFieldCount { get; set; }

        /// <summary>Whether the maintenance factor on the Zones page is not a number or out of range.</summary>
        public bool InvalidMaintenanceFactor { get; set; }

        /// <summary>Whether the calculation engine can run (<c>ICalculationEngine.IsAvailable</c>).</summary>
        public bool EngineAvailable { get; set; } = true;

        /// <summary>Why the engine cannot run (<c>ICalculationEngine.UnavailableReason</c>); shown in the blocker.</summary>
        public string EngineUnavailableReason { get; set; }
    }

    /// <summary>
    /// Checks a run's inputs before it starts, so a wrong setup is reported instead of computed:
    /// no calculation engine, missing boundary, luminaires or photometric files (blockers), and luminaires that do not belong to the boundary –
    /// outside it, on another level, or picked in another project (warnings).
    /// </summary>
    public static class RunPreflight
    {
        /// <summary>A luminaire's level may differ from the room's level or floor by this much before it is reported.</summary>
        public const double LevelToleranceM = 0.5;

        /// <summary>Luminaires this close to the boundary outline count as inside (wall-mounted luminaires sit on it).</summary>
        public const double EdgeToleranceM = 0.5;

        /// <summary>Outdoors, luminaires farther than this from the area are probably not meant for it.</summary>
        public const double OutdoorReachM = 30;

        /// <summary>Outdoors, a light lower than this above the ground is probably a lamp post read at its foot.</summary>
        public const double LowestLightM = 0.2;

        /// <summary>
        /// What the checklist looks at for <paramref name="area"/> in the project with this key. The caller adds what it alone
        /// knows: invalid fields and whether the engine can run.
        /// </summary>
        public static PreflightInput InputFor(AnalysisArea area, string projectKey)
        {
            string letter = JobInputBuilder.GroupLetter(area.GroupFilter);
            var all = area.LuminaireGroups.SelectMany(g => g.Instances).ToList();
            var used = area.LuminaireGroups.Where(JobInputBuilder.IsUsed).ToList();
            bool Included(LuminaireInstance i) => JobInputBuilder.IsIncluded(i, area.GroupFilter);
            var hanging = used.Where(g => g.Mapping?.Mounting != MountingType.WallMounted && g.Mapping?.LightAboveM == null).SelectMany(g => g.Instances).Where(Included).ToList();
            var drops = hanging.Select(i => JobInputBuilder.PendantDropM(i, MountingType.Ceiling)).Where(d => d > 0).ToList();
            var lit = used.Where(g => g.Instances.Any(Included)).ToList();
            bool outdoors = area.Mode == CalculationMode.Exterior;
            List<RoomPolygon> grounds = area.BoundaryRooms.Where(r => r.Vertices.Count >= 3).ToList();
            List<WallSegment2D> walls = outdoors ? area.WallGroups.Where(JobInputBuilder.IsEnclosing).SelectMany(g => g.Segments).ToList() : null;
            return new PreflightInput
            {
                Exterior = area.Exterior,
                BuildingCount = outdoors ? grounds.Sum(b => JobInputBuilder.BuildingsIn(b, walls).Count) : 0,
                WallsWithoutHeightCount = outdoors ? area.WallGroups.Where(g => !JobInputBuilder.IsOpening(g.WallType) && !(g.HeightM > 0)).Sum(g => g.Segments.Count(s => !JobInputBuilder.IsAreaOutline(area, g, s))) : 0,
                LightOnGroundCount = !outdoors || grounds.Count == 0 ? 0 : used.Sum(g => g.Instances.Where(Included)
                    .Count(i => JobInputBuilder.LightPosition(i, g.Mapping).Z < grounds.Min(r => r.FloorElevationM) + LowestLightM)),
                Boundary = area.BoundaryRooms.ToList(),
                WallLineStyleCount = area.WallGroups.Count,
                Luminaires = all,
                LuminaireLinks = area.BoundaryRooms.Any(r => r.IsModelRoom) ? area.LuminaireLinks.ToList() : new List<LuminaireLink>(),
                LeftOutCount = all.Count - used.Sum(g => g.Instances.Count),
                IncludedLuminaires = used.SelectMany(g => g.Instances).Where(Included).ToList(),
                PendantCount = drops.Count,
                LongestDropM = drops.DefaultIfEmpty(0).Max(),
                HeightNotReadCount = hanging.Count(i => i.BodyBelowM == null),
                GroupFilterName = letter == null ? null : "group " + letter,
                ProjectKey = projectKey,
                LayoutProjectKey = area.LayoutProjectKey,
                LayoutProjectName = area.LayoutProjectName,
                LuminairesProjectKey = area.LuminairesProjectKey,
                LuminairesProjectName = area.LuminairesProjectName,
                PhotometryProblems = lit
                    .Select(g => (g.DisplayName, Photometry.PhotometryLibrary.Load(g.Mapping?.PhotometricFilePath ?? "").Problem))
                    .Where(p => p.Problem != null).Select(p => $"{p.DisplayName}: {p.Problem}").ToList(),
                CrosswiseTypes = lit.Select(g => (g.DisplayName, Fit: LightDirection.Of(g.Instances, g.Mapping), g.Mapping))
                    .Where(x => x.Fit != null && !x.Fit.Fits(x.Mapping.PhotometryTurnDeg)).Select(x => (x.DisplayName, x.Fit.TurnDeg)).ToList(),
                OtherLightParts = lit.Select(g => (g.DisplayName, File: Photometry.LightFileParts.NotChosenBeside(g.Mapping?.PhotometricFilePath).FirstOrDefault()))
                    .Where(x => x.File != null).Select(x => (x.DisplayName, Photometry.LightFileParts.Names(x.File))).ToList(),
                AssumedWallM = area.WallGroups.Where(g => g.LineStyleName == ModelRooms.OutlineName && g.UserEdited == false).Sum(g => g.TotalLengthM),
                Zones = area.Zones.ToList(),
                MaintenanceFactor = area.MaintenanceFactor,
                Mode = area.Mode,
                HasOtherLighting = area.Other != null,
                Normal = area.Normal,
                GridSpacingM = area.Settings.GridSpacingM,
                ReceiverHeightM = area.Settings.ReceiverHeightM
            };
        }

        public static List<PreflightItem> Check(PreflightInput input)
        {
            var items = new List<PreflightItem>();
            bool outdoors = input.Mode == CalculationMode.Exterior;
            bool hasBoundary = input.Boundary != null && input.Boundary.Any(r => r.Vertices.Count >= 3);

            // ── Engine ──
            if (!input.EngineAvailable)
                items.Add(Blocker(EngineUnavailableTitle,
                    string.IsNullOrWhiteSpace(input.EngineUnavailableReason)
                        ? "No calculation engine is available." : input.EngineUnavailableReason, null));

            // ── Boundary ──
            if (!hasBoundary)
            {
                items.Add(outdoors
                    ? Blocker("No area boundary", "Select the detail lines that outline the outdoor area, such as the car park.", "Model")
                    : Blocker("No room boundary", "Read the rooms from the model and tick the ones to calculate, or select the detail lines that outline the room.", "Model"));
            }
            else
            {
                double area = input.Boundary.Sum(r => r.Area);
                if (outdoors)
                    items.Add(Ok("Area boundary", input.BuildingCount == 0 ? $"{area:F0} m²"
                        : $"{area:F0} m², {input.BuildingCount} closed wall outline{Plural(input.BuildingCount)} left out as buildings"));
                else if (input.WallLineStyleCount == 0)
                    items.Add(Warning("No walls",
                        $"The boundary ({area:F0} m²) has no walls, so it is treated as one open area." +
                        (input.Mode == CalculationMode.Normal ? " Only the ceiling and the floor reflect light." : ""), "Model"));
                else
                    items.Add(Ok("Room boundary",
                        $"{area:F0} m², {input.WallLineStyleCount} wall line style{Plural(input.WallLineStyleCount)}"));

                if (input.AssumedWallM > 0)
                    items.Add(Warning("Rooms without walls",
                        $"Only room separation lines enclose them, so {input.AssumedWallM:F0} m of outline is taken as solid walls. If it is open or glass, change 'Room outline without walls' in the walls table.", "Model"));

                var floors = input.Boundary.Where(r => r.Vertices.Count >= 3).Select(r => r.LevelElevationM ?? r.FloorElevationM).ToList();
                if (floors.Max() - floors.Min() > ModelRooms.FloorToleranceM)
                    items.Add(Warning("The rooms are on different floors",
                        "Rooms above each other cannot be told apart in the plan. Use a separate area for each floor.", "Model"));

                if (Differs(input.LayoutProjectKey, input.ProjectKey))
                    items.Add(Warning("Boundary is from another project",
                        $"It was selected in {Name(input.LayoutProjectName)}. Select it again in this project.", "Model"));
            }

            // ── Luminaires ──
            int total = input.Luminaires?.Count ?? 0;
            var included = input.IncludedLuminaires ?? new List<LuminaireInstance>();
            if (total == 0)
            {
                var linked = (input.LuminaireLinks ?? new List<LuminaireLink>()).Where(l => !l.IsUsed && l.Count > 0).ToList();
                items.Add(Blocker("No luminaires", linked.Count > 0
                    ? $"The rooms' luminaires are in a linked model: tick {string.Join(" or ", linked.Select(l => $"'{l.Name}' ({l.Count})"))} on the Luminaires page."
                    : "Tick the rooms on the Model page to get their luminaires, or pick luminaires in the model.", "Luminaires"));
            }
            else if (input.LeftOutCount == total)
            {
                items.Add(Blocker("No luminaire type is ticked", "Tick the types to calculate in the luminaire table.", "Luminaires"));
            }
            else if (included.Count == 0)
            {
                items.Add(Blocker($"No luminaires in {input.GroupFilterName ?? "the selected group"}",
                    "Choose All groups on this page, or check the group parameter on the Grid page.", null));
            }
            else
            {
                string detail = input.GroupFilterName != null
                    ? $"{included.Count} of {total} ({input.GroupFilterName})"
                    : $"{included.Count} luminaire{Plural(included.Count)}";
                if (input.LeftOutCount > 0) detail += $", {input.LeftOutCount} left out (type not ticked)";
                items.Add(Ok("Luminaires", detail));
                if (input.PendantCount > 0)
                    items.Add(Ok("Pendants", $"{input.PendantCount} luminaire{Plural(input.PendantCount)}: the light is calculated from the lower edge, " +
                        $"up to {NumberInput.Format(Math.Round(input.LongestDropM, 2))} m below the insertion point"));
                if (input.HeightNotReadCount > 0)
                    items.Add(Warning("The luminaires have to be read again",
                        $"{input.HeightNotReadCount} luminaire{Plural(input.HeightNotReadCount)} came from an earlier version, which did not tell how low a pendant hangs. Press Refresh on the Luminaires page.", "Luminaires"));

                int doubled = RoomLuminaires.Doubled(included).Count;
                if (doubled > 0)
                    items.Add(Warning($"{doubled} linked luminaire{Plural(doubled)} in the place of another",
                        "The same luminaire is probably in both models and gives its light twice. Untick the link or one of the types.", "Luminaires"));

                if (Differs(input.LuminairesProjectKey, input.ProjectKey))
                    items.Add(Warning("Luminaires are from another project",
                        $"They were picked in {Name(input.LuminairesProjectName)}. Pick them again in this project.", "Luminaires"));
            }

            // ── Light distributions ──
            var photometry = input.PhotometryProblems ?? new List<string>();
            if (photometry.Count > 0)
                items.Add(Blocker(
                    photometry.Count == 1 ? "A luminaire type has no light distribution" : $"{photometry.Count} luminaire types have no light distribution",
                    "Choose an IES or LDT file for each type, or untick the types that do not belong to this lighting. " + string.Join(" ", photometry.Take(3)) +
                    (photometry.Count > 3 ? $" And {photometry.Count - 3} more." : ""), "Luminaires"));

            foreach (var (type, turn) in input.CrosswiseTypes)
                items.Add(Warning("The light lies across the luminaire",
                    $"'{type}': the family is long one way and the luminaire of its light file the other. Set its light turn to {turn}° on the Luminaires page.", "Luminaires"));
            foreach (var (type, file) in input.OtherLightParts)
                items.Add(Warning("A luminaire may have a second light part",
                    $"'{type}': the folder also has '{file}' of the same product. If the luminaire has two light parts, add it on the Luminaires page with the + button (the library lists identical files once: choose the same one again), or only part of the light is calculated.", "Luminaires"));

            // ── Do the luminaires belong to the boundary? ──
            if (hasBoundary && included.Count > 0)
            {
                int outside = included.Count(s => !IsInsideOrNear(input.Boundary, s.Position));
                if (outdoors)
                {
                    // A pole beside the area lights it all the same
                    int far = included.Count(s => !IsInsideOrNear(input.Boundary, s.Position, OutdoorReachM));
                    if (far > 0)
                        items.Add(Warning($"{far} luminaire{Plural(far)} far from the area",
                            $"They are more than {OutdoorReachM:0} m from the boundary, so they may belong to another area or project. They are still included.", "Luminaires"));
                    else if (outside > 0)
                        items.Add(Ok("Luminaires beside the area", $"{outside} of {included.Count}: their light counts too"));
                }
                else if (outside == included.Count)
                    items.Add(Warning("No luminaire is inside the boundary",
                        "The boundary and the luminaires do not overlap, so they may come from different areas or projects. Select the boundary again.",
                        "Model"));
                else if (outside > 0)
                    items.Add(Warning($"{outside} of {included.Count} luminaires are outside the boundary",
                        "They are still included, but values are only calculated inside the boundary.", null));

                double floor = input.Boundary[0].FloorElevationM;
                var closed = input.Boundary.Where(r => r.Vertices.Count >= 3).ToList();
                var otherLevel = included
                    .Where(s => !string.IsNullOrEmpty(s.LevelName) && !closed.Any(r => r.IsOfLevel(s.LevelElevationM)))
                    .ToList();
                if (otherLevel.Count > 0 && !outdoors)
                {
                    var top = otherLevel.GroupBy(s => s.LevelName).OrderByDescending(g => g.Count()).First();
                    double delta = top.First().LevelElevationM - floor;
                    items.Add(Warning(
                        $"{otherLevel.Count} luminaire{Plural(otherLevel.Count)} on another level",
                        $"Level '{top.Key}' is {delta:+0.00;-0.00} m from the boundary floor. Calculation points are placed above the " +
                        "boundary floor, so heights would be wrong. Refresh the boundary, or select it in a plan of the luminaires' level.",
                        "Model"));
                }

                // Rooms can have their floors at different heights: the one the luminaire is over counts
                int below = included.Count(s =>
                {
                    var under = closed.Where(r => r.ContainsLuminairePosition(s.Position)).ToList();
                    return (under.Count > 0 ? under : closed).All(r => s.Position.Z < r.FloorElevationM - 0.1);
                });
                if (below > 0 && !outdoors)
                    items.Add(Warning($"{below} luminaire{Plural(below)} below the floor",
                        "They are lower than the boundary floor. Check the boundary's level.", "Model"));
            }

            if (input.Mode == CalculationMode.Normal) CheckNormal(input, items, hasBoundary, included);
            else if (outdoors) CheckExterior(input, items, hasBoundary);
            else CheckZones(input, items, hasBoundary);

            if (input.InvalidFieldCount > 0)
                items.Add(Blocker("Some values are not valid",
                    $"{input.InvalidFieldCount} field{Plural(input.InvalidFieldCount)} on the Grid page " +
                    $"need{(input.InvalidFieldCount == 1 ? "s" : "")} a value in range.", "Grid"));
            if (input.InvalidMaintenanceFactor)
                items.Add(Blocker("The maintenance factor is not valid", "Enter a value from 0.01 to 1, or leave it empty.",
                    input.Mode == CalculationMode.Emergency ? "Zones" : "Grid"));

            return items;
        }

        /// <summary>An outdoor area: settings that give a wrong or no answer to EN 12464-2.</summary>
        static void CheckExterior(PreflightInput input, List<PreflightItem> items, bool hasBoundary)
        {
            ExteriorLighting e = input.Exterior ?? new ExteriorLighting();
            int before = items.Count;
            var grounds = (input.Boundary ?? new List<RoomPolygon>()).Where(r => r.Vertices.Count >= 3).ToList();
            if (input.LightOnGroundCount > 0)
                items.Add(Warning($"{input.LightOnGroundCount} luminaire{Plural(input.LightOnGroundCount)} with the light on the ground",
                    "A lamp post is inserted at its foot. Enter the height of its light on the Luminaires page.", "Luminaires"));
            if (input.WallsWithoutHeightCount > 0)
                items.Add(Warning("Walls without a height",
                    "They keep off the light at any height. Enter the height of the building or fence on the Model page if luminaires are higher.", "Model"));
            CheckSpacing(input, items, grounds, ExteriorLighting.LargestSpacingM);

            if (!e.HasRequirements)
            {
                items.Add(Warning("No required values",
                    "The area is calculated, but not judged. Choose what it is used for, or enter the values from EN 12464-2 or the brief.", "Grid"));
                WithoutFactor(input, items);
            }
            else if (e.NeedsFactor && input.MaintenanceFactor == null && !input.InvalidMaintenanceFactor)
                items.Add(Warning("No maintenance factor",
                    "The required average is a maintained value, so the area is not judged without the factor.", "Grid"));
            CheckTaskAreas(e.TaskAreas, items, grounds, true);
            LeftOutZones(input, items);
            if (items.Count == before)
                items.Add(Ok("Outdoor lighting", FormattableString.Invariant($"Eye height {e.EyeHeightM:0.##} m, ground reflectance {e.GroundReflectance * 100:0.#} %") +
                    (input.MaintenanceFactor is double f ? $", maintenance factor {NumberInput.Format(f)}" : "")));
        }

        /// <summary>Nothing is judged, but the lux values are still read: without a factor they are too high for a used installation.</summary>
        static void WithoutFactor(PreflightInput input, List<PreflightItem> items)
        {
            if (input.MaintenanceFactor == null && !input.InvalidMaintenanceFactor)
                items.Add(Warning("No maintenance factor",
                    "The lux values will be those of a new installation. Enter the factor to get the values that remain as the installation ages.", "Grid"));
        }

        /// <summary>Whether the grid is as fine as the standard asks.</summary>
        static void CheckSpacing(PreflightInput input, List<PreflightItem> items, List<RoomPolygon> rooms, double most)
        {
            if (rooms.Count == 0 || !(input.GridSpacingM > 0)) return;
            double finest = rooms.Min(r => NormalLighting.LargestGridSpacingM(
                r.Vertices.Max(v => v.X) - r.Vertices.Min(v => v.X), r.Vertices.Max(v => v.Y) - r.Vertices.Min(v => v.Y), most));
            double largest = Math.Floor(finest * 100) / 100;
            if (input.GridSpacingM > finest + 1e-9)
                items.Add(Warning(input.Mode == CalculationMode.Exterior ? "The grid is coarser than EN 12464-2 allows" : "The grid is coarser than EN 12464-1 allows",
                    (input.Mode == CalculationMode.Exterior ? $"Use at most {NumberInput.Format(largest)} m between points in an area this size." : $"Use at most {NumberInput.Format(largest)} m between points in a room this size.") +
                    $" The lowest value can be missed with {NumberInput.Format(input.GridSpacingM)} m.", "Grid"));
        }

        /// <summary>Task areas that are not, or only partly, in a room or on the ground of the area.</summary>
        static void CheckTaskAreas(List<TaskArea> areas, List<PreflightItem> items, List<RoomPolygon> rooms, bool outdoors)
        {
            if (rooms.Count == 0 || areas == null || areas.Count == 0) return;
            string Names(IEnumerable<TaskArea> a) => string.Join(", ", a.Select(x => $"'{x.Name}'"));
            var points = areas.Select(a => (Area: a, Set: TaskAreaGeometry.Points(a, areas, rooms, outdoors ? ExteriorLighting.SurroundingM : TaskAreaGeometry.SurroundingM, outdoors ? ExteriorLighting.TaskSpacingM : TaskAreaGeometry.SpacingM))).ToList();
            var none = points.Where(p => p.Set.Task.Count == 0).Select(p => p.Area).ToList();
            var part = points.Where(p => p.Set.Task.Count > 0 && p.Set.OutsideCount > 0).Select(p => p.Area).ToList();
            if (none.Count > 0)
                items.Add(Warning(outdoors ? $"{none.Count} task area{Plural(none.Count)} outside the area" : $"{none.Count} task area{Plural(none.Count)} outside the rooms", $"{Names(none)}: nothing is calculated there. Check the outline.", "Zones"));
            if (part.Count > 0)
                items.Add(Warning(outdoors ? $"{part.Count} task area{Plural(part.Count)} partly outside the area" : $"{part.Count} task area{Plural(part.Count)} partly outside the room",
                    outdoors ? $"{Names(part)}: only the part inside the area is judged." : $"{Names(part)}: only the part inside one room is judged.", "Zones"));
        }

        static void LeftOutZones(PreflightInput input, List<PreflightItem> items)
        {
            int zones = input.Zones?.Count ?? 0;
            if (zones > 0 && !input.HasOtherLighting)
                items.Add(Warning($"{zones} zone{Plural(zones)} left out",
                    input.Mode == CalculationMode.Exterior ? "Escape routes and open areas are calculated only with emergency lighting. Choose Emergency on the Grid page to calculate them; the outdoor results stay."
                        : "Escape routes and open areas are calculated only with emergency lighting. Choose Emergency on the Grid page to calculate them; the normal results stay.", "Grid"));
        }

        /// <summary>Normal lighting: settings that give a wrong or no answer to EN 12464-1.</summary>
        static void CheckNormal(PreflightInput input, List<PreflightItem> items, bool hasBoundary, List<LuminaireInstance> included)
        {
            NormalLighting n = input.Normal ?? new NormalLighting();
            int before = items.Count;
            if (input.ReceiverHeightM < 0.005)
                items.Add(Warning("Calculation points are on the floor",
                    "Normal lighting is usually calculated at the height of the work, such as a desk. Check the calculation height.", "Grid"));

            var rooms = (input.Boundary ?? new List<RoomPolygon>()).Where(r => r.Vertices.Count >= 3).ToList();
            CheckSpacing(input, items, rooms, 10);
            if (hasBoundary && n.CeilingHeightM is double height)
            {
                int above = included.Count(l =>
                {
                    var under = rooms.Where(r => r.ContainsLuminairePosition(l.Position)).ToList();
                    return (under.Count > 0 ? under : rooms).All(r => l.Position.Z > r.FloorElevationM + height + 0.02);
                });
                if (above > 0)
                    items.Add(Warning($"{above} luminaire{Plural(above)} above the ceiling",
                        $"The ceiling height is {NumberInput.Format(height)} m. Check it, or leave it empty to use the height of the ceiling luminaires.", "Grid"));
            }

            if (!n.HasRequirements)
            {
                items.Add(Warning("No required values",
                    "The rooms are calculated, but not judged. Choose what they are used for, or enter the values from EN 12464-1 or the brief.", "Grid"));
                WithoutFactor(input, items);
            }
            else if (n.NeedsFactor && input.MaintenanceFactor == null && !input.InvalidMaintenanceFactor)
                items.Add(Warning("No maintenance factor",
                    "The required average is a maintained value, so the rooms are not judged without the factor.", "Grid"));

            CheckTaskAreas(n.TaskAreas, items, rooms, false);
            LeftOutZones(input, items);
            if (items.Count == before)
                items.Add(Ok("Normal lighting", FormattableString.Invariant(
                    $"Reflectances {n.CeilingReflectance * 100:0.#} / {n.WallReflectance * 100:0.#} / {n.FloorReflectance * 100:0.#} %") +
                    (input.MaintenanceFactor is double f ? $", maintenance factor {NumberInput.Format(f)}" : "")));
        }

        /// <summary>Escape routes and open areas: what keeps one from being judged by EN 1838.</summary>
        static void CheckZones(PreflightInput input, List<PreflightItem> items, bool hasBoundary)
        {
            var zones = input.Zones ?? new List<CalculationZone>();
            if (zones.Count == 0) return;
            int before = items.Count;

            string Names(IEnumerable<CalculationZone> z) => string.Join(", ", z.Select(x => $"'{x.Name}'"));
            var noWidth = zones.Where(z => z.Kind == ZoneKind.EscapeRoute && !(z.WidthM > 0)).ToList();
            if (noWidth.Count > 0)
                items.Add(Warning($"{noWidth.Count} escape route{Plural(noWidth.Count)} without a width",
                    $"Enter the width of {Names(noWidth)}. Without it the route is not judged.", "Zones"));

            var noHeight = zones.Where(z => z.Kind == ZoneKind.Equipment && !(z.HeightM > 0)).ToList();
            if (noHeight.Count > 0)
                items.Add(Warning($"{noHeight.Count} equipment point{Plural(noHeight.Count)} without a height",
                    $"Enter the height of {Names(noHeight)} above the floor. Without it the 5 lx is not checked.", "Zones"));

            var noSurface = zones.Where(z => z.Kind == ZoneKind.HighRiskTaskArea && z.TaskHeightM == null).ToList();
            if (noSurface.Count > 0)
                items.Add(Warning($"{noSurface.Count} high-risk task area{Plural(noSurface.Count)} without a height",
                    $"Enter the height of the working surface of {Names(noSurface)} above the floor. Without it the area is not calculated.", "Zones"));
            var noTask = zones.Where(z => z.Kind == ZoneKind.HighRiskTaskArea && z.TaskLx == null).ToList();
            if (noTask.Count > 0)
                items.Add(Warning($"{noTask.Count} high-risk task area{Plural(noTask.Count)} without the task's lux",
                    $"Enter what the task of {Names(noTask)} needs in normal lighting. The limit of EN 1838 is 10 % of it, at least 15 lx.", "Zones"));

            var sets = zones.Except(noWidth).Except(noHeight).Except(noSurface).Select(z => (Zone: z, Set: ZoneGeometry.Points(z, input.Boundary))).ToList();
            var empty = sets.Where(x => x.Set.Points.Count == 0).Select(x => x.Zone).ToList();
            if (empty.Count > 0)
                items.Add(Warning($"{empty.Count} zone{Plural(empty.Count)} without calculation points",
                    empty.All(z => z.Kind == ZoneKind.HighRiskTaskArea) ? $"{Names(empty)}: the outline encloses nothing. Check it." : $"{Names(empty)}: nothing is left inside the {ZoneGeometry.BorderM:0.0} m border. Check the outline.", "Zones"));
            var outside = sets.Where(x => x.Set.OutsideCount > 0).Select(x => x.Zone).ToList();
            if (hasBoundary && outside.Count > 0)
                items.Add(Warning($"{outside.Count} zone{Plural(outside.Count)} partly outside the boundary",
                    $"{Names(outside)}: walls and luminaires outside the boundary may be missing there.", "Zones"));

            if (input.MaintenanceFactor == null && !input.InvalidMaintenanceFactor)
                items.Add(Warning("No maintenance factor",
                    "The illuminance is calculated, but the zones are not judged by EN 1838 without it.", "Zones"));
            if (items.Count == before && input.MaintenanceFactor != null && !input.InvalidMaintenanceFactor)
                items.Add(Ok("Zones",
                    $"{zones.Count} zone{Plural(zones.Count)}, maintenance factor {NumberInput.Format(input.MaintenanceFactor.Value)}"));
        }

        /// <summary>Title of the blocker shown when the calculation engine is not available.</summary>
        public const string EngineUnavailableTitle = "Calculation not available";

        public static bool CanRun(IEnumerable<PreflightItem> items) => !items.Any(i => i.IsBlocker);

        /// <summary>Why Run is disabled (the first blocker), or null when it can run.</summary>
        public static string BlockReason(IEnumerable<PreflightItem> items)
        {
            PreflightItem b = items.FirstOrDefault(i => i.IsBlocker);
            return b == null ? null : $"{b.Title}. {b.Detail}";
        }

        /// <summary>True when the point lies inside a boundary polygon or within <paramref name="nearM"/> of its outline.</summary>
        public static bool IsInsideOrNear(IEnumerable<RoomPolygon> boundary, Vec3 position, double nearM = EdgeToleranceM)
        {
            var p = new Vec2(position.X, position.Y);
            foreach (RoomPolygon room in boundary)
            {
                if (room.Vertices.Count < 3) continue;
                if (room.ContainsPoint(p) || DistanceToOutline(room.Vertices, p) <= nearM) return true;
            }
            return false;
        }

        internal static double DistanceToOutline(List<Vec2> vertices, Vec2 p)
        {
            double best = double.MaxValue;
            for (int i = 0; i < vertices.Count; i++)
            {
                Vec2 a = vertices[i];
                Vec2 b = vertices[(i + 1) % vertices.Count];
                double abx = b.X - a.X, aby = b.Y - a.Y;
                double len2 = abx * abx + aby * aby;
                double t = len2 < 1e-12 ? 0 : Math.Max(0, Math.Min(1, ((p.X - a.X) * abx + (p.Y - a.Y) * aby) / len2));
                double dx = a.X + t * abx - p.X, dy = a.Y + t * aby - p.Y;
                best = Math.Min(best, Math.Sqrt(dx * dx + dy * dy));
            }
            return best;
        }

        // Unknown origin (settings from before projects were recorded) is not reported.
        static bool Differs(string stored, string current)
            => !string.IsNullOrEmpty(stored) && !string.IsNullOrEmpty(current)
               && !string.Equals(stored, current, StringComparison.OrdinalIgnoreCase);

        static string Name(string projectName) => string.IsNullOrEmpty(projectName) ? "another project" : $"'{projectName}'";
        static string Plural(int n) => n == 1 ? "" : "s";

        static PreflightItem Ok(string title, string detail)
            => new PreflightItem { Severity = PreflightSeverity.Ok, Title = title, Detail = detail };
        static PreflightItem Warning(string title, string detail, string fixPage)
            => new PreflightItem { Severity = PreflightSeverity.Warning, Title = title, Detail = detail, FixPage = fixPage };
        static PreflightItem Blocker(string title, string detail, string fixPage)
            => new PreflightItem { Severity = PreflightSeverity.Blocker, Title = title, Detail = detail, FixPage = fixPage };
    }
}
