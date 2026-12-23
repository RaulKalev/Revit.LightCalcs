using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Report;
using LightCalcs.Report.Pdf;
using LightCalcs.Visualization;

namespace LightCalcs.Harness
{
    /// <summary>Checks of the report inputs: room bookkeeping on the results and the per-room statistics.</summary>
    public static class ReportChecks
    {
        /// <summary>Every result carries its receiver's room, and the room statistics account for every receiver once.</summary>
        public static void RoomIndices(CalculationJobInput input, CalculationJobOutput output, CheckContext ctx)
        {
            if (output.Results.Count == 0) return;
            var byIndex = input.Receivers.ToDictionary(r => r.Index, r => r.RoomIndex);
            int wrong = output.Results.Count(r => !byIndex.TryGetValue(r.ReceiverIndex, out int ri) || ri != r.RoomIndex);
            ctx.Assert("report: each result carries its receiver's room", wrong == 0, $"{wrong} result(s) with another room index");

            List<RoomStatistics> rooms = RoomStatisticsCalculator.Compute(input, output);
            int counted = rooms.Sum(r => r.ReceiverCount);
            int distinct = rooms.SelectMany(r => r.ResultIndices).Distinct().Count();
            ctx.Assert("report: room statistics cover every receiver once",
                counted == output.Results.Count && distinct == counted,
                $"{counted} counted, {distinct} distinct, {output.Results.Count} results");
        }
    
        /// <summary>The scenario as a report area, with the wall and type groups the plugin would keep.</summary>
        public static ReportAreaData Area(ScenarioRun run) => new ReportAreaData
        {
            AreaId = run.Spec.Name,
            AreaName = run.Spec.Name,
            LevelName = "Level 1",
            Notes = run.Spec.Description,
            Input = run.Input,
            Output = run.Output,
            WallGroups = run.Spec.WallGroups(),
            LuminaireGroups = run.Spec.LuminaireGroups()
        };

        /// <summary>--report-quantities: quantity keys (E, TEST); null = the quantity the run has.</summary>
        public static List<string> TableQuantities;

        /// <summary>The run's quantity: <see cref="ResultQuantity.SyntheticTest"/> except in the real-engine scenarios.</summary>
        static ResultQuantity Quantity(IEnumerable<ReportAreaData> areas) => areas.First().Output.Quantities[0];

        // Tables, plans and value charts show the run's quantity, and the criteria are checked on it (with made-up
        // targets, so pass, fail and the max:min ratio all appear)
        static ReportOptions Options(ReportLanguage lang, ResultQuantity quantity)
        {
            var o = new ReportOptions
            {
                Language = lang,
                Layout = ReportLayout.ByArea,
                TableModes = new List<ResultQuantity> { quantity },
                PlanModes = new List<ResultQuantity> { quantity },
                ValueChartModes = new List<ResultQuantity> { quantity }
            };
            if (TableQuantities != null)
                o.TableModes = TableQuantities.Where(q => QuantityRegistry.TryGetByKey(q, out ResultQuantity _))
                    .Select(q => { QuantityRegistry.TryGetByKey(q, out ResultQuantity m); return m; }).ToList();
            return o;
        }

        static ReportCriteria Criteria(ResultQuantity quantity, bool normal)
        {
            if (normal) return new ReportCriteria();     // these areas have required values of their own
            bool made = QuantityRegistry.Get(quantity).IsSyntheticTestData;
            return new ReportCriteria
            {
                Quantity = quantity,
                CheckMinimum = true, MinimumValue = made ? 15 : 0.5,
                CheckAverage = true, AverageMin = made ? 30 : 3,
                CheckMaxToMin = true, MaxToMinLimit = 5
            };
        }

        public static ReportRequest Request(IEnumerable<ReportAreaData> areas, ReportLanguage lang) => new ReportRequest
        {
            Project = new ProjectInfo
            {
                ProjectName = "LightCalcs harness", ProjectNumber = "H-001", Client = "Test client", Company = "RK Tools",
                Author = "Harness", CheckedBy = "Reviewer", Revision = "A", Description = "Headless report built from the harness scenarios."
            },
            Options = Options(lang, Quantity(areas)),
            Criteria = Criteria(Quantity(areas), areas.All(a => En12464.Applies(a.Output) || En12464Part2.Applies(a.Output))),
            Areas = areas.ToList(),
            ModelName = "harness.rvt",
            PluginVersion = "harness",
            Date = new DateTime(2026, 1, 15, 10, 0, 0)
        };

