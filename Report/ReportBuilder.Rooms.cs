using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Photometry;
using LightCalcs.Visualization;

namespace LightCalcs.Report
{
    /// <summary>The room-by-room report: project pages, luminaire list and data sheets, then every storey with its rooms.</summary>
    public static partial class ReportBuilder
    {
        /// <summary>What runs through the whole report: its luminaire types and the numbers of the calculation objects.</summary>
        class RoomReport
        {
            readonly Dictionary<string, LuminaireArticle> _articles = new Dictionary<string, LuminaireArticle>();
            public ReportOptions Options;
            public ReportText Text;
            public int Planes, GlareObjects;
            /// <summary>The types without power that were named already: once in the report is enough.</summary>
            public readonly HashSet<string> NoPowerNoted = new HashSet<string>();

            public LuminaireArticle Article(ComputeSource s)
            {
                string key = LuminaireArticle.KeyOf(s);
                if (!_articles.TryGetValue(key, out LuminaireArticle a)) _articles[key] = a = LuminaireArticle.Of(s);
                return a;
            }

            /// <summary>The types of <paramref name="sources"/> and how many there are of each, in order of appearance.</summary>
            public List<(LuminaireArticle Article, int Count)> Count(IEnumerable<ComputeSource> sources) =>
                sources.GroupBy(LuminaireArticle.KeyOf).Select(g => (Article(g.First()), g.Count())).ToList();
        }

        static void BuildRoomByRoom(Blocks b, ReportRequest req, ReportText t, List<AreaAnalysis> areas, string projectTitle, bool synthetic, CancellationToken token)
        {
            ReportOptions o = req.Options;
            ProjectInfo p = req.Project ?? new ProjectInfo();
            var report = new RoomReport { Options = o, Text = t };

            if (o.IncludeCover) AddCover(b, req, t, areas, projectTitle, synthetic);
            if (o.IncludeContents) b.Add(new ContentsBlock { Levels = 3 });
            if (o.IncludeContacts) AddContacts(b, p, t);
            if (o.IncludeDescription && !string.IsNullOrWhiteSpace(p.Description))
            {
                b.Heading(1, t.Description, true, stays: true);
                foreach (string part in p.Description.Replace("\r\n", "\n").Split('\n')) b.Add(new ParagraphBlock { Text = part });
            }
            if (o.IncludeImages) AddImages(b, p, t);
            if (o.IncludeSummary) AddSummary(b, areas, o, t, false);
            AddEnergy(b, areas, o, t);

            // The luminaires that stand in the report's rooms; those of rooms left out are not listed
            List<ComputeSource> all = SourcesOf(areas);
            if (o.IncludeLuminaireList && all.Count > 0)
            {
                b.Heading(1, t.LuminaireList, true, stays: true);
                AddLuminaireList(b, report, all, IndoorGlare(areas), t.ListGlareNote);
            }
            if (o.IncludeDataSheets && all.Count > 0) AddDataSheets(b, report, all, areas.Any(a => !a.IsExterior));

            var storeys = areas.GroupBy(a => FirstNonEmpty(a.Area.LevelName, LevelOf(a.Area))).ToList();
            foreach (IGrouping<string, AreaAnalysis> storey in storeys)
            {
                token.ThrowIfCancellationRequested();
                AddStorey(b, report, storey.Key, storey.ToList(), storeys.Count > 1, token);
            }
            if (o.IncludeCriteria) AddCriteria(b, req.Criteria, t, areas);
            if (o.IncludeMethod) AddMethod(b, t, areas);
            if (o.IncludeGlossary)
            {
                b.Heading(1, t.Glossary, true, stays: true);
                var kv = new KeyValueBlock { Columns = 1 };
                kv.Items.AddRange(t.GlossaryTerms.OrderBy(g => g.Key, StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo(t.Language == ReportLanguage.Estonian ? "et-EE" : "en-GB"), true)));
                b.Add(kv);
            }
        }

        // ------------------------------------------------------------------ project pages

        static void AddContacts(Blocks b, ProjectInfo p, ReportText t)
        {
            var parts = new List<(string Title, KeyValueBlock Block)>();
            void Part(string title, params (string Key, string Value)[] items)
            {
                var kv = new KeyValueBlock { Columns = 1 };
                kv.Items.AddRange(items.Where(i => !string.IsNullOrWhiteSpace(i.Value)).Select(i => new KeyValuePair<string, string>(i.Key, i.Value)));
                if (kv.Items.Count > 0) parts.Add((title, kv));
            }
            Part(t.Designer, (t.Person, p.Author), (t.Company, p.Company), (t.Phone, p.Phone), (t.Email, p.Email));
            Part(t.CheckedBy, (t.Person, p.CheckedBy));
            Part(t.Client, (t.Company, p.Client));
            Part(t.Site, (t.Project, p.ProjectName), (t.ProjectNumber, p.ProjectNumber), (t.Address, p.Address));
            if (string.IsNullOrWhiteSpace(p.Author + p.Company + p.Phone + p.Email)) return;
            b.Heading(1, t.Contacts, true, stays: true);
            foreach (var part in parts)
            {
                b.Heading(4, part.Title, false);
                b.Add(part.Block);
            }
        }

        static void AddImages(Blocks b, ProjectInfo p, ReportText t)
        {
            var images = (p.Images ?? new List<ReportImage>()).Where(i => !string.IsNullOrWhiteSpace(i?.Path)).ToList();
            if (images.Count == 0) return;
            b.Heading(1, t.Images, true);
            foreach (ReportImage i in images) b.Add(new ImageBlock { Path = i.Path, Caption = i.Caption ?? "" });
        }

        // ------------------------------------------------------------------ luminaires

        static RoomPolygon PolygonOf(CalculationJobOutput output, RoomStatistics r) =>
            r.RoomIndex >= 0 && r.RoomIndex < (output.Rooms?.Count ?? 0) ? output.Rooms[r.RoomIndex] : null;

