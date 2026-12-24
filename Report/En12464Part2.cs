using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;

namespace LightCalcs.Report
{
    /// <summary>
    /// Compares an outdoor area with the values the user entered for it: the average illuminance Em, the uniformity U0 = lowest :
    /// average, the highest glare rating RG and, once the environmental zone is chosen, the share of the light that goes upwards.
    /// EN 12464-2 sets these per task, so nothing is required until the user enters it or picks a row of <see cref="ExteriorProfiles"/>.
    /// <para>
    /// In an area with task areas Em and U0 are judged there and on the 2 m around them, not over the whole area. Em is a
    /// maintained value, so it is not judged without a maintenance factor. RG is judged by its highest value at the grid points
    /// and all directions, not rounded.
    /// </para>
    /// <para>
    /// Not checked: light on neighbouring properties and its intensity, the luminance of facades and signs, the threshold
    /// increment for traffic, and the colour rendering. The report says so.
    /// </para>
    /// </summary>
    public static class En12464Part2
    {
        /// <summary>Lowest uniformity of a task area's surroundings.</summary>
        public const double SurroundingUniformity = 0.1;

        /// <summary>Average illuminance the immediate surroundings of a task area need, lx; between the standard's steps the lower one counts, and under 50 lx it sets none.</summary>
        public static double? SurroundingLx(double taskLx) =>
            taskLx >= 500 ? 100 : taskLx >= 300 ? 75 : taskLx >= 200 ? 50 : taskLx >= 150 ? 30 : taskLx >= 50 ? 20 : (double?)null;

        /// <summary>Highest share of the light that may go upwards in an environmental zone, %.</summary>
        public static double HighestUpward(EnvironmentalZone zone) =>
            zone == EnvironmentalZone.E4 ? 15 : zone == EnvironmentalZone.E3 ? 5 : zone == EnvironmentalZone.E2 ? 2.5 : 0;

        /// <summary>Whether these results are of an outdoor area.</summary>
        public static bool Applies(CalculationJobOutput output) => output?.Engine == ExteriorLightingEngine.EngineId && output.Has(ResultQuantity.Illuminance);

        /// <summary>The task areas of a part of the area (of all parts when <paramref name="room"/> is null) that the results hold, judged when <paramref name="canJudge"/>.</summary>
        public static List<TaskAreaAssessment> TaskAreas(CalculationJobOutput output, ExteriorLighting required, int? room, bool canJudge, ReportText t) =>
            En12464.TaskAreas(output, required?.TaskAreas, required?.RequiredAverageLx, required?.RequiredUniformity, SurroundingLx, SurroundingUniformity, t.SurroundingNamedOutdoors, room, canJudge, t);

