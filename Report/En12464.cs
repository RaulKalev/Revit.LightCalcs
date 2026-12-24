using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;

namespace LightCalcs.Report
{
    /// <summary>Why a room of a normal lighting area has no pass or fail.</summary>
    public enum RoomNotAssessedReason
    {
        None,
        /// <summary>No required value was entered for the area.</summary>
        NoRequirements,
        /// <summary>An average is required, but the run had no maintenance factor.</summary>
        NoMaintenanceFactor,
        /// <summary>No values, or not at every point.</summary>
        NoValues,
        /// <summary>A highest UGR is required, but the tabular method gives none for the room (<see cref="TabularGlare"/>).</summary>
        NoGlare,
        /// <summary>The area's inputs changed after the run.</summary>
        Outdated,
        /// <summary>The result is from a version that did not calculate everything the verdict needs.</summary>
        OlderResult
    }

    /// <summary>The verdict on one task area: the area itself and the strip around it.</summary>
    public class TaskAreaAssessment
    {
        public TaskArea Area { get; set; }
        public TaskAreaResult Result { get; set; }

        /// <summary>The task area's own required values, else those of the room; null = not checked.</summary>
        public double? RequiredLx { get; set; }
        public double? RequiredUniformity { get; set; }

        /// <summary>What the surroundings need, from <see cref="RequiredLx"/> (<see cref="En12464.SurroundingLx"/>).</summary>
        public double? SurroundingLx { get; set; }
        public double? SurroundingUniformity { get; set; }

        /// <summary>What the background area needs, from <see cref="SurroundingLx"/>; null outdoors.</summary>
        public double? BackgroundLx { get; set; }
        public double? BackgroundUniformity { get; set; }

        /// <summary>The background area needs something, but the result is from a version that did not calculate it.</summary>
        public bool LacksBackground => (BackgroundLx != null || BackgroundUniformity != null) && Result.BackgroundPointCount == null;

        /// <summary>One for the task area, one for its surroundings and one for the background area, as far as something is required.</summary>
        public List<CriterionResult> Results { get; } = new List<CriterionResult>();
        public RoomOutcome Outcome => Results.Any(r => !r.Passed) ? RoomOutcome.Fail : Results.Count == 0 || LacksBackground ? RoomOutcome.NotAssessed : RoomOutcome.Pass;
    }

    /// <summary>
    /// Compares the rooms of a normal lighting area with the values the user entered for it: the average
    /// illuminance Em, the uniformity U0 = lowest : average, the highest UGR, and the averages of the cylindrical illuminance, the
    /// walls and the ceiling. EN 12464-1 sets these per task and room, so nothing is required until the user enters it or picks
    /// a row of <see cref="RoomProfiles"/>.
    /// <para>
    /// In a room with task areas Em and U0 are judged there, as the standard means them, and not over the whole room. The 0.5 m around a task
    /// area may have less light, by the standard's steps, and the floor up to 3 m farther out a third of that. A stair is judged on its treads besides the
    /// room's floor, by the same values; a calculation surface only by values of its own.
    /// </para>
    /// <para>
    /// Em is a maintained value, so it is not judged without a maintenance factor. UGR is judged by the tabular method, which the
    /// standard's limits are meant for, rounded to a whole number as DIALux does. UGR at the points shows where it glares and is
    /// information only.
    /// </para>
    /// </summary>
    public static class En12464
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Lowest uniformity of a task area's surroundings, and of the cylindrical illuminance, the walls and the ceiling.</summary>
        public const double SurroundingUniformity = 0.4, SurfaceUniformity = 0.1;

        /// <summary>Lowest uniformity of the background area (EN 12464-1, 5.3.6).</summary>
        public const double BackgroundUniformity = 0.1;

        /// <summary>
        /// Average illuminance the background area needs, lx: a third of what the immediate surroundings need (EN 12464-1, 5.3.5; its annex C
        /// divides the required value, not the calculated one). To one decimal, so that what is shown is what is judged.
        /// </summary>
        public static double BackgroundLx(double surroundingLx) => Math.Round(surroundingLx / 3, 1);

