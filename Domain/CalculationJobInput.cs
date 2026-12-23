using System.Collections.Generic;

namespace LightCalcs.Domain
{
    /// <summary>
    /// A picked luminaire (source) as the calculation engine sees it. Revit-free. Built by
    /// <see cref="JobInputBuilder.BuildSource"/>. Everything a direct-illuminance engine needs about the luminaire
    /// itself is here or behind <see cref="LuminaireTypeMapping.PhotometricFilePath"/>; the photometry is read by the
    /// engine's caller, not stored in the job.
    /// </summary>
    public class ComputeSource
    {
        /// <summary>Position of the luminaire in project coordinates, metres.</summary>
        public Vec3 Position { get; set; }

        /// <summary>Share of its light the luminaire gives (0..1): below 1 only in a light scene (<see cref="LightScenes.Dimmed"/>).</summary>
        [System.ComponentModel.DefaultValue(1.0)]
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public double Level { get; set; } = 1;

        internal ComputeSource Copy() => (ComputeSource)MemberwiseClone();

        /// <summary>
        /// Unit direction the luminaire faces, as resolved from its mounting: straight down for ceiling luminaires,
        /// horizontal along its rotation for wall-mounted ones (<see cref="JobInputBuilder.ResolveFacing"/>).
        /// </summary>
        public Vec3 FacingDirection { get; set; }

        /// <summary>
        /// Horizontal rotation of the luminaire in plan, degrees (0 = +X, counter-clockwise): the family's facing in
        /// Revit with the user's rotation from the plan viewer applied. It orients the C-planes of an asymmetric
        /// distribution, also for ceiling luminaires. For a family that faces straight up or down it comes from its
        /// right-hand direction. Null when neither is known, as in job files written before it was recorded.
        /// </summary>
        public double? RotationDeg { get; set; }

        /// <summary>
        /// The surfaces of the family that give light (<see cref="Domain.LuminousFaces.Of"/>): the light is in their middle, and
        /// equal light parts are on them. Null when not known: then it is at <see cref="Position"/>.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public List<LuminousFace> LuminousFaces { get; set; }

        /// <summary>The per-type settings of the luminaire (mounting, photometric file reference).</summary>
        public LuminaireTypeMapping Mapping { get; set; }

        /// <summary>The Revit element the source was read from (0 = unknown, e.g. harness scenes).</summary>
        public int ElementId { get; set; }

        /// <summary>Unique id of the link instance the element is in; empty for the open model.</summary>
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public string LinkId { get; set; }

        /// <summary>The luminaire's <see cref="LuminaireInstance.Key"/>; empty when the element is unknown.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public string LuminaireKey => ElementId == 0 ? "" : LuminaireKeys.Of(LinkId, ElementId);

        /// <summary>"Family: Type" of the element, for reports. Empty when unknown.</summary>
        public string TypeName { get; set; } = "";

        /// <summary>Name of the luminaire's level; empty when unknown.</summary>
        public string LevelName { get; set; } = "";

        /// <summary>Elevation of the luminaire's level, metres.</summary>
        public double LevelElevationM { get; set; }

        /// <summary>The luminaire's group (A/B) from the group parameter; empty when not set.</summary>
        public string Group { get; set; } = "";
    }

    /// <summary>
    /// A wall segment as a 2D line segment (plan view) with its kind, thickness and height.
    /// </summary>
    public class ComputeWall
    {
        public Vec2 Start { get; set; }
        public Vec2 End { get; set; }

        /// <summary>What the wall line is (solid wall, glazing, door, partition, opening).</summary>
        public WallKind Kind { get; set; } = WallKind.Solid;

        /// <summary>Half the physical wall thickness in meters.</summary>
        public double HalfThicknessM { get; set; } = 0.10;

        /// <summary>
        /// Height of the wall above <see cref="BaseElevationM"/> in metres. 0 = full height
        /// (floor to ceiling). Partial-height walls are screens and low partitions.
        /// </summary>
        public double HeightM { get; set; }

        /// <summary>Elevation of the wall's base (its floor level) in metres.</summary>
        public double BaseElevationM { get; set; }

