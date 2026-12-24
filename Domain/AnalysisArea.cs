using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using LightCalcs.Report;

namespace LightCalcs.Domain
{
    /// <summary>
    /// One area of a project (a room, a floor, a zone): its own boundary, walls, luminaires, room settings and the last
    /// calculation. Areas are what the report lists, like rooms in a lighting calculation.
    /// </summary>
    public class AnalysisArea
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "Area 1";
        public string Notes { get; set; } = "";

        public LinkSelection LinkSelection { get; set; } = new LinkSelection();

        /// <summary>The Grid page values (calculation grid, height, boundary offset, display threshold, ...).</summary>
        public AnalysisSettings Settings { get; set; } = new AnalysisSettings();

        public List<WallLineGroup> WallGroups { get; set; } = new List<WallLineGroup>();
        public List<RoomPolygon> BoundaryRooms { get; set; } = new List<RoomPolygon>();
        public List<int> BoundaryLineIds { get; set; } = new List<int>();
        public bool WallsDetected { get; set; }

        public List<LuminaireTypeGroup> LuminaireGroups { get; set; } = new List<LuminaireTypeGroup>();

        /// <summary>
        /// The linked models with luminaires in the area's rooms. Those of the used ones are in <see cref="LuminaireGroups"/>,
        /// which alone decide the results. Both lightings share it.
        /// </summary>
        public List<LuminaireLink> LuminaireLinks { get; set; } = new List<LuminaireLink>();

        /// <summary>
        /// What the area is calculated for: emergency lighting (direct light, zones, EN 1838), normal lighting
        /// (reflected light, <see cref="Normal"/>, EN 12464-1) or the lighting of an outdoor area (<see cref="Exterior"/>, EN 12464-2).
        /// </summary>
        public CalculationMode Mode { get; set; } = CalculationMode.Emergency;

        /// <summary>Reflectances and required values for normal lighting; kept, but not used, in the other modes.</summary>
        public NormalLighting Normal { get; set; } = new NormalLighting();

        /// <summary>Observers, ground and required values of an outdoor area; kept, but not used, in the other modes.</summary>
        public ExteriorLighting Exterior { get; set; } = new ExteriorLighting();

        /// <summary>
        /// Calculation zones of the area (escape routes, open areas, high-risk task areas), edited on the Zones page; empty by default.
        /// </summary>
        public List<CalculationZone> Zones { get; set; } = new List<CalculationZone>();

        /// <summary>
        /// Share of the light left at the end of the maintenance interval and the battery's rated duration (0..1), entered
        /// by the user; null = not entered. The calculated values are multiplied by it.
        /// </summary>
        public double? MaintenanceFactor { get; set; }

        // Where the layout and the luminaires were read from (document path, else title)
        public string LayoutProjectKey { get; set; }
        public string LayoutProjectName { get; set; }
        public string LuminairesProjectKey { get; set; }
        public string LuminairesProjectName { get; set; }

        /// <summary>The last completed calculation of this area (job files under %AppData%\...\jobs); empty = none.</summary>
        public string LastJobId { get; set; } = "";
        public DateTime? LastRunUtc { get; set; }
        public CalculationQuality? LastRunQuality { get; set; }

        /// <summary><see cref="AreaFingerprint"/> of the inputs the last calculation used.</summary>
        public string ResultFingerprint { get; set; } = "";

        /// <summary>
        /// The other lighting of this area (such as normal while <see cref="Mode"/> is emergency); null when only the shown one is
        /// set up. An area holds two at most: outdoors there is no room, so one that needs all three is better made in two areas.
        /// </summary>
        public LightingState Other { get; set; }

        /// <summary>The lightings the area is set up for, emergency first.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public List<CalculationMode> Lightings =>
            Other == null ? new List<CalculationMode> { Mode } : new[] { Mode, Other.Mode }.OrderBy(m => (int)m).ToList();

