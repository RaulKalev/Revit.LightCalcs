using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Report;
using Newtonsoft.Json.Linq;
using static LightCalcs.Automation.AutomationProtocol;

namespace LightCalcs.Automation
{
    /// <summary>
    /// A calculation's values and verdicts per room and zone, by the same rules and rounding as the window and the report.
    /// Revit-free.
    /// </summary>
    public static class AutomationResults
    {
        /// <summary>
        /// The results of a job. <paramref name="area"/> is the area with the job's lighting shown (its required values are
        /// judged by), or null when it is gone; <paramref name="current"/>: whether its inputs are still those of the job.
        /// </summary>
        public static JObject Row(CalculationJobInput input, CalculationJobOutput output, AnalysisArea area, bool current)
        {
            var t = new ReportText(ReportLanguage.English);
            bool normal = En12464.Applies(output), outdoors = En12464Part2.Applies(output);
            bool outdated = area == null || !current;
            List<RoomStatistics> rooms = RoomStatisticsCalculator.Compute(input, output);
            var row = new JObject
            {
                ["jobId"] = output.JobId, ["areaId"] = output.AreaId, ["areaName"] = output.AreaName, ["mode"] = input.Mode.ToString(),
                ["results"] = (outdated ? AreaResultStatus.Outdated : AreaResultStatus.Current).ToString(),
                ["calculatedUtc"] = output.Timestamp.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                ["calculatedWith"] = new JObject
                {
                    ["gridSpacingM"] = input.Settings.GridSpacingM, ["heightM"] = input.Settings.ReceiverHeightM, ["borderM"] = input.Settings.BoundaryOffsetM,
                    ["maintenanceFactor"] = output.MaintenanceFactor, ["luminaires"] = input.Sources.Count
                },
                ["warnings"] = new JArray(output.Warnings ?? new List<string>()),
                ["rooms"] = new JArray(rooms.Select(r => outdoors ? Ground(r, output, area?.Exterior, outdated, t) : Room(r, output, normal, area?.Normal, outdated, t)))
            };
            if (normal && area != null)
                row["required"] = new JObject
                {
                    ["averageLx"] = area.Normal.RequiredAverageLx, ["uniformity"] = area.Normal.RequiredUniformity, ["highestUgr"] = area.Normal.HighestUgr,
                    ["utilisationProfile"] = area.Normal.UtilisationProfile,
                    ["cylindricalLx"] = area.Normal.RequiredCylindricalLx, ["wallLx"] = area.Normal.RequiredWallLx, ["ceilingLx"] = area.Normal.RequiredCeilingLx
                };
            if (outdoors)
            {
                row["upwardSharePercent"] = output.UpwardShare is double up ? En12464Part2.ShownUpward(up) : (double?)null;
                if (area != null)
                    row["required"] = new JObject
                    {
                        ["averageLx"] = area.Exterior.RequiredAverageLx, ["uniformity"] = area.Exterior.RequiredUniformity, ["highestRg"] = area.Exterior.HighestGlare,
                        ["environmentalZone"] = area.Exterior.Zone?.ToString(), ["utilisationProfile"] = area.Exterior.UtilisationProfile
                    };
                row["notChecked"] = t.OutdoorNotChecked;
            }
            if (!normal && !outdoors)
            {
                List<ZoneAssessment> zones = En1838.Assess(output);
                if (outdated) zones = En1838.WithoutVerdict(zones);
                row["zones"] = new JArray(zones.Select(z => Zone(z, t)));
            }
            return row;
        }

