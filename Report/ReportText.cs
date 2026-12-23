using LightCalcs.Domain;

namespace LightCalcs.Report
{
    /// <summary>Every text the report prints, in English or Estonian.</summary>
    public partial class ReportText
    {
        public readonly ReportLanguage Language;

        public ReportText(ReportLanguage language)
        {
            Language = language;
            bool et = language == ReportLanguage.Estonian;

            ReportTitle = et ? "Valgustuse arvutusaruanne" : "Lighting calculation report";
            ReportSubtitle = et ? "Arvutusvõrgu tulemused ruumide kaupa" : "Grid results per room";
            Contents = et ? "Sisukord" : "Contents";
            PageOf = et ? "Lk {0} / {1}" : "Page {0} of {1}";
            Project = et ? "Projekt" : "Project";
            ProjectNumber = et ? "Projekti number" : "Project number";
            Client = et ? "Tellija" : "Client";
            Company = et ? "Ettevõte" : "Company";
            Author = et ? "Koostaja" : "Prepared by";
            CheckedBy = et ? "Kontrollis" : "Checked by";
            Revision = et ? "Versioon" : "Revision";
            Date = et ? "Kuupäev" : "Date";
            Description = et ? "Kirjeldus" : "Description";
            Model = et ? "Mudel" : "Model";
            AreasInReport = et ? "Aruandes olevad alad" : "Areas in this report";
            CoverNote = et
                ? "Koostatud LightCalcs Revit lisandmooduliga. Tulemused sõltuvad iga ala juures märgitud arvutusmootorist ja sisestatud andmetest."
                : "Made with the LightCalcs Revit plugin. Results depend on the calculation engine named with each area and on the input data.";

            Summary = et ? "Kokkuvõte" : "Summary";
            SummaryIntro = et
                ? "Ruumide põhitulemused. Keskmine on punktide väärtuste aritmeetiline keskmine arvutuskõrgusel."
                : "Main results per room. Means are arithmetic means of the grid values at the calculation height.";
            SummaryIntroOutdoors = et
                ? "Alade põhitulemused. Keskmine on punktide väärtuste aritmeetiline keskmine arvutuskõrgusel."
                : "Main results per area. Means are arithmetic means of the grid values at the calculation height.";
            Area = et ? "Ala" : "Area";
            Room = et ? "Ruum" : "Room";
            FloorArea = et ? "Pind m²" : "Area m²";
            Volume = et ? "Maht m³" : "Volume m³";
            Luminaires = et ? "Valgustid" : "Luminaires";
            Points = et ? "Punktid" : "Points";
            Mean = et ? "Keskmine" : "Mean";
            Min = "Min";
            Max = "Max";
            Spread = et ? "Hajuvus" : "Spread";
            P10 = "P10";
            P90 = "P90";
            Result = et ? "Tulemus" : "Result";
            Pass = et ? "Vastab" : "Pass";
            Fail = et ? "Ei vasta" : "Fail";
            NotAssessed = et ? "Ei hinnatud" : "Not assessed";
            NoCriteria = et ? "Nõudeid pole" : "No criteria";
            AreaSummaryLine = et
                ? "{0} ruumi: {1} vastab, {2} ei vasta, {3} hindamata."
                : "{0} rooms: {1} pass, {2} fail, {3} not assessed.";
            AreaSummaryLineOne = et
                ? "1 ruum: {1} vastab, {2} ei vasta, {3} hindamata."
                : "1 room: {1} pass, {2} fail, {3} not assessed.";
            AreaSummaryLineOutdoors = et
                ? "Välisalasid {0}: {1} vastab, {2} ei vasta, {3} hindamata."
                : "Outdoor areas {0}: {1} pass, {2} fail, {3} not assessed.";

            AreaHeading = et ? "Ala: {0}" : "Area: {0}";
            Level = et ? "Korrus" : "Level";
            Calculated = et ? "Arvutatud" : "Calculated";
            Engine = et ? "Arvutusmootor" : "Calculation engine";
            Receivers = et ? "Arvutuspunkte" : "Calculation points";
            RoomsCount = et ? "Ruume" : "Rooms";
            GroupFilter = et ? "Valgustite grupp" : "Luminaire group";
            AllGroups = et ? "Kõik (A ja B)" : "All (A and B)";
            Outdated = et
                ? "Tähelepanu: ala sisendeid on pärast arvutust muudetud. Tulemused ei pruugi kehtida — arvuta ala uuesti."
                : "Note: this area's inputs changed after it was calculated. The results may be out of date; run the area again.";
            NotCalculated = et ? "Ala pole arvutatud." : "This area has not been calculated.";
            Notes = et ? "Märkused" : "Notes";
            PlanCaption = et ? "{0} arvutuskõrgusel {1:0.0#} m." : "{0} at calculation height {1:0.0#} m.";
            IsolinesCaption = et ? " Samajooned: {0}." : " Contour lines: {0}.";

            Inputs = et ? "Lähteandmed" : "Inputs";
            GridSpacing = et ? "Arvutusvõrgu samm" : "Grid spacing";
            ReceiverHeight = et ? "Arvutuskõrgus" : "Calculation height";
            BoundaryOffset = et ? "Kaugus piirist" : "Offset from boundary";

            Walls = et ? "Seinad" : "Walls";
            LineStyle = et ? "Joonestiil" : "Line style";
            WallType = et ? "Seinatüüp" : "Wall type";
            Height = et ? "Kõrgus" : "Height";
            Segments = et ? "Lõike" : "Segments";
            Length = et ? "Pikkus" : "Length";
            FullHeight = et ? "täiskõrgus" : "full";
            Obstacle = et ? "takistus" : "obstacle";
            NoWalls = et ? "Seinu pole." : "No walls.";

            LuminaireTypes = et ? "Valgustitüübid" : "Luminaire types";
            LuminairePositions = et ? "Valgustite asukohad" : "Luminaire positions";
            FamilyType = et ? "Perekond : tüüp" : "Family : type";
            Count = et ? "Arv" : "Count";
            Mounting = et ? "Paigaldus" : "Mounting";
            LightFile = et ? "Valgusjaotuse fail" : "Photometric file";
            MountingCeiling = et ? "Lagi" : "Ceiling";
            MountingWall = et ? "Sein" : "Wall";
            Id = "ID";
            Type = et ? "Tüüp" : "Type";
            Rotation = et ? "Suund" : "Rotation";
            Down = et ? "alla" : "down";
            Group = et ? "Grupp" : "Group";
            LuminaireTableNote = et
                ? "X ja Y on projekti koordinaadid meetrites; kõrgus on korruse kohal. Suund 0° = +X, vastupäeva."
                : "X and Y are project coordinates in metres; height is above the level. Rotation 0° = +X, counter-clockwise.";
            LinkedLuminaireNote = et ? "* Valgusti on lingitud mudelis." : "* The luminaire is in a linked model.";
            NoLuminaires = et ? "Valgusteid pole." : "No luminaires.";

            RoomResults = et ? "Ruumide tulemused" : "Room results";
            Ceiling = et ? "Lae kõrgus" : "Ceiling height";
            Enclosure = et ? "Seintega suletud" : "Enclosed by walls";
            Quantity = et ? "Suurus" : "Quantity";
            CriteriaHeading = et ? "Nõuete kontroll" : "Criteria check";
            Criterion = et ? "Nõue" : "Criterion";
            Target = et ? "Sihtväärtus" : "Target";
            Value = et ? "Väärtus" : "Value";
            ValueChart = et ? "Väärtuste kaart: {0}" : "Value chart: {0}";
            ValueChartCaption = et
                ? "{0} arvutuspunktides (samm {1:0.0#} m). Min ja max on märgitud. Loetavuse huvides on igas suunas näidatud iga {2}. punkt."
                : "{0} at the grid points (spacing {1:0.0#} m). Min and max are marked. To keep the numbers legible, one point in {2} is labelled in each direction.";
            ValueChartCaptionAll = et
                ? "{0} igas arvutuspunktis (samm {1:0.0#} m). Min ja max on märgitud."
                : "{0} at each grid point (spacing {1:0.0#} m). Min and max are marked.";
            Criteria = et ? "Nõuded" : "Criteria";
            CriteriaIntro = et
                ? "Ruume hinnati järgmiste nõuete järgi suuruse „{0}” väärtustel. Väärtused määratakse iga projekti kohta."
                : "Rooms are judged against these criteria on {0}. The values are set per project.";
            CritMinimum = et ? "Väikseim väärtus punktides" : "Minimum at the points";
            CritAverage = et ? "Ruumi keskmine" : "Room average";
            CritMaxToMin = et ? "Max : min suhe" : "Max : min ratio";
            CritCoverage = et ? "Punktinõuded peavad kehtima {0:0} % punktides (halvimad {1:0} % jäetakse välja)." : "Point criteria must hold at {0:0} % of the points (the worst {1:0} % are left out).";
            CritSkipNoLuminaires = et ? "Valgustiteta ruume ei hinnata." : "Rooms without luminaires are not assessed.";
            CritStandard = et
                ? "Need ruumide sihtväärtused on projekti omad, mitte ühegi standardi nõuded."
                : "These room targets are the project's own, not the requirements of a standard.";

            Method = et ? "Arvutusmeetod" : "Calculation method";
            // The first paragraph is printed only when no reported area has values from a real engine (ReportBuilder.AddMethod)
            MethodParagraphs = et ? new[]
            {
                "Lisandmoodul kogub mudelist ala piiri, seinad ja valitud valgustid ning koostab nende põhjal arvutusvõrgu.",
                "Aruandes olevad väärtused pärinevad arvutusmootorist, mis on märgitud iga ala juures. Sünteetilisteks testandmeteks märgitud väärtused on välja mõeldud aruande ja jooniste kontrollimiseks ega ole valgustuse tulemus."
            } : new[]
            {
                "The plugin collects the area boundary, the walls and the picked luminaires from the model and builds the calculation grid from them.",
                "The values in this report come from the calculation engine named with each area. Values marked as synthetic test data are made up to check the report and the drawings; they are not a lighting result."
            };

            // Compute/DirectIlluminanceEngine: keep in step with what it does
            DirectMethodParagraphs = et ? new[]
            {
                "Horisontaalne valgustustihedus on arvutatud ainult otsese valgusega, ilma peegeldusteta. Iga valgusti valgustugevus on võetud selle IES- või LDT-failist ning valgusti on jagatud väikesteks osadeks üle valgusava.",
                "Seinad varjavad valgust oma kõrguse ulatuses. Klaaspinnad ja uksed on arvestatud läbipaistmatuna. Teisel korrusel olevaid valgusteid ei arvestata.",
                "Kasutatud on failis antud valgusvoogu. Eraldi avariirežiimi valgusvoo tegurit ei ole rakendatud."
            } : new[]
            {
                "The horizontal illuminance is calculated from direct light only, without reflections. Each luminaire's intensity comes from its IES or LDT file, and the luminaire is split into small parts over its luminous opening.",
                "Walls block light up to their height. Glazing and doors are taken as opaque. Luminaires on another level are left out.",
                "The luminous flux given in the file is used. No separate emergency-mode flux factor is applied."
            };
            MethodWithFactor = et
                ? "Kõik väärtused on korrutatud ala juures märgitud hooldeteguriga. See peab arvestama ka valgusvoo langust aku nimikestuse lõpuks."
                : "All values are multiplied by the maintenance factor named with the area. It has to cover the drop in light at the end of the battery's rated duration as well.";
            MethodWithoutFactor = et
                ? "Alades, kus hooldetegurit pole märgitud, on väärtused uue paigaldise omad."
                : "Where an area names no maintenance factor, its values are those of a new installation.";

            ZonesHeadingHighRisk = et ? "Evakuatsiooniteed, avatud alad ja ohtlikud tööpiirkonnad (EN 1838)" : "Escape routes, open areas and high-risk task areas (EN 1838)";
            HighRiskArea = et ? "Ohtlik tööpiirkond" : "High-risk task area";
            HighRiskNote = et
                ? "Ohtlik tööpiirkond: valgustustihedus kogu tööpinnal, hooldetegur {0}. Nõuded: " + En1838.Edition + " (EVS-EN 1838:2025) p 5.3.2 (vähemalt 10 % tööks nõutavast valgustustihedusest, kuid mitte alla 15 lx), 5.3.3 (suurima ja väikseima suhe kuni 10 : 1) ja 5.3.4 (pimestusräigus). LightCalcs ei kontrolli rakendumisaega (0,5 s või pidev), kestust, värviesitust ega stroboskoopnähtust."
                : "High-risk task areas: illuminance over the whole working surface, maintenance factor {0}. Requirements: " + En1838.Edition + ", clauses 5.3.2 (at least 10 % of what the task needs in normal lighting, and never under 15 lx), 5.3.3 (highest to lowest at most 10 : 1) and 5.3.4 (glare). LightCalcs does not check the response time (0.5 s or permanent), the duration, the colour rendering or stroboscopic effects.";
            HighRiskTask = et ? "{0}: tööpind {1:0.0#} m kõrgusel, tavavalgustuses nõutav {2:0.#} lx." : "{0}: working surface at {1:0.0#} m, needs {2:0.#} lx in normal lighting.";
            HighRiskNoTask = et ? "{0}: tööpind {1:0.0#} m kõrgusel, tavavalgustuses nõutav väärtus sisestamata." : "{0}: working surface at {1:0.0#} m, what it needs in normal lighting was not entered.";
            HighRiskMethod = et
                ? "Ohtlik tööpiirkond (p 5.3) hinnatakse kogu pinnal tööpinna kõrgusel. Punktid on võrdsete ruutude keskel, kuni 0,25 m vahega. Tööks nõutava valgustustiheduse sisestas koostaja. Pimestusräiguse piir on kaks korda suurem kui evakuatsiooniteel (tabel 3)."
                : "High-risk task areas (clause 5.3) are evaluated whole, at the height of the working surface. The points are in the middle of equal cells, at most 0.25 m apart. The author entered what the task needs in normal lighting. The glare limit is twice that of an escape route (table 3).";
            NoTaskReason = et ? "Ohtlikku tööpiirkonda ei hinnatud, sest töö tavavalgustuse nõutav valgustustihedus on sisestamata."
                : "A high-risk task area was not assessed because what its task needs in normal lighting was not entered.";
            ZonesHeading = et ? "Evakuatsiooniteed ja avatud alad (EN 1838)" : "Escape routes and open areas (EN 1838)";
            Zone = et ? "Tsoon" : "Zone";
            ZoneWidth = et ? "Laius m" : "Width m";
            ZoneMinimum = et ? "Väikseim lx" : "Lowest lx";
            ZoneOneOut = et ? "Ühe rikkel lx" : "One out lx";
            ZoneIntensity = et ? "Suurim cd / piir" : "Highest cd / limit";
            ZoneOneLuminaire = et
                ? "{0}: kui üks valgusti ei tööta, võib {1} punkti {2}-st pimedaks jääda, sest neid valgustab kõige rohkem üks valgusti (p 5.1.8). Kuni 8 m² alal võib teine valgusti olla seest valgustatud ohutusmärk; seda LightCalcs ei arvesta."
                : "{0}: if one luminaire fails, {1} of {2} points can go dark, because at most one luminaire lights them (clause 5.1.8). In areas up to 8 m² an internally lit safety sign may be the second one; LightCalcs does not take signs into account.";
            ZoneGlare = et
                ? "{0}: pimestusräiguse piiri ületavaid valgusteid on {1}. Suurim ületus: {2} (X {3:0.00} m, Y {4:0.00} m), kõrgus {5:0.00} m, {6} cd, lubatud {7:0} cd."
                : "{0}: luminaires over the glare limit: {1}. Furthest over it: {2} (X {3:0.00} m, Y {4:0.00} m), height {5:0.00} m, {6} cd, at most {7:0} cd.";
            ZonesCaptionDark = et ? "Täpid näitavad kohti, mis jäävad ühe valgusti rikkel pimedaks." : "Dots show where it goes dark if one luminaire fails.";
            ZonesCaptionGlare = et ? "Rõngas on ümber valgustitel, mis ületavad pimestusräiguse piiri." : "Luminaires over the glare limit are ringed.";
            OlderResultReason = et ? "Tsoone ei hinnatud, sest tulemus on arvutatud vanema versiooniga. Arvutage ala uuesti."
                : "Zones were not assessed because the result is from an older version. Calculate the area again.";
            EscapeRoute = et ? "Evakuatsioonitee" : "Escape route";
            OpenArea = et ? "Avatud ala" : "Open area";
            PlacesHeading = et ? "Esiletõstmist nõudvad kohad (EN 1838 p 4.2)" : "Places and equipment to be lit (EN 1838, 4.2)";
            Place = et ? "Koht" : "Place";
            PlaceKind = et ? "Koht teel" : "Exit, stairs, turn";
            EquipmentKind = et ? "Vahend" : "Equipment";
            PlaceSurface = et ? "Pind" : "Surface";
            PlaceFloor = et ? "põrand" : "floor";
            PlaceVertical = et ? "vertikaalne, {0:0.0#} m" : "vertical, {0:0.0#} m";
            PlaceNearest = et ? "Lähim valgusti m" : "Nearest lum. m";
            PlacesNote = et
                ? "Hooldetegur {0}. Vahendi (esmaabi, tuletõrjevahend, teatenupp) vertikaalsel pinnal peab olema vähemalt 5 lx. Väljapääsu, trepi, pöörde ja ristumiskoha juures peab olema valgusti, mis seda kohta valgustab, rõhtsalt kuni 2 m kaugusel, ja põrandal vähemalt 1 lx. Nende kohtade valgustustihedusele standard arvu ei anna; siin on kasutatud evakuatsioonitee nõuet."
                : "Maintenance factor {0}. Equipment (first aid, fire fighting, call points) needs at least 5 lx on its vertical surface. An exit, stair, turn or crossing needs a luminaire that lights it within 2 m in plan, and at least 1 lx on the floor. The standard gives no illuminance for these places; the one for escape routes is used here.";
            PlacesCaption = et ? "Kohad ja vahendid on märgitud ruuduga." : "Places and equipment are marked with a square.";
            PlaceMethod = et
                ? "Esiletõstmist nõudvad kohad (p 4.2): väljapääsu, trepi, pöörde ja ristumiskoha valgustustihedus arvutatakse põrandal, vahendi oma vertikaalsel pinnal selle kõrgusel ja suunas. Lähim valgusti on lähim, mille otsevalgus kohta jõuab."
                : "Places and equipment (clause 4.2): the illuminance of an exit, stair, turn or crossing is calculated on the floor, that of equipment on the vertical surface at its height, in the direction it faces. The nearest luminaire is the nearest one whose direct light reaches it.";
            OtherZone = et ? "Muu" : "Other";
            MaintenanceFactor = et ? "Hooldetegur" : "Maintenance factor";
            FactorNotEntered = et ? "sisestamata" : "not entered";
            ZonesNote = et
                ? "Valgustustihedus põrandal hinnatavas osas, hooldetegur {0}. Nõuded: " + En1838.Edition + " (EVS-EN 1838:2025) p 5.1.1, 5.1.2, 5.1.3 ja 5.1.8 (evakuatsioonitee), 5.2.1, 5.2.2 ja 5.2.3 (avatud ala)."
                : "Illuminance on the floor over the evaluated part, maintenance factor {0}. Requirements: " + En1838.Edition + ", clauses 5.1.1, 5.1.2, 5.1.3 and 5.1.8 (escape routes), 5.2.1, 5.2.2 and 5.2.3 (open areas).";
            ZonesCaption = et
                ? "Tsoonide hinnatav osa on piiritletud (roheline vastab, punane ei vasta) ja väikseima väärtuse koht märgitud."
                : "The evaluated part of each zone is outlined (green passes, red fails) and its lowest value is marked.";
            ZonesCaptionPlain = et ? "Tsoonide hinnatav osa on piiritletud ja väikseima väärtuse koht märgitud."
                : "The evaluated part of each zone is outlined and its lowest value is marked.";
            ZonesOutside = et
                ? "Osaliselt väljaspool ala piiri: {0}. Sealsed seinad ja valgustid võivad arvutusest puududa."
                : "Partly outside the area's boundary: {0}. Walls and luminaires there may be missing from the calculation.";
            NoFactorReason = et
                ? "Tsoone ei hinnatud, sest hooldetegur on sisestamata. Standard nõuab hooldeväärtusi."
                : "Zones were not assessed because no maintenance factor was entered. The standard asks for maintained values.";
            OutdatedZonesReason = et ? "Tsoone ei hinnatud, sest ala sisendeid on pärast arvutust muudetud."
                : "Zones were not assessed because the area's inputs changed after it was calculated.";
            NoValuesReason = et ? "Tsooni ei hinnatud, sest kõigis punktides pole väärtust." : "A zone was not assessed because not every point has a value.";
            NoRuleReason = et ? "Seda liiki tsooni LightCalcs ei hinda." : "LightCalcs does not assess this kind of zone.";
            ZoneMethodParagraphs = et ? new[]
            {
                "Evakuatsiooniteed hinnatakse kogu laiuses, välja arvatud ääred: kuni 2 m laiusel teel veerand laiusest kummalgi pool, laiemal 0,5 m kummalgi pool. Avatud alal jäetakse välja 0,5 m laiune äär. Postide alla jäävat põrandat ei arvestata.",
                "Punktid on põrandal, kuni 0,25 m vahega, ka hinnatava osa servadel. Hinnatakse punktide väikseimat väärtust ning suurima ja väikseima suhet. Evakuatsiooniteel arvutatakse suhe mööda keskjoont, avatud alal kogu hinnatavas osas.",
                "Kahe valgusti nõue (p 5.1.8): igas evakuatsioonitee punktis jäetakse välja valgusti, mis annab sinna kõige rohkem valgust. Punkt loetakse pimedaks, kui alles jääb alla 0,01 lx. Standard arvulist piiri ei anna, seetõttu on väikseim allesjääv väärtus tabelis eraldi näidatud.",
                "Pimestusräigus (p 5.1.3 ja 5.2.3, tabel 3): iga valgusti kohta, mis tsooni valgustab, võrreldakse suurimat valgustugevust vertikaalist 60° kuni 90° nurga all kõigis suundades piiriga, mis sõltub valgusti kõrgusest põrandast. Hooldetegurit siin ei rakendata, sest uus valgusti pimestab kõige rohkem. Evakuatsioonitee loetakse horisontaalseks; treppidel kehtib piir kõigi nurkade kohta ja seda tuleb eraldi kontrollida."
            } : new[]
            {
                "Escape routes are evaluated over their width without the borders: a quarter of the width on each side of a route up to 2 m wide, 0.5 m on each side of a wider one. Open areas are evaluated without a 0.5 m border. Floor under columns is left out.",
                "The points are on the floor, at most 0.25 m apart, and include the edges of the evaluated part. The lowest value and the ratio of the highest to the lowest are judged. The ratio is taken along the centre line of an escape route and over the whole evaluated part of an open area.",
                "Two luminaires (clause 5.1.8): at every point of an escape route the luminaire that gives it the most light is left out. The point counts as dark when less than 0.01 lx is left. The standard gives no number for this, so the table shows the lowest value left.",
                "Disability glare (clauses 5.1.3 and 5.2.3, table 3): for each luminaire that lights a zone, the highest intensity between 60° and 90° from the vertical in all directions is compared with the limit for its height above the floor. The maintenance factor is not applied here, because a new luminaire glares most. Escape routes are taken as level; on stairs the limit holds at every angle and has to be checked separately."
            };

            LightingMode = et ? "Arvutuse liik" : "Lighting";
            LightingEmergency = et ? "Avariivalgustus (EN 1838), ainult otsevalgus" : "Emergency (EN 1838), direct light only";
            LightingNormal = et ? "Tavavalgustus (EN 12464-1), koos peegeldustega" : "Normal (EN 12464-1), with reflected light";
            Reflectances = et ? "Peegeldustegurid (lagi / seinad / põrand)" : "Reflectances (ceiling / walls / floor)";
            CeilingFromLuminaires = et ? "kõrgeima laevalgusti järgi" : "at the highest ceiling luminaire";
            EyeHeight = et ? "Silmade kõrgus (UGR)" : "Eye height (UGR)";
            PlanCaptionGlare = et ? "{0} silmade kõrgusel {1:0.0#} m, suurim neljast vaatesuunast. Värviskaala P2–P98." : "{0} at eye height {1:0.0#} m, the highest of four directions. Colour range P2–P98.";
            CritEm = et ? "Keskmine valgustustihedus Em" : "Average illuminance Em";
            CritU0 = et ? "Ühtlus U0 (min : keskmine)" : "Uniformity U0 (min : average)";
            CritUgr = et ? "UGR (tabelimeetod)" : "UGR (tabular method)";
            RoomLightingHeading = et ? "Ruumide valgustus (EN 12464-1)" : "Room lighting (EN 12464-1)";
            RoomLightingNote = et
                ? "Em on valgustustiheduse keskmine arvutuskõrgusel, U0 selle väikseima väärtuse ja keskmise suhe. Hooldetegur {0}. Nõutud väärtused valis või sisestas koostaja."
                : "Em is the average illuminance at the calculation height, U0 its lowest value divided by the average. Maintenance factor {0}. The required values were chosen or entered by the author.";
            GlareNote = et
                ? "UGR on arvutatud tabelimeetodiga, milleks standardi piirväärtused on mõeldud, ja ümardatud täisarvuni; hinnang tehakse selle järgi. UGR max on suurim väärtus arvutuspunktides ja on antud teadmiseks."
                : "UGR is calculated by the tabular method, which the standard's limits are meant for, and rounded to a whole number; the rooms are judged by it. UGR max is the highest value at the grid points and is given for information.";
            RequiredIntro = et
                ? "Tavavalgustuse alade ruume võrreldi väärtustega, mille koostaja valis või sisestas (EN 12464-1 või lähteülesande järgi)."
                : "The rooms of normal lighting areas are compared with the values the author chose or entered (from EN 12464-1 or the project's brief).";
            NoRequirementsReason = et ? "Ruume ei hinnatud, sest nõutud väärtusi pole sisestatud." : "Rooms were not assessed because no required values were entered.";
            NoFactorRoomsReason = et
                ? "Ruume ei hinnatud, sest hooldetegur on sisestamata. Nõutud keskmine on hooldeväärtus."
                : "Rooms were not assessed because no maintenance factor was entered. The required average is a maintained value.";
            NoRoomValuesReason = et ? "Ruumi ei hinnatud, sest kõigis punktides pole väärtust." : "A room was not assessed because not every point has a value.";
            NoGlareReason = et
                ? "Tabelimeetodi UGR-i ei saa arvutada, kui ruumis endas pole valgustit, valgusti on seinal või silmadest madalamal või selle failis pole valgusava mõõte. Sellise ruumi UGR-i ei hinnatud."
                : "UGR by the tabular method cannot be calculated when a room has no luminaire of its own, a luminaire is on a wall or not above the eyes, or its file gives no size of the luminous opening. The UGR of such a room was not assessed.";
            OutdatedRoomsReason = et ? "Ruume ei hinnatud, sest ala sisendeid on pärast arvutust muudetud."
                : "Rooms were not assessed because the area's inputs changed after it was calculated.";

            // Compute/RoomLightingEngine: keep in step with what it does
            RoomMethodParagraphs = et ? new[]
            {
                "Tavavalgustus: horisontaalne valgustustihedus on otsevalguse ja peegeldunud valguse summa. Iga valgusti valgustugevus on võetud selle IES- või LDT-failist ning valgusti on jagatud väikesteks osadeks üle valgusava. Peegeldunud valgus on arvutatud kiirgusvahetuse meetodil: lagi, seinad ja põrand on jagatud väikesteks pindadeks, mis hajutavad valgust ühtlaselt igas suunas, ja peegeldusi arvestatakse kuni valguse sumbumiseni.",
                "Seinad varjavad valgust oma kõrguse ulatuses. Klaaspinnad, uksed ja ruumi servad, kus seina pole, valgust ei peegelda. Mööblit, päevavalgust ja läikivaid pindu ei arvestata. Teisel korrusel olevaid valgusteid ei arvestata.",
                "Ruumi UGR on arvutatud tabelimeetodiga (CIE 117 ja CIE 190): ruumi asemel on seda ümbritsev ristkülik, mille lagi on täidetud sama tüüpi valgustitega vahega 0,25 H, kus H on valgusti kõrgus silmadest, ja vaatleja on seina keskel. Mitme valgustitüübi korral läheb arvesse suurim väärtus, see ümardatakse täisarvuni ja selle järgi hinnatakse ruumi.",
                "UGR punktides on arvutatud CIE 117 valemiga iga arvutuspunkti kohal silmade kõrgusel, vaatega piki ja risti ruumi pikimat seina, kokku neljas suunas; arvesse läheb suurim. Taustheledus on arvutatud peegeldunud valgusest. Hooldetegurit siin ei rakendata, sest uus valgusti pimestab kõige rohkem. Alla 10 väärtused on antud kujul „≤\u00a010”."
            } : new[]
            {
                "Normal lighting: the horizontal illuminance is the sum of direct and reflected light. Each luminaire's intensity comes from its IES or LDT file, and the luminaire is split into small parts over its luminous opening. The reflected light is calculated by radiosity: the ceiling, walls and floor are divided into small patches that scatter light evenly in all directions, and reflections are followed until the light has died out.",
                "Walls block light up to their height. Glazing, doors and room edges without a wall reflect no light. Furniture, daylight and glossy surfaces are not taken into account. Luminaires on another level are left out.",
                "A room's UGR is calculated by the tabular method (CIE 117 and CIE 190): the room is replaced by its bounding rectangle, whose ceiling is filled with luminaires of the same type at a spacing of 0.25 H, where H is the luminaire's height above the eyes, and the observer is at the middle of a wall. With several luminaire types the highest value counts; it is rounded to a whole number and the room is judged by it.",
                "UGR at the points is calculated with the formula of CIE 117 above each grid point at eye height, looking along and across the room's longest wall, four directions in all; the highest counts. The background luminance comes from the reflected light. The maintenance factor is not applied here, because a new luminaire glares most. Values below 10 are given as “≤\u00a010”."
            };
            RoomMethodWithFactor = et
                ? "Tavavalgustuse valgustustihedused on korrutatud ala juures märgitud hooldeteguriga."
                : "The illuminances of normal lighting are multiplied by the maintenance factor named with the area.";

            OutsideRooms = et ? "Väljaspool ruume" : "Outside rooms";
        }

