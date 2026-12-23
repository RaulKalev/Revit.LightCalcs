using LightCalcs.Domain;

namespace LightCalcs.Report
{
    /// <summary>The words of the report's energy chapter (EN 15193-1).</summary>
    public partial class ReportText
    {
        public string EnergyChapter => L("Lighting energy", "Valgustuse energiakulu");
        public string EnergyIntro => L(
            "Yearly energy of the rooms' normal lighting after EN 15193-1, method 1 (full calculation), with a time step of one year. LENI is this energy per square metre of floor. The standard sets no limit for it, so it is not judged.",
            "Ruumide tavavalgustuse aastane energiakulu standardi EN 15193-1 meetodi 1 (täielik arvutus) järgi, ajasammuks üks aasta. LENI on see kulu põranda ruutmeetri kohta. Standard sellele piiri ei sea, seega hinnangut ei anta.");
        public string LeniUnit => "kWh/(m²·a)";
        public string EnergyLighting => L("Lighting kWh/a", "Valgustus kWh/a");
        public string EnergyStandby => L("Standby kWh/a", "Ooterežiim kWh/a");
        public string EnergyTotal => L("Total kWh/a", "Kokku kWh/a");
        public string LeniScenes => L("LENI with scenes", "LENI stseenidega");
        public string InstalledPower => L("Power W", "Võimsus W");
        public string AllRooms => L("All rooms", "Kõik ruumid");
        public string EnergyInputs => L("What it is calculated from", "Arvutuse lähteandmed");
        public string LightingEnergy => L("Lighting energy", "Energiakulu");

        public string OperatingTime => L("Operating time", "Kasutusaeg");
        public string OperatingTimeText => L("{0:0.#} h by daylight (tD) + {1:0.#} h in the dark (tN) a year", "{0:0.#} h päevavalguse ajal (tD) + {1:0.#} h pimedas (tN) aastas");
        public string StandardDefault => L("default of the standard: {0}", "standardi vaikeväärtus: {0}");
        public string Presence => L("Presence control", "Kohaloleku järgi juhtimine");
        public string PresenceTogether => L("switched together with other rooms or in a large group", "lülitatakse koos teiste ruumidega või suure grupina");
        public string AbsenceText => L("nobody there {0:0.#} % of the time", "ruum on tühi {0:0.#} % ajast");
        public string AbsenceMissing => L("absence not given", "tühjana seisu aega pole antud");
        public string DaylightControl => L("Daylight", "Päevavalgus");
        public string DaylightNotCounted => L("not counted (FD = 1)", "ei arvestata (FD = 1)");
        public string DaylightEntered => L("FD = {0:0.00}, entered by the author", "FD = {0:0.00}, koostaja sisestatud");
        public string ConstantLight => L("Constant light", "Püsivalgus");
        public string ConstantLightYes => L("yes, FC = {0:0.00} from the maintenance factor {1:0.00}", "jah, FC = {0:0.00} hooldetegurist {1:0.00}");
        public string ConstantLightNo => L("no (FC = 1)", "ei (FC = 1)");
        public string ControlStandby => L("Standby of the controls", "Juhtseadmete ooterežiim");
        public string BatteryCharging => L("Charging of emergency luminaires", "Avariivalgustite akude laadimine");
        public string StandbyDefault => L("{0:0.0} kWh/(m²·a), default of the standard", "{0:0.0} kWh/(m²·a), standardi vaikeväärtus");
        public string StandbyPerLuminaire => L("{0:0.##} W per luminaire, all year", "{0:0.##} W valgusti kohta, aasta läbi");
        public string StandbyAll => L("{0:0.##} W in all, all year; divided among the rooms by floor area", "{0:0.##} W kokku, aasta läbi; ruumide vahel jagatud pindala järgi");
        public string NotCounted => L("not counted", "ei arvestata");
        public string TypedPower => L("Power entered by the author", "Koostaja sisestatud võimsus");
        public string SceneTimes => L("Light scenes", "Valgusstseenid");
        public string FullLight => L("full light", "täisvalgus");