        /// <summary>Indices of the job's luminaires that stand in the room.</summary>
        static List<int> SourcesIn(AreaAnalysis a, RoomStatistics r) => TabularGlare.SourcesIn(a.Area.Input, PolygonOf(a.Area.Output, r));

        /// <summary>The luminaires of several calculations. One that serves an area's emergency and normal lighting is there once.</summary>
        static List<ComputeSource> SourcesOf(List<AreaAnalysis> areas) =>
            areas.GroupBy(a => a.Area.LayoutId).SelectMany(g => g.Count() == 1 ? SourcesOf(g.First())
                : g.SelectMany(SourcesOf).GroupBy(s => (s.LuminaireKey, s.Position)).Select(s => s.First()).ToList()).ToList();

        static List<ComputeSource> SourcesOf(AreaAnalysis a) =>
            a.Rooms.SelectMany(r => SourcesIn(a, r)).Distinct().OrderBy(i => i).Select(i => a.Area.Input.Sources[i]).ToList();

        static string Dash(string s) => string.IsNullOrWhiteSpace(s) ? "–" : s;
        static string Watts(double? w) => w is double v ? v.ToString("0.0", Inv) + " W" : "–";
        static string Lumens(double? lm) => lm is double v ? v.ToString("0", Inv) + " lm" : "–";
        static string PerWatt(double? e) => e is double v ? v.ToString("0.0", Inv) + " lm/W" : "–";

        /// <summary>Installed power of the luminaires, W; null when a file gives none.</summary>
        static double? PowerOf(List<(LuminaireArticle Article, int Count)> types) =>
            types.Count == 0 || types.Any(x => x.Article.PowerW == null) ? (double?)null : types.Sum(x => x.Article.PowerW.Value * x.Count);

        static void AddLuminaireList(Blocks b, RoomReport report, List<ComputeSource> sources, Func<LuminaireArticle, double?> glare, string glareNote, bool ofRoom = false)
        {
            ReportText t = report.Text;
            var types = report.Count(sources);
            double? power = PowerOf(types);
            double? flux = types.Any(x => x.Article.FluxLm == null) ? (double?)null : types.Sum(x => x.Article.FluxLm.Value * x.Count);
            double? efficacy = power > 0 && flux != null ? flux / power : null;
            var totals = new KeyValueBlock();
            totals.Items.Add(new KeyValuePair<string, string>(t.TotalFlux, Lumens(flux)));
            totals.Items.Add(new KeyValuePair<string, string>(t.TotalPower, Watts(power)));
            totals.Items.Add(new KeyValuePair<string, string>(t.Luminaires, sources.Count.ToString(Inv)));
            totals.Items.Add(new KeyValuePair<string, string>(t.Efficacy, PerWatt(efficacy)));
            if (!ofRoom) b.Add(totals);      // a room has them in the last row of its table

            bool anyGlare = types.Any(x => glare(x.Article) != null), numbers = types.Any(x => x.Article.ArticleNumber.Length > 0);
            var table = new TableBlock
            {
                TextScale = 0.86f,
                Columns =
                {
                    new TableColumn(t.Pieces, 0.5f, CellAlign.Right), new TableColumn(t.Manufacturer, 1.9f), new TableColumn(t.ArticleNumber, 1.2f),
                    new TableColumn(t.ArticleName, 3.4f), new TableColumn("UGR", 0.7f, CellAlign.Right), new TableColumn("P", 0.8f, CellAlign.Right),
                    new TableColumn("Φ", 1.05f, CellAlign.Right), new TableColumn(t.Efficacy, 1.2f, CellAlign.Right)
                }
            };
            foreach (var (a, n) in types)
                table.AddRow(n.ToString(Inv), Dash(a.Manufacturer), Dash(a.ArticleNumber), a.FluxLm == null ? a.Name + " (" + t.NoPhotometry + ")" : a.Name,
                    glare(a) is double u ? En12464.Tabular(u) : "–", Watts(a.PowerW), Lumens(a.FluxLm), PerWatt(a.Efficacy));
            if (ofRoom && sources.Count > 1)
                table.Rows.Add(new TableRow(sources.Count.ToString(Inv), t.Total, "", "", "", Watts(power), Lumens(flux), PerWatt(efficacy)) { Bold = true });
            if (!numbers)       // no file gives one: the names get the space
            {
                table.Columns.RemoveAt(2);
                foreach (TableRow row in table.Rows) row.Cells = row.Cells.Where((c, i) => i != 2).ToArray();
            }
            b.Add(table);
            if (anyGlare && glareNote.Length > 0) b.Add(new ParagraphBlock { Style = ParagraphStyle.Caption, Text = glareNote });
            var noPower = types.Where(x => x.Article.FluxLm != null && x.Article.PowerW == null).Select(x => x.Article.Name).Distinct().ToList();
            if (noPower.Count > 0 && report.NoPowerNoted.Add(string.Join("\n", noPower))) b.Add(new ParagraphBlock { Style = ParagraphStyle.Note, Text = string.Format(Inv, t.MissingPower, string.Join(", ", noPower)) });
        }

