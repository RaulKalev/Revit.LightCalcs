using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;

namespace LightCalcs.Report
{
    /// <summary>The light scenes of normal lighting: the levels of the luminaire groups, what each scene gives and its plan.</summary>
    public static partial class ReportBuilder
    {
        /// <summary>Scenes side by side in one table of levels.</summary>
        const int ScenesPerTable = 5;

        static bool HasLightScenes(AreaAnalysis a, ReportOptions o) =>
            o.IncludeLightScenes && a.IsNormal && !a.IsSynthetic && a.Required.LightGroups.Count > 0 && a.Required.LightScenes.Count > 0;

        /// <param name="only">The room of the page, or null for all of them.</param>
        /// <param name="plan">Makes a scene's plan from its results.</param>
        static void AddLightScenes(Blocks b, AreaAnalysis a, RoomStatistics only, Func<CalculationJobOutput, PlanFigure> plan, ReportText t)
        {
            NormalLighting n = a.Required;
            CalculationJobInput input = a.Area.Input;
            List<SceneAssessment> all = n.LightScenes.Select(s => SceneAssessment.Of(a.Area.Output, n, s)).ToList(), known = all.Where(s => s != null).ToList();
            if (known.Count < all.Count)
                b.Add(new ParagraphBlock { Style = ParagraphStyle.Note, Text = string.Format(Inv, t.ScenesNotCalculated, string.Join(", ", n.LightScenes.Where((s, i) => all[i] == null).Select(s => s.Name))) });
            if (known.Count == 0) return;

            // ---- Levels ----
            Dictionary<string, string> groupOf = LightScenes.GroupOf(n);
            List<string> ids = (only == null ? input.Sources : SourcesIn(a, only).Select(i => input.Sources[i]))
                .Select(s => groupOf.TryGetValue(s.LuminaireKey, out string id) ? id : LightScenes.RestId).ToList();
            var groups = n.LightGroups.Select(g => (g.Id, g.Name)).Concat(new[] { (Id: LightScenes.RestId, Name: t.OtherLuminaires) })
                .Select(g => (g.Id, g.Name, Count: ids.Count(i => i == g.Id))).Where(g => g.Count > 0).ToList();
            for (int from = 0; from < known.Count && groups.Count > 0; from += ScenesPerTable)
            {
                List<LightScene> shown = known.Skip(from).Take(ScenesPerTable).Select(s => s.Scene).ToList();
                var levels = new TableBlock { TextScale = 0.86f, Columns = { new TableColumn(t.LuminaireGroup, 2.2f), new TableColumn(t.Pieces, 0.6f, CellAlign.Right) } };
                foreach (LightScene s in shown) levels.Columns.Add(new TableColumn(s.Name, 1.1f, CellAlign.Right));
                foreach (var g in groups)
                    levels.AddRow(new[] { g.Name, g.Count.ToString(Inv) }.Concat(shown.Select(s => SceneAssessment.Percent(s.LevelOf(g.Id)))).ToArray());
                b.Add(levels);
            }

            // ---- Results ----
            bool outdated = a.Area.Status == AreaResultStatus.Outdated;
            var table = new TableBlock
            {
                TextScale = 0.86f,
                Columns =
                {
                    new TableColumn(t.LightScene, 2.6f), new TableColumn("Em lx", 1f, CellAlign.Right), new TableColumn(t.Target, 1f, CellAlign.Right),
                    new TableColumn("U0", 0.8f, CellAlign.Right), new TableColumn("UGR max", 1f, CellAlign.Right), new TableColumn(t.Result, 1.1f)
                }
            };
            void Row(SceneAssessment s, string name, LightLevel level, string ugr, bool judged)
            {
                double? need = judged ? s.Scene.RequiredAverageLx : null;
                bool? reached = judged && !outdated && level != null ? s.Reaches(level.AverageLx) : null;
                TableRow row = table.AddRow(name, level == null ? "–" : En12464.Lux(level.AverageLx, need), need is double v ? "≥ " + En12464.Number(v) : "–",
                    level == null ? "–" : En12464.Uniformity(level.Uniformity), ugr,
                    reached is bool ok ? CriteriaEvaluator.OutcomeText(ok ? RoomOutcome.Pass : RoomOutcome.Fail, t) : "–");
                if (reached is bool passed) row.Status = new[] { CellStatus.None, CellStatus.None, CellStatus.None, CellStatus.None, CellStatus.None, passed ? CellStatus.Pass : CellStatus.Fail };
            }
            foreach (SceneAssessment s in known)
            {
                if (only == null) table.Rows.Add(new TableRow(s.Scene.Name) { IsGroup = true });
                foreach (SceneRoom r in s.Rooms.Where(r => only == null || r.RoomIndex == only.RoomIndex))
                {
                    Row(s, only == null ? PlanFigureBuilder.RoomDisplayName(r.Name) : s.Scene.Name, r.Room, r.HighestUgr is double u ? En12464.Glare(u) : "–", !r.HasTask);
                    foreach (var task in r.TaskAreas) Row(s, "    " + task.Area.Name, task.Result.Task, "", task.Area.IsTask);
                }
            }
            b.Add(table);
            b.Add(new ParagraphBlock { Style = ParagraphStyle.Note, Text = t.LightScenesNote + (a.Area.Output.MaintenanceFactor == null && known.Any(s => s.Scene.RequiredAverageLx != null) ? " " + t.ScenesNoFactor : "") });

            foreach (SceneAssessment s in known)
            {
                PlanFigure f = plan(s.Output);
                string caption = string.Format(Inv, t.ScenePlanCaption, s.Scene.Name, t.ModeName(ResultQuantity.Illuminance), input.Settings?.ReceiverHeightM ?? 0);
                if (f.Isolines.Count > 0) caption += string.Format(Inv, t.IsolinesCaption, string.Join(", ", f.Isolines.Select(l => l.Label)));
                b.Add(new FigureBlock { Figure = f, Caption = caption, MaxHeightFraction = 0.34f });
            }
        }
    }
}