        /// <summary>Whether a lighting is judged on the floor or the ground, so its calculation height starts at 0.</summary>
        internal static bool StartsOnFloor(CalculationMode mode) => mode != CalculationMode.Normal;

        /// <summary>
        /// Whether <see cref="SwitchTo"/> can show a lighting: not when the area already has two others that are set up.
        /// </summary>
        public bool CanSwitchTo(CalculationMode mode)
        {
            if (Mode == mode || Other == null || Other.Mode == mode) return true;
            LightingState shown = Shown();
            return !IsSetUp(shown, First(mode, shown), shown.LeftOutTypes.Count > 0);
        }

        /// <summary>A lighting seen for the first time (<see cref="SwitchTo"/>).</summary>
        private LightingState First(CalculationMode mode, LightingState shown)
        {
            var next = new LightingState { Mode = mode, Settings = shown.Settings.Clone(), LeftOutTypes = StartsWithout(shown) };
            // Emergency and outdoor lighting are judged on the floor, so they do not start at the desk height of the normal one
            if (StartsOnFloor(mode)) next.Settings.ReceiverHeightM = 0;
            return next;
        }

        /// <summary>Whether the user set anything up for the shown lighting that <paramref name="next"/> does not have as well.</summary>
        private bool IsSetUp(LightingState shown, LightingState next, bool ownTypes)
        {
            bool own = shown.Mode == CalculationMode.Normal ? (Normal ?? new NormalLighting()).IsChanged
                : shown.Mode == CalculationMode.Exterior ? (Exterior ?? new ExteriorLighting()).IsChanged
                // Safety equipment comes into every area by itself, so it does not say that emergency lighting was set up here
                : Zones?.Any(z => !z.IsFromModel) == true;
            return own || ownTypes || shown.DiffersFrom(next);
        }

        /// <summary>
        /// Shows the area's other lighting: its luminaire types, grid, maintenance factor and results change places with the
        /// shown ones. A lighting seen for the first time starts with the luminaire types the shown one leaves out (every type
        /// when it leaves none out), no factor and the shown one's grid (emergency and outdoor lighting on the floor).
        /// One in which nothing was set up is not kept, so looking at it does not add a calculation. Nothing changes when the
        /// area has no place for a third lighting (<see cref="CanSwitchTo"/>).
        /// </summary>
        public void SwitchTo(CalculationMode mode) => SwitchTo(mode, false);

        private void SwitchTo(CalculationMode mode, bool keepShown)
        {
            if (Mode == mode || (!keepShown && !CanSwitchTo(mode))) return;
            LightingState shown = Shown();
            LightingState next = Other != null && Other.Mode == mode ? Other : First(mode, shown);
            LightingState third = Other != null && Other.Mode != mode ? Other : null;
            bool ownTypes = next == Other ? !new HashSet<string>(shown.LeftOutTypes).SetEquals(StartsWithout(next)) : shown.LeftOutTypes.Count > 0;

            Mode = mode;
            // Where luminaires are picked from is the area's
            AnalysisSettings settings = next.Settings.Clone();
            settings.LuminaireCategoryName = shown.Settings.LuminaireCategoryName;
            settings.GroupParameterName = shown.Settings.GroupParameterName;
            Settings = settings;
            foreach (LuminaireTypeGroup g in LuminaireGroups)
            {
                bool leftOut = next.LeftOutTypes.Contains(g.TypeKey);
                if (g.Mapping == null && !leftOut) continue;
                g.Mapping = g.Mapping?.Clone() ?? new LuminaireTypeMapping { TypeKey = g.TypeKey };
                g.Mapping.IsLeftOut = leftOut;
            }
            MaintenanceFactor = next.MaintenanceFactor;
            LastJobId = next.LastJobId;
            LastRunUtc = next.LastRunUtc;
            LastRunQuality = next.LastRunQuality;
            ResultFingerprint = next.ResultFingerprint;

            Other = keepShown || IsSetUp(shown, next, ownTypes) ? shown : third;
        }

