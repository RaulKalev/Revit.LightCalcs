using System.Globalization;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;

namespace LightCalcs.Report
{
    /// <summary>The texts of the room-by-room report.</summary>
    public partial class ReportText
    {
        string L(string english, string estonian) => Language == ReportLanguage.Estonian ? estonian : english;

        // ---- What EN 12464-1 asks besides Em, U0 and UGR ----
        public string CritCylindrical => L("Cylindrical illuminance Em,z", "Silindriline valgustustihedus Em,z");
        public string CritWalls => L("Average on the walls", "Seinte keskmine");
        public string CritCeiling => L("Average on the ceiling", "Lae keskmine");
        public string TaskAreaNamed => L("Task area “{0}”", "Tööala „{0}”");
        public string SurfaceNamed => L("Calculation surface “{0}”", "Arvutuspind „{0}”");
        public string StairsNamed => L("Stairs “{0}”", "Trepp „{0}”");
        public string PartNamed(TaskAreaKind kind) => kind == TaskAreaKind.Surface ? SurfaceNamed : kind == TaskAreaKind.Stairs ? StairsNamed : TaskAreaNamed;
        public string SurroundingNamed => L("Around “{0}” (0.5 m)", "„{0}” ümbrus (0,5 m)");
        public string BackgroundNamed => L("Background of “{0}” (3 m)", "„{0}” taustaala (3 m)");
        public string SurfacesHeading => L("Faces, walls and ceiling", "Näod, seinad ja lagi");
        public string TaskAreasHeading => L("Task areas", "Tööalad");
        public string TaskAreaTitle => L("Task area", "Tööala");
        public string Surface => L("Calculation surface", "Arvutuspind");
        public string Stairs => L("Stairs", "Trepp");
        public string TaskAreaKindName(TaskAreaKind kind) => kind == TaskAreaKind.Surface ? Surface : kind == TaskAreaKind.Stairs ? Stairs : TaskAreaTitle;
        public string PartsHeading(bool surfaces, bool stairs) => surfaces && stairs ? L("Calculation surfaces and stairs", "Arvutuspinnad ja trepid")
            : stairs ? L("Stairs", "Trepid") : L("Calculation surfaces", "Arvutuspinnad");
        public string SurfaceHeight => L("Height", "Kõrgus");
        public string LowestLx => L("Lowest lx", "Väikseim lx");
        public string HighestLx => L("Highest lx", "Suurim lx");
        public string Steps(int treads, int landings)
        {
            string steps = treads == 1 ? L("1 tread", "1 aste") : string.Format(L("{0} treads", "{0} astet"), treads);
            string flat = landings == 1 ? L("1 landing", "1 podest") : string.Format(L("{0} landings", "{0} podesti"), landings);
            return landings == 0 ? steps : treads == 0 ? flat : steps + ", " + flat;
        }
        public string SurfacesPartNote => L(
            "Calculation surfaces show the light on one place, such as a desk. They are judged only by values entered for them, and the room is judged as without them.",
            "Arvutuspind näitab valgust ühel kohal, näiteks laual. Seda hinnatakse ainult talle endale sisestatud väärtuste järgi ja ruumi hinnatakse nii, nagu teda poleks.");
        public string StairsPartNote => L(
            "Stairs are calculated on their treads and landings, at the height of each one, and judged by the room's values besides the room's floor. The stair keeps the direct light off its own treads; the reflected light and the floor under the stair are calculated as if there were no stair.",
            "Trepp arvutatakse astmetel ja podestidel, igaüks oma kõrgusel, ja seda hinnatakse ruumi väärtuste järgi lisaks ruumi põrandale. Trepp varjab oma astmete eest otsevalgust; peegeldunud valgus ja trepialune põrand on arvutatud nii, nagu treppi poleks.");
        public string StairsPartNoteOutdoors => L(
            "Stairs are calculated on their treads and landings, at the height of each one, and judged by the area's values besides the ground. The ground under the stair is calculated as if there were no stair.",
            "Trepp arvutatakse astmetel ja podestidel, igaüks oma kõrgusel, ja seda hinnatakse ala väärtuste järgi lisaks maapinnale. Trepialune maapind on arvutatud nii, nagu treppi poleks.");
        public string StairsLeftOut => L(
            "{0}: {1} points above the room's ceiling were not calculated, so the stairs were not assessed. Enter the ceiling height of the stairwell.",
            "{0}: {1} punkti jäi ruumi laest kõrgemale ja arvutamata, seepärast treppi ei hinnatud. Sisesta trepikoja lae kõrgus.");
        public string PartsCaption(IEnumerable<TaskAreaKind> kinds)
        {
            var all = kinds.Distinct().OrderBy(k => (int)k).ToList();
            if (all.Count == 1 && all[0] == TaskAreaKind.Task) return TaskAreasCaption;
            if (all.Count == 1) return all[0] == TaskAreaKind.Stairs
                ? L("Treads and landings are outlined, with the average of the stairs; the square marks the lowest value.", "Astmed ja podestid on piiritletud ja juures on trepi keskmine; ruut näitab väikseima väärtuse kohta.")
                : L("Calculation surfaces are outlined with their average; the square marks the lowest value.", "Arvutuspinnad on piiritletud ja nende juures on keskmine; ruut näitab väikseima väärtuse kohta.");
            string list = !all.Contains(TaskAreaKind.Stairs) ? L("Task areas and calculation surfaces", "Tööalad ja arvutuspinnad")
                : all.Count == 3 ? L("Task areas, calculation surfaces and stairs", "Tööalad, arvutuspinnad ja trepid")
                : all[0] == TaskAreaKind.Task ? L("Task areas and stairs", "Tööalad ja trepid") : L("Calculation surfaces and stairs", "Arvutuspinnad ja trepid");
            return list + L(" are outlined with their average; the square marks the lowest value.", " on piiritletud ja nende juures on keskmine; ruut näitab väikseima väärtuse kohta.");
        }