        /// <summary>
        /// Builds and paints the scenario's report: report.pdf and one PNG per page in <paramref name="dir"/>, with
        /// checks of the content (rooms, figures, value charts, criteria, the synthetic-data notice) and of the PDF.
        /// </summary>
        public static void WriteReport(ScenarioRun run, string dir, ReportLanguage lang, CheckContext ctx, List<string> images, string outDir)
        {
            ReportRequest req = Request(new[] { Area(run) }, lang);
            ReportBuildResult built = ReportBuilder.Build(req);
            ReportDocument doc = built.Document;
            AreaAnalysis area = built.Areas.Single();

            // Plan figures use the viewer's colours
            foreach (FigureBlock f in doc.Blocks.OfType<FigureBlock>().Where(f => f.Figure.Values.Count == 0))
            {
                double[] viewer = PlanPicture.Of(run.Output, f.Figure.Mode, null).Colours.From, figure = f.Figure.Picture.Colours.From;
                ctx.Assert($"report: {f.Figure.Mode} plan uses the viewer's colours", viewer.SequenceEqual(figure), $"figure from {figure[0]:0.###} to {figure.Last():0.###}, viewer from {viewer[0]:0.###} to {viewer.Last():0.###}");
            }

            // Value charts: one number per receiver of the room, one min and (unless flat) one max
            var charts = doc.Blocks.OfType<FigureBlock>().Where(f => f.Figure.Values.Count > 0).ToList();
            int expectedCharts = area.Rooms.Count * req.Options.ValueChartModes.Distinct().Count();
            ctx.Assert("report: a value chart per room and quantity", charts.Count == expectedCharts, $"{charts.Count} charts, expected {expectedCharts}");
            int bad = 0;
            for (int i = 0; i < charts.Count && i < expectedCharts; i++)
            {
                RoomStatistics room = area.Rooms[i / req.Options.ValueChartModes.Distinct().Count()];
                PlanFigure fig = charts[i].Figure;
                // Points without a value are listed ("–") but are neither min nor max; a flat room has no separate max
                int k = run.Output.IndexOf(fig.Mode);
                var finite = room.ResultIndices.Select(ri => run.Output.Results[ri].ValueAt(k))
                    .Where(v => !double.IsNaN(v) && !double.IsInfinity(v)).ToList();
                int expectMin = finite.Count > 0 ? 1 : 0, expectMax = finite.Distinct().Count() > 1 ? 1 : 0;
                if (fig.Values.Count != room.ReceiverCount || fig.Values.Count(v => v.IsMin) != expectMin ||
                    fig.Values.Count(v => v.IsMax) != expectMax) bad++;
            }
            ctx.Assert("report: value charts list every point of their room, with one min and one max (none in a flat room)", bad == 0, $"{bad} chart(s) wrong");

            // Criteria: the generic mechanism judged every room with elements on the criteria's quantity
            if (area.IsExterior)
            {
                ctx.Assert("report: the outdoor area is judged on its required values", area.Assessments.All(a => a.Outcome != RoomOutcome.NotAssessed), "");
                ctx.Assert("report: a plan of the illuminance and one of RG", doc.Blocks.OfType<FigureBlock>().Where(f => f.Figure.Values.Count == 0)
                    .Select(f => f.Figure.Mode).SequenceEqual(new[] { ResultQuantity.Illuminance, ResultQuantity.OutdoorGlare }), "");
                ctx.Assert("report: what is not checked is said", doc.Blocks.OfType<ParagraphBlock>().Any(p => p.Text == new ReportText(lang).OutdoorNotChecked), "");
            }
            else if (area.IsNormal)
            {
                ctx.Assert("report: every room is judged on its required values", area.Assessments.All(a => a.Outcome != RoomOutcome.NotAssessed), "");
                int scenes = area.Required.LightGroups.Count > 0 ? area.Required.LightScenes.Count : 0;
                ctx.Assert("report: a plan of the illuminance and one of UGR, and one of each light scene", doc.Blocks.OfType<FigureBlock>().Where(f => f.Figure.Values.Count == 0)
                    .Select(f => f.Figure.Mode).SequenceEqual(new[] { ResultQuantity.Illuminance, ResultQuantity.Ugr }.Concat(Enumerable.Repeat(ResultQuantity.Illuminance, scenes))), "");
            }
            else
            {
            int judged = area.Assessments.Count(a => a.Outcome != RoomOutcome.NotAssessed);
            int withElements = area.Rooms.Count(r => r.LuminaireCount > 0 && r.ReceiverCount > 0);
            ctx.Assert("report: criteria judge every room with elements, three criteria each", judged == withElements &&
                area.Assessments.Where(a => a.Outcome != RoomOutcome.NotAssessed).All(a => a.Results.Count == 3),
                $"{judged} judged, {withElements} with elements");
            ctx.Assert("report: rooms without elements are not assessed",
                area.Assessments.Where(a => a.Room.LuminaireCount == 0).All(a => a.Outcome == RoomOutcome.NotAssessed), "");
            }

            // Synthetic data: labelled on the cover, in every page header and on every plan legend; real results never are,
            // and their report describes the calculation
            string notice = new ReportText(lang).SyntheticNotice;
            bool made = QuantityRegistry.Get(run.Output.Quantities[0]).IsSyntheticTestData;
            string method = area.IsExterior ? new ReportText(lang).OutdoorMethodParagraphs[0] : area.IsNormal ? new ReportText(lang).RoomMethodParagraphs[0] : new ReportText(lang).DirectMethodParagraphs[0];
            bool describes = doc.Blocks.OfType<ParagraphBlock>().Any(p => p.Text == method);
            ctx.Assert("report: the calculation method is described when the plugin's engine ran, and only then", describes == !made, "");
            if (!made)
                ctx.Assert("report: a real result carries no synthetic-data label", string.IsNullOrEmpty(doc.HeaderNotice) &&
                    !doc.Title.Contains(notice) && doc.Blocks.OfType<FigureBlock>().All(f => f.Figure.LegendTitle != notice), doc.HeaderNotice ?? "");
            else
            {
            ctx.Assert("report: synthetic data labelled in the title, the page header and the cover",
                doc.Title.Contains(notice) && doc.HeaderNotice == notice &&
                doc.Blocks.OfType<CoverBlock>().All(c => c.Title == notice), doc.HeaderNotice);
            ctx.Assert("report: every plan figure's legend says synthetic test data, in the report's language",
                doc.Blocks.OfType<FigureBlock>().All(f => f.Figure.LegendTitle == notice),
                string.Join(", ", doc.Blocks.OfType<FigureBlock>().Select(f => f.Figure.LegendTitle).Distinct()));
            }

            // Paint: every heading gets a page; the PDF is a PDF; pages as PNG to look at
            string pdf = Path.Combine(dir, "report.pdf");
            int pages = PdfReportWriter.Write(doc, pdf);
            using (var painter = new SkiaReportPainter(doc))
            {
                var headings = doc.Blocks.OfType<HeadingBlock>().ToList();
                ctx.Assert("report: every heading is placed on a page", headings.All(h => painter.AnchorPages.ContainsKey(h.Anchor)),
                    $"{headings.Count(h => !painter.AnchorPages.ContainsKey(h.Anchor))} missing");
                var order = headings.Select(h => painter.AnchorPages[h.Anchor]).ToList();
                ctx.Assert("report: headings appear in order", order.Zip(order.Skip(1), (a, b) => a <= b).All(x => x), string.Join(",", order));
                for (int i = 0; i < painter.PageCount; i++)
                {
                    string png = Path.Combine(dir, $"report_p{i + 1:00}.png");
                    PdfReportWriter.SavePagePng(painter, i, 110, png);
                    images.Add(Path.GetRelativePath(outDir, png));
                }
            }
            byte[] head = File.ReadAllBytes(pdf).Take(5).ToArray();
            ctx.Assert("report: PDF written", pages >= 3 && System.Text.Encoding.ASCII.GetString(head) == "%PDF-", $"{pages} pages");

            double? coarse = CoarsestPicture(pdf);
            ctx.Assert("report: pictures in the PDF keep their quality", coarse == null || coarse <= 16, $"mean JPEG quantisation step {coarse:0.0}");

            string text = PdfText(pdf);
            if (text != null)
            {
                var missing = area.Rooms.Select(r => PlanFigureBuilder.RoomDisplayName(r.Name)).Where(n => !text.Contains(n)).ToList();
                ctx.Assert("report: PDF text holds every room name (text is selectable)", missing.Count == 0, string.Join(", ", missing));
                // pdftotext may turn the en dash into a hyphen and break long lines: compare normalised text
                string Norm(string x) => System.Text.RegularExpressions.Regex.Replace(x.Replace('–', '-'), @"\s+", " ");
                int pagesWithNotice = text.Split('\f').Count(pg => Norm(pg).Contains(Norm(notice)));
                if (made) ctx.Assert("report: PDF text says SYNTHETIC TEST DATA – NOT A LIGHTING RESULT on every page",
                    Norm(text).Contains(Norm(notice)) && pagesWithNotice >= pages, $"{pagesWithNotice} of {pages} pages");
            }
        }