        /// <summary>A face of a column or other small free-standing solid.</summary>
        public bool IsObstacle { get; set; }

        /// <summary>True for an "Open (No Wall)" line.</summary>
        public bool IsOpening => Kind == WallKind.Open;
    }

    /// <summary>
    /// Complete input for a calculation job.
    /// All positions in meters. No Revit types.
    /// </summary>
    public class CalculationJobInput
    {
        /// <summary>A copy that shares its lists with this one.</summary>
        internal CalculationJobInput Copy() => (CalculationJobInput)MemberwiseClone();

        public string JobId { get; set; } = "";

        /// <summary>The project (document path, else title) and area the job was built for; empty in older files.</summary>
        public string ProjectKey { get; set; } = "";
        public string ProjectName { get; set; } = "";
        public string AreaId { get; set; } = "";
        public string AreaName { get; set; } = "";

        /// <summary>
        /// The grid settings the job was built with (grid spacing, calculation height, boundary offset, ...), for
        /// reports. Null in older files.
        /// </summary>
        public AnalysisSettings Settings { get; set; }

        /// <summary>Which luminaire group (A, B or all) the run included.</summary>
        public GroupFilterType GroupFilter { get; set; } = GroupFilterType.All;

        public List<ComputeSource> Sources { get; set; } = new List<ComputeSource>();
        public List<Polygon> Surfaces { get; set; } = new List<Polygon>();
        public List<ReceiverPoint> Receivers { get; set; } = new List<ReceiverPoint>();
        
        /// <summary>
        /// The room polygons used for this analysis. 
        /// Passed through to output for visualization purposes (creating analysis surfaces).
        /// </summary>
        public List<RoomPolygon> Rooms { get; set; } = new List<RoomPolygon>();

        /// <summary>
        /// Wall segments of the area (solid walls, glazing, doors, partitions, openings).
        /// </summary>
        public List<ComputeWall> Walls { get; set; } = new List<ComputeWall>();

        /// <summary>
        /// What the area is calculated for (<see cref="AnalysisArea.Mode"/>), copied by
        /// <see cref="JobInputBuilder.ApplyAreaState"/>. <c>Compute.LightingEngine</c> chooses the engine by it.
        /// </summary>
        public CalculationMode Mode { get; set; } = CalculationMode.Emergency;

        /// <summary>Reflectances, eye height and required values of a normal calculation (a copy); null in the other modes.</summary>
        public NormalLighting Normal { get; set; }

        /// <summary>Eye height, ground reflectance and required values of an outdoor area (a copy); null in the other modes.</summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public ExteriorLighting Exterior { get; set; }

        /// <summary>The reflectances and ceiling height a picture of the area uses. Outdoors the ground has its own.</summary>
        public NormalLighting SurfacesForPictures() =>
            Mode == CalculationMode.Exterior ? new NormalLighting { FloorReflectance = (Exterior ?? new ExteriorLighting()).GroundReflectance } : Normal ?? new NormalLighting();

        /// <summary>
        /// The area's calculation zones (<see cref="AnalysisArea.Zones"/>, deep copies), by
        /// <see cref="JobInputBuilder.ApplyAreaState"/>. Empty by default.
        /// </summary>
        public List<CalculationZone> Zones { get; set; } = new List<CalculationZone>();

        /// <summary>
        /// The floor points of each zone that can be evaluated (<see cref="ZoneGeometry.Points"/>), in the zones' order.
        /// Separate from <see cref="Receivers"/>, which is a uniform grid.
        /// </summary>
        public List<ZonePointSet> ZonePoints { get; set; } = new List<ZonePointSet>();

        /// <summary>
        /// The area's maintenance factor (<see cref="AnalysisArea.MaintenanceFactor"/>), which the engine multiplies every
        /// value by; null = not entered (values as new).
        /// </summary>
        public double? MaintenanceFactor { get; set; }

        /// <summary>
        /// Calculation fidelity. Always Full: no engine offers a draft mode.
        /// </summary>
        public CalculationQuality Quality { get; set; } = CalculationQuality.Full;
    }
}