        public readonly string ReportTitle, ReportSubtitle, Contents, PageOf, Project, ProjectNumber, Client, Company, Author,
            CheckedBy, Revision, Date, Description, Model, AreasInReport, CoverNote;
        public readonly string Summary, SummaryIntro, SummaryIntroOutdoors, Area, Room, FloorArea, Volume, Luminaires, Points, Mean, Min, Max, Spread,
            P10, P90, Result, Pass, Fail, NotAssessed, NoCriteria, AreaSummaryLine, AreaSummaryLineOne, AreaSummaryLineOutdoors;
        public readonly string AreaHeading, Level, Calculated, Engine, Receivers, RoomsCount,
            GroupFilter, AllGroups, Outdated, NotCalculated, Notes, PlanCaption, IsolinesCaption;
        public readonly string Inputs, GridSpacing, ReceiverHeight, BoundaryOffset;
        public readonly string Walls, LineStyle, WallType, Height, Segments, Length, FullHeight, Obstacle, NoWalls;
        public readonly string LuminaireTypes, LuminairePositions, FamilyType, Count, Mounting, LightFile, MountingCeiling, MountingWall,
            Id, Type, Rotation, Down, Group, LuminaireTableNote, LinkedLuminaireNote, NoLuminaires;
        public readonly string RoomResults, Ceiling, Enclosure, Quantity,
            CriteriaHeading, Criterion, Target, Value, ValueChart, ValueChartCaption, ValueChartCaptionAll;
        public readonly string Criteria, CriteriaIntro, CritMinimum, CritAverage, CritMaxToMin,
            CritCoverage, CritSkipNoLuminaires, CritStandard;
        public readonly string Method;
        public readonly string[] MethodParagraphs, DirectMethodParagraphs;
        public readonly string OutsideRooms;
        public readonly string LightingMode, LightingEmergency, LightingNormal, Reflectances, CeilingFromLuminaires, EyeHeight, PlanCaptionGlare, CritEm, CritU0, CritUgr,
            RoomLightingHeading, RoomLightingNote, GlareNote, RequiredIntro, NoRequirementsReason, NoFactorRoomsReason, NoRoomValuesReason, NoGlareReason,
            OutdatedRoomsReason, RoomMethodWithFactor;
        public readonly string[] RoomMethodParagraphs;
        public readonly string MethodWithFactor, MethodWithoutFactor, ZonesHeading, Zone, ZoneWidth, ZoneMinimum, EscapeRoute, OpenArea,
            HighRiskArea, HighRiskNote, HighRiskTask, HighRiskNoTask, HighRiskMethod, NoTaskReason, ZonesHeadingHighRisk,
            OtherZone, MaintenanceFactor, FactorNotEntered, ZonesNote, ZonesCaption, ZonesCaptionPlain, ZonesOutside, NoFactorReason, NoValuesReason, NoRuleReason, OutdatedZonesReason,
            PlacesHeading, Place, PlaceKind, EquipmentKind, PlaceSurface, PlaceFloor, PlaceVertical, PlaceNearest, PlacesNote, PlacesCaption, PlaceMethod,
            OlderResultReason, ZoneOneOut, ZoneIntensity, ZoneOneLuminaire, ZoneGlare, ZonesCaptionDark, ZonesCaptionGlare;
        public readonly string[] ZoneMethodParagraphs;