        // ---- The same in emergency lighting ----
        public string ZonesTitle(bool stairs, bool risk) => !stairs ? risk ? ZonesHeadingHighRisk : ZonesHeading
            : risk ? L("Escape routes, stairs, open areas and high-risk task areas (EN 1838)", "Evakuatsiooniteed, trepid, avatud alad ja ohtlikud tööpiirkonnad (EN 1838)")
            : L("Escape routes, stairs and open areas (EN 1838)", "Evakuatsiooniteed, trepid ja avatud alad (EN 1838)");
        public string StairsZoneNote => L(
            "Stairs are judged as an escape route, on their treads and landings instead of the floor; the intensity limit holds in every direction (5.1.3). {0}.",
            "Treppi hinnatakse evakuatsiooniteena, põranda asemel astmetel ja podestidel; valgustugevuse piir kehtib igas suunas (p 5.1.3). {0}.");
        public string StairsZoneMethod => L(
            "Stairs: the points are along the front edge and the middle of every tread and over the landings, at their own height, without the borders that a route of the same width has. The treads and risers block light; steps without risers are taken as closed. Luminaires of the level above count when they hang over the stair.",
            "Trepid: punktid on iga astme esiserval ja keskel ning podestidel, nende endi kõrgusel, ilma äärteta, mis jäetakse välja ka sama laial teel. Astmed varjavad valgust; tõusuplaadita astmed loetakse kinnisteks. Ülemise korruse valgusti arvestatakse, kui see ripub trepi kohal.");
        public string SurfacesZoneNote => L(
            "Calculation surfaces show the direct light on one place, maintenance factor {0}. EN 1838 has no requirement for them, so there is no verdict.",
            "Arvutuspind näitab otsevalgust ühel kohal, hooldetegur {0}. EN 1838 neile nõuet ei sea, seepärast hinnangut pole.");

