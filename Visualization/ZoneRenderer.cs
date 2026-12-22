using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using LightCalcs.Domain;
using LightCalcs.Report;
using LightCalcs.Revit;

namespace LightCalcs.Visualization
{
    /// <summary>
    /// Puts a <see cref="ZoneDrawingPlan"/> into a plan view: detail lines, filled regions and text notes. Their line styles and
    /// types are the plugin's own (<see cref="ZoneDrawing.StyleName"/>) and are how <see cref="Clear"/> finds them again. They get
    /// their colours only when created, so a changed line weight or font in the model stays. Call inside a transaction.
    /// </summary>
    internal static class ZoneRenderer
    {
        const string DashPatternName = HeatmapMath.RegionTypePrefix + "Dash";

        /// <summary>Whether a line was drawn by the plugin: its line style's name has the plugin's prefix.</summary>
        public static bool IsOwn(CurveElement line)
        {
            try { return line.LineStyle is GraphicsStyle s && HeatmapMath.IsPluginRegionType(s.GraphicsStyleCategory?.Name ?? s.Name); }
            catch { return false; }
        }

        /// <summary>Deletes the plugin's zone lines and labels of this view (the caller deletes its filled regions).</summary>
        public static void Clear(Document doc, View view)
        {
            var ids = new List<ElementId>();
            using (var lines = new FilteredElementCollector(doc, view.Id))
                ids.AddRange(lines.OfClass(typeof(CurveElement)).Cast<CurveElement>()
                    .Where(l => l.OwnerViewId == view.Id && l.CurveElementType == CurveElementType.DetailCurve && IsOwn(l)).Select(l => l.Id));
            using (var notes = new FilteredElementCollector(doc, view.Id))
                ids.AddRange(notes.OfClass(typeof(TextNote)).Cast<TextNote>()
                    .Where(t => t.OwnerViewId == view.Id && HeatmapMath.IsPluginRegionType(doc.GetElement(t.GetTypeId())?.Name)).Select(t => t.Id));
            foreach (ElementId id in ids)
            {
                try { doc.Delete(id); }
                catch (Exception ex) { IO.FileLogger.Log($"Zone element {id} not deleted: {ex.Message}"); }
            }
        }

        /// <summary>
        /// Commits without Revit's warning window: zones may share edges with each other and with the user's lines, which Revit
        /// reports as overlapping lines.
        /// </summary>
        public static void Commit(Transaction tx)
        {
            FailureHandlingOptions o = tx.GetFailureHandlingOptions();
            o.SetFailuresPreprocessor(new IgnoreWarnings());
            tx.SetFailureHandlingOptions(o);
            if (tx.Commit() != TransactionStatus.Committed)
                throw new InvalidOperationException("Revit did not accept the drawing.");
        }

        class IgnoreWarnings : IFailuresPreprocessor
        {
            public FailureProcessingResult PreprocessFailures(FailuresAccessor a)
            {
                foreach (FailureMessageAccessor f in a.GetFailureMessages())
                    if (f.GetSeverity() == FailureSeverity.Warning) a.DeleteWarning(f);
                return FailureProcessingResult.Continue;
            }
        }

        public static void Draw(Document doc, View view, ZoneDrawingPlan plan)
        {
            // Detail elements lie in the view's own plane
            double z = view.Origin.Z;
            XYZ P(Vec2 v) => new XYZ(v.X * UnitConversion.MetersToFeet, v.Y * UnitConversion.MetersToFeet, z);

            var lineStyles = new Dictionary<string, GraphicsStyle>();
            GraphicsStyle Style(RoomOutcome o, bool centre)
            {
                string name = ZoneDrawing.StyleName(o, centre);
                if (!lineStyles.TryGetValue(name, out GraphicsStyle s)) lineStyles[name] = s = LineStyle(doc, name, ZoneDrawing.Ink(o), centre);
                return s;
            }
            void Curve(Curve c, RoomOutcome o, bool centre) => doc.Create.NewDetailCurve(view, c).LineStyle = Style(o, centre);

            ElementId invisible = FilledRegionRenderer.GetInvisibleLinesStyleId(doc);
            void Region(string type, Rgba ink, IEnumerable<List<Vec2>> rings)
            {
                var loops = rings.Select(q =>
                {
                    var loop = new CurveLoop();
                    for (int i = 0; i < q.Count; i++) loop.Append(Line.CreateBound(P(q[i]), P(q[(i + 1) % q.Count])));
                    return loop;
                }).ToList();
                FilledRegion region = FilledRegion.Create(doc, RegionType(doc, type, ink), view.Id, loops);
                if (invisible != ElementId.InvalidElementId) region.SetLineStyleId(invisible);
            }

            // Later elements are drawn over earlier ones
            foreach (List<List<Vec2>> h in plan.Halos) Region(ZoneDrawing.HaloStyleName, new Rgba(255, 255, 255), h);
            foreach (ZoneLine l in plan.Lines) Curve(Line.CreateBound(P(l.A), P(l.B)), l.Outcome, l.IsCentre);
            foreach (ZoneRing r in plan.Rings)
                for (int half = 0; half < 2; half++)
                    Curve(Arc.Create(P(r.Center), r.Radius * UnitConversion.MetersToFeet, half * Math.PI, (half + 1) * Math.PI, XYZ.BasisX, XYZ.BasisY), r.Outcome, false);

            foreach (ZoneFill f in plan.Fills) Region(ZoneDrawing.StyleName(f.Outcome), ZoneDrawing.Ink(f.Outcome), f.Squares);

            foreach (ZoneLabel l in plan.Labels)
                TextNote.Create(doc, view.Id, P(l.At), l.Text, new TextNoteOptions(TextType(doc, l.Outcome))
                {
                    HorizontalAlignment = l.Align == ZoneLabelAlign.Left ? HorizontalTextAlignment.Left
                        : l.Align == ZoneLabelAlign.Right ? HorizontalTextAlignment.Right : HorizontalTextAlignment.Center,
                    VerticalAlignment = VerticalTextAlignment.Middle
                });
        }