        internal static List<KeyValuePair<string, string>> ArticleItems(LuminaireArticle a, ReportText t, bool full)
        {
            var items = new List<KeyValuePair<string, string>>();
            void KV(string k, string v) { if (!string.IsNullOrWhiteSpace(v) && v != "–") items.Add(new KeyValuePair<string, string>(k, v)); }
            KV(t.Manufacturer, a.Manufacturer);
            KV(t.ArticleNumber, a.ArticleNumber);
            KV(t.ArticleName, a.Name);
            KV(t.Equipment, a.Lamp);
            KV(t.Power, Watts(a.PowerW));
            KV(t.LuminaireFlux, Lumens(a.FluxLm));
            if (!full) return items;
            PhotometricData d = a.Photometry?.Result?.Data;
            KV(t.Efficacy, PerWatt(a.Efficacy));
            KV(t.ColorTemperature, a.ColorTemperature);
            KV(t.ColorRendering, a.ColorRendering);
            if (d != null)
            {
                if (!d.IsAbsolute && d.LightOutputRatioPercent > 0) KV(t.LightOutputRatio, d.LightOutputRatioPercent.Value.ToString("0.#", Inv) + " %");
                if (d.DownwardFluxFractionPercent != null) KV(t.DownwardShare, d.DownwardFluxFractionPercent.Value.ToString("0.#", Inv) + " %");
                string mm(double m) => (m * 1000).ToString("0", Inv);
                if (d.LuminousLengthM > 0)
                    KV(t.LuminousOpening, d.LuminousShape == LuminousShape.Circular ? "Ø " + mm(d.LuminousLengthM) + " mm" : mm(d.LuminousLengthM) + " × " + mm(d.LuminousWidthM) + " mm");
                KV(t.LightFile, d.FileName);
            }
            if (a.TypeName != a.Name) KV(t.ModelType, a.TypeName);
            return items;
        }

        static void AddDataSheets(Blocks b, RoomReport report, List<ComputeSource> sources, bool indoors)
        {
            ReportText t = report.Text;
            bool first = true;
            foreach (LuminaireArticle a in report.Count(sources).Select(x => x.Article).Where(a => a.FluxLm != null))
            {
                if (first) b.Heading(1, t.DataSheets, true);
                b.Heading(2, a.Name, !first);
                first = false;
                b.Add(new LuminaireBlock { ImagePath = a.ImagePath, Items = ArticleItems(a, t, true), Polar = a.Polar(), IsLarge = true });
                if (a.IsWallMounted || !indoors) continue;
                if (a.Glare == null) { b.Add(new ParagraphBlock { Style = ParagraphStyle.Note, Text = t.NoGlareTable }); continue; }
                b.Heading(4, t.GlareTableHeading, false);
                b.Add(GlareTableBlock(a.Glare, t));
                b.Add(new ParagraphBlock { Style = ParagraphStyle.Caption, Text = t.GlareTableNote });
            }
        }

        /// <summary>The UGR of a luminaire in a standard room; none where every area is outdoors, because UGR is for rooms.</summary>
        static Func<LuminaireArticle, double?> IndoorGlare(List<AreaAnalysis> areas) => areas.All(a => a.IsExterior) ? _ => null : (Func<LuminaireArticle, double?>)(a => a.StandardGlare());

        static TableBlock GlareTableBlock(GlareTable glare, ReportText t)
        {
            var table = new TableBlock { TextScale = 0.66f, Columns = { new TableColumn(t.RoomSize, 1.7f) } };
            string R((double Ceiling, double Walls, double Floor) r) => string.Format(Inv, "{0:0}/{1:0}/{2:0}", r.Ceiling * 100, r.Walls * 100, r.Floor * 100);
            foreach (bool cross in new[] { true, false })
                foreach (var r in GlareTable.Reflectances) table.Columns.Add(new TableColumn(R(r), 1f, CellAlign.Right));
            table.Rows.Add(new TableRow(new[] { "" }.Concat(new[] { t.Crosswise, "", "", "", "", t.Endwise, "", "", "", "" }).ToArray()) { Bold = true });
            int depth = 0;
            foreach (var (x, y) in GlareTable.Rooms)
            {
                if (y != depth) table.Rows.Add(new TableRow("Y = " + y.ToString(Inv) + " H") { IsGroup = true });
                depth = y;
                var cells = new List<string> { "X = " + x.ToString(Inv) + " H" };
                foreach (bool cross in new[] { true, false })
                    foreach (var r in GlareTable.Reflectances)
                        cells.Add(En12464.Glare(glare.Ugr(x, y, r.Ceiling, r.Walls, r.Floor, cross)));
                table.AddRow(cells.ToArray());
            }
            return table;
        }

        // ------------------------------------------------------------------ storeys and areas

        static void AddStorey(Blocks b, RoomReport report, string name, List<AreaAnalysis> areas, bool severalStoreys, CancellationToken token)
        {
            ReportOptions o = report.Options;
            ReportText t = report.Text;
            b.Heading(1, name.Length > 0 ? string.Format(t.Storey, name) : string.Format(t.AreaHeading, areas[0].Area.Label(t)), true, follows: true);
            bool fresh = true;

            // In a report of one storey this is the list of the whole project
            var sources = SourcesOf(areas);
            if (severalStoreys && o.IncludeLuminaireList && sources.Count > 0 && areas.GroupBy(a => a.Area.LayoutId).Sum(g => g.Max(a => a.Rooms.Count)) > 1)
            {
                b.Heading(2, t.LuminaireList, false);
                AddLuminaireList(b, report, sources, IndoorGlare(areas), t.ListGlareNote);
                fresh = false;
            }

            foreach (AreaAnalysis a in areas)
            {
                // The run's facts, warnings and escape routes; the plan over all rooms only when the rooms' own pages do not show it
                b.Heading(2, string.Format(t.AreaOverview, a.Area.Label(t)), !fresh, "", Join(" · ", name, a.Area.Label(t)), true, true);
                fresh = false;
                b.LevelShift = 1;
                AddAreaResults(b, a, o, t, a.Rooms.Count != 1 || a.Zones.Count > 0);
                if (o.IncludeInputs) AddInputs(b, a, HeatmapMath.ViewerGridSpacing(a.Area.Output.Results), t);
                if (o.IncludeWalls) AddWalls(b, a.Area, t);
                string problem = "";
                SurfaceScene scene = o.IncludeScenes ? SceneOf(a, t, token, out problem) : null;
                if (problem.Length > 0) b.Add(new ParagraphBlock { Style = ParagraphStyle.Note, Text = problem });
                b.LevelShift = 0;
                for (int i = 0; i < a.Rooms.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    AddRoomPages(b, report, name, a, i, scene);
                }
            }
        }

        // ------------------------------------------------------------------ one room