        /// <summary>
        /// The types a lighting seen for the first time leaves out: once the user has told the types of <paramref name="set"/>
        /// apart by leaving some out, those it uses belong to it and the others to the new one.
        /// </summary>
        private List<string> StartsWithout(LightingState set)
        {
            List<string> types = LuminaireGroups.Select(g => g.TypeKey).ToList();
            return types.Any(set.LeftOutTypes.Contains) ? types.Where(t => !set.LeftOutTypes.Contains(t)).Distinct().ToList() : new List<string>();
        }

        /// <summary>Whether a type takes no part in one of the lightings, or would not when the area is first shown with it.</summary>
        internal bool LeavesOut(LuminaireTypeGroup type, CalculationMode mode) =>
            mode == Mode ? type.Mapping?.IsLeftOut == true : (Other?.Mode == mode ? Other.LeftOutTypes : StartsWithout(Shown())).Contains(type.TypeKey);

        private LightingState Shown() => new LightingState
        {
            Mode = Mode,
            Settings = (Settings ?? new AnalysisSettings()).Clone(),
            LeftOutTypes = LuminaireGroups.Where(g => g.Mapping?.IsLeftOut == true).Select(g => g.TypeKey).ToList(),
            MaintenanceFactor = MaintenanceFactor,
            LastJobId = LastJobId,
            LastRunUtc = LastRunUtc,
            LastRunQuality = LastRunQuality,
            ResultFingerprint = ResultFingerprint
        };

        /// <summary>This area as it is with <paramref name="mode"/> shown (a copy with the same id when that is the other one).</summary>
        public AnalysisArea In(CalculationMode mode)
        {
            if (Mode == mode) return this;
            AnalysisArea c = DeepCopy();
            c.SwitchTo(mode, true);
            return c;
        }

        /// <summary>
        /// The id of one of the area's calculations in the report's options. The area's id, but for the normal or outdoor lighting
        /// of an area that has another one too.
        /// </summary>
        public string KeyOf(CalculationMode mode) => Other == null || mode == CalculationMode.Emergency ? Id
            : Id + (mode == CalculationMode.Normal ? NormalKeySuffix : ExteriorKeySuffix);

        public const string NormalKeySuffix = "/normal", ExteriorKeySuffix = "/exterior";

        /// <summary>The area's id in what <see cref="KeyOf"/> gave.</summary>
        public static string IdOf(string key)
        {
            foreach (string suffix in new[] { NormalKeySuffix, ExteriorKeySuffix })
                if (key != null && key.EndsWith(suffix, StringComparison.Ordinal)) return key.Substring(0, key.Length - suffix.Length);
            return key;
        }

        /// <summary>
        /// Notes a completed calculation of one of the area's lightings. <paramref name="fingerprint"/> is that of the inputs
        /// it used (<see cref="AreaFingerprint"/>), so an area changed since then shows as outdated.
        /// </summary>
        public void RecordRun(CalculationMode mode, CalculationJobOutput output, string fingerprint)
        {
            if (mode == Mode)
            {
                LastJobId = output.JobId;
                LastRunUtc = output.Timestamp;
                LastRunQuality = output.Quality;
                ResultFingerprint = fingerprint ?? "";
            }
            else if (Other?.Mode == mode)
            {
                Other.LastJobId = output.JobId;
                Other.LastRunUtc = output.Timestamp;
                Other.LastRunQuality = output.Quality;
                Other.ResultFingerprint = fingerprint ?? "";
            }
        }

        public bool HasResults => !string.IsNullOrEmpty(LastJobId);

        /// <summary>Whether the last results still match the inputs (none, current or outdated).</summary>
        public AreaResultStatus ResultStatus =>
            !HasResults ? AreaResultStatus.NotCalculated
            : ResultFingerprint == AreaFingerprint.Compute(this) ? AreaResultStatus.Current : AreaResultStatus.Outdated;

