using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Domain
{
    /// <summary>
    /// Luminaires grouped by FamilyType. Used for the mapping UI to show
    /// one row per type with instance count and profile controls.
    /// </summary>
    public class LuminaireTypeGroup
    {
        /// <summary>A copy with its own instances and mapping.</summary>
        public LuminaireTypeGroup Clone()
        {
            var c = (LuminaireTypeGroup)MemberwiseClone();
            c.Instances = (Instances ?? new List<LuminaireInstance>()).Select(i => i.Clone()).ToList();
            c.Mapping = Mapping?.Clone() ?? new LuminaireTypeMapping();
            return c;
        }


        /// <summary>
        /// Composite key: "FamilyName : TypeName"
        /// </summary>
        public string TypeKey { get; set; }

        public string FamilyName { get; set; }
        public string TypeName { get; set; }

        /// <summary>"Family : Type" as shown to the user and written into jobs.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public string DisplayName => $"{FamilyName} : {TypeName}";

        /// <summary>
        /// All instances of this type.
        /// </summary>
        public List<LuminaireInstance> Instances { get; set; } = new List<LuminaireInstance>();

        public int Count => Instances.Count;

        /// <summary>
        /// ElementId of the first instance, for quick selection in Revit.
        /// </summary>
        public int SampleElementId => Instances.Count > 0 ? Instances[0].ElementId : -1;

        /// <summary>
        /// Settings of this luminaire type (mounting, photometric file).
        /// </summary>
        public LuminaireTypeMapping Mapping { get; set; } = new LuminaireTypeMapping();
    }
}
