using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Photometry;

namespace LightCalcs.Report
{
    /// <summary>The yearly lighting energy of one room (EN 15193-1).</summary>
    public class RoomEnergy
    {
        public int RoomIndex { get; set; }
        public string Name { get; set; } = "";
        public double AreaM2 { get; set; }
        public int LuminaireCount { get; set; }

        /// <summary>Installed power Pn, W.</summary>
        public double PowerW { get; set; }

        /// <summary>For the light itself (formula 10) and for controls and battery charging (formula 11), kWh a year.</summary>
        public double LightingKWh { get; set; }
        public double StandbyKWh { get; set; }

        /// <summary>The same as <see cref="LightingKWh"/> with the light scenes' levels and times; null when no scene has a time.</summary>
        public double? SceneLightingKWh { get; set; }

        public double TotalKWh => LightingKWh + StandbyKWh;
        public double Leni => TotalKWh / AreaM2;
        public double? SceneTotalKWh => SceneLightingKWh + StandbyKWh;
        public double? SceneLeni => SceneTotalKWh / AreaM2;
    }

    /// <summary>Why an area's energy cannot be calculated.</summary>
    public enum EnergyProblem
    {
        None,
        /// <summary>The user has entered no operating hours.</summary>
        NoHours,
        /// <summary>The light files of some types give no power and the user typed none (<see cref="EnergyAssessment.WithoutPower"/>).</summary>
        NoPower,
        /// <summary>Constant light needs the maintenance factor.</summary>
        NoFactor,
        /// <summary>The light scenes take more than all of the time.</summary>
        SceneTimes,
        /// <summary>No luminaire stands in a room.</summary>
        NoLuminaires
    }

    /// <summary>
    /// The energy an area's normal lighting uses in a year and the LENI (kWh/m² a year), after method 1 of EN 15193-1 with the time step
    /// of a year. Daylight counts only when the user gives its factor. The standard knows no light scenes, so their energy stands beside
    /// its result and never in place of it; a luminaire's power is then taken in proportion to its light.
    /// </summary>
    public class EnergyAssessment
    {
        public EnergyUse Use { get; private set; }
        public EnergyProblem Problem { get; private set; }

        /// <summary>Types whose light file gives no power, and whether the user has typed it.</summary>
        public List<(string TypeName, double? TypedW)> WithoutPower { get; } = new List<(string, double?)>();

        /// <summary>FO, FD and FC.</summary>
        public double OccupancyFactor { get; private set; } = 1;
        public double DaylightFactor { get; private set; } = 1;
        public double ConstantLightFactor { get; private set; } = 1;

        /// <summary>The rooms with luminaires, in the job's order; empty with a <see cref="Problem"/>.</summary>
        public List<RoomEnergy> Rooms { get; } = new List<RoomEnergy>();

        /// <summary>Names of the rooms without a luminaire of their own: they are in no sum.</summary>
        public List<string> DarkRooms { get; } = new List<string>();

        public RoomEnergy Of(int roomIndex) => Rooms.FirstOrDefault(r => r.RoomIndex == roomIndex);

        public static string TypeNameOf(ComputeSource s) => string.IsNullOrEmpty(s.TypeName) ? s.Mapping?.TypeKey ?? "" : s.TypeName;

        /// <summary>Power by the light file, W; null when it gives none.</summary>
        static double? FilePower(ComputeSource s)
        {
            string path = s.Mapping?.PhotometricFilePath ?? "";
            double? w = path.Length == 0 ? null : PhotometryLibrary.Load(path)?.Result?.Data?.InputPowerW;
            return w > 0 ? w : null;
        }

