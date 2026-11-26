using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace LightCalcs.Domain
{
    /// <summary>
    /// First guess of the wall type of a detected wall from its type name (plus material names for IFC walls), and
    /// the name heuristics the wall readers use. The user reviews and overrides it in the walls table.
    /// </summary>
    public static class WallTypeEstimator
    {
        /// <summary>
        /// Wall type for a wall named <paramref name="typeName"/> (type name, plus material names for IFC walls):
        /// glazing when the name says glass, else a solid wall.
        /// </summary>
        public static WallTypeInfo Estimate(string typeName) =>
            WallTypeCatalog.FindByKind(NamesGlazing(typeName) ? WallKind.Glazing : WallKind.Solid);

        /// <summary>
        /// The thickness a wall type name states as its last number in millimetres, as Revit writes them
        /// ("SS-01 150", "VS-01-VÄLINE OSA 313 (IFC)"); null when there is none between 50 and 1000 mm.
        /// </summary>
        public static double? NominalThicknessM(string typeName)
        {
            Match m = Regex.Match(typeName ?? "", @"(?<![\d.,x×*])(\d{2,4})\s*(mm)?\s*(\(IFC\))?\s*$", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            double mm = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            return mm >= 50 && mm <= 1000 ? mm / 1000 : (double?)null;
        }

        /// <summary>
        /// Type for a door (<paramref name="isDoor"/>) or window named <paramref name="name"/>: glazed doors,
        /// windows and curtain panels are glazing, other doors are doors.
        /// </summary>
        public static WallTypeInfo EstimateOpening(string name, bool isDoor) =>
            WallTypeCatalog.FindByKind(isDoor && !NamesGlazing(name) && !Clean(name).Contains("curtain") && !Clean(name).Contains("panel")
                ? WallKind.Door : WallKind.Glazing);

        /// <summary>Whether a type or material name says glass ("Glazed partition", "Klaasvahesein"); "glass wool" is insulation.</summary>
        public static bool NamesGlazing(string name)
        {
            string n = Clean(name);
            return n.Contains("glass") || n.Contains("glaz") || n.Contains("klaas") || n.Contains("curtain");
        }

        /// <summary>
        /// Whether a material is an insulation, membrane or air layer: it says nothing about what the wall is made
        /// of ("Insulation - Fiberglass", "Soojustus - Mineraalvill", "Air Space").
        /// </summary>
        public static bool IsInsulation(string material)
        {
            string n = (material ?? "").ToLowerInvariant();
            return Regex.IsMatch(n, @"insulat|soojustus|isolatsioon|wool|vill\b|mineraal|fib(er|re)\s*glass|membra|vapou?r|aurut|tuulet|air\s*space|õhkvahe|\bxps\b|\beps\b|\bpir\b|vahtpol");
        }

        // Lower case, without the words that name glass but mean insulation ("fiberglass", "glass wool")
        private static string Clean(string name) =>
            Regex.Replace((name ?? "").ToLowerInvariant(), @"fib(er|re)\s*glass|glass\s*wool|klaasvill", " ");

        /// <summary>
        /// Whether an object type names a wall (an IfcBuildingElementProxy exported for a wall), not something on
        /// one: "Wall", "Partition wall", but not "Wall cabinet", "Wall-mounted TV" or "Drywall ceiling".
        /// </summary>
        public static bool NamesAWall(string objectType)
        {
            string n = (objectType ?? "").ToLowerInvariant();
            if (!Regex.IsMatch(n, @"(?<![a-z])walls?(?![a-z\-])")) return false;
            return !Regex.IsMatch(n, @"mount|cabinet|\btv\b|lamp|light|luminaire|socket|outlet|switch|shelf|hung|sconce|clock|heater|radiator|ceiling|floor");
        }
    }
}
