using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Visualization;

namespace LightCalcs.Report
{
    /// <summary>One area of the project as the report sees it: its last job and the layout it was set up with.</summary>
    public class ReportAreaData
    {
        public string AreaId { get; set; } = "";
        public string AreaName { get; set; } = "";

        /// <summary>The lighting of this calculation when the area has both (the report then names it); null otherwise.</summary>
        public CalculationMode? Lighting { get; set; }

        /// <summary>The lighting the area is, or would be, calculated for.</summary>
        public CalculationMode Mode { get; set; } = CalculationMode.Emergency;

        /// <summary>The area's name, with the lighting when it has both.</summary>
        public string Label(ReportText t) => Lighting is CalculationMode m ? AreaName + " – " + t.LightingName(m) : AreaName;

        /// <summary>The same for both calculations of an area, which place the same luminaires.</summary>
        public string LayoutId => Lighting == null ? AreaId : AnalysisArea.IdOf(AreaId);

        public string LevelName { get; set; } = "";
        public string Notes { get; set; } = "";
        public CalculationJobInput Input { get; set; }
        public CalculationJobOutput Output { get; set; }
        public List<WallLineGroup> WallGroups { get; set; } = new List<WallLineGroup>();
        public List<LuminaireTypeGroup> LuminaireGroups { get; set; } = new List<LuminaireTypeGroup>();
        public AreaResultStatus Status { get; set; } = AreaResultStatus.Current;

        /// <summary>The values a normal lighting area has to reach, as they are entered now; null = those of the job's input.</summary>
        public NormalLighting Required { get; set; }

        /// <summary>The same for an outdoor area.</summary>
        public ExteriorLighting RequiredOutdoors { get; set; }

        public bool HasResults => Input != null && Output != null && Output.Results != null && Output.Results.Count > 0;
    }

    public class ReportRequest
    {
        public ProjectInfo Project { get; set; } = new ProjectInfo();
        public ReportCriteria Criteria { get; set; } = new ReportCriteria();
        public ReportOptions Options { get; set; } = new ReportOptions();
        public List<ReportAreaData> Areas { get; set; } = new List<ReportAreaData>();
        public string ModelName { get; set; } = "";
        public string PluginVersion { get; set; } = "";
        public DateTime Date { get; set; } = DateTime.Now;
    }

    /// <summary>The numbers behind one area's part of the report.</summary>
    public class AreaAnalysis
    {
        public ReportAreaData Area { get; set; }

        /// <summary>The rooms in the report (excluded rooms left out), in the job's order.</summary>
        public List<RoomStatistics> Rooms { get; set; } = new List<RoomStatistics>();
        public List<RoomAssessment> Assessments { get; set; } = new List<RoomAssessment>();

        /// <summary>The EN 1838 verdicts on the area's escape routes and open areas.</summary>
        public List<ZoneAssessment> Zones { get; set; } = new List<ZoneAssessment>();

        /// <summary>The verdicts on the task areas of normal lighting or of an outdoor area.</summary>
        public List<TaskAreaAssessment> TaskAreas { get; set; } = new List<TaskAreaAssessment>();

        /// <summary>Whether the room's average and uniformity are judged on task areas; calculation surfaces and stairs leave them where they are.</summary>
        public bool HasTaskAreas(RoomStatistics r) => TaskAreas.Any(x => x.Area.IsTask && x.Result.RoomIndex == r.RoomIndex);

        /// <summary>The yearly energy; null when the area has no energy settings (<see cref="NormalLighting.Energy"/>).</summary>
        public EnergyAssessment Energy { get; set; }

        /// <summary>Whether the area is normal lighting (EN 12464-1), and the values its rooms have to reach.</summary>
        public bool IsNormal => En12464.Applies(Area?.Output);
        public NormalLighting Required => Area?.Required ?? Area?.Input?.Normal ?? new NormalLighting();

        /// <summary>Whether the area is outdoors (EN 12464-2), and the values it has to reach.</summary>
        public bool IsExterior => En12464Part2.Applies(Area?.Output);
        public ExteriorLighting RequiredOutdoors => Area?.RequiredOutdoors ?? Area?.Input?.Exterior ?? new ExteriorLighting();

        /// <summary>The required average and uniformity, indoors or outdoors; null for emergency lighting.</summary>
        public double? RequiredLx => IsNormal ? Required.RequiredAverageLx : IsExterior ? RequiredOutdoors.RequiredAverageLx : null;
        public double? RequiredUniformity => IsNormal ? Required.RequiredUniformity : IsExterior ? RequiredOutdoors.RequiredUniformity : null;

        /// <summary>Whether the area's job carries synthetic test data (harness and tests only).</summary>
        public bool IsSynthetic => QuantityRegistry.AnySynthetic(Area?.Output?.Quantities);

        public int PassCount => Assessments.Count(a => a.Outcome == RoomOutcome.Pass);
        public int FailCount => Assessments.Count(a => a.Outcome == RoomOutcome.Fail);
        public int NotAssessedCount => Assessments.Count(a => a.Outcome == RoomOutcome.NotAssessed);
    }

    public class ReportBuildResult
    {
        public ReportDocument Document { get; set; }
        public List<AreaAnalysis> Areas { get; set; } = new List<AreaAnalysis>();
    }

    /// <summary>
    /// Turns a project's areas, criteria and options into a <see cref="ReportDocument"/>. Revit-free: the harness builds
    /// reports from its scenarios with it, and the plugin paints the result to PDF.
    /// </summary>
    public static partial class ReportBuilder
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>The areas the options include that have results, in request order.</summary>
        public static List<ReportAreaData> IncludedAreas(ReportRequest req) =>
            req.Areas.Where(a => a.HasResults &&
                (req.Options.ExcludedAreaIds == null || !req.Options.ExcludedAreaIds.Contains(a.AreaId))).ToList();

        /// <summary>Statistics and criteria of every included area and room.</summary>
        public static List<AreaAnalysis> Analyse(ReportRequest req)
        {
            var t = new ReportText(req.Options.Language);
            var list = new List<AreaAnalysis>();
            foreach (ReportAreaData area in IncludedAreas(req))
            {
                var a = new AreaAnalysis { Area = area };
                foreach (RoomStatistics room in RoomStatisticsCalculator.Compute(area.Input, area.Output, t.OutsideRooms))
                {
                    if (req.Options.ExcludedRooms != null &&
                        req.Options.ExcludedRooms.Contains(ReportOptions.RoomKey(area.AreaId, room.Name))) continue;
                    a.Rooms.Add(room);
                    RoomAssessment criteria = CriteriaEvaluator.Assess(room, area.Output, req.Criteria, t);
                    a.Assessments.Add(a.IsExterior ? En12464.With(En12464Part2.Assess(room, area.Output, a.RequiredOutdoors, area.Status == AreaResultStatus.Outdated, t), criteria)
                        : !a.IsNormal ? criteria
                        : En12464.With(En12464.Assess(room, area.Output, a.Required, area.Status == AreaResultStatus.Outdated, t), criteria));
                }
                if (a.IsNormal) a.TaskAreas = En12464.TaskAreas(area.Output, a.Required, null, area.Status != AreaResultStatus.Outdated, t).Where(x => a.Rooms.Any(r => r.RoomIndex == x.Result.RoomIndex)).ToList();
                if (a.IsExterior) a.TaskAreas = En12464Part2.TaskAreas(area.Output, a.RequiredOutdoors, null, area.Status != AreaResultStatus.Outdated, t).Where(x => a.Rooms.Any(r => r.RoomIndex == x.Result.RoomIndex)).ToList();
                if (a.IsNormal && !a.IsSynthetic && a.Required.Energy?.IsChanged == true) a.Energy = EnergyAssessment.Of(area.Input, area.Output, a.Required);
                a.Zones = En1838.Assess(area.Output);
                if (area.Status == AreaResultStatus.Outdated) a.Zones = En1838.WithoutVerdict(a.Zones);
                list.Add(a);
            }
            return list;
        }

        public static ReportBuildResult Build(ReportRequest req, CancellationToken token = default(CancellationToken))
        {
            var t = new ReportText(req.Options.Language);
            ReportOptions o = req.Options;
            ProjectInfo p = req.Project ?? new ProjectInfo();
            List<AreaAnalysis> areas = Analyse(req);
            // Synthetic test data is labelled on the cover, in the header of every page, in the PDF metadata and at
            // every area, so no page of such a report can pass for a lighting result
            bool synthetic = areas.Any(a => a.IsSynthetic);

            string projectTitle = FirstNonEmpty(p.ProjectName, req.ModelName, t.ReportTitle);
            var doc = new ReportDocument
            {
                Title = t.ReportTitle + " – " + projectTitle + (synthetic ? " – " + t.SyntheticNotice : ""),
                Subject = synthetic ? t.SyntheticNotice : t.ReportSubtitle,
                Author = FirstNonEmpty(p.Author, p.Company),
                Created = req.Date,
                PageFormat = o.PageFormat,
                HeaderLeft = Join(" · ", projectTitle, p.ProjectNumber),
                // On its own header line, so a long project name or the longer Estonian text never cuts it off
                HeaderNotice = synthetic ? t.SyntheticNotice : "",
                FooterLeft = Join(" · ", t.ReportTitle, string.IsNullOrEmpty(p.Revision) ? "" : t.Revision + " " + p.Revision,
                    req.Date.ToString("yyyy-MM-dd", Inv)),
                PageNumberFormat = t.PageOf,
                ContentsTitle = t.Contents
            };
            var b = new Blocks(doc);
            if (o.Layout == ReportLayout.RoomByRoom)
            {
                doc.HeaderLogoPath = p.LogoPath ?? "";
                BuildRoomByRoom(b, req, t, areas, projectTitle, synthetic, token);
                return new ReportBuildResult { Document = doc, Areas = areas };
            }

            if (o.IncludeCover) AddCover(b, req, t, areas, projectTitle, synthetic);
            if (o.IncludeContents) b.Add(new ContentsBlock());
            if (o.IncludeSummary) AddSummary(b, areas, o, t, o.IncludeContents && !o.IncludeCover);
            AddEnergy(b, areas, o, t);
            foreach (AreaAnalysis a in areas)
            {
                token.ThrowIfCancellationRequested();
                AddArea(b, a, o, t, token);
            }
            if (o.IncludeCriteria) AddCriteria(b, req.Criteria, t, areas);
            if (o.IncludeMethod) AddMethod(b, t, areas);
            return new ReportBuildResult { Document = doc, Areas = areas };
        }

