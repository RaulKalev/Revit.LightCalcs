using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using LightCalcs.Domain;
using LightCalcs.Revit;

namespace LightCalcs.Visualization
{
    /// <summary>
    /// Renders one result quantity as colored FilledRegion elements in the active Revit
    /// plan view. Each value band gets its own FilledRegionType with a solid fill color; runs of adjacent
    /// grid cells in the same band are merged into rectangles (decided in HeatmapMath.PlanFilledRegions).
    ///
    /// The area's zones go on top (<see cref="ZoneRenderer"/>). Must be called on the Revit API thread.
    /// </summary>
    public class FilledRegionRenderer
    {
        // -----------------------------------------------------------------------
        // Color palette – 8 bands, red (bad) → green (good). Defined in HeatmapMath
        // so the headless harness and tests use exactly the same colours.
        // -----------------------------------------------------------------------
        private static readonly int BandCount = HeatmapMath.RevitBandColors.Length;

        // Type names are built by HeatmapMath.RegionTypeName ("LightCalcs_<key>_<lo>-<hi> <unit> #n"); a type belongs to
        // the plugin only when HeatmapMath.IsPluginRegionType says so (exact, case-sensitive prefix).

        // -----------------------------------------------------------------------
        // Public API
        // -----------------------------------------------------------------------

        /// <summary>
        /// Band info for the panel legend of <paramref name="quantity"/>.
        /// Returns (bandIndex, colorHex, labelText) for each band, highest first.
        /// </summary>
        public static List<(int Band, string ColorHex, string Label)> GetLegendBands(
            double minVal, double maxVal, ResultQuantity quantity)
            => HeatmapMath.GetLegendBands(minVal, maxVal, QuantityRegistry.Get(quantity));

        /// <summary>
        /// Draws the heatmap and, on top of it, the zones in <paramref name="zones"/> (from <see cref="ZoneDrawing.Plan"/>; null =
        /// none) in one transaction. What the plugin drew in this view before is replaced.
        /// </summary>
        public void Render(Document doc, View view, CalculationJobOutput output,
            ResultQuantity quantity,
            double? threshold = null,
            ZoneDrawingPlan zones = null)
        {
            if (output == null || output.Results.Count == 0)
            {
                Debug.WriteLine("[LightCalcs] No results to visualize.");
                return;
            }

            // Range, per-receiver bands and merged rectangles are decided in pure
            // code (HeatmapMath) so the headless harness can verify them.
            FilledRegionPlan plan = HeatmapMath.PlanFilledRegions(output, quantity, threshold);
            if (plan == null)
            {
                Debug.WriteLine("[LightCalcs] No point with a value above the threshold — nothing to render.");
                return;
            }

            QuantityInfo info = QuantityRegistry.Get(quantity);
            double minVal = plan.MinVal;
            double maxVal = plan.MaxVal;
            int numBands = plan.NumBands;
            var strips = plan.Strips;

            // Filled regions are drawn in the view's plane: plan views only (3D views can't hold them, and a
            // section's plane is vertical)
            if (!(view is ViewPlan))
                throw new InvalidOperationException("Heatmaps can be drawn in plan views (floor or ceiling plans) only. Open a plan view and try again.");

            using (Transaction tx = new Transaction(doc, "LightCalcs: Render Heatmap"))
            {
                tx.Start();
                try
                {
                    ClearOldRegions(doc, view);

                    ElementId[] regionTypeIds = EnsureFilledRegionTypes(doc, info, minVal, maxVal);

                    double mToFt = UnitConversion.MetersToFeet;
                    int created = 0;
                    ElementId invisibleStyle = GetInvisibleLinesStyleId(doc);

                    for (int band = 0; band < numBands; band++)
                    {
                        ElementId typeId = regionTypeIds[band];
                        if (typeId == ElementId.InvalidElementId) continue;

                        if (!strips.ContainsKey(band)) continue;
                        foreach (var (x0, y0, x1, y1, z) in strips[band])
                        {
                            try
                            {
                                var p0 = new XYZ(x0 * mToFt, y0 * mToFt, z * mToFt);
                                var p1 = new XYZ(x1 * mToFt, y0 * mToFt, z * mToFt);
                                var p2 = new XYZ(x1 * mToFt, y1 * mToFt, z * mToFt);
                                var p3 = new XYZ(x0 * mToFt, y1 * mToFt, z * mToFt);

                                var loop = new CurveLoop();
                                loop.Append(Line.CreateBound(p0, p1));
                                loop.Append(Line.CreateBound(p1, p2));
                                loop.Append(Line.CreateBound(p2, p3));
                                loop.Append(Line.CreateBound(p3, p0));

                                var region = FilledRegion.Create(doc, typeId, view.Id,
                                    new List<CurveLoop> { loop });

                                if (invisibleStyle != ElementId.InvalidElementId)
                                    region.SetLineStyleId(invisibleStyle);

                                created++;
                            }
                            catch (Exception ex)
                            {
                                IO.FileLogger.Log($"Heatmap strip failed (band {band}): {ex.Message}");
                            }
                        }
                    }

                    if (created == 0)
                        throw new InvalidOperationException("No heatmap region could be created in this view (details in the log).");
                    if (zones != null) ZoneRenderer.Draw(doc, view, zones);
                    ZoneRenderer.Commit(tx);

                    // Write back the exact range used so the UI legend matches.
                    output.RenderedMinVal = minVal;
                    output.RenderedMaxVal = maxVal;
                    output.RenderedMode = info.Key;

                    Debug.WriteLine($"[LightCalcs] {info.Name} heatmap rendered. " +
                        $"{output.Results.Count} pts, range {minVal:F2}\u2013{maxVal:F2}");
                }
                catch (Exception ex)
                {
                    if (tx.GetStatus() == TransactionStatus.Started)
                        tx.RollBack();
                    Debug.WriteLine($"[LightCalcs] RENDER FAILED: {ex}");
                    throw;
                }
            }
        }