        public string WallsShort => L("Walls lx", "Seinad lx");
        public string CeilingShort => L("Ceiling lx", "Lagi lx");
        public string SurfacesNote => L(
            "Em,z is the average cylindrical illuminance {0:0.0#} m above the floor, which decides how well faces are seen. Walls are all walls of the room without glazing. Where a value is required, the uniformity (lowest : average) has to be at least 0.1 as well; it is in brackets.",
            "Em,z on keskmine silindriline valgustustihedus {0:0.0#} m kõrgusel põrandast, sellest sõltub, kui hästi on näod näha. Seinad on ruumi kõik seinad ilma klaaspindadeta. Kui väärtus on nõutud, peab ka ühtlus (min : keskmine) olema vähemalt 0,1; see on sulgudes.");
        public string TaskAreasNote => L(
            "In a room with task areas the average and the uniformity are judged on these, not over the whole room. The 0.5 m around a task area needs one step less light than the task and a uniformity of 0.4. The background area is the room's floor up to 3 m farther out, without other task areas and what is around them; it needs a third of what the surroundings need and a uniformity of 0.1 (EN 12464-1).",
            "Tööaladega ruumis hinnatakse keskmist ja ühtlust tööaladel, mitte kogu ruumis. Tööala ümber olev 0,5 m vajab ühe astme võrra vähem valgust kui tööala ja ühtlust 0,4. Taustaala on ruumi põrand kuni 3 m sellest edasi, ilma teiste tööalade ja nende ümbruseta; see vajab kolmandikku ümbruse nõudest ja ühtlust 0,1 (EN 12464-1).");
        public string TaskAreasCaption => L("Task areas are outlined with their average; the square marks the lowest value.", "Tööalad on piiritletud ja nende juures on keskmine; ruut näitab väikseima väärtuse kohta.");
        public string OlderRoomsReason => L(
            "Rooms were not fully assessed, because the result is from a version that did not calculate the cylindrical illuminance, walls, ceiling and background areas. Calculate again.",
            "Ruume ei hinnatud täielikult, sest tulemus on versioonist, mis ei arvutanud silindrilist valgustustihedust, seinu, lage ega taustaalasid. Arvuta uuesti.");
        public string SurfaceMethod => L(
            "The cylindrical illuminance is the average on vertical planes in all directions at each grid point's place, at eye height, from direct and reflected light. The averages of the walls and the ceiling are taken over their small patches by area. Task areas and their surroundings have calculation points of their own, at most 0.25 m apart; those of the background areas are on the floor, at most 0.43 m apart and up to the walls.",
            "Silindriline valgustustihedus on iga arvutuspunkti kohal silmade kõrgusel igas suunas vaatavate vertikaalpindade keskmine otse- ja peegeldunud valgusest. Seinte ja lae keskmine on võetud nende väikeste pindade järgi, pindalaga kaalutult. Tööaladel ja nende ümbruses on oma arvutuspunktid, kõige rohkem 0,25 m vahega; taustaalade punktid on põrandal, kõige rohkem 0,43 m vahega ja kuni seinteni.");

        // ---- Light scenes ----
        public string LightScenes => L("Light scenes", "Valgusstseenid");
        public string LightScene => L("Light scene", "Valgusstseen");
        public string LuminaireGroup => L("Luminaire group", "Valgustigrupp");
        public string OtherLuminaires => L("Other luminaires", "Muud valgustid");
        public string ScenePlanCaption => L("{0}: {1} at a height of {2:0.0#} m.", "{0}: {1} kõrgusel {2:0.0#} m.");
        public string LightScenesNote => L(
            "The levels are the share of its light that each group gives; a dimmer's control signal and the power can differ from it. UGR max is the highest value at the points, for new luminaires, and is for information: the limits of EN 12464-1 are for the tabular method at full light.",
            "Tase näitab, kui suure osa oma valgusest grupp annab; hämardi juhtsignaal ja võimsus võivad sellest erineda. UGR max on suurim väärtus punktides uute valgustitega ja on teadmiseks: EN 12464-1 piirid käivad tabelimeetodi kohta täisvalgusel.");
        public string ScenesNoFactor => L("The scenes are not judged, because no maintenance factor was entered.", "Stseene ei hinnatud, sest hooldetegurit ei sisestatud.");
        public string ScenesNotCalculated => L("Calculate the area again to see these scenes; its groups were made or changed after the calculation: {0}.", "Nende stseenide nägemiseks arvuta ala uuesti; grupid tehti või neid muudeti pärast arvutust: {0}.");