        // ------------------------------------------------------------------ cover / summary

        static void AddCover(Blocks b, ReportRequest req, ReportText t, List<AreaAnalysis> areas, string projectTitle, bool synthetic)
        {
            ProjectInfo p = req.Project ?? new ProjectInfo();
            var cover = new CoverBlock
            {
                Title = synthetic ? t.SyntheticNotice : t.ReportTitle,
                Subtitle = synthetic ? t.ReportTitle + " – " + projectTitle : projectTitle,
                LogoPath = p.LogoPath ?? "",
                ImagePath = p.CoverImagePath ?? "",
                ListTitle = t.AreasInReport,
                Note = Join("\n", synthetic ? t.SyntheticNotice : "",
                    req.Options.Layout == ReportLayout.RoomByRoom && req.Options.IncludeDescription ? "" : p.Description,     // it has a page of its own
                    t.CoverNote + (string.IsNullOrEmpty(req.PluginVersion) ? "" : " (LightCalcs " + req.PluginVersion + ")"))
            };
            void F(string k, string v) { if (!string.IsNullOrWhiteSpace(v)) cover.Fields.Add(new KeyValuePair<string, string>(k, v)); }
            F(t.ProjectNumber, p.ProjectNumber);
            F(t.Site, p.Address);
            F(t.Client, p.Client);
            F(t.Company, p.Company);
            F(t.Author, p.Author);
            F(t.CheckedBy, p.CheckedBy);
            F(t.Revision, p.Revision);
            F(t.Date, req.Date.ToString("yyyy-MM-dd", Inv));
            F(t.Model, req.ModelName);
            foreach (AreaAnalysis a in areas)
                cover.ListItems.Add(a.Area.Label(t) + (!a.IsExterior ? " – " + t.RoomCount(a.Rooms.Count) : a.Area.Lighting == null ? " – " + t.LightingName(CalculationMode.Exterior) : ""));
            b.Add(cover);
        }

        /// <summary>A summary column: header, width, alignment and the cell of a room.</summary>
        class SummaryColumn
        {
            public TableColumn Column;
            public Func<RoomStatistics, RoomAssessment, string> Cell;
            public bool IsResult;
        }

        /// <summary>The summary's columns for the quantities the options put in the tables.</summary>
        static List<SummaryColumn> SummaryColumns(ReportOptions o, ReportText t, List<AreaAnalysis> areas)
        {
            string mean = t.Mean.ToLowerInvariant();
            var cols = new List<SummaryColumn>
            {
                new SummaryColumn { Column = new TableColumn(areas.All(a => a.IsExterior) ? t.OutdoorPart : t.Room, 2.6f), Cell = (r, a) => PlanFigureBuilder.RoomDisplayName(r.Name) },
                new SummaryColumn { Column = new TableColumn(t.FloorArea, 0.9f, CellAlign.Right), Cell = (r, a) => r.AreaM2 > 0 ? r.AreaM2.ToString("0.0", Inv) : "–" },
                new SummaryColumn { Column = new TableColumn(t.Luminaires, 0.8f, CellAlign.Right), Cell = (r, a) => r.LuminaireCount.ToString(Inv) }
            };
            // Mean (min–max) of every quantity the tables show, in the registry's order and format
            foreach (QuantityInfo info in QuantityRegistry.All)
            {
                ResultQuantity m = info.Quantity;
                if (!o.InTables(m)) continue;
                if (m == ResultQuantity.Ugr)
                {
                    // Only normal lighting has it: the tabular method's value, which is judged, and the highest at the points
                    if (areas.Any(a => a.IsNormal))
                        cols.Add(new SummaryColumn { Column = new TableColumn("UGR", 0.6f, CellAlign.Right), Cell = (r, a) => r.TabularUgr is double u ? En12464.Tabular(u) : "–" });
                    if (areas.Any(a => a.Area.Output.Has(m)))
                        cols.Add(new SummaryColumn { Column = new TableColumn("UGR max", 0.9f, CellAlign.Right), Cell = (r, a) => r[m] == null || r[m].Count == 0 ? "–" : En12464.Glare(r[m].Max) });
                    continue;
                }
                if (m == ResultQuantity.OutdoorGlare)
                {
                    if (areas.Any(a => a.Area.Output.Has(m)))
                        cols.Add(new SummaryColumn { Column = new TableColumn("RG max", 0.9f, CellAlign.Right), Cell = (r, a) => r[m] == null || r[m].Count == 0 ? "–" : En12464Part2.Glare(r[m].Max) });
                    continue;
                }
                cols.Add(new SummaryColumn
                {
                    Column = new TableColumn(info.ShortName + " " + mean + " (min–max)", 2.0f, CellAlign.Right),
                    Cell = (r, a) => r[m] == null || r[m].Count == 0 ? "–"
                        : info.Format(r[m].Mean) + " (" + info.Format(r[m].Min) + "–" + info.Format(r[m].Max) + ")"
                });
                if (m == ResultQuantity.Illuminance && areas.Any(a => a.IsNormal || a.IsExterior))
                    cols.Add(new SummaryColumn { Column = new TableColumn("U0", 0.6f, CellAlign.Right), Cell = (r, a) => r[m] == null ? "–" : En12464.Uniformity(r[m].UniformityMinToMean()) });
            }
            cols.Add(new SummaryColumn { Column = new TableColumn(t.Result, 1.1f), Cell = (r, a) => CriteriaEvaluator.OutcomeText(a.Outcome, t), IsResult = true });
            return cols;
        }

        static void AddSummary(Blocks b, List<AreaAnalysis> areas, ReportOptions o, ReportText t, bool samePage)
        {
            b.Heading(1, t.Summary, !samePage, stays: true);
            b.Add(new ParagraphBlock { Text = areas.All(a => a.IsExterior) ? t.SummaryIntroOutdoors : t.SummaryIntro, Style = ParagraphStyle.Note });
            foreach (AreaAnalysis a in areas.Where(a => a.Area.Status == AreaResultStatus.Outdated))
                b.Add(new ParagraphBlock { Text = (areas.Count > 1 ? a.Area.Label(t) + ": " : "") + t.Outdated, Style = ParagraphStyle.Warning });
            List<SummaryColumn> cols = SummaryColumns(o, t, areas);
            var table = new TableBlock { TextScale = 0.86f };
            table.Columns.AddRange(cols.Select(c => c.Column));
            foreach (AreaAnalysis a in areas)
            {
                if (areas.Count > 1)
                    table.Rows.Add(new TableRow(new[] { a.Area.Label(t) }.Concat(Enumerable.Repeat("", cols.Count - 1)).ToArray()) { IsGroup = true });
                for (int i = 0; i < a.Rooms.Count; i++)
                {
                    RoomStatistics r = a.Rooms[i];
                    RoomAssessment ra = a.Assessments[i];
                    var row = table.AddRow(cols.Select(c => c.Cell(r, ra)).ToArray());
                    row.Status = cols.Select(c => c.IsResult ? CriteriaEvaluator.OutcomeStatus(ra.Outcome) : CellStatus.None).ToArray();
                }
            }
            b.Add(table);
            foreach (AreaAnalysis a in areas)
                b.Add(new ParagraphBlock
                {
                    Style = ParagraphStyle.Note,
                    Text = (areas.Count > 1 ? a.Area.Label(t) + ": " : "") +
                           string.Format(Inv, a.IsExterior ? t.AreaSummaryLineOutdoors : a.Rooms.Count == 1 ? t.AreaSummaryLineOne : t.AreaSummaryLine,
                               a.Rooms.Count, a.PassCount, a.FailCount, a.NotAssessedCount)
                });

            var judged = areas.Where(a => a.Zones.Count > 0).ToList();
            if (judged.Count == 0) return;
            ZoneTables(b, judged, areas.Count > 1, t);
        }

        // ------------------------------------------------------------------ area

        static void AddArea(Blocks b, AreaAnalysis a, ReportOptions o, ReportText t, CancellationToken token)
        {
            ReportAreaData area = a.Area;
            CalculationJobInput input = area.Input;
            CalculationJobOutput output = area.Output;
            b.Heading(1, string.Format(t.AreaHeading, area.Label(t)), true);
            Dictionary<ResultQuantity, (double, double)> ranges = AddAreaResults(b, a, o, t, true);
            if (o.IncludeScenes)
            {
                SurfaceScene scene = SceneOf(a, t, token, out string problem);
                if (scene != null || problem.Length > 0) b.Heading(2, t.Scenes, false);
                if (scene != null) AddScene(b, scene, output, -1, t);
                else if (problem.Length > 0) b.Add(new ParagraphBlock { Style = ParagraphStyle.Note, Text = problem });
            }

            if (HasLightScenes(a, o))
            {
                b.Heading(2, t.LightScenes, false);
                AddLightScenes(b, a, null, scene => PlanFigureBuilder.ForArea(input, scene, ResultQuantity.Illuminance, o.ShowIsolines, o.Language), t);
            }

            if (o.IncludeInputs) AddInputs(b, a, HeatmapMath.ViewerGridSpacing(output.Results), t);
            if (o.IncludeWalls) AddWalls(b, area, t);
            if (o.IncludeLuminaires) AddLuminaires(b, area, o, t);

            if (o.IncludeRoomDetails || o.IncludeValueCharts)
            {
                b.Heading(2, t.RoomResults, false);
                for (int i = 0; i < a.Rooms.Count; i++)
                    AddRoom(b, a, i, o, t, ranges);
            }
        }

