namespace LightCalcs.Domain
{
    /// <summary>
    /// A single luminaire instance extracted from the Revit host model.
    /// Positions and orientations are in meters (converted from Revit feet).
    /// </summary>
    public class LuminaireInstance
    {
        public LuminaireInstance Clone() => (LuminaireInstance)MemberwiseClone();


        /// <summary>
        /// Revit ElementId as integer for round-tripping.
        /// </summary>
        public int ElementId { get; set; }

        /// <summary>
        /// Composite key: "FamilyName : TypeName"
        /// </summary>
        public string TypeKey { get; set; }

        /// <summary>
        /// The family's insertion point, in meters. The light of a pendant is lower: <see cref="JobInputBuilder.LightPosition"/>.
        /// </summary>
        public Vec3 Position { get; set; }

        /// <summary>
        /// How far the luminaire's body reaches below <see cref="Position"/>, in meters (0 = not below it). Null for
        /// luminaires read before this was recorded.
        /// </summary>
        public double? BodyBelowM { get; set; }

        /// <summary>
        /// Forward-facing direction (normalized). Defaults to -Z (downward).
        /// </summary>
        public Vec3 FacingDirection { get; set; } = new Vec3(0, 0, -1);

        /// <summary>
        /// Level name for display purposes.
        /// </summary>
        public string LevelName { get; set; } = "";

        /// <summary>
        /// Elevation of the assigned level in meters (e.g. Level 1 = 0, Level 2 = 3.5).
        /// </summary>
        public double LevelElevationM { get; set; }

        /// <summary>
        /// Luminaire height above its assigned level in meters (Position.Z - LevelElevationM).
        /// </summary>
        public double ElevationFromLevelM { get; set; }

        /// <summary>
        /// Group (A or B) read from the configured group parameter (e.g. "A", "B"; see JobInputBuilder.IsInGroup).
        /// Empty string when the parameter is not configured or not set on the element.
        /// </summary>
        public string Group { get; set; } = "";

        /// <summary>
        /// Horizontal angle of the family's own facing in Revit, degrees (0 = East, CCW).
        /// Null when the family faces straight up or down, or for luminaires saved before this was recorded.
        /// </summary>
        public double? ModelAimDeg { get; set; }

        /// <summary>
        /// Horizontal angle of the family's right-hand direction in Revit, degrees (0 = East, CCW). Recorded only when
        /// the family faces straight up or down, where it is what tells the rotation in plan; otherwise null.
        /// </summary>
        public double? ModelHandDeg { get; set; }

        /// <summary>
        /// The user's aim correction from the plan viewer, degrees relative to <see cref="ModelAimDeg"/>.
        /// Null when the luminaire keeps the family's facing. Relative, so it survives moving the luminaire
        /// to another wall (the family turns, the correction turns with it).
        /// </summary>
        public double? AimOffsetDeg { get; set; }

        public override string ToString() => $"{TypeKey} @ {Position} [Id={ElementId}]";
    }
}
