namespace LightCalcs.Report
{
    /// <summary>The texts of outdoor areas (EN 12464-2).</summary>
    public partial class ReportText
    {
        public string LightingExterior => L("Outdoor (EN 12464-2), direct light only", "Välisvalgustus (EN 12464-2), ainult otsevalgus");
        public string CritRg => L("Glare rating RG", "Räigustegur RG");
        public string CritRul => L("Light upwards RUL", "Üles suunduv valgus RUL");
        public string SurroundingNamedOutdoors => L("Around “{0}” (2 m)", "„{0}” ümbrus (2 m)");
        public string GroundReflectance => L("Ground reflectance (for RG)", "Maapinna peegeldustegur (RG jaoks)");
        public string EyeHeightRg => L("Eye height (RG)", "Silmade kõrgus (RG)");
        public string EnvironmentalZone => L("Environmental zone", "Keskkonnatsoon");
        public string NotChosen => L("not chosen", "valimata");
        public string OutdoorPart => L("Outdoor area", "Välisala");
        public string GroundName => L("Ground", "Maapind");
        public string OutdoorHeading => L("Outdoor lighting (EN 12464-2)", "Välisvalgustus (EN 12464-2)");
        public string OutdoorNote => L(
            "Em is the average illuminance at the calculation height, U0 its lowest value divided by the average. Maintenance factor {0}. The required values were chosen or entered by the author.",
            "Em on valgustustiheduse keskmine arvutuskõrgusel, U0 selle väikseima väärtuse ja keskmise suhe. Hooldetegur {0}. Nõutud väärtused valis või sisestas koostaja.");
        public string OutdoorGlareNote => L(
            "RG is the highest value at the grid points: eye height {0:0.0#} m, line of sight 2° below the horizontal, eight directions every 45°, ground reflectance {1:0.#} %, luminaires as new. RUL is the share of the luminaires' light that goes above the horizontal as they are mounted.",
            "RG on suurim väärtus arvutuspunktides: silmade kõrgus {0:0.0#} m, vaatesuund 2° allapoole horisontaali, kaheksa suunda iga 45° järel, maapinna peegeldustegur {1:0.#} %, valgustid uuena. RUL on see osa valgustite valgusest, mis läheb paigaldusasendis horisontaalist ülespoole.");
        public string OutdoorNotChecked => L(
            "Not checked: light on neighbouring windows and properties, the intensity of the luminaires towards them, the luminance of facades and signs, glare for passing traffic (TI).",
            "Kontrollimata: naaberkinnistutele ja akendele langev valgus, valgustite valgustugevus nende suunas, fassaadide ja siltide heledus, räigus mööduvale liiklusele (TI).");
        public string OutdoorColourRendering => L("Colour rendering of at least Ra {0} is required as well; check it from the luminaire's data sheet.",
            "Nõutud on ka värviesitus vähemalt Ra {0}; kontrolli seda valgusti andmelehelt.");
        public string OutdoorTaskAreasNote => L(
            "In an area with task areas the average and the uniformity are judged on these, not over the whole area. The 2 m around a task area needs less light than the task and a uniformity of 0.1; for tasks under 50 lx no illuminance is set for it (EN 12464-2).",
            "Tööaladega välisalal hinnatakse keskmist ja ühtlust tööaladel, mitte kogu alal. Tööala ümber olev 2 m vajab vähem valgust kui tööala ja ühtlust 0,1; alla 50 lx tööala puhul ümbruse valgustustihedust ette ei nähta (EN 12464-2).");
        public string PlanCaptionOutdoorGlare => L("{0} at eye height {1:0.0#} m, the highest of eight directions. Colour range P2–P98.",
            "{0} silmade kõrgusel {1:0.0#} m, suurim kaheksast vaatesuunast. Värviskaala P2–P98.");
        public string RequiredIntroOutdoors => L(
            "The outdoor areas are compared with the values the author chose or entered (from EN 12464-2 or the project's brief).",
            "Välisalasid võrreldi väärtustega, mille koostaja valis või sisestas (EN 12464-2 või lähteülesande järgi).");
        public string OutdoorNotAssessedText(RoomNotAssessedReason reason) =>
            reason == RoomNotAssessedReason.NoRequirements ? L("The area was not assessed because no required values were entered.", "Ala ei hinnatud, sest nõutud väärtusi pole sisestatud.")
            : reason == RoomNotAssessedReason.NoMaintenanceFactor ? L("The area was not assessed because no maintenance factor was entered. The required average is a maintained value.",
                "Ala ei hinnatud, sest hooldetegur on sisestamata. Nõutud keskmine on hooldeväärtus.")
            : reason == RoomNotAssessedReason.Outdated ? L("The area was not assessed because its inputs changed after it was calculated.", "Ala ei hinnatud, sest selle sisendeid on pärast arvutust muudetud.")
            : reason == RoomNotAssessedReason.NoValues ? L("The area was not fully assessed because not every point has a value.", "Ala ei hinnatud täielikult, sest kõigis punktides pole väärtust.") : "";