        /// <summary>Draws only the zones: what the plugin drew in this view before, the heatmap too, is replaced.</summary>
        public void RenderZones(Document doc, View view, ZoneDrawingPlan zones)
        {
            if (!(view is ViewPlan))
                throw new InvalidOperationException("Zones can be drawn in plan views (floor or ceiling plans) only. Open a plan view and try again.");

            using (Transaction tx = new Transaction(doc, "LightCalcs: Draw Zones"))
            {
                tx.Start();
                try
                {
                    ClearOldRegions(doc, view);
                    ZoneRenderer.Draw(doc, view, zones);
                    ZoneRenderer.Commit(tx);
                }
                catch
                {
                    if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
                    throw;
                }
            }
        }

        public void Clear(Document doc, View view)
        {
            using (Transaction tx = new Transaction(doc, "LightCalcs: Clear Heatmap"))
            {
                tx.Start();
                try
                {
                    ClearOldRegions(doc, view);
                    tx.Commit();
                    Debug.WriteLine("[LightCalcs] Heatmap cleared.");
                }
                catch (Exception ex)
                {
                    if (tx.GetStatus() == TransactionStatus.Started)
                        tx.RollBack();
                    Debug.WriteLine($"[LightCalcs] Clear failed: {ex.Message}");
                }
            }
        }

        // -----------------------------------------------------------------------
        // FilledRegionType management
        // -----------------------------------------------------------------------

        /// <summary>Deletes the LightCalcs regions, zone lines and labels of this view only: other views keep theirs.</summary>
        private static void ClearOldRegions(Document doc, View view)
        {
            ZoneRenderer.Clear(doc, view);

            foreach (ElementId id in RegionsIn(doc, view))
            {
                try { doc.Delete(id); }
                catch { }
            }
        }

        private static List<ElementId> RegionsIn(Document doc, View view)
        {
            HashSet<ElementId> lcTypeIds = GetLightCalcsRegionTypeIds(doc);
            if (lcTypeIds.Count == 0) return new List<ElementId>();
            using (var coll = new FilteredElementCollector(doc, view.Id))
                return coll.OfClass(typeof(FilledRegion)).Cast<FilledRegion>().Where(fr => lcTypeIds.Contains(fr.GetTypeId())).Select(fr => fr.Id).ToList();
        }

        /// <summary>Everything the plugin drew in this view: heatmap regions, zone lines, fills and labels.</summary>
        public static List<ElementId> DrawnIn(Document doc, View view) => RegionsIn(doc, view).Concat(ZoneRenderer.DrawnIn(doc, view)).ToList();

        /// <summary>The views that hold a heatmap or zones drawn by the plugin.</summary>
        public static List<View> ViewsDrawnIn(Document doc)
        {
            HashSet<ElementId> lcTypeIds = GetLightCalcsRegionTypeIds(doc);
            if (lcTypeIds.Count == 0) return new List<View>();
            using (var coll = new FilteredElementCollector(doc))
                return coll.OfClass(typeof(FilledRegion)).Cast<FilledRegion>().Where(fr => lcTypeIds.Contains(fr.GetTypeId())).Select(fr => fr.OwnerViewId)
                    .Distinct().Select(id => doc.GetElement(id)).OfType<View>().OrderBy(v => v.Name).ToList();
        }