        /// <summary>Average illuminance the immediate surroundings of a task area need, lx; between the standard's steps the lower one counts.</summary>
        public static double SurroundingLx(double taskLx) => taskLx >= 750 ? 500 : taskLx >= 500 ? 300 : taskLx >= 300 ? 200 : taskLx >= 200 ? 150 : Math.Min(taskLx, 150);

        /// <summary>The task areas of a room (of all rooms when <paramref name="room"/> is null) that the results hold, judged when <paramref name="canJudge"/>.</summary>
        public static List<TaskAreaAssessment> TaskAreas(CalculationJobOutput output, NormalLighting required, int? room, bool canJudge, ReportText t) =>
            TaskAreas(output, required?.TaskAreas, required?.RequiredAverageLx, required?.RequiredUniformity, lx => SurroundingLx(lx), SurroundingUniformity, t.SurroundingNamed, room, canJudge, t, true);

        /// <summary>The same with what is required of the room and of the surroundings, which differ outdoors (<see cref="En12464Part2"/>).</summary>
        internal static List<TaskAreaAssessment> TaskAreas(CalculationJobOutput output, List<TaskArea> areas, double? averageLx, double? uniformity,
            Func<double, double?> surroundingLx, double surroundingUniformity, string surroundingName, int? room, bool canJudge, ReportText t, bool background = false)
        {
            var list = new List<TaskAreaAssessment>();
            foreach (TaskArea area in areas ?? new List<TaskArea>())
            {
                TaskAreaResult r = output?.TaskAreas?.FirstOrDefault(x => x.TaskAreaId == area.Id);
                if (r?.Task == null || (room != null && r.RoomIndex != room)) continue;
                var a = new TaskAreaAssessment
                {
                    Area = area, Result = r, RequiredLx = area.RequiredAverageLx ?? (area.Kind == TaskAreaKind.Surface ? null : averageLx),
                    RequiredUniformity = area.RequiredUniformity ?? (area.Kind == TaskAreaKind.Surface ? null : uniformity)
                };
                if (area.IsTask && a.RequiredLx is double lx) a.SurroundingLx = surroundingLx(lx);
                if (area.IsTask && a.RequiredUniformity != null) a.SurroundingUniformity = surroundingUniformity;
                if (background && a.SurroundingLx is double around) a.BackgroundLx = BackgroundLx(around);
                if (background && a.SurroundingUniformity != null) a.BackgroundUniformity = BackgroundUniformity;
                list.Add(a);
                // A stair with steps that were not calculated could be darker than it looks
                if (!canJudge || r.LeftOutCount > 0 || (a.RequiredLx != null && output.MaintenanceFactor == null)) continue;
                Judge(a.Results, string.Format(Inv, t.PartNamed(area.Kind), area.Name), r.Task, a.RequiredLx, a.RequiredUniformity);
                Judge(a.Results, string.Format(Inv, surroundingName, area.Name), r.Surrounding, a.SurroundingLx, a.SurroundingUniformity);
                Judge(a.Results, string.Format(Inv, t.BackgroundNamed, area.Name), r.Background, a.BackgroundLx, a.BackgroundUniformity);
            }
            return list;
        }

        /// <summary>Adds one result for an average and its uniformity, when either is required and there are values.</summary>
        static void Judge(List<CriterionResult> results, string name, LightLevel level, double? lx, double? uniformity)
        {
            if (level == null || (lx == null && uniformity == null)) return;
            string Both(string average, string u0) => string.Join(", ", new[] { average, u0 }.Where(s => s != null));
            results.Add(new CriterionResult
            {
                Name = name,
                Target = Both(lx is double e ? "≥ " + Number(e) + " lx" : null, uniformity is double u ? "U0 ≥ " + Number(u) : null),
                Value = Both(Lux(level.AverageLx, lx) + " lx", uniformity == null ? null : "U0 " + Uniformity(level.Uniformity)),
                Passed = !(lx is double min && !(level.AverageLx >= min - 1e-9)) && !(uniformity is double least && !(level.Uniformity >= least - 1e-9))
            });
        }

        /// <summary>Whether these results are of normal lighting.</summary>
        public static bool Applies(CalculationJobOutput output) => output?.Engine == RoomLightingEngine.EngineId && output.Has(ResultQuantity.Illuminance);

