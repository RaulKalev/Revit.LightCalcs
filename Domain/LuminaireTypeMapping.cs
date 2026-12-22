namespace LightCalcs.Domain
{
    /// <summary>
    /// How an element type is mounted. It decides which way the element faces in the calculation input
    /// (<see cref="JobInputBuilder.ResolveFacing"/>) and whether its horizontal aim can be changed. Persisted as an
    /// integer: append-only.
    /// </summary>
    public enum MountingType
    {
        /// <summary>On or in the ceiling (or pendant): faces straight down; its horizontal aim has no effect.</summary>
        Ceiling = 0,
        /// <summary>On a wall: faces horizontally along its per-instance aim.</summary>
        WallMounted = 1
    }

    /// <summary>
    /// Per-type settings of a picked luminaire family type ("Family : Type"). Serialized with the area (and in the
    /// user's type library), hashed in <see cref="AreaFingerprint"/>, and passed to the engine with every
    /// <see cref="ComputeSource"/>.
    /// <para>
    /// Luminous flux, lamp count overrides and the emergency (battery) factor are deliberately not here yet: they
    /// arrive together with the IES/LDT readers (<c>LightCalcs.Photometry</c>), which define where each value comes
    /// from.
    /// </para>
    /// </summary>
    public class LuminaireTypeMapping
    {
        /// <summary>A copy of the mapping.</summary>
        public LuminaireTypeMapping Clone() => (LuminaireTypeMapping)MemberwiseClone();

        /// <summary>
        /// The type key this mapping belongs to: "FamilyName : TypeName".
        /// </summary>
        public string TypeKey { get; set; } = "";

        /// <summary>How elements of this type are mounted.</summary>
        public MountingType Mounting { get; set; } = MountingType.Ceiling;

        /// <summary>
        /// Full path of the photometric file (IES LM-63 or EULUMDAT/LDT) for this type, chosen on the Luminaires page;
        /// empty = none, and then the area cannot be calculated.
        /// </summary>
        public string PhotometricFilePath { get; set; } = "";

        /// <summary>
        /// Turns the light distribution about the luminaire's axis, degrees counter-clockwise seen from above (0, 90,
        /// 180 or 270). At 0 the C0 plane of an LDT file points to the family's right-hand side and the luminaire's
        /// length runs along the family's front-back direction, as in DIALux evo; families drawn otherwise need a turn.
        /// </summary>
        public int PhotometryTurnDeg { get; set; }

        /// <summary>
        /// True when luminaires of this type take no part in the calculation (such as the normal luminaires of a room when
        /// its emergency lighting is calculated). They stay in the list.
        /// </summary>
        public bool IsLeftOut { get; set; }

        /// <summary>
        /// These settings, with the light file (and its turn) of <paramref name="known"/> when no file was chosen here. A copy
        /// when that changes something.
        /// </summary>
        public LuminaireTypeMapping WithFileOf(LuminaireTypeMapping known)
        {
            if (!string.IsNullOrWhiteSpace(PhotometricFilePath) || string.IsNullOrWhiteSpace(known?.PhotometricFilePath)) return this;
            LuminaireTypeMapping m = Clone();
            m.PhotometricFilePath = known.PhotometricFilePath;
            m.PhotometryTurnDeg = known.PhotometryTurnDeg;
            return m;
        }
    }
}