        static Color ToColor(Rgba c) => new Color(c.R, c.G, c.B);

        static GraphicsStyle LineStyle(Document doc, string name, Rgba ink, bool centre)
        {
            Category lines = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
            Category own = lines.SubCategories.Contains(name) ? lines.SubCategories.get_Item(name) : null;
            if (own == null)
            {
                own = doc.Settings.Categories.NewSubcategory(lines, name);
                own.LineColor = ToColor(ink);
                own.SetLineWeight(centre ? 2 : 5, GraphicsStyleType.Projection);
                own.SetLinePatternId(centre ? DashPattern(doc) : LinePatternElement.GetSolidPatternId(), GraphicsStyleType.Projection);
                doc.Regenerate();
            }
            return own.GetGraphicsStyle(GraphicsStyleType.Projection);
        }

        static ElementId DashPattern(Document doc)
        {
            LinePatternElement found = LinePatternElement.GetLinePatternElementByName(doc, DashPatternName);
            if (found != null) return found.Id;
            var pattern = new LinePattern(DashPatternName);
            pattern.SetSegments(new List<LinePatternSegment>
            {
                new LinePatternSegment(LinePatternSegmentType.Dash, 3 / 304.8),
                new LinePatternSegment(LinePatternSegmentType.Space, 1.5 / 304.8)
            });
            return LinePatternElement.Create(doc, pattern).Id;
        }

        static ElementId RegionType(Document doc, string name, Rgba ink)
        {
            List<FilledRegionType> types;
            using (var coll = new FilteredElementCollector(doc))
                types = coll.OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>().ToList();
            FilledRegionType own = types.FirstOrDefault(t => t.Name == name);
            if (own != null) return own.Id;
            FilledRegionType template = types.FirstOrDefault(t => !HeatmapMath.IsPluginRegionType(t.Name)) ??
                throw new InvalidOperationException("The model has no filled region type to copy.");
            own = (FilledRegionType)template.Duplicate(name);
            ElementId solid = FilledRegionRenderer.GetSolidFillPatternId(doc);
            if (solid != ElementId.InvalidElementId) own.ForegroundPatternId = solid;
            own.ForegroundPatternColor = ToColor(ink);
            own.IsMasking = false;
            return own.Id;
        }

        static ElementId TextType(Document doc, RoomOutcome outcome)
        {
            string name = ZoneDrawing.StyleName(outcome);
            List<TextNoteType> types;
            using (var coll = new FilteredElementCollector(doc))
                types = coll.OfClass(typeof(TextNoteType)).Cast<TextNoteType>().ToList();
            TextNoteType own = types.FirstOrDefault(t => t.Name == name);
            if (own != null) return own.Id;
            TextNoteType template = types.FirstOrDefault(t => !HeatmapMath.IsPluginRegionType(t.Name)) ??
                throw new InvalidOperationException("The model has no text type to copy.");
            own = (TextNoteType)template.Duplicate(name);

            void Set(BuiltInParameter p, Action<Parameter> set)
            {
                Parameter q = own.get_Parameter(p);
                if (q != null && !q.IsReadOnly) set(q);
            }
            Rgba c = ZoneDrawing.Ink(outcome);
            Set(BuiltInParameter.TEXT_FONT, p => p.Set("Arial"));
            Set(BuiltInParameter.TEXT_SIZE, p => p.Set(ZoneDrawing.TextMm / 304.8));
            Set(BuiltInParameter.TEXT_WIDTH_SCALE, p => p.Set(1.0));
            Set(BuiltInParameter.TEXT_STYLE_BOLD, p => p.Set(1));
            Set(BuiltInParameter.TEXT_STYLE_ITALIC, p => p.Set(0));
            Set(BuiltInParameter.TEXT_STYLE_UNDERLINE, p => p.Set(0));
            Set(BuiltInParameter.LINE_COLOR, p => p.Set(c.R | c.G << 8 | c.B << 16));
            Set(BuiltInParameter.TEXT_BACKGROUND, p => p.Set(0));                          // opaque, so it reads on a heatmap
            Set(BuiltInParameter.TEXT_BOX_VISIBILITY, p => p.Set(0));
            Set(BuiltInParameter.LEADER_OFFSET_SHEET, p => p.Set(0.4 / 304.8));
            return own.Id;
        }
    }
}