        /// <summary>
        /// What an area has besides its rooms: facts about the run, warnings, zones, the rooms' table and, with
        /// <paramref name="plans"/>, the plans over all rooms. Returns the colour range of each plan.
        /// </summary>
        static Dictionary<ResultQuantity, (double, double)> AddAreaResults(Blocks b, AreaAnalysis a, ReportOptions o, ReportText t, bool plans)
        {
            ReportAreaData area = a.Area;
            CalculationJobInput input = area.Input;
            CalculationJobOutput output = area.Output;
            if (area.Status == AreaResultStatus.Outdated)
                b.Add(new ParagraphBlock { Text = t.Outdated, Style = ParagraphStyle.Warning });

            var kv = new KeyValueBlock();
            void KV(string k, string v) { if (!string.IsNullOrWhiteSpace(v)) kv.Items.Add(new KeyValuePair<string, string>(k, v)); }
            KV(t.Level, FirstNonEmpty(area.LevelName, LevelOf(area)));
            KV(t.Calculated, output.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm", Inv));
            KV(t.Engine, output.Engine);
            KV(t.Receivers, output.Results.Count.ToString(Inv));
            KV(t.Luminaires, input.Sources.Count.ToString(Inv));
            KV(t.RoomsCount, a.Rooms.Count.ToString(Inv));
            b.Add(kv);
            if (a.IsSynthetic)
                b.Add(new ParagraphBlock { Text = t.SyntheticNotice, Style = ParagraphStyle.Warning });
            if (!string.IsNullOrWhiteSpace(area.Notes))
                b.Add(new ParagraphBlock { Text = t.Notes + ": " + area.Notes, Style = ParagraphStyle.Note });

            if (a.Zones.Count > 0) AddZones(b, a, t);
            if (a.IsNormal) AddRoomLighting(b, a, t);
            if (a.IsExterior) AddOutdoorLighting(b, a, t);

            double gridH = input.Settings?.ReceiverHeightM ?? (input.Receivers.Count > 0 ? input.Receivers[0].Position.Z : 0.0);
            var ranges = new Dictionary<ResultQuantity, (double, double)>();
            foreach (ResultQuantity mode in ReportOptions.WithGlare(o.PlanModes))
            {
                if (!plans || !output.Has(mode)) continue;
                PlanFigure fig = PlanFigureBuilder.ForArea(input, output, mode, o.ShowIsolines, o.Language);
                PlanFigureBuilder.AddZones(fig, input, a.Zones);
                bool tasks = mode == ResultQuantity.Illuminance && a.TaskAreas.Count > 0;
                ranges[mode] = PlanFigureBuilder.Range(output, mode);
                string caption = mode == ResultQuantity.Ugr
                    ? string.Format(Inv, t.PlanCaptionGlare, t.ModeName(mode), input.Normal?.EyeHeightM ?? new NormalLighting().EyeHeightM)
                    : mode == ResultQuantity.OutdoorGlare ? string.Format(Inv, t.PlanCaptionOutdoorGlare, t.ModeName(mode), (input.Exterior ?? new ExteriorLighting()).EyeHeightM)
                    : string.Format(Inv, t.PlanCaption, t.ModeName(mode), gridH);
                if (fig.Isolines.Count > 0)
                    caption += string.Format(Inv, t.IsolinesCaption, string.Join(", ", fig.Isolines.Select(l => l.Label)));
                if (a.Zones.Any(z => z.Zone.Kind != ZoneKind.General) && fig.Zones.Count > 0) caption += " " + (fig.Zones.Any(z => z.Outcome != RoomOutcome.NotAssessed) ? t.ZonesCaption : t.ZonesCaptionPlain);
                if (fig.Zones.Count > 0 && a.Zones.Any(z => z.Zone.Kind == ZoneKind.General)) caption += " " + t.PartsCaption(new[] { TaskAreaKind.Surface });
                if (tasks)
                {
                    fig.Zones.AddRange(PlanFigureBuilder.TaskAreas(a.TaskAreas.Select(x => x.Area), a.TaskAreas));
                    caption += " " + t.PartsCaption(a.TaskAreas.Select(x => x.Area.Kind));
                }
                if (a.Zones.Any(z => ZoneResult.IsPoint(z.Zone.Kind))) caption += " " + t.PlacesCaption;
                if (fig.Zones.Any(z => z.Dark.Count > 0)) caption += " " + t.ZonesCaptionDark;
                if (fig.Zones.Any(z => z.Glaring.Count > 0)) caption += " " + t.ZonesCaptionGlare;
                var figure = new FigureBlock { Figure = fig, Caption = caption };
                if (b.LevelShift > 0) figure.MaxHeightFraction = 0.4f;       // an overview before the rooms' own plans
                b.Add(figure);
            }
            return ranges;
        }

        static void AddInputs(Blocks b, AreaAnalysis a, double spacing, ReportText t)
        {
            CalculationJobInput input = a.Area.Input;
            bool normal = a.IsNormal;
            b.Heading(2, t.Inputs, false);
            AnalysisSettings s = input.Settings;
            var kv = new KeyValueBlock();
            void KV(string k, string v) => kv.Items.Add(new KeyValuePair<string, string>(k, v));
            KV(t.GridSpacing, (s != null ? s.GridSpacingM : spacing).ToString("0.0#", Inv) + " m");
            KV(t.ReceiverHeight, s != null ? s.ReceiverHeightM.ToString("0.0#", Inv) + " m" : "–");
            KV(t.BoundaryOffset, s != null ? s.BoundaryOffsetM.ToString("0.0#", Inv) + " m" : "–");
            KV(t.MaintenanceFactor, FactorText(input.MaintenanceFactor, t));
            KV(t.LightingMode, normal ? t.LightingNormal : a.IsExterior ? t.LightingExterior : t.LightingEmergency);
            if (a.IsExterior)
            {
                ExteriorLighting x = input.Exterior ?? new ExteriorLighting();
                KV(t.EyeHeightRg, x.EyeHeightM.ToString("0.0#", Inv) + " m");
                KV(t.GroundReflectance, (x.GroundReflectance * 100).ToString("0.#", Inv) + " %");
                KV(t.EnvironmentalZone, a.RequiredOutdoors.Zone?.ToString() ?? t.NotChosen);
            }
            if (normal)
            {
                NormalLighting n = input.Normal ?? new NormalLighting();
                KV(t.Reflectances, string.Format(Inv, "{0:0.#} / {1:0.#} / {2:0.#} %", n.CeilingReflectance * 100, n.WallReflectance * 100, n.FloorReflectance * 100));
                KV(t.Ceiling, n.CeilingHeightM is double h ? h.ToString("0.0#", Inv) + " m" : t.CeilingFromLuminaires);
                KV(t.EyeHeight, n.EyeHeightM.ToString("0.0#", Inv) + " m");
            }
            b.Add(kv);
        }

        /// <summary>Average, uniformity and UGR of each room of a normal lighting area, with the values entered for it.</summary>
        static void AddRoomLighting(Blocks b, AreaAnalysis a, ReportText t)
        {
            NormalLighting n = a.Required;
            string Limit(string sign, double? v) => v is double x ? sign + " " + En12464.Number(x) : "–";
            var table = new TableBlock
            {
                TextScale = 0.86f,
                Columns =
                {
                    new TableColumn(t.Room, 2.4f), new TableColumn("Em lx", 1f, CellAlign.Right), new TableColumn(t.Target, 1f, CellAlign.Right),
                    new TableColumn("U0", 0.8f, CellAlign.Right), new TableColumn(t.Target, 1f, CellAlign.Right),
                    new TableColumn("UGR", 0.7f, CellAlign.Right), new TableColumn(t.Target, 1f, CellAlign.Right), new TableColumn("UGR max", 1f, CellAlign.Right),
                    new TableColumn(t.Result, 1.1f)
                }
            };
            for (int i = 0; i < a.Rooms.Count; i++)
            {
                RoomAssessment ra = a.Assessments[i];
                ModeStatistics e = a.Rooms[i][ResultQuantity.Illuminance], g = a.Rooms[i][ResultQuantity.Ugr];
                CellStatus Of(string name) => ra.Results.Any(r => r.Name == name && !r.Passed) ? CellStatus.Fail : CellStatus.None;
                bool byTask = a.HasTaskAreas(a.Rooms[i]);
                TableRow row = table.AddRow(PlanFigureBuilder.RoomDisplayName(a.Rooms[i].Name),
                    e == null ? "–" : En12464.Lux(e.Mean, byTask ? null : n.RequiredAverageLx), Limit("≥", byTask ? null : n.RequiredAverageLx),
                    e == null ? "–" : En12464.Uniformity(e.UniformityMinToMean()), Limit("≥", byTask ? null : n.RequiredUniformity),
                    a.Rooms[i].TabularUgr is double u ? En12464.Tabular(u) : "–", Limit("≤", n.HighestUgr),
                    g == null || g.Count == 0 ? "–" : En12464.Glare(g.Max), CriteriaEvaluator.OutcomeText(ra.Outcome, t));
                row.Status = new[] { CellStatus.None, Of(t.CritEm), CellStatus.None, Of(t.CritU0), CellStatus.None, Of(t.CritUgr), CellStatus.None, CellStatus.None,
                    CriteriaEvaluator.OutcomeStatus(ra.Outcome) };
            }
            b.Heading(2, t.RoomLightingHeading, false);
            b.Add(table);
            b.Add(new ParagraphBlock { Style = ParagraphStyle.Caption, Text = string.Format(Inv, t.RoomLightingNote, FactorText(a.Area.Output.MaintenanceFactor, t)) });
            b.Add(new ParagraphBlock { Style = ParagraphStyle.Caption, Text = t.GlareNote });
            if (a.Rooms.Any(r => r.TabularUgr == null)) b.Add(new ParagraphBlock { Style = ParagraphStyle.Warning, Text = t.NoGlareReason });
            foreach (RoomNotAssessedReason r in a.Assessments.Select(x => x.Reason).Where(x => x != RoomNotAssessedReason.None && x != RoomNotAssessedReason.NoGlare).Distinct())
                b.Add(new ParagraphBlock { Style = r == RoomNotAssessedReason.NoRequirements ? ParagraphStyle.Note : ParagraphStyle.Warning, Text = t.RoomNotAssessedText(r) });
            if (!string.IsNullOrWhiteSpace(n.UtilisationProfile)) b.Add(new ParagraphBlock { Style = ParagraphStyle.Note, Text = t.UtilisationProfile + ": " + RoomProfiles.Describe(n, t.Language == ReportLanguage.Estonian) });
            if (a.Rooms.Any(r => r.Light != null)) AddSurfaces(b, a, t);
            AddTaskAreas(b, a, a.TaskAreas, t, a.Rooms.Count > 1, 2);
        }

        /// <summary>Cylindrical illuminance and the averages of the walls and the ceiling of each room.</summary>
        static void AddSurfaces(Blocks b, AreaAnalysis a, ReportText t)
        {
            NormalLighting n = a.Required;
            var table = new TableBlock
            {
                TextScale = 0.86f,
                Columns =
                {
                    new TableColumn(t.Room, 2.4f), new TableColumn("Em,z lx", 1.3f, CellAlign.Right), new TableColumn(t.Target, 0.9f, CellAlign.Right),
                    new TableColumn(t.WallsShort, 1.3f, CellAlign.Right), new TableColumn(t.Target, 0.9f, CellAlign.Right),
                    new TableColumn(t.CeilingShort, 1.3f, CellAlign.Right), new TableColumn(t.Target, 0.9f, CellAlign.Right)
                }
            };
            string Limit(double? v) => v is double x ? "≥ " + En12464.Number(x) : "–";
            string Value(LightLevel l, double? limit) => l == null ? "–" : En12464.Lux(l.AverageLx, limit) + " (" + En12464.Uniformity(l.Uniformity) + ")";
            for (int i = 0; i < a.Rooms.Count; i++)
            {
                RoomLight l = a.Rooms[i].Light;
                CellStatus Of(string name) => a.Assessments[i].Results.Any(r => r.Name == name && !r.Passed) ? CellStatus.Fail : CellStatus.None;
                TableRow row = table.AddRow(PlanFigureBuilder.RoomDisplayName(a.Rooms[i].Name), Value(l?.Cylindrical, n.RequiredCylindricalLx), Limit(n.RequiredCylindricalLx),
                    Value(l?.Walls, n.RequiredWallLx), Limit(n.RequiredWallLx), Value(l?.Ceiling, n.RequiredCeilingLx), Limit(n.RequiredCeilingLx));
                row.Status = new[] { CellStatus.None, Of(t.CritCylindrical), CellStatus.None, Of(t.CritWalls), CellStatus.None, Of(t.CritCeiling), CellStatus.None };
            }
            b.Heading(2, t.SurfacesHeading, false);
            b.Add(table);
            b.Add(new ParagraphBlock { Style = ParagraphStyle.Caption, Text = string.Format(Inv, t.SurfacesNote, a.Area.Input.Normal?.EyeHeightM ?? new NormalLighting().EyeHeightM) });
        }

        /// <summary>The task areas with what is around them, then the calculation surfaces and stairs, each under its heading when there are any.</summary>
        static void AddTaskAreas(Blocks b, AreaAnalysis a, List<TaskAreaAssessment> areas, ReportText t, bool rooms, int level)
        {
            void Note(string text, ParagraphStyle style = ParagraphStyle.Caption) => b.Add(new ParagraphBlock { Style = style, Text = text });
            if (areas.Any(x => x.Area.IsTask))
            {
                b.Heading(level, t.TaskAreasHeading, false);
                b.Add(TaskAreaTable(a, areas.Where(x => x.Area.IsTask), t, rooms));
                Note(a.IsExterior ? t.OutdoorTaskAreasNote : t.TaskAreasNote);
            }
            var parts = areas.Where(x => !x.Area.IsTask).ToList();
            if (parts.Count == 0) return;
            bool surfaces = parts.Any(x => x.Area.Kind == TaskAreaKind.Surface), stairs = parts.Any(x => x.Area.Kind == TaskAreaKind.Stairs);
            b.Heading(level, t.PartsHeading(surfaces, stairs), false);
            var table = new TableBlock
            {
                TextScale = 0.86f,
                Columns =
                {
                    new TableColumn(!stairs ? t.Surface : !surfaces ? t.Stairs : t.Surface + " / " + t.Stairs.ToLowerInvariant(), 2.4f), new TableColumn(t.SurfaceHeight, 1.8f),
                    new TableColumn("Em lx", 0.9f, CellAlign.Right), new TableColumn(t.Target, 0.8f, CellAlign.Right), new TableColumn(t.LowestLx, 1f, CellAlign.Right),
                    new TableColumn("U0", 0.7f, CellAlign.Right), new TableColumn(t.Target, 0.8f, CellAlign.Right), new TableColumn(t.Result, 1.1f)
                }
            };
            string Limit(double? v) => v is double x ? "≥ " + En12464.Number(x) : "–";
            foreach (TaskAreaAssessment x in parts)
            {
                LightLevel own = x.Result.Task;
                string room = rooms ? PlanFigureBuilder.RoomDisplayName(a.Rooms.First(r => r.RoomIndex == x.Result.RoomIndex).Name) + ": " : "";
                TableRow row = table.AddRow(room + x.Area.Name,
                    x.Area.Kind == TaskAreaKind.Stairs ? StepsText(x.Area.Treads, t) : x.Result.HeightM.ToString("0.0#", Inv) + " m",
                    En12464.Lux(own.AverageLx, x.RequiredLx), Limit(x.RequiredLx), En12464.Lux(own.LowestLx, null), En12464.Uniformity(own.Uniformity), Limit(x.RequiredUniformity),
                    CriteriaEvaluator.OutcomeText(x.Outcome, t));
                bool judged = x.Results.Count > 0;
                CellStatus Low(double value, double? limit) => judged && value < limit - 1e-9 ? CellStatus.Fail : CellStatus.None;
                row.Status = new[]
                {
                    CellStatus.None, CellStatus.None, Low(own.AverageLx, x.RequiredLx), CellStatus.None, CellStatus.None, Low(own.Uniformity, x.RequiredUniformity), CellStatus.None,
                    CriteriaEvaluator.OutcomeStatus(x.Outcome)
                };
            }
            b.Add(table);
            if (surfaces) Note(t.SurfacesPartNote);
            if (stairs) Note(a.IsExterior ? t.StairsPartNoteOutdoors : t.StairsPartNote);
            foreach (TaskAreaAssessment x in parts.Where(x => x.Result.LeftOutCount > 0)) Note(string.Format(Inv, t.StairsLeftOut, x.Area.Name, x.Result.LeftOutCount), ParagraphStyle.Warning);
        }

        internal static string StepsText(IEnumerable<StairTread> treads, ReportText t)
        {
            var all = (treads ?? new List<StairTread>()).ToList();
            return t.Steps(all.Count(x => !x.IsLanding), all.Count(x => x.IsLanding));
        }

        /// <summary>A row for each task area, one for what is around it and, indoors, one for the background area: the average and the uniformity, what is required and the verdict.</summary>
        static TableBlock TaskAreaTable(AreaAnalysis a, IEnumerable<TaskAreaAssessment> areas, ReportText t, bool rooms)
        {
            var table = new TableBlock
            {
                TextScale = 0.86f,
                Columns =
                {
                    new TableColumn(t.TaskAreaTitle, 3.6f), new TableColumn("Em lx", 0.9f, CellAlign.Right), new TableColumn(t.Target, 0.8f, CellAlign.Right),
                    new TableColumn("U0", 0.7f, CellAlign.Right), new TableColumn(t.Target, 0.8f, CellAlign.Right), new TableColumn(t.Result, 1.1f)
                }
            };
            string Limit(double? v) => v is double x ? "≥ " + En12464.Number(x) : "–";
            foreach (TaskAreaAssessment x in areas)
            {
                bool judged = x.Results.Count > 0;
                void Row(string name, LightLevel level, double? lx, double? uniformity, bool bold = false)
                {
                    bool Low(double? value, double? limit) => judged && limit != null && !(value >= limit - 1e-9);
                    bool dark = level != null && Low(level.AverageLx, lx), uneven = level != null && Low(level.Uniformity, uniformity);
                    RoomOutcome outcome = !judged || level == null || (lx == null && uniformity == null) ? RoomOutcome.NotAssessed : dark || uneven ? RoomOutcome.Fail : RoomOutcome.Pass;
                    TableRow row = table.AddRow(name, level == null ? "–" : En12464.Lux(level.AverageLx, lx), Limit(lx), level == null ? "–" : En12464.Uniformity(level.Uniformity), Limit(uniformity),
                        CriteriaEvaluator.OutcomeText(outcome, t));
                    row.Bold = bold;
                    row.Status = new[]
                    {
                        CellStatus.None, dark ? CellStatus.Fail : CellStatus.None, CellStatus.None, uneven ? CellStatus.Fail : CellStatus.None, CellStatus.None, CriteriaEvaluator.OutcomeStatus(outcome)
                    };
                }
                string room = rooms ? PlanFigureBuilder.RoomDisplayName(a.Rooms.First(r => r.RoomIndex == x.Result.RoomIndex).Name) + ": " : "";
                Row(room + x.Area.Name, x.Result.Task, x.RequiredLx, x.RequiredUniformity, true);
                if (x.Result.Surrounding != null) Row(room + string.Format(Inv, a.IsExterior ? t.SurroundingNamedOutdoors : t.SurroundingNamed, x.Area.Name), x.Result.Surrounding, x.SurroundingLx, x.SurroundingUniformity);
                if (x.Result.Background != null || x.LacksBackground) Row(room + string.Format(Inv, t.BackgroundNamed, x.Area.Name), x.Result.Background, x.BackgroundLx, x.BackgroundUniformity);
            }
            return table;
        }

        static string FactorText(double? factor, ReportText t) =>
            factor.HasValue ? factor.Value.ToString("0.0##", Inv) : t.FactorNotEntered;

        /// <summary>The EN 1838 table of one area and what it depends on.</summary>
        static void AddZones(Blocks b, AreaAnalysis a, ReportText t)
        {
            string factor = FactorText(a.Area.Output.MaintenanceFactor, t);
            void Note(string text) => b.Add(new ParagraphBlock { Style = ParagraphStyle.Caption, Text = string.Format(Inv, text, factor) });
            ZoneTables(b, new List<AreaAnalysis> { a }, false, t, () =>
            {
                if (a.Zones.Any(z => ZoneResult.IsJudgedArea(z.Zone.Kind) && z.Zone.Kind != ZoneKind.HighRiskTaskArea)) Note(t.ZonesNote);
                var stairs = (a.Area.Input.Zones ?? new List<CalculationZone>()).Where(z => z.Kind == ZoneKind.Stairs && a.Zones.Any(x => x.Zone.ZoneId == z.Id)).ToList();
                if (stairs.Count > 0)
                    b.Add(new ParagraphBlock { Style = ParagraphStyle.Caption, Text = string.Format(Inv, t.StairsZoneNote, string.Join("; ", stairs.Select(z => z.Name + ": " + StepsText(z.Treads, t)))) });
                var risk = a.Zones.Where(z => z.Zone.Kind == ZoneKind.HighRiskTaskArea).ToList();
                if (risk.Count == 0) return;
                Note(t.HighRiskNote);
                // What each limit comes from
                b.Add(new ParagraphBlock
                {
                    Style = ParagraphStyle.Caption,
                    Text = string.Join(" ", risk.Select(z => z.Zone.TaskLx is double lx
                        ? string.Format(Inv, t.HighRiskTask, z.Zone.Name, z.Zone.HeightM, lx) : string.Format(Inv, t.HighRiskNoTask, z.Zone.Name, z.Zone.HeightM)))
                });
            }, () => Note(t.PlacesNote), () => Note(t.SurfacesZoneNote));
            foreach (ZoneNotAssessedReason r in a.Zones.Where(z => z.Zone.Kind != ZoneKind.General && z.Outcome == RoomOutcome.NotAssessed).Select(z => z.Reason).Distinct())
                b.Add(new ParagraphBlock { Style = ParagraphStyle.Warning, Text = t.NotAssessedReason(r) });
            var outside = a.Zones.Where(z => z.Zone.OutsideCount > 0).Select(z => z.Zone.Name).ToList();
            if (outside.Count > 0)
                b.Add(new ParagraphBlock { Style = ParagraphStyle.Warning, Text = string.Format(Inv, t.ZonesOutside, string.Join(", ", outside)) });

            foreach (ZoneAssessment z in a.Zones.Where(z => z.SecondLuminaire?.Passed == false))
                b.Add(new ParagraphBlock
                {
                    Style = ParagraphStyle.Warning,
                    Text = string.Format(Inv, t.ZoneOneLuminaire, z.Zone.Name, z.Zone.DarkWithoutStrongest.Count, z.Zone.Values.Length)
                });
            foreach (ZoneAssessment z in a.Zones.Where(z => z.Glaring.Count > 0))
                b.Add(new ParagraphBlock
                {
                    Style = ParagraphStyle.Warning,
                    Text = string.Format(Inv, t.ZoneGlare, z.Zone.Name, z.Glaring.Count, z.GlareAt.TypeName, z.GlareAt.Position.X, z.GlareAt.Position.Y,
                        z.GlareAt.HeightM, En1838.Candela(z.Glare.Value), z.Glare.Limit)
                });
        }

        /// <summary>The routes, open areas and high-risk task areas, then the places and equipment, each under its heading when there are any.</summary>
        static void ZoneTables(Blocks b, List<AreaAnalysis> areas, bool groups, ReportText t, Action afterZones = null, Action afterPlaces = null, Action afterSurfaces = null)
        {
            bool Has(ZoneKind kind) => areas.Any(a => a.Zones.Any(z => z.Zone.Kind == kind));
            if (areas.Any(a => a.Zones.Any(z => ZoneResult.IsJudgedArea(z.Zone.Kind))))
            {
                b.Heading(2, t.ZonesTitle(Has(ZoneKind.Stairs), Has(ZoneKind.HighRiskTaskArea)), false);
                b.Add(ZoneTable(areas, groups, t));
                afterZones?.Invoke();
            }
            if (areas.Any(a => a.Zones.Any(z => ZoneResult.IsPoint(z.Zone.Kind))))
            {
                b.Heading(2, t.PlacesHeading, false);
                b.Add(PlaceTable(areas, groups, t));
                afterPlaces?.Invoke();
            }
            if (Has(ZoneKind.General))
            {
                b.Heading(2, t.PartsHeading(true, false), false);
                b.Add(SurfaceTable(areas, groups, t));
                afterSurfaces?.Invoke();
            }
        }

        /// <summary>One row per calculation surface of emergency lighting: values only.</summary>
        static TableBlock SurfaceTable(IEnumerable<AreaAnalysis> areas, bool groups, ReportText t)
        {
            var table = new TableBlock
            {
                TextScale = 0.86f,
                Columns =
                {
                    new TableColumn(t.Surface, 3f), new TableColumn(t.SurfaceHeight, 1f, CellAlign.Right), new TableColumn(t.LowestLx, 1f, CellAlign.Right),
                    new TableColumn("Em lx", 1f, CellAlign.Right), new TableColumn(t.HighestLx, 1f, CellAlign.Right), new TableColumn("U0", 0.8f, CellAlign.Right)
                }
            };
            foreach (AreaAnalysis a in areas)
            {
                var surfaces = a.Zones.Where(z => z.Zone.Kind == ZoneKind.General).ToList();
                if (surfaces.Count == 0) continue;
                if (groups) table.Rows.Add(new TableRow(new[] { a.Area.Label(t) }.Concat(Enumerable.Repeat("", 5)).ToArray()) { IsGroup = true });
                foreach (ZoneResult z in surfaces.Select(z => z.Zone))
                    table.AddRow(z.Name, z.HeightM.ToString("0.0#", Inv) + " m", En1838.Lux(z.Summary.Min), En1838.Lux(z.Summary.Avg), En1838.Lux(z.Summary.Max),
                        En12464.Uniformity(z.Summary.UniformityMinToAvg()));
            }
            return table;
        }

        static CellStatus FailedCell(ZoneCheck c) => c == null || c.Passed ? CellStatus.None : CellStatus.Fail;

        /// <summary>One row per place or equipment (EN 1838, 4.2): its illuminance, the nearest luminaire, the limits and the verdict.</summary>
        static TableBlock PlaceTable(IEnumerable<AreaAnalysis> areas, bool groups, ReportText t)
        {
            var table = new TableBlock
            {
                TextScale = 0.86f,
                Columns =
                {
                    new TableColumn(t.Place, 2.6f), new TableColumn(t.Type, 1.6f), new TableColumn(t.PlaceSurface, 1.8f),
                    new TableColumn("E lx", 0.9f, CellAlign.Right), new TableColumn(t.Target, 1.0f, CellAlign.Right),
                    new TableColumn(t.PlaceNearest, 1.4f, CellAlign.Right), new TableColumn(t.Target, 1.0f, CellAlign.Right), new TableColumn(t.Result, 1.1f)
                }
            };
            foreach (AreaAnalysis a in areas)
            {
                var places = a.Zones.Where(z => ZoneResult.IsPoint(z.Zone.Kind)).ToList();
                if (places.Count == 0) continue;
                if (groups) table.Rows.Add(new TableRow(new[] { a.Area.Label(t) }.Concat(Enumerable.Repeat("", 7)).ToArray()) { IsGroup = true });
                foreach (ZoneAssessment z in places)
                {
                    var row = table.AddRow(z.Zone.Name, t.ZoneKindName(z.Zone.Kind),
                        z.Zone.Kind == ZoneKind.Equipment ? string.Format(Inv, t.PlaceVertical, z.Zone.HeightM) : t.PlaceFloor,
                        En1838.Lux(z.Zone.Summary.Min), z.Minimum == null ? "–" : "≥ " + z.Minimum.Limit.ToString("0.0", Inv),
                        En1838.Metres(z.Zone.NearestM), z.Nearest == null ? "–" : "≤ " + z.Nearest.Limit.ToString("0.0", Inv),
                        CriteriaEvaluator.OutcomeText(z.Outcome, t));
                    row.Status = new[] { CellStatus.None, CellStatus.None, CellStatus.None, FailedCell(z.Minimum), CellStatus.None, FailedCell(z.Nearest), CellStatus.None,
                        CriteriaEvaluator.OutcomeStatus(z.Outcome) };
                }
            }
            return table;
        }

        /// <summary>One row per zone: what it is, its lowest value and max : min ratio with the limits, what is left without a luminaire, the highest intensity, and the verdict.</summary>
        static TableBlock ZoneTable(IEnumerable<AreaAnalysis> areas, bool groups, ReportText t)
        {
            var table = new TableBlock
            {
                TextScale = 0.86f,
                Columns =
                {
                    new TableColumn(t.Zone, 1.8f), new TableColumn(t.Type, 1.95f), new TableColumn(t.ZoneWidth, 0.8f, CellAlign.Right),
                    new TableColumn(t.ZoneMinimum, 1.0f, CellAlign.Right), new TableColumn(t.Target, 1.0f, CellAlign.Right),
                    new TableColumn(t.CritMaxToMin, 1.1f, CellAlign.Right), new TableColumn(t.Target, 1.0f, CellAlign.Right),
                    new TableColumn(t.ZoneOneOut, 1.0f, CellAlign.Right), new TableColumn(t.ZoneIntensity, 1.2f, CellAlign.Right),
                    new TableColumn(t.Result, 1.1f)
                }
            };
            foreach (AreaAnalysis a in areas)
            {
                var zones = a.Zones.Where(z => ZoneResult.IsJudgedArea(z.Zone.Kind)).ToList();
                if (zones.Count == 0) continue;
                if (groups) table.Rows.Add(new TableRow(new[] { a.Area.Label(t) }.Concat(Enumerable.Repeat("", 9)).ToArray()) { IsGroup = true });
                foreach (ZoneAssessment z in zones)
                {
                    CellStatus Of(ZoneCheck c) => FailedCell(c);
                    var row = table.AddRow(z.Zone.Name, t.ZoneKindName(z.Zone.Kind),
                        z.Zone.WidthM > 0 ? z.Zone.WidthM.ToString("0.0#", Inv) : "–",
                        En1838.Lux(z.Zone.Summary.Min), z.Minimum == null ? "–" : "≥ " + z.Minimum.Limit.ToString("0.0", Inv),
                        En1838.Ratio(z.Zone.MaxToMinRatio()), z.MaxToMin == null ? "–" : "≤ " + CriteriaEvaluator.RatioText(z.MaxToMin.Limit),
                        z.SecondLuminaire == null ? "–" : En1838.Lux(z.SecondLuminaire.Value),
                        z.Glare == null ? "–" : En1838.Candela(z.Glare.Value) + " / " + z.Glare.Limit.ToString("0", Inv),
                        CriteriaEvaluator.OutcomeText(z.Outcome, t));
                    row.Status = new[] { CellStatus.None, CellStatus.None, CellStatus.None, Of(z.Minimum), CellStatus.None, Of(z.MaxToMin), CellStatus.None,
                        Of(z.SecondLuminaire), Of(z.Glare),
                        CriteriaEvaluator.OutcomeStatus(z.Outcome) };
                }
            }
            return table;
        }

        static void AddWalls(Blocks b, ReportAreaData area, ReportText t)
        {
            b.Heading(2, t.Walls, false);
            if (area.WallGroups == null || area.WallGroups.Count == 0)
            {
                b.Add(new ParagraphBlock { Text = t.NoWalls, Style = ParagraphStyle.Note });
                return;
            }
            var table = new TableBlock
            {
                TextScale = 0.9f,
                Columns =
                {
                    new TableColumn(t.LineStyle, 2.6f), new TableColumn(t.WallType, 2.2f), new TableColumn(t.Height, 0.9f, CellAlign.Right),
                    new TableColumn(t.Segments, 0.8f, CellAlign.Right), new TableColumn(t.Length, 0.9f, CellAlign.Right)
                }
            };
            foreach (WallLineGroup g in area.WallGroups)
            {
                WallTypeInfo wt = g.WallType ?? WallTypeCatalog.Default;
                table.AddRow(g.LineStyleName + (g.IsObstacle ? " (" + t.Obstacle + ")" : ""), wt.DisplayName,
                    g.HeightM > 0 ? g.HeightM.ToString("0.0#", Inv) + " m" : t.FullHeight,
                    g.SegmentCount.ToString(Inv), g.TotalLengthM.ToString("0.0", Inv) + " m");
            }
            b.Add(table);
        }

        static void AddLuminaires(Blocks b, ReportAreaData area, ReportOptions o, ReportText t)
        {
            CalculationJobInput input = area.Input;
            b.Heading(2, t.LuminaireTypes, false);
            if (input.Sources.Count == 0)
            {
                b.Add(new ParagraphBlock { Text = t.NoLuminaires, Style = ParagraphStyle.Note });
                return;
            }

            var types = new TableBlock
            {
                TextScale = 0.86f,
                Columns =
                {
                    new TableColumn(t.FamilyType, 4.0f), new TableColumn(t.Count, 0.8f, CellAlign.Right), new TableColumn(t.Mounting, 1.4f),
                    new TableColumn(t.LightFile, 3.0f)
                }
            };
            // Types: the area's type groups, else the distinct types of the job's sources
            var groups = area.LuminaireGroups ?? new List<LuminaireTypeGroup>();
            var rows = new List<(string Name, LuminaireTypeMapping Map, int Count)>();
            foreach (LuminaireTypeGroup g in groups)
            {
                string name = g.FamilyName + " : " + g.TypeName;
                int n = input.Sources.Count(s => s.TypeName == name);
                if (n == 0 && input.Sources.All(s => string.IsNullOrEmpty(s.TypeName))) n = g.Instances.Count;
                if (n > 0) rows.Add((name, g.Mapping, n));
            }
            if (rows.Count == 0)
                foreach (var grp in input.Sources.GroupBy(s => FirstNonEmpty(s.TypeName, s.Mapping?.TypeKey, "–")))
                    rows.Add((grp.Key, grp.First().Mapping, grp.Count()));
            foreach (var r in rows)
            {
                LuminaireTypeMapping m = r.Map ?? new LuminaireTypeMapping();
                types.AddRow(r.Name, r.Count.ToString(Inv), MountingText(m, t),
                    LightFileText(m));
            }
            b.Add(types);

            if (!o.IncludeLuminaireInstances) return;
            b.Heading(3, t.LuminairePositions, false);
            var instances = groups.SelectMany(g => g.Instances).GroupBy(i => i.Key).ToDictionary(g => g.Key, g => g.First());
            var pos = new TableBlock
            {
                TextScale = 0.82f,
                Columns =
                {
                    new TableColumn("#", 0.5f), new TableColumn(t.Id, 0.9f, CellAlign.Right), new TableColumn(t.Type, 3.0f),
                    new TableColumn("X m", 0.9f, CellAlign.Right), new TableColumn("Y m", 0.9f, CellAlign.Right),
                    new TableColumn(t.Height, 0.9f, CellAlign.Right), new TableColumn(t.Level, 1.4f),
                    new TableColumn(t.Rotation, 0.8f, CellAlign.Right), new TableColumn(t.Group, 0.6f)
                }
            };
            for (int i = 0; i < input.Sources.Count; i++)
            {
                ComputeSource s = input.Sources[i];
                instances.TryGetValue(s.LuminaireKey, out LuminaireInstance inst);
                double hx = s.FacingDirection.X, hy = s.FacingDirection.Y;
                string aim = Math.Sqrt(hx * hx + hy * hy) > (s.Mapping?.TiltDeg == null ? 0.5 : 0.01)
                    ? ((Math.Atan2(hy, hx) * 180 / Math.PI + 360) % 360).ToString("0", Inv) + "°" : t.Down;
                pos.AddRow(PlanFigureBuilder.LuminaireLabel(i), s.ElementId > 0 ? s.ElementId.ToString(Inv) + (string.IsNullOrEmpty(s.LinkId) ? "" : "*") : "–",
                    FirstNonEmpty(s.TypeName, s.Mapping?.TypeKey, "–"),
                    s.Position.X.ToString("0.00", Inv), s.Position.Y.ToString("0.00", Inv),
                    (inst != null ? s.Position.Z - inst.LevelElevationM : s.Position.Z).ToString("0.00", Inv),
                    inst?.LevelName ?? "", aim, inst?.Group ?? "");
            }
            b.Add(pos);
            b.Add(new ParagraphBlock { Text = t.LuminaireTableNote + (input.Sources.Any(s => !string.IsNullOrEmpty(s.LinkId)) ? " " + t.LinkedLuminaireNote : ""), Style = ParagraphStyle.Caption });
        }

        // ------------------------------------------------------------------ room

        static void AddRoom(Blocks b, AreaAnalysis a, int index, ReportOptions o, ReportText t,
            Dictionary<ResultQuantity, (double, double)> ranges)
        {
            RoomStatistics r = a.Rooms[index];
            RoomAssessment ra = a.Assessments[index];
            CalculationJobOutput output = a.Area.Output;
            b.Heading(3, PlanFigureBuilder.RoomDisplayName(r.Name), false);

            if (o.IncludeRoomDetails)
            {
                var kv = new KeyValueBlock();
                void KV(string k, string v) => kv.Items.Add(new KeyValuePair<string, string>(k, v));
                KV(t.FloorArea.Replace(" m²", ""), r.AreaM2.ToString("0.0", Inv) + " m²");
                if (!a.IsExterior) KV(t.Volume.Replace(" m³", ""), r.VolumeM3.ToString("0", Inv) + " m³");
                if (!a.IsExterior) KV(t.Ceiling, r.CeilingHeightM.ToString("0.0#", Inv) + " m");
                if (!a.IsExterior) KV(t.Enclosure, (r.EnclosureRatio * 100).ToString("0", Inv) + " %");
                KV(t.Points, r.ReceiverCount.ToString(Inv));
                KV(t.Luminaires, r.LuminaireCount.ToString(Inv));
                KV(t.Result, CriteriaEvaluator.OutcomeText(ra.Outcome, t));
                b.Add(kv);

                var stats = new TableBlock
                {
                    TextScale = 0.86f,
                    Columns =
                    {
                        new TableColumn(t.Quantity, 2.2f), new TableColumn(t.Mean, 1f, CellAlign.Right), new TableColumn(t.Min, 1f, CellAlign.Right),
                        new TableColumn(t.Max, 1f, CellAlign.Right), new TableColumn(t.Spread, 1f, CellAlign.Right),
                        new TableColumn(t.P10, 1f, CellAlign.Right), new TableColumn(t.P90, 1f, CellAlign.Right)
                    }
                };
                foreach (ResultQuantity m in output.Quantities)
                {
                    ModeStatistics s = r[m];
                    if (s == null || s.Count == 0 || !o.InTables(m)) continue;
                    stats.AddRow(ReportText.ModeShort(m), ReportText.Format(m, s.Mean), ReportText.Format(m, s.Min),
                        ReportText.Format(m, s.Max), ReportText.Format(m, s.Spread), ReportText.Format(m, s.P10), ReportText.Format(m, s.P90));
                }
                if (stats.Rows.Count > 0) b.Add(stats);

                if (ra.Results.Count > 0)
                {
                    var crit = new TableBlock
                    {
                        Caption = t.CriteriaHeading,
                        TextScale = 0.86f,
                        Columns =
                        {
                            new TableColumn(t.Criterion, 3.2f), new TableColumn(t.Target, 1.2f, CellAlign.Right),
                            new TableColumn(t.Value, 1.4f, CellAlign.Right), new TableColumn(t.Result, 1.1f)
                        }
                    };
                    foreach (CriterionResult c in ra.Results)
                    {
                        var row = crit.AddRow(c.Name, c.Target, c.Value, c.Passed ? t.Pass : t.Fail);
                        row.Status = new[] { CellStatus.None, CellStatus.None, CellStatus.None, c.Passed ? CellStatus.Pass : CellStatus.Fail };
                    }
                    b.Add(crit);
                }
            }

            if (o.IncludeValueCharts)
            {
                double spacing = HeatmapMath.ViewerGridSpacing(output.Results);
                foreach (ResultQuantity m in (o.ValueChartModes ?? new List<ResultQuantity>()).Distinct())
                {
                    if (!output.Has(m)) continue;
                    (double, double) range = ranges.TryGetValue(m, out var rr) ? rr : PlanFigureBuilder.Range(output, m);
                    PlanFigure fig = PlanFigureBuilder.ForRoom(a.Area.Input, output, r, m, range, true, false, o.Language);
                    b.Add(new FigureBlock
                    {
                        Figure = fig,
                        MaxHeightFraction = 0.5f,
                        Caption = string.Format(Inv, t.ValueChart, t.ModeName(m)) + ". " +
                                  string.Format(Inv, t.ValueChartCaptionAll, ReportText.ModeShort(m), spacing),
                        CaptionWhenThinned = string.Format(Inv, t.ValueChart, t.ModeName(m)) + ". " +
                                  string.Format(Inv, t.ValueChartCaption, ReportText.ModeShort(m), spacing, "{0}")
                    });
                }
            }
        }

        // ------------------------------------------------------------------ criteria / method

        static void AddCriteria(Blocks b, ReportCriteria c, ReportText t, List<AreaAnalysis> areas)
        {
            b.Heading(1, t.Criteria, true, stays: true);
            var normal = areas.Where(a => a.IsNormal).ToList();
            if (normal.Count > 0)
            {
                string Limit(string sign, double? v, string unit) => v is double x ? sign + " " + En12464.Number(x) + unit : "–";
                b.Add(new ParagraphBlock { Text = t.RequiredIntro });
                var required = new TableBlock
                {
                    Columns =
                    {
                        new TableColumn(t.Area, 2.2f), new TableColumn("Em", 1f, CellAlign.Right), new TableColumn("U0", 0.8f, CellAlign.Right), new TableColumn("UGR", 0.8f, CellAlign.Right),
                        new TableColumn("Em,z", 1f, CellAlign.Right), new TableColumn(t.CritWalls, 1.2f, CellAlign.Right), new TableColumn(t.CritCeiling, 1.2f, CellAlign.Right)
                    }
                };
                foreach (AreaAnalysis a in normal)
                    required.AddRow(a.Area.Label(t), Limit("≥", a.Required.RequiredAverageLx, " lx"), Limit("≥", a.Required.RequiredUniformity, ""), Limit("≤", a.Required.HighestUgr, ""),
                        Limit("≥", a.Required.RequiredCylindricalLx, " lx"), Limit("≥", a.Required.RequiredWallLx, " lx"), Limit("≥", a.Required.RequiredCeilingLx, " lx"));
                b.Add(required);
            }
            var outdoors = areas.Where(a => a.IsExterior).ToList();
            if (outdoors.Count > 0)
            {
                string Limit(string sign, double? v, string unit) => v is double x ? sign + " " + En12464.Number(x) + unit : "–";
                b.Add(new ParagraphBlock { Text = t.RequiredIntroOutdoors });
                var required = new TableBlock
                {
                    Columns =
                    {
                        new TableColumn(t.Area, 2.2f), new TableColumn("Em", 1f, CellAlign.Right), new TableColumn("U0", 0.8f, CellAlign.Right), new TableColumn("RG", 0.8f, CellAlign.Right),
                        new TableColumn("RUL", 0.9f, CellAlign.Right)
                    }
                };
                foreach (AreaAnalysis a in outdoors)
                    required.AddRow(a.Area.Label(t), Limit("≥", a.RequiredOutdoors.RequiredAverageLx, " lx"), Limit("≥", a.RequiredOutdoors.RequiredUniformity, ""), Limit("≤", a.RequiredOutdoors.HighestGlare, ""),
                        Limit("≤", a.RequiredOutdoors.Zone is EnvironmentalZone z ? En12464Part2.HighestUpward(z) : (double?)null, " %"));
                b.Add(required);
            }
            if (!c.AnyChecked && normal.Count + outdoors.Count == areas.Count && areas.Count > 0) return;
            b.Add(new ParagraphBlock { Text = string.Format(Inv, t.CriteriaIntro,
                QuantityRegistry.IsRegistered(c.Quantity) ? t.ModeName(c.Quantity) : c.Quantity.ToString()) });
            var table = new TableBlock
            {
                Columns = { new TableColumn(t.Criterion, 3.4f), new TableColumn(t.Target, 1.4f, CellAlign.Right) }
            };
            QuantityInfo info = QuantityRegistry.IsRegistered(c.Quantity) ? QuantityRegistry.Get(c.Quantity) : null;
            string unit = info == null || string.IsNullOrEmpty(info.Unit) ? "" : " " + info.Unit;
            string Fmt(double v) => info != null ? info.Format(v) : v.ToString("0.##", Inv);
            if (c.CheckMinimum) table.AddRow(t.CritMinimum, "≥ " + Fmt(c.MinimumValue) + unit);
            if (c.CheckAverage) table.AddRow(t.CritAverage, "≥ " + Fmt(c.AverageMin) + unit);
            if (c.CheckMaxToMin) table.AddRow(t.CritMaxToMin, "≤ " + CriteriaEvaluator.RatioText(c.MaxToMinLimit));
            if (table.Rows.Count == 0) table.AddRow(t.NoCriteria, "–");
            b.Add(table);
            if (c.PointCoverage < 1.0)
                b.Add(new ParagraphBlock { Style = ParagraphStyle.Note, Text = string.Format(Inv, t.CritCoverage, c.PointCoverage * 100, (1 - c.PointCoverage) * 100) });
            if (c.SkipRoomsWithoutLuminaires)
                b.Add(new ParagraphBlock { Style = ParagraphStyle.Note, Text = t.CritSkipNoLuminaires });
            b.Add(new ParagraphBlock { Style = ParagraphStyle.Note, Text = t.CritStandard });
        }

        /// <summary>The photometric file's name, with the turn of the light distribution when there is one.</summary>
        static string LightFileText(LuminaireTypeMapping m)
        {
            if (string.IsNullOrEmpty(m.PhotometricFilePath)) return "–";
            string name = Photometry.LightFileParts.Names(m.PhotometricFilePath);
            return m.PhotometryTurnDeg == 0 ? name : $"{name} ({m.PhotometryTurnDeg}°)";
        }

        /// <summary>How a type is mounted, with its tilt and the height of its light where these were entered.</summary>
        static string MountingText(LuminaireTypeMapping m, ReportText t)
        {
            // What lights from above its insertion point stands on a pole, whatever the family's mounting says
            string text = m.Mounting == MountingType.WallMounted ? t.MountingWall : m.LightAboveM != null ? t.MountingPole : t.MountingCeiling;
            if (m.TiltDeg is double tilt) text = string.Format(Inv, t.MountingTilt, text, tilt);
            return m.LightAboveM is double above ? string.Format(Inv, t.MountingAbove, text, above) : text;
        }

        static void AddMethod(Blocks b, ReportText t, List<AreaAnalysis> areas)
        {
            b.Heading(1, t.Method, true, stays: true);
            // [0] the inputs, always; [1] what "synthetic" means, only when an area holds such values
            b.Add(new ParagraphBlock { Text = t.MethodParagraphs[0] });
            if (areas.Any(a => a.IsSynthetic)) b.Add(new ParagraphBlock { Text = t.MethodParagraphs[1] });
            var direct = areas.Where(a => a.Area?.Output?.Engine == Compute.DirectIlluminanceEngine.EngineId).ToList();
            if (direct.Count > 0)
            {
                foreach (string text in t.DirectMethodParagraphs) b.Add(new ParagraphBlock { Text = text });
                // Factors entered for some areas only: each area's part of the report names its own
                if (direct.Any(a => a.Area.Output.MaintenanceFactor.HasValue)) b.Add(new ParagraphBlock { Text = t.MethodWithFactor });
                if (direct.Any(a => !a.Area.Output.MaintenanceFactor.HasValue)) b.Add(new ParagraphBlock { Text = t.MethodWithoutFactor });
            }
            if (areas.Any(a => a.IsNormal))
            {
                foreach (string text in t.RoomMethodParagraphs) b.Add(new ParagraphBlock { Text = text });
                if (areas.Any(a => a.Rooms.Any(r => r.Light != null))) b.Add(new ParagraphBlock { Text = t.SurfaceMethod });
                if (areas.Any(a => a.IsNormal && a.Area.Output.MaintenanceFactor.HasValue)) b.Add(new ParagraphBlock { Text = t.RoomMethodWithFactor });
                if (areas.Any(a => a.IsNormal && !a.Area.Output.MaintenanceFactor.HasValue) && !areas.Any(a => !a.IsNormal && !a.IsExterior && !a.Area.Output.MaintenanceFactor.HasValue))
                    b.Add(new ParagraphBlock { Text = t.MethodWithoutFactor });
            }
            var outdoors = areas.Where(a => a.IsExterior).ToList();
            if (outdoors.Count > 0)
            {
                foreach (string text in t.OutdoorMethodParagraphs) b.Add(new ParagraphBlock { Text = text });
                if (outdoors.Any(a => a.Area.Output.MaintenanceFactor.HasValue)) b.Add(new ParagraphBlock { Text = t.OutdoorMethodWithFactor });
                if (outdoors.Any(a => !a.Area.Output.MaintenanceFactor.HasValue) && !areas.Any(a => !a.IsExterior && !a.Area.Output.MaintenanceFactor.HasValue))
                    b.Add(new ParagraphBlock { Text = t.MethodWithoutFactor });
            }
            if (areas.Any(a => a.Zones.Any(z => ZoneResult.IsJudgedArea(z.Zone.Kind))))
                foreach (string text in t.ZoneMethodParagraphs) b.Add(new ParagraphBlock { Text = text });
            if (areas.Any(a => a.Zones.Any(z => z.Zone.Kind == ZoneKind.Stairs))) b.Add(new ParagraphBlock { Text = t.StairsZoneMethod });
            if (areas.Any(a => a.Zones.Any(z => z.Zone.Kind == ZoneKind.HighRiskTaskArea))) b.Add(new ParagraphBlock { Text = t.HighRiskMethod });
            if (areas.Any(a => a.Zones.Any(z => ZoneResult.IsPoint(z.Zone.Kind)))) b.Add(new ParagraphBlock { Text = t.PlaceMethod });
        }

        // ------------------------------------------------------------------ CSV

        /// <summary>
        /// The summary as CSV, one row per room, with the quantities the options put in the tables (all when
        /// <paramref name="options"/> is null), in <paramref name="culture"/>'s number format and list separator (so a
        /// spreadsheet in that locale opens it in columns).
        /// </summary>
        public static string SummaryCsv(List<AreaAnalysis> areas, ReportText t, CultureInfo culture, ReportOptions options = null)
        {
            ReportOptions o = options ?? new ReportOptions();
            string sep = Separator(culture);
            var sb = new StringBuilder();
            string N(double v, string fmt) => double.IsNaN(v) ? "" : v.ToString(fmt, culture);
            string Q(string s) => s == null ? "" : (s.Contains(sep) || s.Contains("\"") || s.Contains("\n")) ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

            var head = new List<string> { t.Area, t.Room, t.FloorArea, t.Volume, t.Luminaires, t.Points };
            var cells = new List<Func<RoomStatistics, string>>();
            // Mean / min / max of every tabled quantity
            foreach (ResultQuantity m in JobQuantities(areas))
            {
                QuantityInfo info = QuantityRegistry.Get(m);
                if (!o.InTables(m)) continue;
                string name = info.ShortName, fmt = info.NumberFormat;
                head.AddRange(new[] { name + " mean", name + " min", name + " max" });
                cells.Add(r => r[m] == null ? "" : N(r[m].Mean, fmt));
                cells.Add(r => r[m] == null ? "" : N(r[m].Min, fmt));
                cells.Add(r => r[m] == null ? "" : N(r[m].Max, fmt));
                if (m != ResultQuantity.Illuminance || !areas.Any(a => a.IsNormal || a.IsExterior)) continue;
                head.Add("U0");
                cells.Add(r => r[m] == null ? "" : N(En12464.ShownUniformity(r[m].UniformityMinToMean()), "0.00"));
            }
            if (areas.Any(a => a.Rooms.Any(r => r.Light != null)))
            {
                void Level(string name, Func<RoomLight, LightLevel> of)
                {
                    head.Add(name);
                    cells.Add(r => r.Light == null || of(r.Light) == null ? "" : N(of(r.Light).AverageLx, "0.0"));
                }
                Level("Em,z lx", l => l.Cylindrical);
                Level(t.WallsShort, l => l.Walls);
                Level(t.CeilingShort, l => l.Ceiling);
            }
            head.Add(t.Result);
            AppendSyntheticNotice(sb, areas, t);
            sb.AppendLine(string.Join(sep, head.Select(Q)));
            foreach (AreaAnalysis a in areas)
                for (int i = 0; i < a.Rooms.Count; i++)
                {
                    RoomStatistics r = a.Rooms[i];
                    var row = new List<string>
                    {
                        Q(a.Area.Label(t)), Q(PlanFigureBuilder.RoomDisplayName(r.Name)), N(r.AreaM2, "0.0"), N(r.VolumeM3, "0"),
                        r.LuminaireCount.ToString(culture), r.ReceiverCount.ToString(culture)
                    };
                    row.AddRange(cells.Select(c => c(r)));
                    row.Add(Q(CriteriaEvaluator.OutcomeText(a.Assessments[i].Outcome, t)));
                    sb.AppendLine(string.Join(sep, row));
                }
            return sb.ToString();
        }

        /// <summary>Every grid point of the included rooms as CSV (area, room, x, y and the chosen quantities).</summary>
        public static string ValuesCsv(List<AreaAnalysis> areas, ReportText t, CultureInfo culture, ReportOptions options = null)
        {
            ReportOptions o = options ?? new ReportOptions();
            string sep = Separator(culture);
            // Every tabled quantity in the jobs' order
            var columns = JobQuantities(areas).Where(o.InTables).ToList();
            var cols = columns.Select(m => (Name: QuantityRegistry.Get(m).ShortName, Quantity: m)).ToList();

            var sb = new StringBuilder();
            AppendSyntheticNotice(sb, areas, t);
            sb.AppendLine(string.Join(sep, new[] { t.Area, t.Room, "X m", "Y m" }.Concat(cols.Select(c => c.Name))));
            foreach (AreaAnalysis a in areas)
                foreach (RoomStatistics r in a.Rooms)
                    foreach (int i in r.ResultIndices)
                    {
                        CalculationJobOutput output = a.Area.Output;
                        ReceiverResult x = output.Results[i];
                        var cells = new List<string>
                        {
                            a.Area.Label(t).Replace(sep, " "), PlanFigureBuilder.RoomDisplayName(r.Name).Replace(sep, " "),
                            x.Position.X.ToString("0.00", culture), x.Position.Y.ToString("0.00", culture)
                        };
                        cells.AddRange(cols.Select(c => QuantityRegistry.Get(c.Quantity).Format(x.ValueAt(output.IndexOf(c.Quantity)), culture)));
                        sb.AppendLine(string.Join(sep, cells));
                    }
            return sb.ToString();
        }

        /// <summary>
        /// A CSV made from synthetic test data starts with a notice line ("# SYNTHETIC TEST DATA – …"), so the file cannot
        /// pass for a lighting result once it is away from the report. CSVs without synthetic data are unchanged.
        /// </summary>
        static void AppendSyntheticNotice(StringBuilder sb, List<AreaAnalysis> areas, ReportText t)
        {
            if (areas.Any(a => a.IsSynthetic)) sb.AppendLine("# " + t.SyntheticNotice);
        }

        /// <summary>The registered quantities of the areas' jobs, in the order the jobs list them (first job first).</summary>
        static List<ResultQuantity> JobQuantities(List<AreaAnalysis> areas)
        {
            var list = new List<ResultQuantity>();
            foreach (AreaAnalysis a in areas)
                foreach (ResultQuantity q in a.Area.Output?.Quantities ?? new List<ResultQuantity>())
                    if (!list.Contains(q) && QuantityRegistry.IsRegistered(q)) list.Add(q);
            return list;
        }

        /// <summary>The culture's list separator, or ';' when it clashes with the decimal separator.</summary>
        static string Separator(CultureInfo culture)
        {
            string sep = culture.TextInfo.ListSeparator;
            return string.IsNullOrEmpty(sep) || sep == culture.NumberFormat.NumberDecimalSeparator ? ";" : sep;
        }

        // ------------------------------------------------------------------ helpers

        static string LevelOf(ReportAreaData area) =>
            area.LuminaireGroups?.SelectMany(g => g.Instances).Select(i => i.LevelName).FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? "";

        static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";

        static string Join(string sep, params string[] parts) => string.Join(sep, parts.Where(x => !string.IsNullOrWhiteSpace(x)));

        /// <summary>Adds blocks and gives headings their anchors.</summary>
        class Blocks
        {
            readonly ReportDocument _doc;
            int _anchor;

            public Blocks(ReportDocument doc) { _doc = doc; }

            public void Add(ReportBlock block) => _doc.Blocks.Add(block);

            /// <summary>Added to every level: the parts of an area move down when the area is itself a part of a storey.</summary>
            public int LevelShift { get; set; }

            /// <summary>A page filled no further than this is not left behind for a new section.</summary>
            const float LittleOnPage = 1 / 3f;

            /// <param name="stays">Without a page break of its own when the whole section still fits on the page before.</param>
            /// <param name="follows">Without one, too, when at most a third of the page before is filled: the section goes on over the page.</param>
            public void Heading(int level, string text, bool pageBreak, string overline = "", string section = "", bool stays = false, bool follows = false) =>
                _doc.Blocks.Add(new HeadingBlock
                {
                    Level = level + LevelShift, Text = text, PageBreakBefore = pageBreak, Anchor = "h" + (++_anchor).ToString(Inv),
                    Overline = overline, PageSection = section, StaysIfItFits = stays, FollowsBelow = follows ? LittleOnPage : 0
                });
        }
    }
}