        public string Contacts => L("Contacts", "Kontaktid");
        public string Designer => L("Lighting design", "Valgustusprojekt");
        public string Address => L("Address", "Aadress");
        public string Site => L("Site", "Objekt");
        public string Phone => L("Phone", "Telefon");
        public string Email => L("E-mail", "E-post");
        public string Person => L("Name", "Nimi");
        public string Images => L("Images", "Pildid");

        public string LuminaireList => L("Luminaire list", "Valgustite loend");
        public string DataSheets => L("Product data sheets", "Toodete andmelehed");
        public string Pieces => L("Pcs.", "Tk");
        public string Manufacturer => L("Manufacturer", "Tootja");
        public string ArticleNumber => L("Article no.", "Artikli nr");
        public string ArticleName => L("Article name", "Artikli nimi");
        public string Efficacy => L("Efficacy", "Valgusviljakus");
        public string TotalFlux => L("Total luminous flux", "Valgusvoog kokku");
        public string TotalPower => L("Total power", "Võimsus kokku");
        public string Power => L("Power P", "Võimsus P");
        public string LuminaireFlux => L("Luminous flux Φ", "Valgusvoog Φ");
        public string Equipment => L("Lamp", "Valgusallikas");
        public string ColorTemperature => L("Colour temperature", "Värvsustemperatuur");
        public string ColorRendering => L("Colour rendering", "Värviesitus");
        public string LightOutputRatio => L("Light output ratio", "Valgusti kasutegur");
        public string LuminousOpening => L("Luminous opening", "Valgusava");
        public string DownwardShare => L("Light downwards", "Valgust alla");
        public string ModelType => L("Type in the model", "Tüüp mudelis");
        public string MissingPower => L("The photometric file of these types gives no power, so power, efficacy and power density leave them out or are not given: {0}.",
            "Nende tüüpide valgusjaotuse failis pole võimsust, seega on võimsus, valgusviljakus ja erivõimsus nendeta või andmata: {0}.");
        public string ListGlareNote => L("UGR: tabular method in a room 4H × 8H (H = height above the eyes), reflectances 70 / 50 / 20 %, the higher of the two viewing directions.",
            "UGR: tabelimeetod ruumis 4H × 8H (H = kõrgus silmadest), peegeldustegurid 70 / 50 / 20 %, kahest vaatesuunast suurem.");
        public string GlareTableHeading => L("UGR table", "UGR tabel");
        public string GlareTableNote => L("Tabular method, spacing 0.25 H. X across, Y along the view; H: height above the eyes. Across, along: the luminaire's length.",
            "Tabelimeetod, vahe 0,25 H. X on vaatega risti, Y piki; H: kõrgus silmadest. Risti, piki: valgusti pikisuund vaate suhtes.");
        public string RoomCount(int n) => n.ToString(CultureInfo.InvariantCulture) + " " + (n == 1 ? L("room", "ruum") : L("rooms", "ruumi"));
        public string Crosswise => L("Across", "Risti");
        public string Endwise => L("Along", "Piki");
        public string RoomSize => L("Room X × Y", "Ruum X × Y");
        public string ReflectancesShort => L("Ceiling / walls / floor %", "Lagi / seinad / põrand %");
        public string NoGlareTable => L("No UGR table: the file gives no size for the luminous opening.", "UGR tabelit pole: failis pole valgusava mõõte.");
        public string NoPhotometry => L("No photometric data", "Valgusjaotuse andmeid pole");