        public string EnergyMethodNote => L(
            "W = Pn · FC · FO · (tD · FD + tN) + standby. The installed power is from the light files, or entered by the author where they give none. The hours and controls are assumptions of the author; the real use can differ. LENI covers the rooms listed here: it is a building's LENI only when all of its rooms are.",
            "W = Pn · FC · FO · (tD · FD + tN) + ooterežiim. Paigaldatud võimsus on valgusjaotuse failidest või koostaja sisestatud, kui failis seda pole. Kasutusaeg ja juhtimine on koostaja eeldused; tegelik kasutus võib erineda. LENI kehtib siin loetletud ruumide kohta: hoone LENI on see ainult siis, kui kõik hoone ruumid on arvestatud.");
        public string EnergyScenesNote => L(
            "LENI with scenes also counts how long each light scene is on. The standard has no rule for scenes: this is LightCalcs' own addition, with the power taken in proportion to the light. A real driver can use a little more at low levels.",
            "LENI stseenidega arvestab ka iga valgusstseeni kestust. Standardis stseenide kohta reeglit pole: see on LightCalcsi enda lisa, kus võimsus on võetud võrdeliseks valgusega. Tegelik liiteseade võib madalal tasemel kulutada veidi rohkem.");
        public string EnergyDarkRooms => L("Not counted, because no luminaire stands in them: {0}.", "Arvestamata, sest neis pole ühtegi valgustit: {0}.");
        public string EnergyRoomNote => L("({0}) EN 15193-1, with FO = {1:0.00}, FD = {2:0.00} and FC = {3:0.00}; see the chapter Lighting energy.", "({0}) EN 15193-1, FO = {1:0.00}, FD = {2:0.00} ja FC = {3:0.00}; vaata peatükki „Valgustuse energiakulu“.");

        /// <summary>Why there is no result, for the window and the report; empty when there is one.</summary>
        public string EnergyProblemText(EnergyAssessment a)
        {
            switch (a?.Problem ?? EnergyProblem.None)
            {
                case EnergyProblem.NoHours: return L("The energy is not calculated: the operating hours are missing.", "Energiakulu ei ole arvutatud: kasutusaeg puudub.");
                case EnergyProblem.NoPower:
                    var types = new System.Collections.Generic.List<string>();
                    foreach (var x in a.WithoutPower) if (x.TypedW == null) types.Add(x.TypeName);
                    return string.Format(L("The energy is not calculated: the power of these types is missing in their light files and was not entered: {0}.", "Energiakulu ei ole arvutatud: nende tüüpide võimsust pole valgusjaotuse failis ega sisestatud: {0}."), string.Join(", ", types));
                case EnergyProblem.NoFactor: return L("The energy is not calculated: constant light needs the maintenance factor.", "Energiakulu ei ole arvutatud: püsivalguse jaoks on vaja hooldetegurit.");
                case EnergyProblem.SceneTimes: return L("The energy is not calculated: the light scenes take more than 100 % of the time.", "Energiakulu ei ole arvutatud: valgusstseenid võtavad üle 100 % ajast.");
                case EnergyProblem.NoLuminaires: return L("The energy is not calculated: no luminaire stands in a room.", "Energiakulu ei ole arvutatud: üheski ruumis pole valgustit.");
                default: return "";
            }
        }

        public string PresenceName(PresenceControl c)
        {
            switch (c)
            {
                case PresenceControl.ManualOnOff: return L("switched by hand", "käsitsi sisse ja välja");
                case PresenceControl.ManualWithSweep: return L("by hand, everything off once a day", "käsitsi, kord päevas kõik välja");
                case PresenceControl.AutoOnDimmed: return L("on by a sensor, then dimmed", "andur lülitab sisse, siis hämardab");
                case PresenceControl.AutoOnAutoOff: return L("on and off by a sensor", "andur lülitab sisse ja välja");
                case PresenceControl.ManualOnDimmed: return L("on by hand, dimmed by a sensor", "käsitsi sisse, andur hämardab");
                case PresenceControl.ManualOnAutoOff: return L("on by hand, off by a sensor", "käsitsi sisse, andur lülitab välja");
                default: return L("not given: no saving counted", "määramata: säästu ei arvestata");
            }
        }
    }
}
