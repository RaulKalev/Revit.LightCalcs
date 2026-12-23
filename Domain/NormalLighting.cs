using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Domain
{
    /// <summary>
    /// What a normal (EN 12464-1) calculation needs besides the grid: how much light the room's surfaces reflect, the
    /// observers' eyes, and the values the area has to reach. Stored with the area (<see cref="AnalysisArea.Normal"/>).
    /// </summary>
    public class NormalLighting
    {
        /// <summary>
        /// Share of the light each surface reflects (0..<see cref="MaxReflectance"/>). The starting values are the usual ones of
        /// a light room; the page and the report always show them.
        /// </summary>
        public double CeilingReflectance { get; set; } = 0.7;
        public double WallReflectance { get; set; } = 0.5;
        public double FloorReflectance { get; set; } = 0.2;

        /// <summary>Highest reflectance accepted: fresh white paint stays below it, and at 1 the light would never end.</summary>
        public const double MaxReflectance = 0.95;

        /// <summary>Ceiling height above the floor, metres; null = the height of the highest ceiling luminaire of each room.</summary>
        public double? CeilingHeightM { get; set; }

        /// <summary>Height of the observers' eyes for UGR, metres: 1.2 m sitting.</summary>
        public double EyeHeightM { get; set; } = 1.2;

        /// <summary>
        /// The values the area has to reach, entered by the user from EN 12464-1 or the project's brief; null = not checked.
        /// They do not change the calculation.
        /// </summary>
        public double? RequiredAverageLx { get; set; }
        public double? RequiredUniformity { get; set; }
        public double? HighestUgr { get; set; }

        /// <summary>Required averages (lx) of the cylindrical illuminance and on the walls and the ceiling; null = not checked.</summary>
        public double? RequiredCylindricalLx { get; set; }
        public double? RequiredWallLx { get; set; }
        public double? RequiredCeilingLx { get; set; }

        /// <summary>Where the work is done. In a room with one, the average and the uniformity are judged there and not over the whole room.</summary>
        public List<TaskArea> TaskAreas { get; set; } = new List<TaskArea>();

        /// <summary>
        /// Luminaires dimmed together, and the scenes that dim them. The required values above are for the full light; a scene has
        /// its own (<see cref="LightScene.RequiredAverageLx"/>). Neither changes the results at full light.
        /// </summary>
        public List<LightGroup> LightGroups { get; set; } = new List<LightGroup>();
        public List<LightScene> LightScenes { get; set; } = new List<LightScene>();

        /// <summary>Hours, controls and standby for the yearly energy; they change no lighting result.</summary>
        public EnergyUse Energy { get; set; } = new EnergyUse();

        /// <summary>What the rooms are used for, as the user words it ("Office: writing, reading"): printed with the required values.</summary>
        public string UtilisationProfile { get; set; } = "";

        public bool HasRequirements => RequiredAverageLx != null || RequiredUniformity != null || HighestUgr != null || HasSurfaceRequirements ||
                                       TaskAreas.Any(a => a.RequiredAverageLx != null || a.RequiredUniformity != null);

        [Newtonsoft.Json.JsonIgnore]
        public bool HasSurfaceRequirements => RequiredCylindricalLx != null || RequiredWallLx != null || RequiredCeilingLx != null;

        /// <summary>Whether an average is required anywhere: averages are maintained values and need the maintenance factor.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public bool NeedsFactor => RequiredAverageLx != null || HasSurfaceRequirements || TaskAreas.Any(a => a.RequiredAverageLx != null);

        /// <summary>Whether anything differs from the starting values.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public bool IsChanged
        {
            get
            {
                var fresh = new NormalLighting();
                return HasRequirements || TaskAreas.Count > 0 || LightGroups.Count > 0 || LightScenes.Count > 0 || Energy?.IsChanged == true || !string.IsNullOrEmpty(UtilisationProfile) || CeilingHeightM != null || EyeHeightM != fresh.EyeHeightM ||
                       CeilingReflectance != fresh.CeilingReflectance || WallReflectance != fresh.WallReflectance || FloorReflectance != fresh.FloorReflectance;
            }
        }

        public NormalLighting Clone()
        {
            var c = (NormalLighting)MemberwiseClone();
            c.TaskAreas = (TaskAreas ?? new List<TaskArea>()).Select(a => a.Clone()).ToList();
            c.LightGroups = (LightGroups ?? new List<LightGroup>()).Select(g => g.Clone()).ToList();
            c.LightScenes = (LightScenes ?? new List<LightScene>()).Select(s => s.Clone()).ToList();
            c.Energy = (Energy ?? new EnergyUse()).Clone();
            return c;
        }

        /// <summary>Puts values a file should not hold back to usable ones.</summary>
        public void Normalise()
        {
            var fresh = new NormalLighting();
            if (!IsReflectance(CeilingReflectance)) CeilingReflectance = fresh.CeilingReflectance;
            if (!IsReflectance(WallReflectance)) WallReflectance = fresh.WallReflectance;
            if (!IsReflectance(FloorReflectance)) FloorReflectance = fresh.FloorReflectance;
            if (!(EyeHeightM > 0 && EyeHeightM <= 3)) EyeHeightM = fresh.EyeHeightM;
            if (!(CeilingHeightM > 0.5 && CeilingHeightM <= 50)) CeilingHeightM = null;
            if (!(RequiredAverageLx > 0)) RequiredAverageLx = null;
            if (!(RequiredUniformity > 0 && RequiredUniformity <= 1)) RequiredUniformity = null;
            if (!(HighestUgr > 0)) HighestUgr = null;
            if (!(RequiredCylindricalLx > 0)) RequiredCylindricalLx = null;
            if (!(RequiredWallLx > 0)) RequiredWallLx = null;
            if (!(RequiredCeilingLx > 0)) RequiredCeilingLx = null;
            UtilisationProfile = UtilisationProfile ?? "";
            TaskAreas = (TaskAreas ?? new List<TaskArea>()).Where(a => a != null).ToList();
            foreach (TaskArea a in TaskAreas) a.Normalise();
            Domain.LightScenes.Normalise(this);
            Energy = Energy ?? new EnergyUse();
            Energy.Normalise();
        }

        /// <summary>
        /// Largest distance between calculation points in a room this size (EN 12464-1): 0.2 * 5^log10(d) metres, where d is the longer
        /// side, or the shorter one when the room is at least twice as long as it is wide; never over <paramref name="most"/> metres (10 indoors, 5 outdoors).
        /// </summary>
        public static double LargestGridSpacingM(double lengthM, double widthM, double most = 10)
        {
            double longer = System.Math.Max(lengthM, widthM), shorter = System.Math.Min(lengthM, widthM);
            double d = longer >= 2 * shorter - 1e-9 ? shorter : longer;
            return d > 0 ? System.Math.Min(most, 0.2 * System.Math.Pow(5, System.Math.Log10(d))) : most;
        }

        static bool IsReflectance(double v) => v >= 0 && v <= MaxReflectance;
    }
}