        static void AddRoomPages(Blocks b, RoomReport report, string storey, AreaAnalysis a, int index, SurfaceScene scene)
        {
            ReportOptions o = report.Options;
            ReportText t = report.Text;
            RoomStatistics r = a.Rooms[index];
            CalculationJobInput input = a.Area.Input;
            CalculationJobOutput output = a.Area.Output;
            RoomPolygon room = PolygonOf(output, r);
            string name = PlanFigureBuilder.RoomDisplayName(r.Name) + (a.Area.Lighting is CalculationMode lighting ? " – " + t.LightingName(lighting) : "");
            // A room of a drawn boundary is called after the boundary: name the area as well
            string where = Join(" · ", storey.Length > 0 ? storey : a.Area.AreaName, name);
            bool planes = o.IncludeFalseColours || o.IncludeValueCharts;
            if (!o.IncludeRoomSummary && !o.IncludeRoomLayoutPlan && !o.IncludeCalculationObjects && !planes && scene == null && !HasLightScenes(a, o)) return;

            List<int> own = SourcesIn(a, r);
            ResultQuantity main = output.Quantities[0];
            var ranges = output.Quantities.Where(QuantityRegistry.IsRegistered).ToDictionary(q => q, q => RoomRange(output, r, q));
            string plane = "WP" + (++report.Planes).ToString(Inv), glare = output.Has(ResultQuantity.Ugr) || output.Has(ResultQuantity.OutdoorGlare) ? "CG" + (++report.GlareObjects).ToString(Inv) : "";

            b.Heading(2, name, true, storey, where, follows: true);
            // The room's parts follow each other on its pages; the page header says which room it is
            void Section(string title) => b.Heading(3, title, false);

            PlanFigure Plan(ResultQuantity q, bool isolines)
            {
                PlanFigure f = PlanFigureBuilder.ForRoom(input, output, r, q, ranges[q], false, isolines, o.Language);
                Prepare(f, report, input, own, room);
                if (q == ResultQuantity.Illuminance)
                {
                    var tasks = a.TaskAreas.Where(x => x.Result.RoomIndex == r.RoomIndex).ToList();
                    f.Zones.AddRange(PlanFigureBuilder.TaskAreas(tasks.Select(x => x.Area), tasks));
                }
                return f;
            }
            // A plan without colours: its legend says nothing, unless it has to name synthetic data
            PlanFigure Lines(bool isolines)
            {
                PlanFigure f = Plan(main, isolines);
                f.ShowColours = false;
                if (!isolines) f.Picture = null;
                f.Legend.Clear();
                if (!a.IsSynthetic) f.LegendTitle = "";
                return f;
            }

            // The index of the calculation objects, on the layout plan or, without one, on a plan of its own
            void Tag(PlanFigure f)
            {
                Vec2 at = room != null ? WorkingPlane.Middle(room, own.Select(i => new Vec2(input.Sources[i].Position.X, input.Sources[i].Position.Y)).ToList()) : new Vec2((f.MinX + f.MaxX) / 2, (f.MinY + f.MaxY) / 2);
                f.Tags.Add(new FigureTag { Position = at, Text = glare.Length > 0 ? plane + " · " + glare : plane });
            }
            bool layout = o.IncludeRoomLayoutPlan && own.Count > 0;

            if (o.IncludeRoomSummary)
            {
                Section(t.RoomSummary);
                PlanFigure f = Lines(true);
                string caption = string.Format(Inv, t.SummaryPlanCaption, t.ModeName(main));
                if (f.Isolines.Count > 0) caption += string.Format(Inv, t.IsolinesCaption, string.Join(", ", f.Isolines.Select(l => l.Label)));
                b.Add(new FigureBlock { Figure = f, Caption = caption, MaxHeightFraction = 0.22f, Beside = RoomFacts(a, r, room, own, t) });
                b.Heading(4, t.ResultsHeading, false);
                AddRoomResults(b, report, a, index, own, plane, glare);
                if (own.Count > 0)
                {
                    b.Heading(4, t.LuminaireList, false);
                    List<ComputeSource> placed = own.Select(i => input.Sources[i]).ToList();
                    AddLuminaireList(b, report, placed, x => a.IsNormal ? TabularGlare.OfType(x, placed, input.Normal, room) : null, "", true);
                }
                else b.Add(new ParagraphBlock { Style = ParagraphStyle.Note, Text = t.NoLuminaires });
            }

            if (layout)
            {
                Section(t.LayoutPlan);
                PlanFigure f = Lines(false);
                f.Origin = OriginOf(room);
                f.LegendTitle = "";
                if (o.IncludeCalculationObjects) Tag(f);
                b.Add(new FigureBlock
                {
                    Figure = f, MaxHeightFraction = 0.36f,
                    Caption = (a.IsExterior ? t.OutdoorLayoutCaption : t.LayoutCaption) + (o.IncludeCalculationObjects ? " " + t.ObjectsMark : "")
                });
                AddLayout(b, report, input, own, room);
            }

            if (scene != null && room != null)
            {
                Section(t.Scenes);
                AddScene(b, scene, output, r.RoomIndex, t);
            }

            if (o.IncludeCalculationObjects)
            {
                Section(t.CalculationObjects);
                if (!layout)
                {
                    PlanFigure f = Lines(false);
                    f.LegendTitle = "";
                    Tag(f);
                    b.Add(new FigureBlock { Figure = f, Caption = t.ObjectsCaption, MaxHeightFraction = 0.25f });
                }
                AddObjects(b, a, index, room, plane, glare, t);
            }

            if (HasLightScenes(a, o) && room != null)
            {
                Section(t.LightScenes);
                AddLightScenes(b, a, r, lit =>
                {
                    PlanFigure f = PlanFigureBuilder.ForRoom(input, lit, r, ResultQuantity.Illuminance, RoomRange(lit, r, ResultQuantity.Illuminance), false, o.ShowIsolines, o.Language);
                    Prepare(f, report, input, own, room);
                    return f;
                }, t);
            }

            if (!planes) return;
            Section(PlaneName(a, t) + " (" + plane + ")");
            double height = input.Settings?.ReceiverHeightM ?? 0, eyes = input.Exterior?.EyeHeightM ?? input.Normal?.EyeHeightM ?? new NormalLighting().EyeHeightM;
            bool Coloured(ResultQuantity q) => o.IncludeFalseColours && ReportOptions.WithGlare(o.PlanModes).Contains(q);
            bool Numbered(ResultQuantity q) => o.IncludeValueCharts && (o.ValueChartModes ?? new List<ResultQuantity>()).Contains(q);
            List<ResultQuantity> shown = output.Quantities.Where(QuantityRegistry.IsRegistered).ToList();
            // Plans of a deep room stand side by side; three of a wide one go under each other on one page, unless it is so large
            // that its numbers need the space
            Vec2 size = room != null ? room.BoundsMax - room.BoundsMin : new Vec2(1, 1);
            float most = shown.Count(Coloured) + shown.Count(Numbered) > 2 && size.X > 0.8 * size.Y && size.Y <= 6 ? 0.25f : 0.39f;
            foreach (ResultQuantity q in shown)
            {
                if (Coloured(q))
                {
                    PlanFigure f = Plan(q, o.ShowIsolines);
                    string caption = q == ResultQuantity.Ugr ? string.Format(Inv, t.PlanCaptionGlare, t.ModeName(q), eyes)
                        : q == ResultQuantity.OutdoorGlare ? string.Format(Inv, t.PlanCaptionOutdoorGlare, t.ModeName(q), eyes) : string.Format(Inv, t.PlanCaption, t.ModeName(q), height);
                    if (f.Isolines.Count > 0) caption += string.Format(Inv, t.IsolinesCaption, string.Join(", ", f.Isolines.Select(l => l.Label)));
                    if (f.Zones.Count > 0) caption += " " + t.TaskAreasCaption;
                    b.Add(new FigureBlock { Figure = f, Caption = caption, MaxHeightFraction = most });
                }
                if (Numbered(q))
                {
                    PlanFigure f = PlanFigureBuilder.ForRoom(input, output, r, q, ranges[q], true, false, o.Language);
                    f.Luminaires.Clear();           // the numbers need the space
                    Tighten(f, room);
                    double spacing = HeatmapMath.ViewerGridSpacing(output.Results);
                    string title = string.Format(Inv, t.ValueChart, t.ModeName(q)) + ". ";
                    b.Add(new FigureBlock
                    {
                        Figure = f, MaxHeightFraction = most,
                        Caption = title + string.Format(Inv, t.ValueChartCaptionAll, ReportText.ModeShort(q), spacing),
                        CaptionWhenThinned = title + string.Format(Inv, t.ValueChartCaption, ReportText.ModeShort(q), spacing, "{0}")
                    });
                }
            }
        }

