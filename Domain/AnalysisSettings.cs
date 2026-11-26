namespace LightCalcs.Domain
{
    /// <summary>
    /// How the analysis scope is defined.
    /// </summary>
    public enum AnalysisScopeType
    {
        SelectedRooms,
        ActiveViewCropRegion,
        EntireModel
    }

    /// <summary>
    /// Grid and analysis parameters set by the user.
    /// </summary>
    public class AnalysisSettings
    {
        /// <summary>A copy of the settings.</summary>
        public AnalysisSettings Clone() => (AnalysisSettings)MemberwiseClone();

        /// <summary>
        /// Distance between calculation grid points in meters.
        /// </summary>
        public double GridSpacingM { get; set; } = 1.0;

        /// <summary>
        /// Height of the calculation grid above the floor in meters. 0 = on the floor (escape routes).
        /// </summary>
        public double ReceiverHeightM { get; set; } = 0.0;

        /// <summary>
        /// Inset distance from the area boundary in meters: no grid points closer to it than this.
        /// </summary>
        public double BoundaryOffsetM { get; set; } = 0.5;

        /// <summary>
        /// Scope for analysis.
        /// </summary>
        public AnalysisScopeType Scope { get; set; } = AnalysisScopeType.SelectedRooms;

        /// <summary>
        /// Revit category (BuiltInCategory name) the picked elements are collected from.
        /// </summary>
        public string LuminaireCategoryName { get; set; } = DefaultCategoryName;

        /// <summary>The category picked elements come from unless the user chooses another.</summary>
        public const string DefaultCategoryName = "OST_LightingFixtures";

        /// <summary>
        /// When true, grid points whose value is below <see cref="MinValueThreshold"/> are not drawn in the Revit
        /// heatmap.
        /// </summary>
        public bool UseMinValueThreshold { get; set; }

        /// <summary>
        /// Smallest value drawn in the Revit heatmap when <see cref="UseMinValueThreshold"/> is on, in the unit
        /// of the quantity shown (lx for illuminance).
        /// </summary>
        public double MinValueThreshold { get; set; } = 1.0;

        /// <summary>
        /// Default wall height in meters (assigned to detail-line walls).
        /// 0 = full height. When > 0, walls are treated as surfaces from floor to floor + WallHeightM.
        /// </summary>
        public double WallHeightM { get; set; } = 0.0;

        /// <summary>
        /// Name of the Revit instance parameter that holds each luminaire's group, A or B (e.g. an emergency
        /// circuit). Leave empty to disable the group filter.
        /// </summary>
        public string GroupParameterName { get; set; } = "";
    }

    /// <summary>
    /// Calculation fidelity level. Persisted as an integer. No engine offers a draft mode at present, so jobs are
    /// always <see cref="Full"/>.
    /// </summary>
    public enum CalculationQuality
    {
        Draft,
        Full
    }

    /// <summary>
    /// Which group (A, B, or all) of picked luminaires to include in the calculation. The group comes from the
    /// instance parameter named in <see cref="AnalysisSettings.GroupParameterName"/>. Persisted as an integer:
    /// append-only.
    /// </summary>
    public enum GroupFilterType
    {
        All = 0,
        GroupA = 1,
        GroupB = 2
    }
}
