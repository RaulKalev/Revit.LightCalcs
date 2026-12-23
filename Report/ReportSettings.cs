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

        /// <summary>Address of the site, on the cover.</summary>
        public string Address { get; set; } = "";
        public string Phone { get; set; } = "";
        public string Email { get; set; } = "";

        /// <summary>PNG or JPEG drawn on the cover and in the header of every page; empty = none.</summary>
        public string LogoPath { get; set; } = "";

        /// <summary>A large picture on the cover, such as a view of the building; empty = none.</summary>
        public string CoverImagePath { get; set; } = "";

        /// <summary>Pictures for the report's picture pages (renderings, views exported from Revit), in order.</summary>
        public List<ReportImage> Images { get; set; } = new List<ReportImage>();

        public ProjectInfo Clone()
        {
            var c = (ProjectInfo)MemberwiseClone();
            c.Images = (Images ?? new List<ReportImage>()).Where(i => i != null).Select(i => i.Clone()).ToList();
            return c;
        }
    }

    /// <summary>A picture the user adds to the report.</summary>
    public class ReportImage
    {
        public string Path { get; set; } = "";
        public string Caption { get; set; } = "";

        public ReportImage Clone() => (ReportImage)MemberwiseClone();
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

    /// <summary>How a report is arranged. Persisted as an integer: append-only.</summary>
    public enum ReportLayout
    {
        /// <summary>Storey by storey and room by room: each room has its summary, luminaires, layout plan and calculation objects.</summary>
        RoomByRoom = 0,
        /// <summary>One part per area, with its tables and plans over all its rooms.</summary>
        ByArea = 1
    }

    /// <summary>What a report contains. The last options used are stored with the project.</summary>
    public class ReportOptions
    {
        public ReportLanguage Language { get; set; } = ReportLanguage.English;
        public ReportPageFormat PageFormat { get; set; } = ReportPageFormat.A4;

        public ReportLayout Layout { get; set; } = ReportLayout.RoomByRoom;

        // ---- Room by room only ----
        public bool IncludeContacts { get; set; } = true;
        public bool IncludeDescription { get; set; } = true;
        public bool IncludeImages { get; set; } = true;
        /// <summary>Every luminaire type of the report with its article data, power and flux.</summary>
        public bool IncludeLuminaireList { get; set; } = true;
        /// <summary>One data sheet per luminaire type: polar curve, technical data and UGR table.</summary>
        public bool IncludeDataSheets { get; set; } = true;
        public bool IncludeRoomSummary { get; set; } = true;
        public bool IncludeRoomLayoutPlan { get; set; } = true;
        public bool IncludeCalculationObjects { get; set; } = true;
        public bool IncludeFalseColours { get; set; } = true;
        public bool IncludeGlossary { get; set; } = true;

        /// <summary>The most a year can have (a leap year).</summary>
        public const double HoursPerYear = 8784;

        /// <summary>Hours per year the lighting is on at full power, for the simple energy estimate of rooms without settings on the Energy page; null = no estimate.</summary>
        public double? AnnualOperatingHours { get; set; }

        // ---- Both layouts ----
        public bool IncludeCover { get; set; } = true;
        public bool IncludeContents { get; set; } = true;
        public bool IncludeSummary { get; set; } = true;
        public bool IncludeInputs { get; set; } = true;
        public bool IncludeWalls { get; set; } = true;
        public bool IncludeLuminaires { get; set; } = true;
        public bool IncludeLuminaireInstances { get; set; } = true;
        public bool IncludeRoomDetails { get; set; } = true;
        public bool IncludeValueCharts { get; set; } = true;
        /// <summary>The rooms in three dimensions, as they look and in false colours.</summary>
        public bool IncludeScenes { get; set; } = true;
        /// <summary>The light scenes of normal lighting: levels, results and a plan of each. Nothing where there are none.</summary>
        public bool IncludeLightScenes { get; set; } = true;
        /// <summary>The yearly energy and LENI of normal lighting. Nothing where no area has its energy settings.</summary>
        public bool IncludeEnergy { get; set; } = true;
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
            (chosen ?? new ResultQuantity[0]).SelectMany(q => q == ResultQuantity.Illuminance ? new[] { q, ResultQuantity.Ugr, ResultQuantity.OutdoorGlare } : new[] { q }).Distinct().ToList();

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