        public string RoomSummary => L("Summary", "Kokkuvõte");
        public string ResultsHeading => L("Results", "Tulemused");
        public string GroundArea => L("Ground area", "Põhipind");
        public string ClearanceHeight => L("Clearance height", "Ruumi kõrgus");
        public string MountingHeight => L("Mounting height", "Paigalduskõrgus");
        public string WorkingPlaneHeight => L("Height of the working plane", "Töötasandi kõrgus");
        public string WallZone => L("Wall zone", "Ääretsoon");
        public string WorkingPlaneName => L("Working plane", "Töötasand");
        public string FloorPlane => L("Calculation plane", "Arvutustasand");
        public string Symbol => L("Symbol", "Tähis");
        public string CalculatedValue => L("Calculated", "Arvutatud");
        public string Required => L("Required", "Nõutav");
        public string Check => L("Check", "Kontroll");
        public string Index => L("Index", "Indeks");
        public string PowerDensity => L("Power density", "Erivõimsus");
        public string GlareAtPoints => L("Glare at the points", "Pimestus punktides");
        public string GlareTabular => L("Glare valuation", "Pimestuse hinnang");
        public string GlareTabularNote => L("({0}) Tabular method for a rectangular room of {1:0.00} m × {2:0.00} m, luminaire spacing 0.25 H; the highest of the room's luminaire types, rounded to a whole number.",
            "({0}) Tabelimeetod ristkülikukujulises ruumis {1:0.00} m × {2:0.00} m, valgustite vahe 0,25 H; ruumi valgustitüüpidest suurim, ümardatud täisarvuni.");
        public string GlarePointsNote => L("({0}) The highest value at the calculation points at eye height; for information, not judged.", "({0}) Suurim väärtus arvutuspunktides silmade kõrgusel; teadmiseks, selle järgi ei hinnata.");
        public string Space => L("Space", "Ruum");
        public string Energy => L("Energy estimate", "Energiakulu hinnang");
        public string EnergyNote => L("({0}) Installed power × {1:0.#} h per year, the operating hours the author entered; no control or daylight is taken into account.",
            "({0}) Paigaldatud võimsus × {1:0.#} h aastas, koostaja sisestatud kasutusaeg; juhtimist ega päevavalgust ei arvestata.");
        public string PerYear => L("kWh/a", "kWh/a");
        public string UtilisationProfile => L("Utilisation profile", "Kasutamisprofiil");
        public string SummaryPlanCaption => L("{0}. The dashed line is the edge of the calculation area.", "{0}. Kriipsjoon on arvutusala piir.");

        public string LayoutPlan => L("Luminaire layout plan", "Valgustite asendiskeem");
        public string LayoutCaption => L("Luminaires to scale with their numbers. X and Y start at the lower left corner of the room.", "Valgustid mõõtkavas koos numbritega. X ja Y algavad ruumi vasakust alumisest nurgast.");
        public string Arrangement => L("Arrangement", "Paigutus");
        public string ArrangementGrid => L("regular grid", "korrapärane võrk");
        public string DirectionX => L("X-direction", "X-suund");
        public string DirectionY => L("Y-direction", "Y-suund");
        public string DirectionText => L("{0} pcs., centre to centre {1:0.000} m", "{0} tk, keskmest keskmeni {1:0.000} m");
        public string DirectionOne => L("1 pc.", "1 tk");
        public string LuminaireNumber => L("Luminaire", "Valgusti");
        public string LayoutNote => L("X and Y are measured from the lower left corner of the room (its smallest X and Y), the height from its floor. Angle 0° = +X, counter-clockwise.",
            "X ja Y on mõõdetud ruumi vasakust alumisest nurgast (väikseim X ja Y), kõrgus põrandast. Nurk 0° = +X, vastupäeva.");
        public string Angle => L("Angle", "Nurk");