        public static RoomAssessment Assess(RoomStatistics room, CalculationJobOutput output, NormalLighting required, bool outdated, ReportText t)
        {
            var a = new RoomAssessment { Room = room };
            ModeStatistics e = room[ResultQuantity.Illuminance];
            RoomAssessment Not(RoomNotAssessedReason why) { a.Results.Clear(); a.Reason = why; return a; }

            if (required == null || !required.HasRequirements) return Not(RoomNotAssessedReason.NoRequirements);
            if (outdated) return Not(RoomNotAssessedReason.Outdated);
            if (e == null || e.Count == 0 || e.Count < room.ReceiverCount) return Not(RoomNotAssessedReason.NoValues);
            if (required.NeedsFactor && output.MaintenanceFactor == null) return Not(RoomNotAssessedReason.NoMaintenanceFactor);

            List<TaskAreaAssessment> tasks = TaskAreas(output, required, room.RoomIndex, true, t);
            bool byTask = tasks.Any(x => x.Area.IsTask);
            if (!byTask && required.RequiredAverageLx is double lx)
                a.Results.Add(new CriterionResult { Name = t.CritEm, Target = "≥ " + Number(lx) + " lx", Value = Lux(e.Mean, lx) + " lx", Passed = e.Mean >= lx - 1e-9 });
            if (!byTask && required.RequiredUniformity is double u)
                a.Results.Add(new CriterionResult { Name = t.CritU0, Target = "≥ " + Number(u), Value = Uniformity(e.UniformityMinToMean()), Passed = e.UniformityMinToMean() >= u - 1e-9 });
            bool noGlare = required.HighestUgr != null && room.TabularUgr == null;
            if (required.HighestUgr is double limit && room.TabularUgr is double ugr)
                a.Results.Add(new CriterionResult { Name = t.CritUgr, Target = "≤ " + Number(limit), Value = Tabular(ugr), Passed = Whole(ugr) <= limit + 1e-9 });
            if (required.RequiredCylindricalLx != null) Judge(a.Results, t.CritCylindrical, room.Light?.Cylindrical, required.RequiredCylindricalLx, SurfaceUniformity);
            if (required.RequiredWallLx != null) Judge(a.Results, t.CritWalls, room.Light?.Walls, required.RequiredWallLx, SurfaceUniformity);
            if (required.RequiredCeilingLx != null) Judge(a.Results, t.CritCeiling, room.Light?.Ceiling, required.RequiredCeilingLx, SurfaceUniformity);
            foreach (TaskAreaAssessment task in tasks) a.Results.AddRange(task.Results);
            bool older = (required.HasSurfaceRequirements && room.Light == null) || tasks.Any(x => x.LacksBackground);
            bool part = tasks.Any(x => x.Result.LeftOutCount > 0 && (x.RequiredLx != null || x.RequiredUniformity != null));
            a.Outcome = a.Results.Any(r => !r.Passed) ? RoomOutcome.Fail : noGlare || older || part || a.Results.Count == 0 ? RoomOutcome.NotAssessed : RoomOutcome.Pass;
            if (older) a.Reason = RoomNotAssessedReason.OlderResult;
            else if (noGlare) a.Reason = RoomNotAssessedReason.NoGlare;
            else if (part) a.Reason = RoomNotAssessedReason.NoValues;
            else if (a.Results.Count == 0) a.Reason = RoomNotAssessedReason.NoRequirements;       // only a desk in another room asks for something
            return a;
        }

        /// <summary>The verdict on the entered values together with that on the project's own report criteria.</summary>
        public static RoomAssessment With(RoomAssessment required, RoomAssessment criteria)
        {
            if (criteria.Results.Count == 0) return required;
            required.Results.AddRange(criteria.Results);
            if (criteria.Outcome == RoomOutcome.Fail) required.Outcome = RoomOutcome.Fail;
            else if (required.Reason == RoomNotAssessedReason.NoRequirements) required.Outcome = criteria.Outcome;
            return required;
        }