        private static JObject Room(RoomStatistics r, CalculationJobOutput output, bool normal, NormalLighting required, bool outdated, ReportText t)
        {
            ModeStatistics e = r[ResultQuantity.Illuminance];
            bool any = e != null && e.Count > 0;
            var row = new JObject
            {
                ["room"] = PlanFigureBuilder.RoomDisplayName(r.Name),
                ["key"] = r.RoomIndex >= 0 && r.RoomIndex < (output.Rooms?.Count ?? 0) ? output.Rooms[r.RoomIndex].ModelRoomKey : "",
                ["areaM2"] = Round(r.AreaM2, 1), ["luminaires"] = r.LuminaireCount, ["points"] = r.ReceiverCount,
                // A lowest value is cut off and a uniformity too, so neither reads as reaching what it does not
                ["averageLx"] = !any ? null : normal ? Shown(En12464.Lux(e.Mean, required?.RequiredAverageLx)) : Round(e.Mean),
                ["minimumLx"] = any ? Shown(En1838.Lux(e.Min)) : null,
                ["maximumLx"] = any ? Round(e.Max) : (double?)null,
                ["uniformity"] = any ? Shown(En12464.Uniformity(e.UniformityMinToMean())) : null
            };
            if (!normal) return row;
            RoomAssessment a = En12464.Assess(r, output, required, outdated, t);
            // Without the area nobody knows what was required
            if (required == null) a.Reason = RoomNotAssessedReason.Outdated;
            ModeStatistics ugr = r[ResultQuantity.Ugr];
            row["ugr"] = r.TabularUgr is double u ? En12464.Tabular(u) : null;
            row["ugrAtPointsUpTo"] = ugr != null && ugr.Count > 0 ? En12464.Glare(ugr.Max) : null;
            row["cylindricalLx"] = Average(r.Light?.Cylindrical, required?.RequiredCylindricalLx);
            row["wallLx"] = Average(r.Light?.Walls, required?.RequiredWallLx);
            row["ceilingLx"] = Average(r.Light?.Ceiling, required?.RequiredCeilingLx);
            List<TaskAreaAssessment> tasks = En12464.TaskAreas(output, required, r.RoomIndex, !outdated, t);
            if (tasks.Count > 0) row["taskAreas"] = new JArray(tasks.Select(TaskAreaRow));
            row["verdict"] = a.Outcome.ToString();
            string why = t.RoomNotAssessedText(a.Reason);
            if (why.Length > 0) row["reason"] = why;
            row["checks"] = new JArray(a.Results.Select(c =>
                new JObject { ["name"] = c.Name, ["required"] = c.Target, ["value"] = c.Value, ["passed"] = c.Passed }));
            return row;
        }

        /// <summary>An outdoor area judged by EN 12464-2.</summary>
        private static JObject Ground(RoomStatistics r, CalculationJobOutput output, ExteriorLighting required, bool outdated, ReportText t)
        {
            JObject row = Room(r, output, false, null, outdated, t);
            RoomAssessment a = En12464Part2.Assess(r, output, required, outdated, t);
            if (required == null) a.Reason = RoomNotAssessedReason.Outdated;
            ModeStatistics e = r[ResultQuantity.Illuminance], g = r[ResultQuantity.OutdoorGlare];
            if (e != null && e.Count > 0) row["averageLx"] = Shown(En12464.Lux(e.Mean, required?.RequiredAverageLx));
            row["rgUpTo"] = g != null && g.Count > 0 ? En12464Part2.Glare(g.Max, required?.HighestGlare) : null;
            List<TaskAreaAssessment> tasks = En12464Part2.TaskAreas(output, required, r.RoomIndex, !outdated, t);
            if (tasks.Count > 0) row["taskAreas"] = new JArray(tasks.Select(TaskAreaRow));
            row["verdict"] = a.Outcome.ToString();
            string why = t.OutdoorNotAssessedText(a.Reason);
            if (why.Length > 0) row["reason"] = why;
            row["checks"] = new JArray(a.Results.Select(c =>
                new JObject { ["name"] = c.Name, ["required"] = c.Target, ["value"] = c.Value, ["passed"] = c.Passed }));
            return row;
        }

        private static double? Average(LightLevel level, double? required) => level == null ? null : Shown(En12464.Lux(level.AverageLx, required));

