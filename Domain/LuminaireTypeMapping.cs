using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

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
        /// empty = none, and then the area cannot be calculated. A luminaire with several light parts names the file of each
        /// (<see cref="Photometry.LightFileParts"/>).
        /// </summary>
        public string PhotometricFilePath { get; set; } = "";

        /// <summary>
        /// Turns the light distribution about the luminaire's axis, degrees counter-clockwise seen from above (0, 90,
        /// 180 or 270). At 0 the C0 plane of an LDT file points to the family's right-hand side and the luminaire's
        /// length runs along the family's front-back direction, as in DIALux evo; families drawn otherwise need a turn.
        /// </summary>
        public int PhotometryTurnDeg { get; set; }

        /// <summary>
        /// How far the light is turned up from straight down towards the luminaire's front, degrees (0 = down, 90 = level), as for
        /// a floodlight on a pole or on a facade. Null = as the mounting says: down from a ceiling, level from a wall.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? TiltDeg { get; set; }

        /// <summary>
        /// Height of the light above the family's insertion point, metres, as for a lamp post that is inserted at its foot. Null =
        /// at the insertion point, or at the lower edge of a pendant.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? LightAboveM { get; set; }

        /// <summary>Limits of what is accepted for <see cref="TiltDeg"/> (no light is aimed over the horizon) and <see cref="LightAboveM"/>.</summary>
        public const double MaxTiltDeg = 90, MaxLightAboveM = 60;

        internal void Normalise()
        {
            PhotometricFilePath = PhotometricFilePath ?? "";
            if (!(TiltDeg >= 0 && TiltDeg <= MaxTiltDeg)) TiltDeg = null;
            if (!(LightAboveM > 0 && LightAboveM <= MaxLightAboveM)) LightAboveM = null;
        }

        /// <summary>
        /// True when luminaires of this type take no part in the calculation (such as the normal luminaires of a room when
        /// its emergency lighting is calculated). They stay in the list.
        /// </summary>
        public bool IsLeftOut { get; set; }

        /// <summary>
        /// Only in the user's type library: the project the light file was chosen in. A family type such as "Round : Recessed"
        /// is another product in the next project, so a file is never offered outside its own. Null = not known (older settings).
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string ProjectKey { get; set; }

        bool IsOf(string projectKey) => !string.IsNullOrEmpty(ProjectKey) && string.Equals(ProjectKey, projectKey, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// What the user's <paramref name="library"/> says about each type in one project, as copies: everything chosen in that
        /// project, else only the mounting last used.
        /// </summary>
        public static List<LuminaireTypeMapping> InProject(IEnumerable<LuminaireTypeMapping> library, string projectKey) =>
            (library ?? Enumerable.Empty<LuminaireTypeMapping>()).Reverse().OrderByDescending(m => m.IsOf(projectKey))
                .GroupBy(m => m.TypeKey).Select(g => g.First()).Select(m =>
                {
                    bool own = m.IsOf(projectKey);
                    m = m.Clone();
                    m.ProjectKey = null;
                    m.IsLeftOut = false;                                  // the library does not know the lighting
                    if (!own) { m.PhotometricFilePath = ""; m.PhotometryTurnDeg = 0; m.TiltDeg = null; m.LightAboveM = null; }
                    return m;
                }).ToList();

        /// <summary>
        /// Puts these settings in the user's <paramref name="library"/> as those of the type in one project. A light file is not
        /// replaced by none.
        /// </summary>
        public void KeepIn(List<LuminaireTypeMapping> library, string projectKey)
        {
            LuminaireTypeMapping kept = WithFileOf(library.LastOrDefault(m => m.TypeKey == TypeKey && m.IsOf(projectKey))).Clone();
            // Entries that offer nothing any more (another project's are kept for that project)
            library.RemoveAll(m => m.TypeKey == TypeKey && (m.IsOf(projectKey) || string.IsNullOrEmpty(m.ProjectKey) || string.IsNullOrWhiteSpace(m.PhotometricFilePath)));
            kept.ProjectKey = string.IsNullOrEmpty(projectKey) ? null : projectKey;
            library.Add(kept);
        }

        /// <summary>The project is saved under a new name: what was chosen in it is known there too.</summary>
        public static void CopyProject(List<LuminaireTypeMapping> library, string fromKey, string toKey)
        {
            foreach (LuminaireTypeMapping m in library.Where(m => m.IsOf(fromKey)).ToList()) m.KeepIn(library, toKey);
        }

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
