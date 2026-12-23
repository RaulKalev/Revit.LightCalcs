using System;
using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Domain
{
    /// <summary>
    /// How dark the surroundings of an outdoor area are by nature (EN 12464-2, 5.5): it decides how much light may go upwards.
    /// Persisted as an integer: append-only.
    /// </summary>
    public enum EnvironmentalZone
    {
        E0 = 0,
        E1 = 1,
        E2 = 2,
        E3 = 3,
        E4 = 4
    }

    /// <summary>
    /// What a calculation of an outdoor area (EN 12464-2) needs besides the grid: the observers' eyes, how much light the ground
    /// reflects, and the values the area has to reach. Stored with the area (<see cref="AnalysisArea.Exterior"/>).
    /// </summary>
    public class ExteriorLighting
    {
        /// <summary>Height of the observers' eyes for glare, metres: 1.5 m, as usual for the glare rating of outdoor areas.</summary>
        public double EyeHeightM { get; set; } = 1.5;

        /// <summary>
        /// Share of the light the ground reflects (0..<see cref="NormalLighting.MaxReflectance"/>). Only the glare rating uses it; the
        /// starting value is the one EN 12464-2 gives for when it is not known.
        /// </summary>
        public double GroundReflectance { get; set; } = 0.15;

        /// <summary>The values the area has to reach, chosen or entered by the user; null = not checked. They do not change the calculation.</summary>
        public double? RequiredAverageLx { get; set; }
        public double? RequiredUniformity { get; set; }

        /// <summary>Highest glare rating RG allowed.</summary>
        public double? HighestGlare { get; set; }

        /// <summary>Null = the light upwards is shown, but not checked.</summary>
        public EnvironmentalZone? Zone { get; set; }

        /// <summary>
        /// The places where something is done, such as a loading bay. Outdoors they work as <see cref="NormalLighting.TaskAreas"/> do in
        /// a room, with <see cref="SurroundingM"/> around them.
        /// </summary>
        public List<TaskArea> TaskAreas { get; set; } = new List<TaskArea>();

        /// <summary>What the area is used for, as the user words it: printed with the required values.</summary>
        public string UtilisationProfile { get; set; } = "";

        /// <summary>Width of the immediate surroundings of a task area (EN 12464-2: at least 2 m).</summary>
        public const double SurroundingM = 2;

        /// <summary>Largest distance between the points of a task area; a small one gets closer ones by the standard's grid formula.</summary>
        public const double TaskSpacingM = 1;

        /// <summary>Largest distance between calculation points that EN 12464-2 allows, metres.</summary>
        public const double LargestSpacingM = 5;

        public bool HasRequirements => RequiredAverageLx != null || RequiredUniformity != null || HighestGlare != null || Zone != null ||
                                       TaskAreas.Any(a => a.RequiredAverageLx != null || a.RequiredUniformity != null);

        /// <summary>Whether an average is required anywhere: averages are maintained values and need the maintenance factor.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public bool NeedsFactor => RequiredAverageLx != null || TaskAreas.Any(a => a.RequiredAverageLx != null);

        /// <summary>Whether anything differs from the starting values.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public bool IsChanged
        {
            get
            {
                var fresh = new ExteriorLighting();
                return HasRequirements || TaskAreas.Count > 0 || !string.IsNullOrEmpty(UtilisationProfile) ||
                       EyeHeightM != fresh.EyeHeightM || GroundReflectance != fresh.GroundReflectance;
            }
        }

        public ExteriorLighting Clone()
        {
            var c = (ExteriorLighting)MemberwiseClone();
            c.TaskAreas = (TaskAreas ?? new List<TaskArea>()).Select(a => a.Clone()).ToList();
            return c;
        }

        /// <summary>Puts values a file should not hold back to usable ones.</summary>
        public void Normalise()
        {
            var fresh = new ExteriorLighting();
            if (!(EyeHeightM > 0 && EyeHeightM <= 3)) EyeHeightM = fresh.EyeHeightM;
            if (!(GroundReflectance > 0 && GroundReflectance <= NormalLighting.MaxReflectance)) GroundReflectance = fresh.GroundReflectance;
            if (!(RequiredAverageLx > 0)) RequiredAverageLx = null;
            if (!(RequiredUniformity > 0 && RequiredUniformity <= 1)) RequiredUniformity = null;
            if (!(HighestGlare > 0)) HighestGlare = null;
            if (Zone is EnvironmentalZone z && !Enum.IsDefined(typeof(EnvironmentalZone), z)) Zone = null;
            UtilisationProfile = UtilisationProfile ?? "";
            TaskAreas = (TaskAreas ?? new List<TaskArea>()).Where(a => a != null).ToList();
            foreach (TaskArea a in TaskAreas) a.Normalise();
        }
    }
}