        /// <summary>The room's numbers in one line for the Results page: "Em 512.3 lx (≥ 500), U0 0.64 (≥ 0.6), UGR 18 (≤ 19), at the points up to 19.4".</summary>
        public static string Line(RoomStatistics room, NormalLighting required, bool byTaskArea = false)
        {
            string Limit(string sign, double? v) => v is double x ? $" ({sign} {Number(x)})" : "";
            ModeStatistics e = room[ResultQuantity.Illuminance], ugr = room[ResultQuantity.Ugr];
            if (e == null || e.Count == 0) return "";
            string line = $"Average {Lux(e.Mean, byTaskArea ? null : required?.RequiredAverageLx)} lx{Limit("≥", byTaskArea ? null : required?.RequiredAverageLx)}, uniformity {Uniformity(e.UniformityMinToMean())}{Limit("≥", byTaskArea ? null : required?.RequiredUniformity)}";
            line += room.TabularUgr is double u ? $", UGR {Tabular(u)}{Limit("≤", required?.HighestUgr)}" : ", UGR not calculated";
            if (ugr != null && ugr.Count > 0) line += $", at the points up to {Glare(ugr.Max)}";
            void Level(string name, LightLevel level, double? limit)
            {
                if (level != null) line += $", {name} {Lux(level.AverageLx, limit)} lx{Limit("≥", limit)}";
            }
            Level("cylindrical", room.Light?.Cylindrical, required?.RequiredCylindricalLx);
            Level("walls", room.Light?.Walls, required?.RequiredWallLx);
            Level("ceiling", room.Light?.Ceiling, required?.RequiredCeilingLx);
            return line;
        }

        /// <summary>A task area in one line for the window: "512.3 lx (≥ 500), uniformity 0.71 (≥ 0.6); around it 420.1 lx (≥ 300), uniformity 0.55 (≥ 0.4); background 180.2 lx (≥ 100), uniformity 0.31 (≥ 0.1)".</summary>
        public static string Line(TaskAreaAssessment a)
        {
            string Limit(double? v) => v is double x ? $" (≥ {Number(x)})" : "";
            string Of(LightLevel l, double? lx, double? u) => $"{Lux(l.AverageLx, lx)} lx{Limit(lx)}, uniformity {Uniformity(l.Uniformity)}{Limit(u)}";
            return Of(a.Result.Task, a.RequiredLx, a.RequiredUniformity) +
                   (a.Area.IsTask ? "" : $", lowest {Lux(a.Result.Task.LowestLx)} lx") +
                   (a.Result.LeftOutCount == 0 ? "" : ". Part of the stair is above the room's ceiling: enter the ceiling height of the stairwell") +
                   (a.Result.Surrounding == null ? "" : "; around it " + Of(a.Result.Surrounding, a.SurroundingLx, a.SurroundingUniformity)) +
                   (a.Result.Background == null ? "" : "; background " + Of(a.Result.Background, a.BackgroundLx, a.BackgroundUniformity));
        }

        /// <summary>An average with one decimal; one just below what is required is cut off, so 499.97 does not read as 500.0.</summary>
        public static string Lux(double v, double? required = null)
        {
            if (double.IsNaN(v)) return "–";
            double shown = Math.Round(v, 1);
            return (v < required - 1e-9 && shown >= required ? Math.Floor(v * 10) / 10 : shown).ToString("0.0", Inv);
        }

        /// <summary>A uniformity with two decimals, cut off, so 0.598 does not read as 0.60.</summary>
        public static string Uniformity(double v) => double.IsNaN(v) ? "–" : ShownUniformity(v).ToString("0.00", Inv);

        /// <summary>The value <see cref="Uniformity"/> shows, for the CSV files in their own number format.</summary>
        internal static double ShownUniformity(double v) => Math.Floor(v * 100 + 1e-6) / 100;

        /// <summary>UGR of the tabular method as it is judged and shown: a whole number, halves up.</summary>
        public static double Whole(double ugr) => Math.Floor(ugr + 0.5 + 1e-9);

        /// <summary>The text of a <see cref="Whole"/> tabular UGR; 10 stands for everything below.</summary>
        public static string Tabular(double ugr) => (ugr <= GlareRating.Lowest ? "≤ " : "") + Number(Whole(ugr));

        /// <summary>UGR at points, with one decimal. The engine gives 10 for everything below.</summary>
        public static string Glare(double v)
        {
            if (double.IsNaN(v)) return "–";
            if (v <= GlareRating.Lowest) return "≤ " + Number(GlareRating.Lowest);
            return v.ToString("0.0", Inv);
        }

        public static string Number(double v) => v.ToString("0.###", Inv);
    }
}