        /// <summary>The colour range of a room's own values.</summary>
        static (double Min, double Max) RoomRange(CalculationJobOutput output, RoomStatistics r, ResultQuantity q)
        {
            int k = output.IndexOf(q);
            return HeatmapMath.ComputeViewerRange(r.ResultIndices.Select(i => output.Results[i].ValueAt(k)).ToArray(), q);
        }

        /// <summary>Keeps the room's own luminaires, drawn to scale, and marks the edge of the calculation area.</summary>
        static void Prepare(PlanFigure f, RoomReport report, CalculationJobInput input, List<int> own, RoomPolygon room)
        {
            foreach (int i in own) f.Luminaires[i].Outline = LuminaireArticle.Outline(input.Sources[i], report.Article(input.Sources[i]).Photometry);
            f.Luminaires = own.Select(i => f.Luminaires[i]).ToList();
            foreach (FigureRoom x in f.Rooms) x.Label = "";      // the page says which room it is
            Tighten(f, room);
            double zone = input.Settings?.BoundaryOffsetM ?? 0;
            if (zone > 0 && !double.IsNaN(WorkingPlane.AreaM2(room, zone))) f.WorkingPlane = WorkingPlane.Rings(room, zone);
        }

        /// <summary>Less empty space round the room, so that it is drawn as large as the page allows.</summary>
        static void Tighten(PlanFigure f, RoomPolygon room)
        {
            if (room == null) return;
            Vec2 lo = room.BoundsMin, hi = room.BoundsMax;
            double edge = Math.Min(1.0, Math.Max(0.25, 0.07 * Math.Max(hi.X - lo.X, hi.Y - lo.Y)));
            f.MinX = Math.Max(f.MinX, lo.X - edge);
            f.MinY = Math.Max(f.MinY, lo.Y - edge);
            f.MaxX = Math.Min(f.MaxX, hi.X + edge);
            f.MaxY = Math.Min(f.MaxY, hi.Y + edge);
        }

        static Vec2? OriginOf(RoomPolygon room) => room == null ? (Vec2?)null : room.BoundsMin;

        static string PlaneName(AreaAnalysis a, ReportText t) => a.IsNormal ? t.WorkingPlaneName : a.IsExterior && !(a.Area.Input.Settings?.ReceiverHeightM > 0.005) ? t.GroundName : t.FloorPlane;

        static string Metres3(double m) => m.ToString("0.000", Inv) + " m";

