namespace LightCalcs.Domain
{
    /// <summary>
    /// A single luminaire of the open Revit model or of a linked one. Positions and orientations are in meters, in the open
    /// model's coordinates.
    /// </summary>
    public class LuminaireInstance
    {
        public LuminaireInstance Clone() => (LuminaireInstance)MemberwiseClone();


        /// <summary>
        /// Revit ElementId as integer for round-tripping, in the model the luminaire is in: the same number can be another
        /// element in another model, so tell luminaires apart by <see cref="Key"/>.
        /// </summary>
        public int ElementId { get; set; }

        /// <summary>Unique id of the link instance the luminaire is in; empty for the open model.</summary>
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public string LinkId { get; set; }

        /// <summary>Tells the luminaire apart from every other one of the open model and its links.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public string Key => LuminaireKeys.Of(LinkId, ElementId);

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
        /// Size of the luminaire's body in plan, in meters: along the family's right-hand side and along its front. Null for
        /// luminaires read before this was recorded, and when the family draws no body.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public double? BodyAcrossM { get; set; }
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public double? BodyAlongM { get; set; }

        /// <summary>
        /// The surfaces of the family that give light, seen in plan. Null for luminaires read before this was recorded, and when
        /// the family's underside is not flat.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public System.Collections.Generic.List<LuminousFace> LuminousFaces { get; set; }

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
        /// Group read from the configured group parameter (<see cref="AnalysisSettings.GroupParameterName"/>), for the light scenes.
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

        /// <summary>
        /// The correction was made here for a luminaire of a linked model, which LightCalcs cannot write to: the list keeps it
        /// whatever the link says.
        /// </summary>
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public bool AimKeptHere { get; set; }

        public override string ToString() => $"{TypeKey} @ {Position} [Id={Key}]";
    }

    /// <summary>
    /// Keys of luminaires: the element id for one of the open model ("123"), with the link instance's unique id before it for
    /// one of a linked model ("…|123").
    /// </summary>
    public static class LuminaireKeys
    {
        public static string Of(string linkId, int elementId)
        {
            string id = elementId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return string.IsNullOrEmpty(linkId) ? id : linkId + "|" + id;
        }

        /// <summary>The link part of a key; empty for the open model.</summary>
        public static string LinkOf(string key) => TryParse(key, out string link, out _) ? link : "";

        /// <summary>Splits a key; <paramref name="linkId"/> is empty for the open model. False when it is not one.</summary>
        public static bool TryParse(string key, out string linkId, out int elementId)
        {
            int k = (key ?? "").LastIndexOf('|');
            linkId = k > 0 ? key.Substring(0, k) : "";
            return int.TryParse((key ?? "").Substring(k + 1), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out elementId);
        }
    }

    /// <summary>A linked model with luminaires in an area's rooms, and whether the area takes them.</summary>
    public class LuminaireLink
    {
        /// <summary>The link instance's unique id.</summary>
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";

        /// <summary>The user ticked the link. Off at first: a luminaire is often in both models, and would light twice.</summary>
        public bool IsUsed { get; set; }

        /// <summary>Its luminaires in the area's rooms when they were read last.</summary>
        public int Count { get; set; }

        /// <summary>Whether its luminaires can be read now; false only when the model says so.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public bool IsLoaded { get; set; } = true;

        public LuminaireLink Clone() => (LuminaireLink)MemberwiseClone();
    }
}