        // Compute/ExteriorLightingEngine: keep in step with what it does
        public string[] OutdoorMethodParagraphs => new[]
        {
            L("Outdoor lighting: the horizontal illuminance is the direct light of all luminaires. Each luminaire's intensity comes from its IES or LDT file, and the luminaire is split into small parts over its luminous opening. Light reflected by facades and the ground is not counted, so the real values are a little higher. The ground is level; trees, vehicles and the luminaires' own shadows are not taken into account.",
              "Välisvalgustus: horisontaalne valgustustihedus on kõigi valgustite otsevalgus. Iga valgusti valgustugevus on võetud selle IES- või LDT-failist ning valgusti on jagatud väikesteks osadeks üle valgusava. Fassaadidelt ja maapinnalt peegelduvat valgust ei arvestata, seega on tegelikud väärtused veidi suuremad. Maapind on tasane; puid, sõidukeid ja valgustite endi varje ei arvestata."),
            L("Walls block light up to their height, and one without a height at any height. Closed wall outlines inside the area are buildings: there are no calculation points in them.",
              "Seinad varjavad valgust oma kõrguse ulatuses, kõrguseta sein igal kõrgusel. Suletud seinapiirjooned ala sees on hooned: nende sees arvutuspunkte pole."),
            L("The glare rating RG is calculated by the CIE's method, RG = 27 + 24 log10(Lvl / Lve^0.9). The veiling luminance of the luminaires Lvl is the sum of 10 E / Θ² over all of them, where E is the illuminance at the eye across the line of sight and Θ the angle between the line of sight and the luminaire in degrees (at least 1.5°). That of the surroundings Lve comes from the area's average illuminance as new and the ground's reflectance. The highest of all points and directions is judged, not rounded. Values below 10 are given as “≤\u00a010”.",
              "Räigustegur RG on arvutatud CIE meetodiga, RG = 27 + 24 log10(Lvl / Lve^0,9). Valgustite loorheledus Lvl on summa 10 E / Θ² üle kõigi valgustite, kus E on valgustustihedus silmal risti vaatesuunaga ja Θ vaatesuuna ja valgusti vaheline nurk kraadides (vähemalt 1,5°). Ümbruse loorheledus Lve tuleb ala keskmisest valgustustihedusest uue paigaldisega ja maapinna peegeldustegurist. Hinnatakse kõigi punktide ja suundade suurimat väärtust, ümardamata. Alla 10 väärtused on antud kujul „≤\u00a010”."),
            L("The share of the light upwards is worked out from the luminaires' light distributions at the tilt they are mounted, and rounded to 0.1 %.",
              "Üles suunduva valguse osa on leitud valgustite valgusjaotusest nende paigalduskaldega ja ümardatud 0,1 protsendini.")
        };
        public string OutdoorMethodWithFactor => L("The illuminances of outdoor areas are multiplied by the maintenance factor named with the area.",
            "Välisalade valgustustihedused on korrutatud ala juures märgitud hooldeteguriga.");

        public string OutdoorLayoutCaption => L("Luminaires to scale with their numbers. X and Y start at the lower left corner of the area.", "Valgustid mõõtkavas koos numbritega. X ja Y algavad ala vasakust alumisest nurgast.");
        public string OutdoorLayoutNote => L("X and Y are measured from the lower left corner of the area (its smallest X and Y), the height from the ground to the light. Angle 0° = +X, counter-clockwise. Tilt 0° = straight down, 90° = level.",
            "X ja Y on mõõdetud ala vasakust alumisest nurgast (väikseim X ja Y), kõrgus maapinnast valguseni. Nurk 0° = +X, vastupäeva. Kalle 0° = otse alla, 90° = horisontaalne.");
        public string SceneOutdoors => L("View from above; the nearest walls are left out.", "Vaade ülalt; lähimad seinad on ära jäetud.");
        public string SceneOutdoorNote => L("The brightness follows the calculated direct light, without reflections; colours and the shape of the luminaires are only indicative.",
            "Heledus tuleneb arvutatud otsesest valgusest ilma peegeldusteta; värvid ja valgustite kuju on tinglikud.");
        public string SceneOutdoorColours => L("Illuminance on the ground and the walls themselves. The surface with contour lines is the calculation plane.",
            "Valgustustihedus maapinnal ja seintel. Samajoontega pind on arvutustasand.");
        public string MountingPole => L("Pole", "Post");
        public string MountingTilt => L("{0}, tilt {1:0.#}°", "{0}, kalle {1:0.#}°");
        public string MountingAbove => L("{0}, light {1:0.##} m above the insertion point", "{0}, valgus {1:0.##} m sisestuspunktist kõrgemal");
        public string Tilt => L("Tilt", "Kalle");
        public string HighestRg => L("Highest RG", "Suurim RG");
        public string RgPlane => L("RG surface", "RG pind");
        public string RgObjectNote => L("Eye height {0:0.0#} m, eight viewing directions every 45° from the longest side, 2° below the horizontal. Highest RG at X {1:0.00} m, Y {2:0.00} m of the area.",
            "Silmade kõrgus {0:0.0#} m, kaheksa vaatesuunda iga 45° järel alates pikimast küljest, 2° allapoole horisontaali. Suurim RG on ala punktis X {1:0.00} m, Y {2:0.00} m.");
    }
}