        static KeyValueBlock RoomFacts(AreaAnalysis a, RoomStatistics r, RoomPolygon room, List<int> own, ReportText t)
        {
            CalculationJobInput input = a.Area.Input;
            var kv = new KeyValueBlock();
            void KV(string k, string v) => kv.Items.Add(new KeyValuePair<string, string>(k, v));
            KV(t.GroundArea, r.AreaM2.ToString("0.00", Inv) + " m²");
            if (!a.IsExterior) KV(t.ClearanceHeight, Metres3(r.CeilingHeightM));
            if (a.IsNormal)
            {
                NormalLighting n = input.Normal ?? new NormalLighting();
                KV(t.Reflectances, string.Format(Inv, "{0:0.#} / {1:0.#} / {2:0.#} %", n.CeilingReflectance * 100, n.WallReflectance * 100, n.FloorReflectance * 100));
            }
            else KV(t.LightingMode, a.IsExterior ? t.LightingExterior : t.LightingEmergency);
            if (own.Count > 0)
            {
                double floor = room?.FloorElevationM ?? 0;
                double lo = own.Min(i => input.Sources[i].Position.Z) - floor, hi = own.Max(i => input.Sources[i].Position.Z) - floor;
                KV(t.MountingHeight, hi - lo < 0.0005 ? Metres3(lo) : Metres3(lo) + " – " + Metres3(hi));
            }
            KV(t.MaintenanceFactor, FactorText(a.Area.Output.MaintenanceFactor, t));
            if (input.Settings != null)
            {
                KV(a.IsNormal ? t.WorkingPlaneHeight : t.ReceiverHeight, Metres3(input.Settings.ReceiverHeightM));
                KV(t.WallZone, Metres3(input.Settings.BoundaryOffsetM));
            }
            return kv;
        }

        static void AddRoomResults(Blocks b, RoomReport report, AreaAnalysis a, int index, List<int> own, string plane, string glareIndex)
        {
            ReportText t = report.Text;
            RoomStatistics r = a.Rooms[index];
            RoomAssessment ra = a.Assessments[index];
            CalculationJobInput input = a.Area.Input;
            CalculationJobOutput output = a.Area.Output;
            RoomPolygon room = PolygonOf(output, r);
            NormalLighting need = a.IsNormal ? a.Required : new NormalLighting();
            ResultQuantity main = output.Quantities[0];
            string unit = QuantityRegistry.IsRegistered(main) ? " " + QuantityRegistry.Get(main).Unit : "";

            var table = new TableBlock
            {
                TextScale = 0.86f,
                Columns =
                {
                    new TableColumn("", 2.8f), new TableColumn(t.Symbol, 1.2f), new TableColumn(t.CalculatedValue, 2.6f, CellAlign.Right),
                    new TableColumn(t.Required, 1.3f, CellAlign.Right), new TableColumn(t.Check, 1.0f), new TableColumn(t.Index, 0.8f)
                }
            };
            void Row(string what, string symbol, string value, string required = "–", bool? passed = null, string mark = "")
            {
                TableRow row = table.AddRow(what, symbol, value, required, passed == null ? "" : passed.Value ? t.Pass : t.Fail, mark);
                CellStatus s = passed == null ? CellStatus.None : passed.Value ? CellStatus.Pass : CellStatus.Fail;
                row.Status = new[] { CellStatus.None, CellStatus.None, CellStatus.None, CellStatus.None, s, CellStatus.None };
            }
            bool? Judged(string name) => ra.Results.FirstOrDefault(x => x.Name == name)?.Passed;
            string Limit(string sign, double? v, string u = "") => v is double x ? sign + " " + En12464.Number(x) + u : "–";

            var types = report.Count(own.Select(i => input.Sources[i]));
            double? power = PowerOf(types);
            ModeStatistics e = r[main];
            string surface = PlaneName(a, t);
            if (e != null && e.Count > 0)
            {
                if (a.IsNormal || a.IsExterior)
                {
                    double? em = a.HasTaskAreas(r) ? null : a.RequiredLx, u0 = a.HasTaskAreas(r) ? null : a.RequiredUniformity;
                    Row(surface, "Ē", En12464.Lux(e.Mean, em) + " lx", Limit("≥", em, " lx"), Judged(t.CritEm), plane);
                    Row("", "Uo (g1)", En12464.Uniformity(e.UniformityMinToMean()), Limit("≥", u0), Judged(t.CritU0), plane);
                }
                else
                {
                    Row(surface, "Emin", ReportText.Format(main, e.Min) + unit, mark: plane);
                    Row("", "Emax", ReportText.Format(main, e.Max) + unit, mark: plane);
                    Row("", "Ē", ReportText.Format(main, e.Mean) + unit, mark: plane);
                    Row("", "Uo (g1)", En12464.Uniformity(e.UniformityMinToMean()), mark: plane);
                }
                double planeArea = WorkingPlane.AreaM2(room, input.Settings?.BoundaryOffsetM ?? 0);
                if (a.IsNormal && power != null && planeArea > 0)
                {
                    Row("", t.PowerDensity, (power.Value / planeArea).ToString("0.00", Inv) + " W/m²" +
                        (e.Mean > 0 ? " = " + (power.Value / planeArea / e.Mean * 100).ToString("0.00", Inv) + " W/m²/100 lx" : ""));
                }
            }

            var notes = new List<string>();
            string Note(string text, params object[] args)
            {
                notes.Add(string.Format(Inv, text, new object[] { notes.Count + 1 }.Concat(args).ToArray()));
                return " (" + notes.Count.ToString(Inv) + ")";
            }
            if (r.TabularUgr is double u)
                Row(t.GlareTabular + Note(t.GlareTabularNote, room.BoundsMax.X - room.BoundsMin.X, room.BoundsMax.Y - room.BoundsMin.Y), "UGR",
                    En12464.Tabular(u), Limit("≤", need.HighestUgr), Judged(t.CritUgr));
            else if (a.IsNormal && need.HighestUgr != null) Row(t.GlareTabular, "UGR", "–", Limit("≤", need.HighestUgr));
            ModeStatistics g = r[ResultQuantity.Ugr];
            if (g != null && g.Count > 0)
                Row(t.GlareAtPoints + Note(t.GlarePointsNote), "UGR max", En12464.Glare(g.Max), mark: glareIndex);
            if (a.IsExterior)
            {
                ExteriorLighting x = a.RequiredOutdoors;
                ModeStatistics rg = r[ResultQuantity.OutdoorGlare];
                Row(t.CritRg, "RG max", rg == null || rg.Count == 0 ? "–" : En12464Part2.Glare(rg.Max, x.HighestGlare), Limit("≤", x.HighestGlare), Judged(t.CritRg), glareIndex);
                if (output.UpwardShare is double up)
                    Row(t.CritRul, "RUL", En12464Part2.Upward(up), Limit("≤", x.Zone is EnvironmentalZone zone ? En12464Part2.HighestUpward(zone) : (double?)null, " %"), Judged(t.CritRul));
            }
            void Level(string name, string symbol, LightLevel level, double? limit)
            {
                if (level == null) return;
                Row(name, symbol, En12464.Lux(level.AverageLx, limit) + " lx", Limit("≥", limit, " lx"), limit == null || Judged(name) == null ? (bool?)null : level.AverageLx >= limit - 1e-9);
                Row("", "Uo", En12464.Uniformity(level.Uniformity), limit == null ? "–" : "≥ " + En12464.Number(En12464.SurfaceUniformity),
                    limit == null || Judged(name) == null ? (bool?)null : level.Uniformity >= En12464.SurfaceUniformity - 1e-9);
            }
            Level(t.CritCylindrical, "Ēz", r.Light?.Cylindrical, need.RequiredCylindricalLx);
            Level(t.CritWalls, "Ē", r.Light?.Walls, need.RequiredWallLx);
            Level(t.CritCeiling, "Ē", r.Light?.Ceiling, need.RequiredCeilingLx);
            var shown = new HashSet<string> { t.CritEm, t.CritU0, t.CritUgr, t.CritRg, t.CritRul, t.CritCylindrical, t.CritWalls, t.CritCeiling };
            foreach (TaskAreaAssessment x in a.TaskAreas) shown.UnionWith(x.Results.Select(c => c.Name));      // in a table of their own
            foreach (CriterionResult c in ra.Results.Where(c => !shown.Contains(c.Name)))
                Row(c.Name, "", c.Value, c.Target, c.Passed);
            RoomEnergy energy = report.Options.IncludeEnergy ? a.Energy?.Of(r.RoomIndex) : null;
            if (energy != null)
            {
                Row(t.LightingEnergy + Note(t.EnergyRoomNote, a.Energy.OccupancyFactor, a.Energy.DaylightFactor, a.Energy.ConstantLightFactor), "W", KWh(energy.TotalKWh) + " " + t.PerYear);
                Row("", "LENI", Leni(energy.Leni) + " " + t.LeniUnit);
            }
            if (power != null && r.AreaM2 > 0)
            {
                if (report.Options.AnnualOperatingHours is double hours && a.IsNormal && energy == null)
                    Row(t.Energy + Note(t.EnergyNote, hours), "", (power.Value * hours / 1000).ToString("0", Inv) + " " + t.PerYear);
                Row(a.IsExterior ? t.OutdoorPart : t.Space, t.PowerDensity, (power.Value / r.AreaM2).ToString("0.00", Inv) + " W/m²" +
                    ((a.IsNormal || a.IsExterior) && e?.Mean > 0 ? " = " + (power.Value / r.AreaM2 / e.Mean * 100).ToString("0.00", Inv) + " W/m²/100 lx" : ""));
            }
            b.Add(table);
            foreach (string n in notes) b.Add(new ParagraphBlock { Style = ParagraphStyle.Caption, Text = n });
            if (a.IsNormal && !string.IsNullOrWhiteSpace(need.UtilisationProfile))
                b.Add(new ParagraphBlock { Style = ParagraphStyle.Note, Text = t.UtilisationProfile + ": " + RoomProfiles.Describe(need, t.Language == ReportLanguage.Estonian) });
            if (a.IsExterior) AddOutdoorNotes(b, a, t);
            if (ra.Reason != RoomNotAssessedReason.None)
                b.Add(new ParagraphBlock { Style = ParagraphStyle.Note, Text = a.IsExterior ? t.OutdoorNotAssessedText(ra.Reason) : t.RoomNotAssessedText(ra.Reason) });
            if (!a.HasTaskAreas(r)) return;
            b.Heading(4, t.TaskAreasHeading, false);
            b.Add(TaskAreaTable(a, a.TaskAreas.Where(x => x.Result.RoomIndex == r.RoomIndex), t, false));
            b.Add(new ParagraphBlock { Style = ParagraphStyle.Caption, Text = a.IsExterior ? t.OutdoorTaskAreasNote : t.TaskAreasNote });
        }

