using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Domain
{
    /// <summary>A luminaire family type loaded in the model, whether one is placed or not.</summary>
    public class LoadedLuminaireType
    {
        public int TypeId { get; set; }
        public string FamilyName { get; set; } = "";
        public string TypeName { get; set; } = "";

        /// <summary>Revit's FamilyPlacementType of the family, such as "OneLevelBased" or "WorkPlaneBased".</summary>
        public string PlacementType { get; set; } = "";

        public string TypeKey => FamilyName + " : " + TypeName;

        /// <summary>The type without luminaires, with the settings <paramref name="known"/> has for it.</summary>
        public LuminaireTypeGroup ToGroup(IEnumerable<LuminaireTypeMapping> known) => new LuminaireTypeGroup
        {
            TypeKey = TypeKey, FamilyName = FamilyName, TypeName = TypeName,
            Mapping = known?.FirstOrDefault(m => m.TypeKey == TypeKey)?.Clone() ?? new LuminaireTypeMapping { TypeKey = TypeKey }
        };
    }
}