        /// <summary>A deep copy with a new id and no results (Duplicate).</summary>
        public AnalysisArea CloneAsNew(string name)
        {
            AnalysisArea c = DeepCopy();
            c.Id = Guid.NewGuid().ToString("N");
            c.Name = name;
            c.LastJobId = "";
            c.LastRunUtc = null;
            c.LastRunQuality = null;
            c.ResultFingerprint = "";
            c.Other?.ClearResults();
            return c;
        }

        /// <summary>A copy that shares nothing mutable with this area.</summary>
        public AnalysisArea DeepCopy()
        {
            var c = (AnalysisArea)MemberwiseClone();
            c.LinkSelection = LinkSelection == null ? new LinkSelection() : (LinkSelection)LinkSelection.Clone();
            c.Settings = Settings == null ? new AnalysisSettings() : Settings.Clone();
            c.WallGroups = (WallGroups ?? new List<WallLineGroup>()).Select(g => g.Clone()).ToList();
            c.BoundaryRooms = (BoundaryRooms ?? new List<RoomPolygon>()).Select(r => r.Clone()).ToList();
            c.BoundaryLineIds = new List<int>(BoundaryLineIds ?? new List<int>());
            c.LuminaireGroups = (LuminaireGroups ?? new List<LuminaireTypeGroup>()).Select(g => g.Clone()).ToList();
            c.LuminaireLinks = (LuminaireLinks ?? new List<LuminaireLink>()).Select(l => l.Clone()).ToList();
            c.Normal = Normal == null ? new NormalLighting() : Normal.Clone();
            c.Exterior = Exterior == null ? new ExteriorLighting() : Exterior.Clone();
            c.Zones = (Zones ?? new List<CalculationZone>()).Select(z => z.Clone()).ToList();
            c.Other = Other?.Clone();
            return c;
        }
    }

    /// <summary>A Revit project's LightCalcs data: its areas and its report settings. Stored per user and document.</summary>
    public class LightCalcsProject
    {
        public int Version { get; set; } = 1;

        /// <summary>Document path (title while unsaved) and title.</summary>
        public string ProjectKey { get; set; } = "";
        public string ProjectName { get; set; } = "";

        public List<AnalysisArea> Areas { get; set; } = new List<AnalysisArea>();
        public string ActiveAreaId { get; set; } = "";

        public ProjectInfo ProjectInfo { get; set; } = new ProjectInfo();
        public ReportCriteria Criteria { get; set; } = new ReportCriteria();
        public ReportOptions ReportOptions { get; set; } = new ReportOptions();

        /// <summary>Folder the last report was saved to.</summary>
        public string LastReportFolder { get; set; } = "";

        /// <summary>Folder every photorealistic picture of the project is saved to; empty until the user chose it.</summary>
        public string PhotoFolder { get; set; } = "";
        /// <summary>The saved pictures, in the order they were made.</summary>
        public List<PhotoRecord> Photos { get; set; } = new List<PhotoRecord>();

        /// <summary>What was written for DIALux, oldest first: a DIALux project that comes back is compared with it.</summary>
        public List<Dialux.DialuxExport> DialuxExports { get; set; } = new List<Dialux.DialuxExport>();

        /// <summary>Keeps an export, and with it the last few of the same area.</summary>
        public void Keep(Dialux.DialuxExport export)
        {
            const int ofOneArea = 5;
            DialuxExports.Add(export);
            foreach (Dialux.DialuxExport old in DialuxExports.Where(e => e.AreaId == export.AreaId).Reverse().Skip(ofOneArea).ToList()) DialuxExports.Remove(old);
        }

        /// <summary>Takes over the picture folder and pictures of the project this one replaces: they are files on the disk, which loading areas or undoing it does not change.</summary>
        public void KeepPhotosOf(LightCalcsProject replaced)
        {
            if (replaced == null) return;
            if (!string.IsNullOrEmpty(replaced.PhotoFolder)) PhotoFolder = replaced.PhotoFolder;
            Photos = Photos.Concat(replaced.Photos).GroupBy(p => p.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.Last()).OrderBy(p => p.MadeUtc).ToList();
        }

        /// <summary>The family types the user marked as safety equipment: every area has their pieces in its rooms (<see cref="SafetyEquipment"/>).</summary>
        public List<SafetyFamily> SafetyFamilies { get; set; } = new List<SafetyFamily>();

        public AnalysisArea ActiveArea =>
            Areas.FirstOrDefault(a => a.Id == ActiveAreaId) ?? Areas.FirstOrDefault();

        /// <summary>
        /// Gives the luminaire type of <paramref name="mapping"/> the same light file and turn in every area but
        /// <paramref name="except"/>: a type is one product, so its file is chosen once. Mounting and whether the type takes
        /// part stay as each area has them. Returns the areas that changed.
        /// </summary>
        public List<AnalysisArea> ShareLightFile(LuminaireTypeMapping mapping, AnalysisArea except)
        {
            var changed = new List<AnalysisArea>();
            foreach (AnalysisArea a in Areas.Where(a => a != except))
                foreach (LuminaireTypeGroup g in a.LuminaireGroups.Where(g => g.TypeKey == mapping.TypeKey))
                {
                    if (g.Mapping == null) g.Mapping = new LuminaireTypeMapping { TypeKey = g.TypeKey };
                    if (g.Mapping.PhotometricFilePath == mapping.PhotometricFilePath && g.Mapping.PhotometryTurnDeg == mapping.PhotometryTurnDeg) continue;
                    g.Mapping.PhotometricFilePath = mapping.PhotometricFilePath;
                    g.Mapping.PhotometryTurnDeg = mapping.PhotometryTurnDeg;
                    if (!changed.Contains(a)) changed.Add(a);
                }
            return changed;
        }

        /// <summary>Whether an area has luminaires of the type.</summary>
        public bool HasLuminairesOf(string typeKey) => Areas.Any(a => a.LuminaireGroups.Any(g => g.TypeKey == typeKey && g.Count > 0));

        /// <summary>
        /// The settings new luminaires start from, one per type: those of the project's areas (the active one first, then the
        /// newest), else what the user's <paramref name="library"/> knows about this project (<see cref="LuminaireTypeMapping.InProject"/>).
        /// The light file comes from the first that has one.
        /// Whether a type takes part follows the areas with the active one's lighting, or what they would start it with; the library does not know the lighting,
        /// so its types take part.
        /// </summary>
        /// <param name="onTypes">The light files on the family types in the model; they are used where nothing was chosen here.</param>
        public List<LuminaireTypeMapping> KnownMappings(IEnumerable<LuminaireTypeMapping> library, IEnumerable<TypeLightFile> onTypes = null) =>
            Enumerable.Reverse(Areas)
                .OrderByDescending(a => a == ActiveArea).ThenByDescending(a => a.Lightings.Contains(ActiveArea.Mode))
                .SelectMany(a => a.LuminaireGroups.Where(g => g.Mapping != null).Select(g =>
                {
                    LuminaireTypeMapping m = g.Mapping.Clone();
                    m.TypeKey = g.TypeKey;
                    m.IsLeftOut = a.LeavesOut(g, ActiveArea.Mode);
                    return m;
                }))
                .Concat(LuminaireTypeMapping.InProject(library, ProjectKey))
                .Concat((onTypes ?? Enumerable.Empty<TypeLightFile>()).Select(t => t.ToMapping()))
                .GroupBy(m => m.TypeKey).Select(g => g.Aggregate((m, next) => m.WithFileOf(next))).ToList();

        /// <summary><see cref="KnownMappings"/> of a project, also when it has no areas yet (<paramref name="project"/> null).</summary>
        public static List<LuminaireTypeMapping> Known(LightCalcsProject project, IEnumerable<LuminaireTypeMapping> library, string projectKey, IEnumerable<TypeLightFile> onTypes) =>
            project != null ? project.KnownMappings(library, onTypes)
                : LuminaireTypeMapping.InProject(library, projectKey).Concat((onTypes ?? Enumerable.Empty<TypeLightFile>()).Select(t => t.ToMapping()))
                    .GroupBy(m => m.TypeKey).Select(g => g.Aggregate((m, next) => m.WithFileOf(next))).ToList();

        public AnalysisArea Find(string id) => Areas.FirstOrDefault(a => a.Id == id);

        /// <summary>"Area N" with the lowest N not in use.</summary>
        public string NextAreaName(string stem = "Area")
        {
            for (int n = 1; ; n++)
            {
                string name = stem + " " + n.ToString(CultureInfo.InvariantCulture);
                if (Areas.All(a => !string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase))) return name;
            }
        }

        /// <summary>Makes the project usable after loading: at least one area, a valid active area, settings present.</summary>
        public void Normalise()
        {
            if (Areas == null) Areas = new List<AnalysisArea>();
            if (Areas.Count == 0) Areas.Add(new AnalysisArea { Name = "Area 1" });
            foreach (AnalysisArea a in Areas)
            {
                if (string.IsNullOrEmpty(a.Id)) a.Id = Guid.NewGuid().ToString("N");
                if (a.Settings == null) a.Settings = new AnalysisSettings();
                if (a.LinkSelection == null) a.LinkSelection = new LinkSelection();
                if (a.WallGroups == null) a.WallGroups = new List<WallLineGroup>();
                if (a.BoundaryRooms == null) a.BoundaryRooms = new List<RoomPolygon>();
                if (a.BoundaryLineIds == null) a.BoundaryLineIds = new List<int>();
                if (a.LuminaireGroups == null) a.LuminaireGroups = new List<LuminaireTypeGroup>();
                a.LuminaireLinks = (a.LuminaireLinks ?? new List<LuminaireLink>()).Where(l => !string.IsNullOrEmpty(l?.Id)).ToList();
                foreach (LuminaireTypeGroup g in a.LuminaireGroups)
                    g.Mapping?.Normalise();
                a.Zones = (a.Zones ?? new List<CalculationZone>()).Where(z => z != null).ToList();
                foreach (CalculationZone z in a.Zones) z.Normalise();
                if (a.Normal == null) a.Normal = new NormalLighting();
                a.Normal.Normalise();
                if (a.Exterior == null) a.Exterior = new ExteriorLighting();
                a.Exterior.Normalise();
                if (a.Other?.Mode == a.Mode) a.Other = null;
                a.Other?.Normalise();
                if (!(a.MaintenanceFactor > 0 && a.MaintenanceFactor <= 1)) a.MaintenanceFactor = null;
                foreach (WallLineGroup g in a.WallGroups)
                    g.WallType = WallTypeCatalog.FindByKey(g.WallType?.Key ?? "");
            }
            if (Find(ActiveAreaId) == null) ActiveAreaId = Areas[0].Id;
            if (ProjectInfo == null) ProjectInfo = new ProjectInfo();
            if (Criteria == null) Criteria = new ReportCriteria();
            if (ReportOptions == null) ReportOptions = new ReportOptions();
            ProjectInfo.Images = (ProjectInfo.Images ?? new List<ReportImage>()).Where(i => i != null && !string.IsNullOrWhiteSpace(i.Path)).ToList();
            DialuxExports = (DialuxExports ?? new List<Dialux.DialuxExport>()).Where(e => e?.Rooms != null && e.Luminaires != null && e.Types?.Count > 0 && e.Rooms.Count > 0).ToList();
            SafetyFamilies = (SafetyFamilies ?? new List<SafetyFamily>()).Where(f => !string.IsNullOrEmpty(f?.TypeKey)).GroupBy(f => f.TypeKey).Select(g => g.First()).ToList();
            foreach (SafetyFamily f in SafetyFamilies) if (string.IsNullOrWhiteSpace(f.Name)) f.Name = SafetyEquipment.NameFor(f.TypeKey);
            Photos = (Photos ?? new List<PhotoRecord>()).Where(p => !string.IsNullOrWhiteSpace(p?.Path)).ToList();
            if (!(ReportOptions.AnnualOperatingHours > 0 && ReportOptions.AnnualOperatingHours <= ReportOptions.HoursPerYear)) ReportOptions.AnnualOperatingHours = null;
            // Files written before lists were replaced on load hold each default many times over; quantities are stored
            // as integers, so values this version does not know (a newer file) are dropped
            ReportOptions.TableModes = (ReportOptions.TableModes ?? new ReportOptions().TableModes).Distinct().Where(QuantityRegistry.IsRegistered).ToList();
            ReportOptions.PlanModes = (ReportOptions.PlanModes ?? new ReportOptions().PlanModes).Distinct().Where(QuantityRegistry.IsRegistered).ToList();
            ReportOptions.ValueChartModes = (ReportOptions.ValueChartModes ?? new ReportOptions().ValueChartModes).Distinct().Where(QuantityRegistry.IsRegistered).ToList();
        }
    }

    /// <summary>
    /// A hash of everything in an area that changes its results (geometry, walls, grid settings, picked luminaires and
    /// their type settings including the photometric file and its content, the calculation mode, the maintenance factor and the zones' kind and geometry), so
    /// a report can tell when an area's results no longer match its inputs. Names, notes, zone names and sources, and
    /// display settings are left out.
    /// </summary>
    public static class AreaFingerprint
    {
        public static string Compute(AnalysisArea a)
        {
            var sb = new StringBuilder();
            void N(double v) => sb.Append(v.ToString("R", CultureInfo.InvariantCulture)).Append(';');
            void S(string v) => sb.Append(v ?? "").Append('|');
            void P(Vec2 v) { N(v.X); N(v.Y); }
            void P3(Vec3 v) { N(v.X); N(v.Y); N(v.Z); }

            AnalysisSettings s = a.Settings ?? new AnalysisSettings();
            N(s.GridSpacingM); N(s.ReceiverHeightM); N(s.BoundaryOffsetM);
            S("All");                                                               // was the choice of luminaire group; kept so that stored results stay current

            foreach (RoomPolygon r in a.BoundaryRooms ?? new List<RoomPolygon>())
            {
                sb.Append("R:"); N(r.FloorElevationM);
                if (r.LevelElevationM is double level && Math.Abs(level - r.FloorElevationM) > 1e-6) { sb.Append('l'); N(level); }
                foreach (Vec2 v in r.Vertices) P(v);
                foreach (List<Vec2> h in r.Holes ?? new List<List<Vec2>>()) { sb.Append('h'); foreach (Vec2 v in h) P(v); }
            }
            foreach (WallLineGroup g in a.WallGroups ?? new List<WallLineGroup>())
            {
                sb.Append("W:"); S(g.WallType?.Key); N(g.HeightM); S(g.IsObstacle.ToString());
                foreach (WallSegment2D seg in g.Segments) { P(seg.Start); P(seg.End); N(seg.ThicknessM); N(seg.HeightM); N(seg.BaseElevationM); }
            }
            foreach (LuminaireTypeGroup g in a.LuminaireGroups ?? new List<LuminaireTypeGroup>())
            {
                if (g.Mapping?.IsLeftOut == true) continue;
                sb.Append("S:"); S(g.TypeKey);
                LuminaireTypeMapping m = g.Mapping ?? new LuminaireTypeMapping();
                S(m.Mounting.ToString()); S(m.PhotometricFilePath);
                if (!string.IsNullOrWhiteSpace(m.PhotometricFilePath)) S(Photometry.PhotometricFileStamp.Of(m.PhotometricFilePath));
                if (m.PhotometryTurnDeg != 0) { sb.Append('t'); N(m.PhotometryTurnDeg); }
                if (m.TiltDeg is double tilt) { sb.Append('k'); N(tilt); }
                if (m.LightAboveM is double above) { sb.Append('a'); N(above); }
                foreach (LuminaireInstance i in g.Instances)
                {
                    sb.Append(i.Key).Append(':'); P3(i.Position); P3(i.FacingDirection); N(i.LevelElevationM); S(i.Group);
                    if (i.ModelHandDeg is double hand) { sb.Append('h'); N(hand); }
                    double drop = JobInputBuilder.PendantDropM(i, m);
                    if (drop > 0) { sb.Append('d'); N(drop); }
                    // The surfaces matter when the light is beside the insertion point or its parts are placed on them
                    List<LuminousFace> faces = LuminousFaces.Of(i, m);
                    if (faces != null && (Photometry.LightFileParts.IsSeveral(m.PhotometricFilePath) || LuminousFaces.Middle(faces).Length > 0))
                        foreach (LuminousFace f in faces) { sb.Append('f'); P(f.Offset); P(f.Along); N(f.WidthM); }
                }
            }
            S(a.Mode.ToString());
            if (a.Mode == CalculationMode.Normal)
            {
                // The required values change the verdict only, and the results at full light do not depend on the light scenes and their groups
                NormalLighting n = a.Normal ?? new NormalLighting();
                sb.Append("N:"); N(n.CeilingReflectance); N(n.WallReflectance); N(n.FloorReflectance); N(n.EyeHeightM);
                if (n.CeilingHeightM is double height) { sb.Append('h'); N(height); }
                Tasks(n.TaskAreas);
            }
            if (a.Mode == CalculationMode.Exterior)
            {
                ExteriorLighting e = a.Exterior ?? new ExteriorLighting();
                sb.Append("X:"); N(e.EyeHeightM); N(e.GroundReflectance);
                Tasks(e.TaskAreas);
            }
            void Tasks(List<TaskArea> areas)
            {
                foreach (TaskArea t in areas ?? new List<TaskArea>())
                {
                    sb.Append("T:"); S(t.Id);
                    if (t.Kind != TaskAreaKind.Task) sb.Append(t.Kind.ToString());
                    if (t.HeightM is double at) { sb.Append('h'); N(at); }
                    Steps(t.Treads);
                    foreach (Vec2 v in t.Outline) P(v);
                }
            }
            void Steps(List<StairTread> treads)
            {
                foreach (StairTread t in treads ?? new List<StairTread>()) { sb.Append('s'); N(t.ElevationM); N(t.RiseM); P(t.Up); foreach (Vec2 v in t.Outline) P(v); }
            }
            if (a.MaintenanceFactor is double mf) { sb.Append("M:"); N(mf); }
            // Only emergency lighting calculates the zones
            foreach (CalculationZone z in a.Mode != CalculationMode.Emergency ? new List<CalculationZone>() : a.Zones ?? new List<CalculationZone>())
            {
                if (z == null) continue;
                sb.Append("Z:"); S(z.Kind.ToString()); N(z.WidthM);
                if (z.HeightM > 0) { sb.Append('h'); N(z.HeightM); }
                if (z.TaskHeightM is double work) { sb.Append('t'); N(work); }
                if (z.TaskLx is double lx) { sb.Append('l'); N(lx); }
                sb.Append('o'); foreach (Vec2 v in z.Outline ?? new List<Vec2>()) P(v);
                sb.Append('c'); foreach (Vec2 v in z.CentreLine ?? new List<Vec2>()) P(v);
                Steps(z.Treads);
            }

            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
                return string.Concat(hash.Take(12).Select(b => b.ToString("x2")));
            }
        }
    }
}