        // ------------------------------------------------------------------ layout plan

        static void AddLayout(Blocks b, RoomReport report, CalculationJobInput input, List<int> own, RoomPolygon room)
        {
            ReportText t = report.Text;
            Vec2 origin = OriginOf(room) ?? Vec2.Zero;
            double floor = room?.FloorElevationM ?? 0;
            foreach (IGrouping<string, int> type in own.GroupBy(i => LuminaireArticle.KeyOf(input.Sources[i])))
            {
                LuminaireArticle a = report.Article(input.Sources[type.First()]);
                List<int> members = type.ToList();
                List<KeyValuePair<string, string>> items = ArticleItems(a, t, false);
                LuminaireArrangement grid = LuminaireArrangement.Of(members.Select(i => new Vec2(input.Sources[i].Position.X, input.Sources[i].Position.Y)).ToList());
                if (grid != null)
                {
                    string Direction(int n, double? s) => s is double v ? string.Format(Inv, t.DirectionText, n, v) : t.DirectionOne;
                    items.Add(new KeyValuePair<string, string>(t.Arrangement, t.ArrangementGrid));
                    items.Add(new KeyValuePair<string, string>(t.DirectionX, Direction(grid.CountX, grid.SpacingX)));
                    items.Add(new KeyValuePair<string, string>(t.DirectionY, Direction(grid.CountY, grid.SpacingY)));
                }
                b.Add(new LuminaireBlock { Title = members.Count.ToString(Inv) + " × " + Join(" ", a.Manufacturer, a.Name), ImagePath = a.ImagePath, Items = items, Polar = a.Polar() });
                var table = new TableBlock
                {
                    TextScale = 0.86f,
                    Columns =
                    {
                        new TableColumn(t.LuminaireNumber, 1f), new TableColumn("X", 1f, CellAlign.Right), new TableColumn("Y", 1f, CellAlign.Right),
                        new TableColumn(t.MountingHeight, 1.3f, CellAlign.Right), new TableColumn(t.Angle, 0.9f, CellAlign.Right)
                    }
                };
                double? tilt = input.Sources[type.First()].Mapping?.TiltDeg;
                if (tilt != null) table.Columns.Add(new TableColumn(t.Tilt, 0.8f, CellAlign.Right));
                foreach (int i in members)
                {
                    ComputeSource s = input.Sources[i];
                    double? angle = a.IsWallMounted && tilt == null ? LuminaireAim.HorizontalAngleDeg(s.FacingDirection) : s.RotationDeg;
                    var cells = new List<string>
                    {
                        PlanFigureBuilder.LuminaireLabel(i), Metres3(s.Position.X - origin.X), Metres3(s.Position.Y - origin.Y), Metres3(s.Position.Z - floor),
                        angle is double d ? ((d % 360 + 360) % 360).ToString("0", Inv) + "°" : "–"
                    };
                    if (tilt is double up) cells.Add(up.ToString("0.#", Inv) + "°");
                    table.AddRow(cells.ToArray());
                }
                b.Add(table);
            }
            b.Add(new ParagraphBlock { Style = ParagraphStyle.Caption, Text = input.Mode == CalculationMode.Exterior ? t.OutdoorLayoutNote : t.LayoutNote });
        }