        /// <summary>The lighting's name after an area's or a room's name.</summary>
        public string LightingName(CalculationMode mode) => mode == CalculationMode.Exterior ? L("outdoor lighting", "välisvalgustus") : mode == CalculationMode.Normal
            ? Language == ReportLanguage.Estonian ? "tavavalgustus" : "normal lighting"
            : Language == ReportLanguage.Estonian ? "avariivalgustus" : "emergency lighting";

        public string ZoneKindName(ZoneKind kind) =>
            kind == ZoneKind.EscapeRoute ? EscapeRoute : kind == ZoneKind.OpenArea ? OpenArea : kind == ZoneKind.HighRiskTaskArea ? HighRiskArea
            : kind == ZoneKind.Place ? PlaceKind : kind == ZoneKind.Equipment ? EquipmentKind : OtherZone;

        public string NotAssessedReason(ZoneNotAssessedReason reason) =>
            reason == ZoneNotAssessedReason.NoMaintenanceFactor ? NoFactorReason
            : reason == ZoneNotAssessedReason.NoValues ? NoValuesReason
            : reason == ZoneNotAssessedReason.Outdated ? OutdatedZonesReason
            : reason == ZoneNotAssessedReason.OlderResult ? OlderResultReason
            : reason == ZoneNotAssessedReason.NoTaskIlluminance ? NoTaskReason : NoRuleReason;