        public string Scenes => L("3D views", "3D-vaated");
        public string SceneInside => L("View into the room.", "Vaade ruumi.");
        public string SceneAbove => L("View from above; the ceiling and the nearest walls are left out.", "Vaade ülalt; lagi ja lähimad seinad on ära jäetud.");
        public string SceneLightNote => L("The brightness follows the calculated light and the reflectances; colours and the shape of the luminaires are only indicative, and furniture is not shown.",
            "Heledus tuleneb arvutatud valgusest ja peegeldusteguritest; värvid ja valgustite kuju on tinglikud ning mööblit ei näidata.");
        public string SceneDirectNote => L("The brightness follows the calculated direct light, without reflections, so real rooms look brighter; colours and the shape of the luminaires are only indicative.",
            "Heledus tuleneb arvutatud otsesest valgusest ilma peegeldusteta, seega paistab tegelik ruum heledam; värvid ja valgustite kuju on tinglikud.");
        public string SceneColours => L("Illuminance on the floor, walls and ceiling themselves, not on the calculation plane, so it differs from the values in the tables. The surface with contour lines is the calculation plane.",
            "Valgustustihedus põrandal, seintel ja laes endil, mitte arvutustasandil, seega erineb see tabelite väärtustest. Samajoontega pind on arvutustasand.");
        public string NoScene => L("No 3D view: {0}", "3D-vaadet pole: {0}");

        public string CalculationObjects => L("Calculation objects", "Arvutuse objektid");
        public string Properties => L("Object", "Objekt");
        public string Total => L("Total", "Kokku");
        public string ObjectsMark => L("The framed index names the calculation objects.", "Raamitud tähis näitab arvutuse objekte.");
        public string ObjectsCaption => L("Where the calculation objects lie.", "Arvutuse objektide asukohad.");
        public string HighestGlare => L("Highest UGR", "Suurim UGR");
        public string GlarePlane => L("UGR surface", "UGR pind");
        public string GlareObjectNote => L("Eye height {0:0.0#} m, viewing directions along and across the longest wall (4, step 90°). Highest UGR at X {1:0.00} m, Y {2:0.00} m of the room.",
            "Silmade kõrgus {0:0.0#} m, vaatesuunad piki ja risti pikimat seina (4, samm 90°). Suurim UGR on ruumi punktis X {1:0.00} m, Y {2:0.00} m.");
        public string ObjectNote => L("Ē = average, Uo (g1) = Emin / Ē, g2 = Emin / Emax. Height {0:0.0#} m, wall zone {1:0.0#} m, grid {2:0.0#} m, {3} points.",
            "Ē = keskmine, Uo (g1) = Emin / Ē, g2 = Emin / Emax. Kõrgus {0:0.0#} m, ääretsoon {1:0.0#} m, võrgu samm {2:0.0#} m, {3} punkti.");
        public string AreaOverview => L("Overview: {0}", "Ülevaade: {0}");
        public string Storey => L("Storey: {0}", "Korrus: {0}");

        public string Glossary => L("Glossary", "Sõnastik");