        /// <summary>
        /// The same areas as a room-by-room report (rooms.pdf and one PNG per page), with made-up project data and pictures, and
        /// checks that every room has its pages and that the numbers on them agree with the results.
        /// </summary>
        public static void WriteRoomReport(ScenarioRun run, string dir, ReportLanguage lang, CheckContext ctx, List<string> images, string outDir)
        {
            ReportRequest req = Request(new[] { Area(run) }, lang);
            req.Options.Layout = ReportLayout.RoomByRoom;
            req.Options.AnnualOperatingHours = 2500;
            req.Project.Address = "Test street 1";
            req.Project.Phone = "000 0000";
            req.Project.Email = "test@example.com";
            string picture = Path.Combine(outDir, "test-picture.png"), logo = Path.Combine(outDir, "test-logo.png");
            TestPicture(picture, 1600, 900, "TEST PICTURE");
            TestPicture(logo, 400, 120, "TEST LOGO");
            req.Project.LogoPath = logo;
            req.Project.CoverImagePath = picture;
            req.Project.Images = new List<ReportImage> { new ReportImage { Path = picture, Caption = "Made-up picture of the harness" }, new ReportImage { Path = "missing.png", Caption = "x" } };
            req.Areas[0].Input.Normal = req.Areas[0].Input.Normal?.Clone();
            if (req.Areas[0].Input.Normal != null) req.Areas[0].Input.Normal.UtilisationProfile = "Test room";

            ReportBuildResult built = ReportBuilder.Build(req);
            ReportDocument doc = built.Document;
            AreaAnalysis area = built.Areas.Single();
            var t = new ReportText(lang);
            var headings = doc.Blocks.OfType<HeadingBlock>().ToList();
            int Named(string text) => headings.Count(h => h.Level == 3 && h.Text == text);
            int withLuminaires = area.Rooms.Count(r => r.LuminaireCount > 0);
            ctx.Assert("rooms: every room has a summary, its calculation objects and, with luminaires, a layout plan",
                Named(t.RoomSummary) == area.Rooms.Count && Named(t.CalculationObjects) == area.Rooms.Count && Named(t.LayoutPlan) == withLuminaires,
                $"{area.Rooms.Count} rooms, {Named(t.RoomSummary)} summaries, {Named(t.CalculationObjects)} objects, {Named(t.LayoutPlan)} plans");
            ctx.Assert("rooms: every value figure of synthetic data says so", !area.IsSynthetic || doc.Blocks.OfType<FigureBlock>()
                .Where(f => f.Figure.Picture != null).All(f => f.Figure.LegendTitle == t.SyntheticNotice), "");

            string pdf = Path.Combine(dir, "rooms.pdf");
            int pages = PdfReportWriter.Write(doc, pdf);
            using (var painter = new SkiaReportPainter(doc))
            {
                var order = headings.Select(h => painter.AnchorPages.TryGetValue(h.Anchor, out int p) ? p : -1).ToList();
                ctx.Assert("rooms: every heading is placed on a page, in order", order.All(p => p >= 0) && order.Zip(order.Skip(1), (a, b) => a <= b).All(x => x), string.Join(",", order));
                for (int i = 0; i < painter.PageCount; i++)
                {
                    string png = Path.Combine(dir, $"rooms_p{i + 1:00}.png");
                    PdfReportWriter.SavePagePng(painter, i, 110, png);
                    images.Add(Path.GetRelativePath(outDir, png));
                }
                var thin = Enumerable.Range(0, painter.PageCount - 1).Where(i => painter.FilledShare(i) < 0.15f).Select(i => i + 1).ToList();
                ctx.Assert("rooms: no page is nearly empty", thin.Count == 0, "page " + string.Join(", ", thin));
            }
            // A section too long for the rest of a page: it starts on a page with little on it, not on a fuller one
            bool FollowsAfter(int lines)
            {
                var d = new ReportDocument();
                d.Blocks.Add(new HeadingBlock { Level = 2, Text = "Before", Anchor = "a", PageBreakBefore = true });
                for (int i = 0; i < lines; i++) d.Blocks.Add(new ParagraphBlock { Text = "Line" });
                d.Blocks.Add(new HeadingBlock { Level = 2, Text = "Room", Anchor = "b", PageBreakBefore = true, StaysIfItFits = true, FollowsBelow = 1 / 3f });
                for (int i = 0; i < 80; i++) d.Blocks.Add(new ParagraphBlock { Text = "Line" });
                using (var painter = new SkiaReportPainter(d)) return painter.AnchorPages["a"] == painter.AnchorPages["b"];
            }
            ctx.Assert("rooms: a room follows on a page with little on it, and on no other", FollowsAfter(4) && !FollowsAfter(28), $"{FollowsAfter(4)}, {FollowsAfter(28)}");
            double? coarse = CoarsestPicture(pdf);
            ctx.Assert("rooms: pictures in the PDF keep their quality", coarse != null && coarse <= 16, $"mean JPEG quantisation step {coarse:0.0}");
            string text = PdfText(pdf);
            if (text != null && area.IsSynthetic)
            {
                string Norm(string x) => System.Text.RegularExpressions.Regex.Replace(x.Replace('–', '-'), @"\s+", " ");
                int labelled = text.Split('\f').Count(pg => Norm(pg).Contains(Norm(t.SyntheticNotice)));
                ctx.Assert("rooms: the synthetic-data notice is on every page", labelled >= pages, $"{labelled} of {pages}");
            }
        }

