using System.Globalization;
using System.Collections.Generic;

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
        public string SurroundingNamed => L("Around “{0}” (0.5 m)", "„{0}” ümbrus (0,5 m)");
        public string SurfacesHeading => L("Faces, walls and ceiling", "Näod, seinad ja lagi");
        public string TaskAreasHeading => L("Task areas", "Tööalad");
        public string TaskAreaTitle => L("Task area", "Tööala");
        public string SurroundingTitle => L("Around it lx", "Ümbrus lx");
        public string WallsShort => L("Walls lx", "Seinad lx");
        public string CeilingShort => L("Ceiling lx", "Lagi lx");
        public string SurfacesNote => L(
            "Em,z is the average cylindrical illuminance {0:0.0#} m above the floor, which decides how well faces are seen. Walls are all walls of the room without glazing. Where a value is required, the uniformity (lowest : average) has to be at least 0.1 as well; it is in brackets.",
            "Em,z on keskmine silindriline valgustustihedus {0:0.0#} m kõrgusel põrandast, sellest sõltub, kui hästi on näod näha. Seinad on ruumi kõik seinad ilma klaaspindadeta. Kui väärtus on nõutud, peab ka ühtlus (min : keskmine) olema vähemalt 0,1; see on sulgudes.");
        public string TaskAreasNote => L(
            "In a room with task areas the average and the uniformity are judged on these, not over the whole room. The 0.5 m around a task area needs one step less light than the task and a uniformity of 0.4 (EN 12464-1). The background area farther out was not judged.",
            "Tööaladega ruumis hinnatakse keskmist ja ühtlust tööaladel, mitte kogu ruumis. Tööala ümber olev 0,5 m vajab ühe astme võrra vähem valgust kui tööala ja ühtlust 0,4 (EN 12464-1). Kaugemat taustaala ei hinnatud.");
        public string TaskAreasCaption => L("Task areas are outlined with their average; the square marks the lowest value.", "Tööalad on piiritletud ja nende juures on keskmine; ruut näitab väikseima väärtuse kohta.");
        public string OlderRoomsReason => L(
            "Rooms were not fully assessed, because the result is from a version that did not calculate the cylindrical illuminance, walls and ceiling. Calculate again.",
            "Ruume ei hinnatud täielikult, sest tulemus on versioonist, mis ei arvutanud silindrilist valgustustihedust, seinu ega lage. Arvuta uuesti.");
        public string SurfaceMethod => L(
            "The cylindrical illuminance is the average on vertical planes in all directions at each grid point's place, at eye height, from direct and reflected light. The averages of the walls and the ceiling are taken over their small patches by area. Task areas and their surroundings have calculation points of their own, at most 0.25 m apart.",
            "Silindriline valgustustihedus on iga arvutuspunkti kohal silmade kõrgusel igas suunas vaatavate vertikaalpindade keskmine otse- ja peegeldunud valgusest. Seinte ja lae keskmine on võetud nende väikeste pindade järgi, pindalaga kaalutult. Tööaladel ja nende ümbruses on oma arvutuspunktid, kõige rohkem 0,25 m vahega.");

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