        /// <param name="output">The last results: their rooms and maintenance factor.</param>
        /// <param name="normal">The area's settings as they are entered now.</param>
        public static EnergyAssessment Of(CalculationJobInput input, CalculationJobOutput output, NormalLighting normal)
        {
            EnergyUse use = normal?.Energy ?? new EnergyUse();
            var a = new EnergyAssessment { Use = use };
            List<RoomPolygon> rooms = output?.Rooms?.Count > 0 ? output.Rooms : input?.Rooms ?? new List<RoomPolygon>();
            var own = rooms.Select(r => TabularGlare.SourcesIn(input, r).Select(i => input.Sources[i]).ToList()).ToList();

            var power = new Dictionary<string, double>();
            foreach (ComputeSource s in own.SelectMany(x => x).GroupBy(LuminaireArticle.KeyOf).Select(g => g.First()))
            {
                double? w = FilePower(s);
                if (w == null)
                {
                    string type = TypeNameOf(s);
                    if (use.TypePowers.TryGetValue(type, out double typed)) w = typed;
                    if (a.WithoutPower.All(x => x.TypeName != type)) a.WithoutPower.Add((type, w));
                }
                power[LuminaireArticle.KeyOf(s)] = w ?? 0;
            }

            List<LightScene> scenes = (normal?.LightScenes ?? new List<LightScene>()).Where(s => s.TimeShare > 0).ToList();
            double timed = scenes.Sum(s => s.TimeShare.Value);
            double? factor = output?.MaintenanceFactor;
            a.Problem = own.All(x => x.Count == 0) ? EnergyProblem.NoLuminaires
                : !use.HasHours ? EnergyProblem.NoHours
                : a.WithoutPower.Any(x => x.TypedW == null) ? EnergyProblem.NoPower
                : use.HasConstantLight && factor == null ? EnergyProblem.NoFactor
                : timed > 1 + 1e-9 ? EnergyProblem.SceneTimes : EnergyProblem.None;
            if (a.Problem != EnergyProblem.None) return a;

            a.OccupancyFactor = use.OccupancyFactor;
            a.DaylightFactor = use.DaylightFactor ?? 1;
            a.ConstantLightFactor = use.HasConstantLight ? EnergyDefaults.ConstantLightFactor(factor.Value) : 1;
            double hours = a.ConstantLightFactor * a.OccupancyFactor * (use.DaylightHours.Value * a.DaylightFactor + use.NightHours.Value);

            Dictionary<string, string> groupOf = LightScenes.GroupOf(normal);
            double LevelIn(LightScene scene, ComputeSource s) => scene.LevelOf(groupOf.TryGetValue(s.LuminaireKey, out string id) ? id : LightScenes.RestId);
            double litArea = rooms.Where((r, i) => own[i].Count > 0).Sum(r => r.EffectiveAreaM2);
            for (int i = 0; i < rooms.Count; i++)
            {
                double area = rooms[i].EffectiveAreaM2;
                if (own[i].Count == 0 || !(area > 0)) { a.DarkRooms.Add(rooms[i].Name ?? ""); continue; }
                double PowerOf(ComputeSource s) => power[LuminaireArticle.KeyOf(s)];
                double installed = own[i].Sum(PowerOf);
                // The batteries' power is one figure for the area, so a room gets its share by floor area
                double standby = (use.UsesDefaultControlStandby ? EnergyDefaults.ControlStandbyPerM2 * area : (use.ControlStandbyW ?? 0) * own[i].Count * EnergyDefaults.HoursPerYear / 1000)
                    + (use.UsesDefaultBatteryCharging ? EnergyDefaults.BatteryChargingPerM2 * area : (use.BatteryChargingW ?? 0) * area / litArea * EnergyDefaults.HoursPerYear / 1000);
                a.Rooms.Add(new RoomEnergy
                {
                    RoomIndex = i, Name = rooms[i].Name ?? "", AreaM2 = area, LuminaireCount = own[i].Count, PowerW = installed,
                    LightingKWh = installed * hours / 1000, StandbyKWh = standby,
                    SceneLightingKWh = scenes.Count == 0 ? (double?)null
                        : (scenes.Sum(s => s.TimeShare.Value * own[i].Sum(x => PowerOf(x) * LevelIn(s, x))) + (1 - timed) * installed) * hours / 1000
                });
            }
            return a;
        }

        /// <summary>Several rooms as one: the sums, and LENI over all their floor.</summary>
        public static RoomEnergy Sum(IReadOnlyCollection<RoomEnergy> rooms) => new RoomEnergy
        {
            RoomIndex = -1, AreaM2 = rooms.Sum(r => r.AreaM2), LuminaireCount = rooms.Sum(r => r.LuminaireCount), PowerW = rooms.Sum(r => r.PowerW),
            LightingKWh = rooms.Sum(r => r.LightingKWh), StandbyKWh = rooms.Sum(r => r.StandbyKWh),
            SceneLightingKWh = rooms.All(r => r.SceneLightingKWh == null) ? (double?)null : rooms.Sum(r => r.SceneLightingKWh ?? r.LightingKWh)
        };
    }
}