        public static RoomAssessment Assess(RoomStatistics room, CalculationJobOutput output, ExteriorLighting required, bool outdated, ReportText t)
        {
            var a = new RoomAssessment { Room = room };
            ModeStatistics e = room[ResultQuantity.Illuminance], g = room[ResultQuantity.OutdoorGlare];
            RoomAssessment Not(RoomNotAssessedReason why) { a.Results.Clear(); a.Reason = why; return a; }

            if (required == null || !required.HasRequirements) return Not(RoomNotAssessedReason.NoRequirements);
            if (outdated) return Not(RoomNotAssessedReason.Outdated);
            if (e == null || e.Count == 0 || e.Count < room.ReceiverCount) return Not(RoomNotAssessedReason.NoValues);
            if (required.NeedsFactor && output.MaintenanceFactor == null) return Not(RoomNotAssessedReason.NoMaintenanceFactor);

            List<TaskAreaAssessment> tasks = TaskAreas(output, required, room.RoomIndex, true, t);
            bool byTask = tasks.Any(x => x.Area.IsTask);
            if (!byTask && required.RequiredAverageLx is double lx)
                a.Results.Add(new CriterionResult { Name = t.CritEm, Target = "≥ " + En12464.Number(lx) + " lx", Value = En12464.Lux(e.Mean, lx) + " lx", Passed = e.Mean >= lx - 1e-9 });
            if (!byTask && required.RequiredUniformity is double u)
                a.Results.Add(new CriterionResult { Name = t.CritU0, Target = "≥ " + En12464.Number(u), Value = En12464.Uniformity(e.UniformityMinToMean()), Passed = e.UniformityMinToMean() >= u - 1e-9 });
            bool noGlare = required.HighestGlare != null && (g == null || g.Count < room.ReceiverCount);
            if (required.HighestGlare is double limit && !noGlare)
                a.Results.Add(new CriterionResult { Name = t.CritRg, Target = "≤ " + En12464.Number(limit), Value = Glare(g.Max, limit), Passed = g.Max <= limit + 1e-9 });
            bool noUpward = required.Zone != null && output.UpwardShare == null;
            if (required.Zone is EnvironmentalZone zone && output.UpwardShare is double up)
                a.Results.Add(new CriterionResult { Name = t.CritRul, Target = "≤ " + En12464.Number(HighestUpward(zone)) + " %", Value = Upward(up), Passed = ShownUpward(up) <= HighestUpward(zone) + 1e-9 });
            foreach (TaskAreaAssessment task in tasks) a.Results.AddRange(task.Results);
            a.Outcome = a.Results.Any(r => !r.Passed) ? RoomOutcome.Fail : noGlare || noUpward || a.Results.Count == 0 ? RoomOutcome.NotAssessed : RoomOutcome.Pass;
            if (noGlare || noUpward) a.Reason = RoomNotAssessedReason.NoValues;
            else if (a.Results.Count == 0) a.Reason = RoomNotAssessedReason.NoRequirements;       // only a task area elsewhere asks for something
            return a;
        }

        /// <summary>The numbers in one line for the Results page: "Average 12.3 lx (≥ 10), uniformity 0.31 (≥ 0.25), RG 41.2 (≤ 50), light upwards 0.0 %".</summary>
        public static string Line(RoomStatistics room, CalculationJobOutput output, ExteriorLighting required, bool byTaskArea = false)
        {
            string Limit(string sign, double? v, string unit = "") => v is double x ? $" ({sign} {En12464.Number(x)}{unit})" : "";
            ModeStatistics e = room[ResultQuantity.Illuminance], g = room[ResultQuantity.OutdoorGlare];
            if (e == null || e.Count == 0) return "";
            double? lx = byTaskArea ? null : required?.RequiredAverageLx, u0 = byTaskArea ? null : required?.RequiredUniformity;
            string line = $"Average {En12464.Lux(e.Mean, lx)} lx{Limit("≥", lx)}, uniformity {En12464.Uniformity(e.UniformityMinToMean())}{Limit("≥", u0)}";
            line += g != null && g.Count > 0 ? $", RG {Glare(g.Max, required?.HighestGlare)}{Limit("≤", required?.HighestGlare)}" : ", RG not calculated";
            if (output?.UpwardShare is double up)
                line += $", light upwards {Upward(up)}{Limit("≤", required?.Zone is EnvironmentalZone z ? HighestUpward(z) : (double?)null, " %")}";
            return line;
        }

        /// <summary>RG with one decimal; one just above what is allowed is rounded up, so 50.04 does not read as 50.0. The engine gives 10 for everything below.</summary>
        public static string Glare(double v, double? highest = null)
        {
            if (double.IsNaN(v)) return "–";
            if (v <= OutdoorGlareRating.Lowest) return "≤ " + En12464.Number(OutdoorGlareRating.Lowest);
            double shown = Math.Round(v, 1);
            return (v > highest + 1e-9 && shown <= highest ? Math.Ceiling(v * 10) / 10 : shown).ToString("0.0", CultureInfo.InvariantCulture);
        }

        /// <summary>The upward share in per cent as it is judged and shown, with one decimal: no light file is more exact.</summary>
        public static double ShownUpward(double share) => Math.Round(share * 100, 1, MidpointRounding.AwayFromZero);
        public static string Upward(double share) => ShownUpward(share).ToString("0.0", CultureInfo.InvariantCulture) + " %";
    }
}
