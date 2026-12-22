using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;

namespace LightCalcs.Report
{
    /// <summary>Language of the report text.</summary>
    public enum ReportLanguage
    {
        English,
        Estonian
    }

    /// <summary>Paper size; pages are always portrait.</summary>
    public enum ReportPageFormat
    {
        A4,
        A3
    }

    /// <summary>Who and what the report is for: the cover page and the page header. Stored with the project.</summary>
    public class ProjectInfo
    {
        public string ProjectName { get; set; } = "";
        public string ProjectNumber { get; set; } = "";
        public string Client { get; set; } = "";
        public string Company { get; set; } = "";
        public string Author { get; set; } = "";
        public string CheckedBy { get; set; } = "";
        public string Revision { get; set; } = "";
        public string Description { get; set; } = "";

        /// <summary>PNG or JPEG drawn on the cover; empty = none.</summary>
        public string LogoPath { get; set; } = "";

        public ProjectInfo Clone() => (ProjectInfo)MemberwiseClone();
    }

    /// <summary>
    /// Pass/fail targets evaluated per room on one result quantity. Every check is off and every target is empty by
    /// default: the values come from the project's own requirements, not from this plugin. Stored with the project.
    /// </summary>
    public class ReportCriteria
    {
        /// <summary>The quantity the criteria are checked on.</summary>
        public ResultQuantity Quantity { get; set; } = ResultQuantity.Illuminance;

        public bool CheckMinimum { get; set; }
        /// <summary>Lowest value allowed at the room's points (in the quantity's unit).</summary>
        public double MinimumValue { get; set; }

        public bool CheckAverage { get; set; }
        /// <summary>Lowest room average allowed (in the quantity's unit).</summary>
        public double AverageMin { get; set; }

        public bool CheckMaxToMin { get; set; }
        /// <summary>Largest max : min ratio allowed within a room (n for n : 1).</summary>
        public double MaxToMinLimit { get; set; }

        /// <summary>
        /// Share of a room's points (0..1) that has to meet the point criteria (minimum, max : min).
        /// 1 = every point; e.g. 0.9 ignores the worst 10 % (points close to walls and corners).
        /// </summary>
        public double PointCoverage { get; set; } = 1.0;

        /// <summary>Rooms without picked elements are listed but not judged (what reaches them from the next room is not a design target).</summary>
        public bool SkipRoomsWithoutLuminaires { get; set; } = true;

        /// <summary>Whether any criterion is switched on.</summary>
        public bool AnyChecked => CheckMinimum || CheckAverage || CheckMaxToMin;

        public ReportCriteria Clone() => (ReportCriteria)MemberwiseClone();
    }

    /// <summary>What a report contains. The last options used are stored with the project.</summary>
    public class ReportOptions
    {
        public ReportLanguage Language { get; set; } = ReportLanguage.English;
        public ReportPageFormat PageFormat { get; set; } = ReportPageFormat.A4;

        public bool IncludeCover { get; set; } = true;
        public bool IncludeContents { get; set; } = true;
        public bool IncludeSummary { get; set; } = true;
        public bool IncludeInputs { get; set; } = true;
        public bool IncludeWalls { get; set; } = true;
        public bool IncludeLuminaires { get; set; } = true;
        public bool IncludeLuminaireInstances { get; set; } = true;
        public bool IncludeRoomDetails { get; set; } = true;
        public bool IncludeValueCharts { get; set; } = true;
        public bool IncludeCriteria { get; set; } = true;
        public bool IncludeMethod { get; set; } = true;

        /// <summary>Contour lines on the plan figures.</summary>
        public bool ShowIsolines { get; set; } = true;

        /// <summary>
        /// Quantities in the tables (summary, room statistics) and the CSV files. Criteria are checked whatever is
        /// chosen here.
        /// </summary>
        public List<ResultQuantity> TableModes { get; set; } = new List<ResultQuantity> { ResultQuantity.Illuminance };

        /// <summary>Whether the tables show <paramref name="mode"/>. UGR goes with the illuminance.</summary>
        public bool InTables(ResultQuantity mode) => WithGlare(TableModes).Contains(mode);

        /// <summary>The chosen quantities, with UGR after the illuminance it belongs to (areas of emergency lighting have none).</summary>
        public static List<ResultQuantity> WithGlare(IEnumerable<ResultQuantity> chosen) =>
            (chosen ?? new ResultQuantity[0]).SelectMany(q => q == ResultQuantity.Illuminance ? new[] { q, ResultQuantity.Ugr } : new[] { q }).Distinct().ToList();

        /// <summary>Quantities drawn as plan figures for every area.</summary>
        public List<ResultQuantity> PlanModes { get; set; } = new List<ResultQuantity> { ResultQuantity.Illuminance };

        /// <summary>Quantities printed as value charts (numbers on the grid) for every room.</summary>
        public List<ResultQuantity> ValueChartModes { get; set; } = new List<ResultQuantity> { ResultQuantity.Illuminance };

        /// <summary>Areas left out (by id); every other calculated area is in the report (also areas added later).</summary>
        public List<string> ExcludedAreaIds { get; set; } = new List<string>();

        /// <summary>Rooms left out, as <see cref="RoomKey"/> values.</summary>
        public List<string> ExcludedRooms { get; set; } = new List<string>();

        /// <summary>Key of a room within an area for <see cref="ExcludedRooms"/>.</summary>
        public static string RoomKey(string areaId, string roomName) => (areaId ?? "") + "|" + (roomName ?? "");

        public ReportOptions Clone()
        {
            var c = (ReportOptions)MemberwiseClone();
            c.TableModes = new List<ResultQuantity>(TableModes ?? new List<ResultQuantity>());
            c.PlanModes = new List<ResultQuantity>(PlanModes ?? new List<ResultQuantity>());
            c.ValueChartModes = new List<ResultQuantity>(ValueChartModes ?? new List<ResultQuantity>());
            c.ExcludedAreaIds = new List<string>(ExcludedAreaIds ?? new List<string>());
            c.ExcludedRooms = new List<string>(ExcludedRooms ?? new List<string>());
            return c;
        }

        /// <summary>Paper size in PDF points (1/72 inch), portrait.</summary>
        public static (float Width, float Height) PageSizePt(ReportPageFormat format) =>
            format == ReportPageFormat.A3 ? (841.89f, 1190.55f) : (595.28f, 841.89f);
    }
}