        // ------------------------------------------------------------------ calculation objects

        static void AddObjects(Blocks b, AreaAnalysis a, int index, RoomPolygon room, string plane, string glare, ReportText t)
        {
            RoomStatistics r = a.Rooms[index];
            RoomAssessment ra = a.Assessments[index];
            CalculationJobInput input = a.Area.Input;
            CalculationJobOutput output = a.Area.Output;
            ResultQuantity main = output.Quantities[0];
            ModeStatistics e = r[main];
            if (e != null && e.Count > 0)
            {
                string unit = QuantityRegistry.IsRegistered(main) ? " " + QuantityRegistry.Get(main).Unit : "";
                string With(string value, double? limit, string u) => limit is double x ? value + " (≥ " + En12464.Number(x) + u + ")" : value;
                CellStatus Of(string name) => ra.Results.FirstOrDefault(x => x.Name == name) is CriterionResult c ? (c.Passed ? CellStatus.Pass : CellStatus.Fail) : CellStatus.None;
                var table = new TableBlock
                {
                    TextScale = 0.86f,
                    Columns =
                    {
                        new TableColumn(t.Properties, 1.7f), new TableColumn("Ē", 1.7f, CellAlign.Right), new TableColumn("Emin", 1f, CellAlign.Right), new TableColumn("Emax", 1f, CellAlign.Right),
                        new TableColumn("Uo (g1)", 1.3f, CellAlign.Right), new TableColumn("g2", 0.8f, CellAlign.Right), new TableColumn(t.Index, 0.7f)
                    }
                };
                // In a room with task areas these are judged there
                double? least = a.HasTaskAreas(r) ? null : a.RequiredLx, even = a.HasTaskAreas(r) ? null : a.RequiredUniformity;
                TableRow row = table.AddRow(PlaneName(a, t),
                    With((a.IsNormal || a.IsExterior ? En12464.Lux(e.Mean, least) : ReportText.Format(main, e.Mean)) + unit, least, " lx"),
                    ReportText.Format(main, e.Min) + unit, ReportText.Format(main, e.Max) + unit,
                    With(En12464.Uniformity(e.UniformityMinToMean()), even, ""), En12464.Uniformity(e.Max > 0 ? e.Min / e.Max : double.NaN), plane);
                row.Status = new[] { CellStatus.None, Of(t.CritEm), CellStatus.None, CellStatus.None, Of(t.CritU0), CellStatus.None, CellStatus.None };
                b.Add(table);
                b.Add(new ParagraphBlock { Style = ParagraphStyle.Caption, Text = string.Format(Inv, t.ObjectNote, input.Settings?.ReceiverHeightM ?? 0, input.Settings?.BoundaryOffsetM ?? 0,
                    HeatmapMath.ViewerGridSpacing(output.Results), r.ReceiverCount) });
            }

            ResultQuantity glaring = a.IsExterior ? ResultQuantity.OutdoorGlare : ResultQuantity.Ugr;
            ModeStatistics g = r[glaring];
            if (g == null || g.Count == 0) return;
            var ugr = new TableBlock
            {
                TextScale = 0.86f,
                Columns =
                {
                    new TableColumn(t.Properties, 1.7f), new TableColumn(a.IsExterior ? t.HighestRg : t.HighestGlare, 1.4f, CellAlign.Right), new TableColumn(t.Index, 0.7f)
                }
            };
            ugr.AddRow(a.IsExterior ? t.RgPlane : t.GlarePlane, a.IsExterior ? En12464Part2.Glare(g.Max, a.RequiredOutdoors.HighestGlare) : En12464.Glare(g.Max), glare);
            b.Add(ugr);
            int k = output.IndexOf(glaring);
            ReceiverResult worst = r.ResultIndices.Select(i => output.Results[i]).Where(x => !double.IsNaN(x.ValueAt(k))).OrderByDescending(x => x.ValueAt(k)).First();
            Vec2 origin = OriginOf(room) ?? Vec2.Zero;
            b.Add(new ParagraphBlock { Style = ParagraphStyle.Caption, Text = string.Format(Inv, a.IsExterior ? t.RgObjectNote : t.GlareObjectNote, input.Exterior?.EyeHeightM ?? input.Normal?.EyeHeightM ?? new NormalLighting().EyeHeightM,
                worst.Position.X - origin.X, worst.Position.Y - origin.Y) });
        }
    }
}
