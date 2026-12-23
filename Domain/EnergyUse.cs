using System;
using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Domain
{
    /// <summary>How the lighting is switched by presence. Persisted as an integer: append-only.</summary>
    public enum PresenceControl
    {
        /// <summary>Not chosen: no saving is counted.</summary>
        NotChosen = 0,
        ManualOnOff = 1,
        /// <summary>By hand, and a signal switches everything off at least once a day.</summary>
        ManualWithSweep = 2,
        AutoOnDimmed = 3,
        AutoOnAutoOff = 4,
        ManualOnDimmed = 5,
        ManualOnAutoOff = 6
    }

    /// <summary>
    /// What the yearly energy of an area's normal lighting is calculated from (EN 15193-1, method 1), as the user enters it. Nothing is
    /// filled in by itself: without hours there is no result, and what is left empty saves nothing. Stored with
    /// <see cref="NormalLighting.Energy"/>; it changes no lighting result.
    /// </summary>
    public class EnergyUse
    {
        /// <summary>Hours a year the lighting is needed by daylight (tD) and in the dark (tN).</summary>
        public double? DaylightHours { get; set; }
        public double? NightHours { get; set; }

        /// <summary><see cref="EnergyDefaults.BuildingHours"/> row the hours were filled from; empty = typed.</summary>
        public string BuildingKey { get; set; } = "";

        public PresenceControl Presence { get; set; } = PresenceControl.NotChosen;

        /// <summary>Share of the hours nobody is in the room (FA, 0..1); null = not given.</summary>
        public double? Absence { get; set; }

        /// <summary><see cref="EnergyDefaults.Absences"/> row it was filled from; empty = typed.</summary>
        public string AbsenceKey { get; set; } = "";

        /// <summary>
        /// The lights go on together with those of other rooms, or in a shared room or a corridor more than 30 m² at once: absence then
        /// saves nothing (FO = 1).
        /// </summary>
        public bool IsSwitchedTogether { get; set; }

        /// <summary>New luminaires are dimmed to the maintained illuminance (FC from the maintenance factor).</summary>
        public bool HasConstantLight { get; set; }

        /// <summary>Share of the daylight hours' energy that is left with daylight control (FD, 0..1), worked out elsewhere; null = daylight not counted.</summary>
        public double? DaylightFactor { get; set; }

        /// <summary>Power each luminaire's control takes all year, W; null = none counted.</summary>
        public double? ControlStandbyW { get; set; }
        /// <summary>Power that charges the batteries of all emergency luminaires in the area's rooms together, W; null = none counted.</summary>
        public double? BatteryChargingW { get; set; }

        /// <summary>The standard's default per square metre instead of the power above (<see cref="EnergyDefaults"/>).</summary>
        public bool UsesDefaultControlStandby { get; set; }
        public bool UsesDefaultBatteryCharging { get; set; }

        /// <summary>Power (W) by <see cref="ComputeSource.TypeName"/> of luminaires whose light file gives none.</summary>
        public Dictionary<string, double> TypePowers { get; set; } = new Dictionary<string, double>();

        [Newtonsoft.Json.JsonIgnore]
        public bool HasHours => DaylightHours != null && NightHours != null && DaylightHours + NightHours > 0;

        /// <summary>Whether the user has entered anything.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public bool IsChanged => DaylightHours != null || NightHours != null || Presence != PresenceControl.NotChosen || Absence != null || IsSwitchedTogether || HasConstantLight ||
                                 DaylightFactor != null || ControlStandbyW != null || BatteryChargingW != null || UsesDefaultControlStandby || UsesDefaultBatteryCharging || TypePowers.Count > 0;

        /// <summary>FO: how much of the lit time's energy is left when the lights follow presence.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public double OccupancyFactor => IsSwitchedTogether || Presence == PresenceControl.NotChosen || Absence == null ? 1
            : EnergyDefaults.OccupancyFactor(EnergyDefaults.ControlFactor(Presence), Absence.Value);

        public EnergyUse Clone()
        {
            var c = (EnergyUse)MemberwiseClone();
            c.TypePowers = new Dictionary<string, double>(TypePowers ?? new Dictionary<string, double>());
            return c;
        }

        /// <summary>Drops what a file should not hold.</summary>
        internal void Normalise()
        {
            if (!(DaylightHours >= 0 && DaylightHours <= EnergyDefaults.HoursPerYear)) DaylightHours = null;
            if (!(NightHours >= 0 && NightHours <= EnergyDefaults.HoursPerYear)) NightHours = null;
            if (DaylightHours + NightHours > EnergyDefaults.HoursPerYear) DaylightHours = NightHours = null;
            if (!Enum.IsDefined(typeof(PresenceControl), Presence)) Presence = PresenceControl.NotChosen;
            if (!(Absence >= 0 && Absence <= 1)) Absence = null;
            if (!(DaylightFactor >= 0 && DaylightFactor <= 1)) DaylightFactor = null;
            if (!(ControlStandbyW >= 0)) ControlStandbyW = null;
            if (!(BatteryChargingW >= 0)) BatteryChargingW = null;
            BuildingKey = BuildingKey ?? "";
            AbsenceKey = AbsenceKey ?? "";
            TypePowers = (TypePowers ?? new Dictionary<string, double>()).Where(p => p.Value > 0).ToDictionary(p => p.Key, p => p.Value);
        }
    }

    /// <summary>A default of EN 15193-1 that the user can pick.</summary>
    public sealed class EnergyDefault
    {
        /// <summary>Stored: never rename one.</summary>
        public string Key { get; }
        /// <summary>In LightCalcs' own words.</summary>
        public string Name { get; }
        public string NameEt { get; }

        /// <summary>Hours by daylight and in the dark (building types).</summary>
        public double DaylightHours { get; }
        public double NightHours { get; }

        /// <summary>FA (room types).</summary>
        public double Absence { get; }

        internal EnergyDefault(string key, string name, string nameEt, double daylight, double night) { Key = key; Name = name; NameEt = nameEt; DaylightHours = daylight; NightHours = night; }
        internal EnergyDefault(string key, string name, string nameEt, double absence) { Key = key; Name = name; NameEt = nameEt; Absence = absence; }

        public string Text(bool estonian) => estonian ? NameEt : Name;
        public override string ToString() => Name;
    }

    /// <summary>
    /// Numbers of EVS-EN 15193-1:2017+A1:2021, read on 2026-12-23 from the standard (docs/roadmap.md, Energy). The names are LightCalcs'
    /// own; the standard's text is not in the repository. A row is used only when the user picks it.
    /// </summary>
    public static class EnergyDefaults
    {
        public const string Edition = "EN 15193-1:2017+A1:2021";

        /// <summary>The standard's year.</summary>
        public const double HoursPerYear = 8760;

        /// <summary>Default energy of standby, kWh/m² a year (table B.1).</summary>
        public const double BatteryChargingPerM2 = 1.0, ControlStandbyPerM2 = 1.5;

        /// <summary>Hours a year by building type (table B.2).</summary>
        public static readonly IReadOnlyList<EnergyDefault> BuildingHours = new[]
        {
            new EnergyDefault("office", "Offices", "Bürood", 2250, 250),
            new EnergyDefault("education", "Schools and nurseries", "Koolid ja lasteaiad", 1800, 200),
            new EnergyDefault("hospital", "Hospitals", "Haiglad", 3000, 2000),
            new EnergyDefault("hotel", "Hotels", "Hotellid", 3000, 2000),
            new EnergyDefault("restaurant", "Restaurants", "Restoranid", 1250, 1250),
            new EnergyDefault("sport", "Sports buildings", "Spordihooned", 2000, 2000),
            new EnergyDefault("retail", "Shops and services", "Kauplused ja teenindus", 3000, 2000),
            new EnergyDefault("factory", "Factories", "Tootmishooned", 2500, 1500),
            new EnergyDefault("home", "Homes", "Elamud", 1820, 1680)
        };

        /// <summary>Absence by room type (table E.2); a selection.</summary>
        public static readonly IReadOnlyList<EnergyDefault> Absences = new[]
        {
            new EnergyDefault("office-1", "Office: one person", "Büroo: ühe inimese tuba", 0.40),
            new EnergyDefault("office-6", "Office: 2 to 6 people", "Büroo: 2 kuni 6 inimest", 0.30),
            new EnergyDefault("office-open-30", "Office: open plan, a sensor for 30 m²", "Büroo: avatud kontor, andur 30 m² kohta", 0.00),
            new EnergyDefault("office-open-10", "Office: open plan, a sensor for 10 m²", "Büroo: avatud kontor, andur 10 m² kohta", 0.20),
            new EnergyDefault("office-meeting", "Office: meeting room", "Büroo: nõupidamisruum", 0.50),
            new EnergyDefault("office-corridor", "Office: corridor, dimmed", "Büroo: koridor, hämardatav", 0.40),
            new EnergyDefault("office-entrance", "Office: entrance hall", "Büroo: fuajee", 0.00),
            new EnergyDefault("office-rest", "Office: rest room", "Büroo: puhkeruum", 0.50),
            new EnergyDefault("office-copy", "Office: copying or server room", "Büroo: paljundus- või serveriruum", 0.50),
            new EnergyDefault("office-wash", "Office: washroom", "Büroo: pesuruum", 0.90),
            new EnergyDefault("office-store", "Office: store room or cloakroom", "Büroo: ladu või garderoob", 0.90),
            new EnergyDefault("office-plant", "Office: plant room", "Büroo: tehnoruum", 0.98),
            new EnergyDefault("office-archive", "Office: archive", "Büroo: arhiiv", 0.98),
            new EnergyDefault("school-class", "School: classroom", "Kool: klassiruum", 0.25),
            new EnergyDefault("school-group", "School: group room", "Kool: rühmaruum", 0.30),
            new EnergyDefault("school-corridor", "School: corridor, dimmed", "Kool: koridor, hämardatav", 0.60),
            new EnergyDefault("school-common", "School: pupils' common room", "Kool: õpilaste puhkeruum", 0.50),
            new EnergyDefault("school-lecture", "School: lecture hall", "Kool: auditoorium", 0.40),
            new EnergyDefault("school-staff", "School: teachers' room", "Kool: õpetajate tuba", 0.40),
            new EnergyDefault("school-sport", "School: sports hall", "Kool: võimla", 0.30),
            new EnergyDefault("school-dining", "School: canteen", "Kool: söökla", 0.20),
            new EnergyDefault("school-kitchen", "School: kitchen", "Kool: köök", 0.20),
            new EnergyDefault("school-library", "School: library", "Kool: raamatukogu", 0.40),
            new EnergyDefault("school-store", "School: copying or store room", "Kool: paljundusruum või ladu", 0.40),
            new EnergyDefault("hospital-ward", "Hospital: ward", "Haigla: palat", 0.00),
            new EnergyDefault("hospital-treatment", "Hospital: examination or treatment", "Haigla: läbivaatus või ravi", 0.40),
            new EnergyDefault("hospital-corridor", "Hospital: corridor", "Haigla: koridor", 0.00),
            new EnergyDefault("hospital-laboratory", "Hospital: laboratory", "Haigla: labor", 0.20),
            new EnergyDefault("hotel-room", "Hotel: guest room", "Hotell: numbrituba", 0.60),
            new EnergyDefault("hotel-lobby", "Hotel: lobby", "Hotell: fuajee", 0.00),
            new EnergyDefault("hotel-corridor", "Hotel: corridor, dimmed", "Hotell: koridor, hämardatav", 0.40),
            new EnergyDefault("restaurant-dining", "Restaurant: dining room", "Restoran: söögisaal", 0.00),
            new EnergyDefault("shop-sales", "Shop: sales area", "Kauplus: müügisaal", 0.00),
            new EnergyDefault("shop-store", "Shop: store room", "Kauplus: ladu", 0.20),
            new EnergyDefault("factory-hall", "Factory: assembly hall", "Tehas: koostesaal", 0.00),
            new EnergyDefault("factory-small", "Factory: smaller assembly room", "Tehas: väiksem koosteruum", 0.20),
            new EnergyDefault("factory-rack", "Factory: racked storage", "Tehas: riiulladu", 0.40),
            new EnergyDefault("other-waiting", "Waiting room", "Ooteruum", 0.00),
            new EnergyDefault("other-stairs", "Stairs, dimmed", "Trepp, hämardatav", 0.20),
            new EnergyDefault("other-sport", "Sports hall", "Spordisaal", 0.30),
            new EnergyDefault("other-parking", "Car park, public", "Parkla, avalik", 0.80),
            new EnergyDefault("other-parking-office", "Car park of an office", "Büroo parkla", 0.95)
        };

        public static EnergyDefault Building(string key) => BuildingHours.FirstOrDefault(d => d.Key == key);
        public static EnergyDefault Room(string key) => Absences.FirstOrDefault(d => d.Key == key);

        /// <summary>FOC of the control system (table E.1).</summary>
        public static double ControlFactor(PresenceControl c)
        {
            switch (c)
            {
                case PresenceControl.ManualWithSweep:
                case PresenceControl.AutoOnDimmed: return 0.95;
                case PresenceControl.AutoOnAutoOff:
                case PresenceControl.ManualOnDimmed: return 0.90;
                case PresenceControl.ManualOnAutoOff: return 0.80;
                default: return 1;
            }
        }

        /// <summary>FO from the control system's factor and the absence (formulas 4 to 6).</summary>
        public static double OccupancyFactor(double control, double absence) =>
            absence < 0.2 ? 1 - (1 - control) * absence / 0.2
            : absence < 0.9 ? control + 0.2 - absence
            : (7 - 10 * control) * (absence - 1);

        /// <summary>FC with constant light: the mean between new (the maintenance factor) and full power (formula G.2).</summary>
        public static double ConstantLightFactor(double maintenanceFactor) => (1 + maintenanceFactor) / 2;
    }
}