        /// <summary>Terms of the report with explanations in our own words.</summary>
        public KeyValuePair<string, string>[] GlossaryTerms
        {
            get
            {
                KeyValuePair<string, string> G(string en, string enText, string et, string etText) =>
                    Language == ReportLanguage.Estonian ? new KeyValuePair<string, string>(et, etText) : new KeyValuePair<string, string>(en, enText);
                return new[]
                {
                    G("Average illuminance Ē, Em", "Mean of the illuminance at all points of a surface, in lux (lx).",
                      "Keskmine valgustustihedus Ē, Em", "Valgustustiheduse keskmine pinna kõigis punktides, luksides (lx)."),
                    G("Clearance height", "Height from the finished floor to the ceiling.",
                      "Ruumi kõrgus", "Kõrgus valmis põrandast laeni."),
                    G("Colour rendering (CRI, Ra)", "How true colours look under a light source, compared with a reference light. 100 is the highest.",
                      "Värviesitus (CRI, Ra)", "Kui loomulikud paistavad värvid valgusallika all, võrreldes etalonvalgusega. Suurim väärtus on 100."),
                    G("Colour temperature (CCT)", "The tint of white light in kelvin. Low values look warm, high values cool.",
                      "Värvsustemperatuur (CCT)", "Valge valguse toon kelvinites. Väike väärtus on soe, suur väärtus külm toon."),
                    G("Efficacy", "Luminous flux of the luminaire divided by its power, in lm/W.",
                      "Valgusviljakus", "Valgusti valgusvoog jagatud selle võimsusega, lm/W."),
                    G("g2", "Lowest illuminance of a surface divided by the highest.",
                      "g2", "Pinna väikseima ja suurima valgustustiheduse suhe."),
                    G("LENI", "Lighting Energy Numeric Indicator: the lighting's energy in a year per square metre of floor (EN 15193-1).",
                      "LENI", "Valgustuse energiatarbe arvnäitaja: valgustuse aastane energiakulu põranda ruutmeetri kohta (EN 15193-1)."),
                    G("Light output ratio", "Share of the lamp's light that leaves the luminaire.",
                      "Valgusti kasutegur", "Kui suur osa lambi valgusest valgustist väljub."),
                    G("Power density", "Installed lighting power per square metre, also given per 100 lx of average illuminance.",
                      "Erivõimsus", "Valgustuse paigaldatud võimsus ruutmeetri kohta; antud ka 100 lx keskmise valgustustiheduse kohta."),
                    G("Luminous flux Φ", "All the light a source gives, in lumens (lm).",
                      "Valgusvoog Φ", "Kogu valgus, mida allikas annab, luumenites (lm)."),
                    G("Luminous intensity I", "Light sent in one direction, in candelas (cd). The polar curve shows it for every angle.",
                      "Valgustugevus I", "Ühes suunas kiiratav valgus, kandelades (cd). Polaarkõver näitab seda iga nurga all."),
                    G("Maintenance factor", "Allowance for dirt and ageing: the value the installation keeps, divided by its value when new.",
                      "Hooldetegur", "Arvestab määrdumist ja vananemist: väärtus, mille paigaldis säilitab, jagatud uue paigaldise väärtusega."),
                    G("Mounting height", "Height of the luminaire above the floor.",
                      "Paigalduskõrgus", "Valgusti kõrgus põrandast."),
                    G("Reflectance", "Share of the light falling on a surface that it sends back.",
                      "Peegeldustegur", "Kui suure osa pinnale langevast valgusest pind tagasi peegeldab."),
                    G("RG", "Scale of the disability glare from luminaires outdoors: the lower, the less glare.",
                      "RG", "Välisvalgustite pimestava räiguse mõõt: mida väiksem, seda vähem pimestab."),
                    G("RUL", "Share of the luminaires' light that goes above the horizontal as they are mounted.",
                      "RUL", "See osa valgustite valgusest, mis läheb paigaldusasendis horisontaalist ülespoole."),
                    G("UGR", "Scale of the discomfort glare from luminaires: the lower, the less glare. The UGR table gives it for standard rooms.",
                      "UGR", "Valgustite ebamugavuspimestuse mõõt: mida väiksem, seda vähem pimestab. UGR tabel annab selle tüüpruumide kohta."),
                    G("Uniformity Uo (g1)", "Lowest illuminance of a surface divided by its average.",
                      "Ühtlus Uo (g1)", "Pinna väikseima ja keskmise valgustustiheduse suhe."),
                    G("Wall zone", "Strip along the walls that is left out of the working plane.",
                      "Ääretsoon", "Riba seinte ääres, mis jäetakse töötasandist välja."),
                    G("Working plane", "Imaginary surface at the height where the work is done, on which the illuminance is calculated.",
                      "Töötasand", "Mõtteline pind kõrgusel, kus tööd tehakse; sellel arvutatakse valgustustihedus.")
                };
            }
        }
    }
}
