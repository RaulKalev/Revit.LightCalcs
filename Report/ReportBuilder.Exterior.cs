using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;

namespace LightCalcs.Report
{
    /// <summary>What the report says about an outdoor area (EN 12464-2).</summary>
    public static partial class ReportBuilder
    {
        /// <summary>Average, uniformity, RG and the light upwards of an outdoor area, with the values chosen for it.</summary>
        static void AddOutdoorLighting(Blocks b, AreaAnalysis a, ReportText t)
        {
            ExteriorLighting n = a.RequiredOutdoors;
            double? upward = a.Area.Output.UpwardShare, most = n.Zone is EnvironmentalZone z ? En12464Part2.HighestUpward(z) : (double?)null;
            string Limit(string sign, double? v, string unit = "") => v is double x ? sign + " " + En12464.Number(x) + unit : "–";
            var table = new TableBlock
            {
                TextScale = 0.86f,
                Columns =
                {
                    new TableColumn(t.OutdoorPart, 2.2f), new TableColumn("Em lx", 0.9f, CellAlign.Right), new TableColumn(t.Target, 0.9f, CellAlign.Right),
                    new TableColumn("U0", 0.7f, CellAlign.Right), new TableColumn(t.Target, 0.9f, CellAlign.Right),
                    new TableColumn("RG", 0.7f, CellAlign.Right), new TableColumn(t.Target, 0.8f, CellAlign.Right),
                    new TableColumn("RUL", 0.8f, CellAlign.Right), new TableColumn(t.Target, 0.9f, CellAlign.Right), new TableColumn(t.Result, 1.1f)
                }
            };
            for (int i = 0; i < a.Rooms.Count; i++)
            {
                RoomAssessment ra = a.Assessments[i];
                ModeStatistics e = a.Rooms[i][ResultQuantity.Illuminance], g = a.Rooms[i][ResultQuantity.OutdoorGlare];
                CellStatus Of(string name) => ra.Results.Any(r => r.Name == name && !r.Passed) ? CellStatus.Fail : CellStatus.None;
                bool byTask = a.HasTaskAreas(a.Rooms[i]);
                double? lx = byTask ? null : n.RequiredAverageLx, u0 = byTask ? null : n.RequiredUniformity;
                TableRow row = table.AddRow(PlanFigureBuilder.RoomDisplayName(a.Rooms[i].Name),
                    e == null ? "–" : En12464.Lux(e.Mean, lx), Limit("≥", lx), e == null ? "–" : En12464.Uniformity(e.UniformityMinToMean()), Limit("≥", u0),
                    g == null || g.Count == 0 ? "–" : En12464Part2.Glare(g.Max, n.HighestGlare), Limit("≤", n.HighestGlare),
                    upward is double up ? En12464Part2.Upward(up) : "–", Limit("≤", most, " %"), CriteriaEvaluator.OutcomeText(ra.Outcome, t));
                row.Status = new[] { CellStatus.None, Of(t.CritEm), CellStatus.None, Of(t.CritU0), CellStatus.None, Of(t.CritRg), CellStatus.None, Of(t.CritRul), CellStatus.None,
                    CriteriaEvaluator.OutcomeStatus(ra.Outcome) };
            }
            ExteriorLighting used = a.Area.Input.Exterior ?? new ExteriorLighting();
            b.Heading(2, t.OutdoorHeading, false);
            b.Add(table);
            b.Add(new ParagraphBlock { Style = ParagraphStyle.Caption, Text = string.Format(Inv, t.OutdoorNote, FactorText(a.Area.Output.MaintenanceFactor, t)) });
            b.Add(new ParagraphBlock { Style = ParagraphStyle.Caption, Text = string.Format(Inv, t.OutdoorGlareNote, used.EyeHeightM, used.GroundReflectance * 100) });
            foreach (RoomNotAssessedReason r in a.Assessments.Select(x => x.Reason).Where(x => x != RoomNotAssessedReason.None).Distinct())
                b.Add(new ParagraphBlock { Style = r == RoomNotAssessedReason.NoRequirements ? ParagraphStyle.Note : ParagraphStyle.Warning, Text = t.OutdoorNotAssessedText(r) });
            AddOutdoorNotes(b, a, t);
            if (a.TaskAreas.Count == 0) return;
            b.Heading(2, t.TaskAreasHeading, false);
            b.Add(TaskAreaTable(a, a.TaskAreas, t, a.Rooms.Count > 1));
            b.Add(new ParagraphBlock { Style = ParagraphStyle.Caption, Text = t.OutdoorTaskAreasNote });
        }

        /// <summary>What the area is used for, the colour rendering that goes with it, and what was not checked.</summary>
        static void AddOutdoorNotes(Blocks b, AreaAnalysis a, ReportText t)
        {
            ExteriorLighting n = a.RequiredOutdoors;
            void Note(string text) => b.Add(new ParagraphBlock { Style = ParagraphStyle.Note, Text = text });
            if (!string.IsNullOrWhiteSpace(n.UtilisationProfile))
                Note(t.UtilisationProfile + ": " + ExteriorProfiles.Describe(n, t.Language == ReportLanguage.Estonian));
            if (ExteriorProfiles.Of(n) is ExteriorProfile p) Note(string.Format(Inv, t.OutdoorColourRendering, p.ColourRendering));
            Note(t.OutdoorNotChecked);
        }
    }
}
