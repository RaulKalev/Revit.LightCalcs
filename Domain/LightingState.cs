using System;
using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Domain
{
    /// <summary>
    /// What an area keeps apart for each of its lightings (emergency, normal, outdoor): the luminaire types left out, the grid, the maintenance
    /// factor and the last calculation. The area's own properties hold the lighting that is shown; the other one waits here
    /// (<see cref="AnalysisArea.Other"/>) until <see cref="AnalysisArea.SwitchTo"/> changes them over. Layout, luminaires, light
    /// files, zones and <see cref="NormalLighting"/> are the area's, so both lightings share them or only one has them.
    /// </summary>
    public class LightingState
    {
        public CalculationMode Mode { get; set; }
        public AnalysisSettings Settings { get; set; } = new AnalysisSettings();
        public GroupFilterType GroupFilter { get; set; } = GroupFilterType.All;

        /// <summary>Type keys of the luminaires that take no part (<see cref="LuminaireTypeMapping.IsLeftOut"/>).</summary>
        public List<string> LeftOutTypes { get; set; } = new List<string>();

        public double? MaintenanceFactor { get; set; }

        public string LastJobId { get; set; } = "";
        public DateTime? LastRunUtc { get; set; }
        public CalculationQuality? LastRunQuality { get; set; }
        public string ResultFingerprint { get; set; } = "";

        public LightingState Clone()
        {
            var c = (LightingState)MemberwiseClone();
            c.Settings = (Settings ?? new AnalysisSettings()).Clone();
            c.LeftOutTypes = new List<string>(LeftOutTypes ?? new List<string>());
            return c;
        }

        public void ClearResults()
        {
            LastJobId = "";
            LastRunUtc = null;
            LastRunQuality = null;
            ResultFingerprint = "";
        }

        internal void Normalise()
        {
            Settings = Settings ?? new AnalysisSettings();
            LeftOutTypes = (LeftOutTypes ?? new List<string>()).Where(k => k != null).Distinct().ToList();
            LastJobId = LastJobId ?? "";
            ResultFingerprint = ResultFingerprint ?? "";
            if (!(MaintenanceFactor > 0 && MaintenanceFactor <= 1)) MaintenanceFactor = null;
        }

        /// <summary>Whether the user set anything up here, apart from the luminaire types, that the other lighting does not have as well; emergency and outdoor lighting start on the floor.</summary>
        internal bool DiffersFrom(LightingState other) =>
            !string.IsNullOrEmpty(LastJobId) || MaintenanceFactor != null || GroupFilter != other.GroupFilter ||
            Settings.GridSpacingM != other.Settings.GridSpacingM || Settings.ReceiverHeightM != (AnalysisArea.StartsOnFloor(Mode) ? 0 : other.Settings.ReceiverHeightM) ||
            Settings.BoundaryOffsetM != other.Settings.BoundaryOffsetM || Settings.UseMinValueThreshold != other.Settings.UseMinValueThreshold ||
            Settings.MinValueThreshold != other.Settings.MinValueThreshold;
    }

    /// <summary>One calculation of a project: an area and the lighting it is calculated for.</summary>
    public struct AreaRun
    {
        public AreaRun(string areaId, CalculationMode mode) { AreaId = areaId; Mode = mode; }
        public string AreaId { get; }
        public CalculationMode Mode { get; }
    }
}