        private static HashSet<ElementId> GetLightCalcsRegionTypeIds(Document doc)
        {
            var ids = new HashSet<ElementId>();
            using (var coll = new FilteredElementCollector(doc))
            {
                foreach (FilledRegionType frt in coll
                    .OfClass(typeof(FilledRegionType))
                    .Cast<FilledRegionType>())
                {
                    if (HeatmapMath.IsPluginRegionType(frt.Name))
                        ids.Add(frt.Id);
                }
            }
            return ids;
        }

        /// <summary>
        /// The filled-region type of each colour band of <paramref name="info"/> over [minVal, maxVal], created by
        /// duplicating a non-plugin type when missing and styled with the band's solid colour.
        /// </summary>
        private static ElementId[] EnsureFilledRegionTypes(Document doc, QuantityInfo info, double minVal, double maxVal)
        {
            int numBands = BandCount;
            double range = maxVal - minVal;
            double step = numBands > 0 && range > 0 ? range / numBands : 0;

            var bandNames = new string[numBands];
            for (int i = 0; i < numBands; i++)
            {
                double lo = minVal + i * step;
                double hi = minVal + (i + 1) * step;
                bandNames[i] = HeatmapMath.RegionTypeName(info, lo, hi, i);
            }

            // Any non-plugin type serves as the duplication template; the plugin's own types are catalogued by name
            FilledRegionType template = null;
            var existing = new Dictionary<string, FilledRegionType>(StringComparer.Ordinal);
            using (var coll = new FilteredElementCollector(doc))
            {
                foreach (FilledRegionType frt in coll
                    .OfClass(typeof(FilledRegionType))
                    .Cast<FilledRegionType>())
                {
                    if (HeatmapMath.IsPluginRegionType(frt.Name)) existing[frt.Name] = frt;
                    else if (template == null) template = frt;
                }
            }

            if (template == null)
                throw new InvalidOperationException(
                    "[LightCalcs] No FilledRegionType in document to use as template.");

            ElementId solidFillId = GetSolidFillPatternId(doc);
            var typeIds = new ElementId[numBands];

            for (int i = 0; i < numBands; i++)
            {
                string name = bandNames[i];
                Rgba colour = HeatmapMath.RevitBandColor(info, i);
                byte r = colour.R, g = colour.G, b = colour.B;

                FilledRegionType frt = existing.TryGetValue(name, out FilledRegionType found)
                    ? found
                    : template.Duplicate(name) as FilledRegionType;
                if (frt != null) existing[name] = frt;

                if (frt == null)
                {
                    typeIds[i] = ElementId.InvalidElementId;
                    continue;
                }

                try
                {
                    if (solidFillId != ElementId.InvalidElementId)
                        frt.ForegroundPatternId = solidFillId;
                    frt.ForegroundPatternColor = new Color(r, g, b);
                    frt.IsMasking = false;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[LightCalcs] Region type styling ({name}): {ex.Message}");
                }

                typeIds[i] = frt.Id;
            }

            return typeIds;
        }

        internal static ElementId GetSolidFillPatternId(Document doc)
        {
            // Not cached across calls: element ids belong to one document

            using (var coll = new FilteredElementCollector(doc))
            {
                foreach (FillPatternElement fpe in coll
                    .OfClass(typeof(FillPatternElement))
                    .Cast<FillPatternElement>())
                {
                    FillPattern fp = fpe.GetFillPattern();
                    if (fp != null && fp.IsSolidFill)
                    {
                        return fpe.Id;
                    }
                }
            }

            return ElementId.InvalidElementId;
        }

        /// <summary>
        /// Find the built-in "&lt;Invisible lines&gt;" GraphicsStyle element of <paramref name="doc"/>.
        /// </summary>
        internal static ElementId GetInvisibleLinesStyleId(Document doc)
        {
            // Not cached across calls: element ids belong to one document

            using (var coll = new FilteredElementCollector(doc))
            {
                foreach (GraphicsStyle gs in coll
                    .OfClass(typeof(GraphicsStyle))
                    .Cast<GraphicsStyle>())
                {
                    if (gs.GraphicsStyleCategory != null &&
                        gs.GraphicsStyleCategory.Name.IndexOf("Invisible", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return gs.Id;
                    }
                }
            }

            Debug.WriteLine("[LightCalcs] 'Invisible lines' style not found; boundaries will remain visible.");
            return ElementId.InvalidElementId;
        }
    }
}