        static void TestPicture(string path, int w, int h, string label)
        {
            if (File.Exists(path)) return;
            using (var bmp = new SkiaSharp.SKBitmap(w, h))
            using (var c = new SkiaSharp.SKCanvas(bmp))
            using (var p = new SkiaSharp.SKPaint { Color = new SkiaSharp.SKColor(0x9A, 0xA8, 0xB5), TextSize = h / 5f, IsAntialias = true })
            {
                c.Clear(new SkiaSharp.SKColor(0xDD, 0xE4, 0xEA));
                c.DrawText(label, (w - p.MeasureText(label)) / 2, h * 0.56f, p);
                using (var img = SkiaSharp.SKImage.FromBitmap(bmp))
                using (var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90))
                using (var fs = File.Create(path)) data.SaveTo(fs);
            }
        }

        /// <summary>
        /// The mean brightness step of the coarsest JPEG in the PDF (about 12 at quality 90, 58 at 50, 255 at the worst),
        /// or null without a JPEG.
        /// </summary>
        static double? CoarsestPicture(string pdf)
        {
            byte[] b = File.ReadAllBytes(pdf);
            double? worst = null;
            for (int i = 0; i + 3 < b.Length; i++)
            {
                if (b[i] != 0xFF || b[i + 1] != 0xD8 || b[i + 2] != 0xFF) continue;
                // The segments of the header up to the picture data: FF, kind, length (2 bytes)
                for (int k = i + 2; k + 69 < b.Length && b[k] == 0xFF && b[k + 1] != 0xDA; k += 2 + b[k + 2] * 256 + b[k + 3])
                    if (b[k + 1] == 0xDB && b[k + 4] == 0)
                        worst = Math.Max(worst ?? 0, b.Skip(k + 5).Take(64).Average(x => (double)x));
            }
            return worst;
        }

        /// <summary>The PDF's text by pdftotext, or null when the tool is not installed.</summary>
        static string PdfText(string pdf)
        {
            try
            {
                // UTF-8 both ways, so Estonian text (õ, ü, …) compares on Windows too
                var psi = new ProcessStartInfo("pdftotext", $"-enc UTF-8 -layout \"{pdf}\" -")
                {
                    RedirectStandardOutput = true, UseShellExecute = false, StandardOutputEncoding = System.Text.Encoding.UTF8
                };
                using (var p = Process.Start(psi))
                {
                    string s = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(20000);
                    return p.ExitCode == 0 ? s : null;
                }
            }
            catch { return null; }
        }
    }
}