        public string RoomNotAssessedText(RoomNotAssessedReason reason) =>
            reason == RoomNotAssessedReason.NoRequirements ? NoRequirementsReason
            : reason == RoomNotAssessedReason.NoMaintenanceFactor ? NoFactorRoomsReason
            : reason == RoomNotAssessedReason.NoGlare ? NoGlareReason
            : reason == RoomNotAssessedReason.Outdated ? OutdatedRoomsReason
            : reason == RoomNotAssessedReason.OlderResult ? OlderRoomsReason
            : reason == RoomNotAssessedReason.NoValues ? NoRoomValuesReason : "";

        /// <summary>The notice on everything made from synthetic test data.</summary>
        public string SyntheticNotice => Language == ReportLanguage.Estonian
            ? QuantityRegistry.SyntheticTestLabelEt : QuantityRegistry.SyntheticTestLabel;

        /// <summary>Name of a quantity with its unit, e.g. "Illuminance E (lx)" (from the quantity registry).</summary>
        public string ModeName(ResultQuantity quantity)
        {
            QuantityInfo info = QuantityRegistry.Get(quantity);
            return Language == ReportLanguage.Estonian ? info.NameEt : info.Name;
        }

        /// <summary>Short name of a quantity for table cells and legends, e.g. "E lx".</summary>
        public static string ModeShort(ResultQuantity quantity) => QuantityRegistry.Get(quantity).ShortName;

        /// <summary>Number format of a quantity (its registry decimals, with a decimal point); "–" for NaN.</summary>
        public static string Format(ResultQuantity quantity, double value) => QuantityRegistry.Get(quantity).Format(value);
    }
}