        private static JObject TaskAreaRow(TaskAreaAssessment a) => new JObject
        {
            ["name"] = a.Area.Name, ["kind"] = a.Area.Kind.ToString(), ["heightM"] = a.Area.Kind == TaskAreaKind.Stairs ? (double?)null : a.Result.HeightM,
            ["lowestLx"] = Shown(En12464.Lux(a.Result.Task.LowestLx)), ["pointsAboveTheCeiling"] = a.Result.LeftOutCount, ["points"] = a.Result.PointCount,
            ["averageLx"] = Average(a.Result.Task, a.RequiredLx), ["uniformity"] = Shown(En12464.Uniformity(a.Result.Task.Uniformity)),
            ["requiredAverageLx"] = a.RequiredLx, ["requiredUniformity"] = a.RequiredUniformity,
            ["surroundingAverageLx"] = Average(a.Result.Surrounding, a.SurroundingLx),
            ["surroundingUniformity"] = a.Result.Surrounding == null ? null : Shown(En12464.Uniformity(a.Result.Surrounding.Uniformity)),
            ["requiredSurroundingLx"] = a.SurroundingLx, ["requiredSurroundingUniformity"] = a.SurroundingUniformity,
            ["backgroundAverageLx"] = Average(a.Result.Background, a.BackgroundLx),
            ["backgroundUniformity"] = a.Result.Background == null ? null : Shown(En12464.Uniformity(a.Result.Background.Uniformity)),
            ["requiredBackgroundLx"] = a.BackgroundLx, ["requiredBackgroundUniformity"] = a.BackgroundUniformity, ["verdict"] = a.Outcome.ToString()
        };

        private static JObject Zone(ZoneAssessment z, ReportText t)
        {
            FieldSummary s = z.Zone.Summary;
            bool any = s != null && s.Count > 0;
            var checks = new JArray();
            void Add(string name, ZoneCheck c, string value, string limit)
            {
                if (c != null) checks.Add(new JObject { ["name"] = name, ["clause"] = c.Clause, ["required"] = limit, ["value"] = value, ["passed"] = c.Passed });
            }
            Add("lowest illuminance", z.Minimum, En1838.Lux(z.Minimum?.Value ?? 0) + " lx", "≥ " + En12464.Number(z.Minimum?.Limit ?? 0) + " lx");
            Add("highest : lowest", z.MaxToMin, En1838.Ratio(z.MaxToMin?.Value ?? 0), "≤ " + CriteriaEvaluator.RatioText(z.MaxToMin?.Limit ?? 0));
            Add("lowest without the strongest luminaire", z.SecondLuminaire, En1838.Lux(z.SecondLuminaire?.Value ?? 0) + " lx", "≥ " + En12464.Number(z.SecondLuminaire?.Limit ?? 0) + " lx");
            Add(z.Zone.Kind == ZoneKind.Stairs ? "intensity in any direction" : "intensity near the horizontal", z.Glare, En1838.Candela(z.Glare?.Value ?? 0) + " cd", "≤ " + En12464.Number(z.Glare?.Limit ?? 0) + " cd");
            Add("distance to the nearest luminaire", z.Nearest, En1838.Metres(z.Nearest?.Value ?? 0) + " m", "≤ " + En12464.Number(z.Nearest?.Limit ?? 0) + " m");
            var row = new JObject
            {
                ["zone"] = z.Zone.Name, ["kind"] = z.Zone.Kind.ToString(), ["points"] = z.Zone.Values?.Length ?? 0,
                ["minimumLx"] = any ? Shown(En1838.Lux(s.Min)) : null, ["averageLx"] = any ? Round(s.Avg) : (double?)null, ["maximumLx"] = any ? Round(s.Max) : (double?)null,
                ["verdict"] = z.Outcome.ToString()
            };
            if (z.Zone.Kind == ZoneKind.General) row["heightM"] = z.Zone.HeightM;
            if (z.Zone.Kind == ZoneKind.HighRiskTaskArea)
            {
                row["heightM"] = z.Zone.HeightM;
                row["taskLx"] = z.Zone.TaskLx;
            }
            if (z.Outcome == RoomOutcome.NotAssessed) row["reason"] = t.NotAssessedReason(z.Reason);
            row["checks"] = checks;
            return row;
        }

        /// <summary>The number in a text that was rounded on purpose; null for "–".</summary>
        private static double? Shown(string text) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : (double?)null;
    }
}
