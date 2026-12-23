using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Report;
using LightCalcs.Visualization;
using Newtonsoft.Json.Linq;
using static LightCalcs.Automation.AutomationProtocol;

namespace LightCalcs.Automation
{
    /// <summary>
    /// The "draw" operation: an area's results as they are drawn into a Revit plan view, or their removal. The drawing itself is
    /// decided by the window's code (<see cref="HeatmapMath.PlanFilledRegions"/>, <see cref="ZoneDrawing"/>). Revit-free.
    /// </summary>
    public class AutomationDrawing
    {
        private static readonly string[] Fields = { "operation", "area", "mode", "view", "quantity", "zonesOnly", "remove", "preview" };

        public string Area { get; private set; }
        public CalculationMode? Mode { get; private set; }

        /// <summary>A view's id or name; empty = the active one.</summary>
        public string View { get; private set; }
        public ResultQuantity Quantity { get; private set; }
        public bool ZonesOnly { get; private set; }
        public bool Remove { get; private set; }

        /// <summary>Only tell what would be drawn or removed.</summary>
        public bool Preview { get; private set; }

        public static AutomationDrawing Parse(JObject json)
        {
            RefuseUnknown(json, Fields);
            var r = new AutomationDrawing
            {
                Area = Text(json, "area"), Mode = AutomationRunRequest.ModeOf(json), View = Text(json, "view"), Quantity = ResultQuantity.Illuminance,
                ZonesOnly = Flag(json, "zonesOnly"), Remove = Flag(json, "remove"), Preview = Flag(json, "preview")
            };
            string quantity = Text(json, "quantity");
            if (quantity.Length > 0)
                r.Quantity = new[] { ResultQuantity.Illuminance, ResultQuantity.Ugr, ResultQuantity.OutdoorGlare }.Cast<ResultQuantity?>()
                    .FirstOrDefault(q => string.Equals(q.ToString(), quantity, StringComparison.OrdinalIgnoreCase))
                    ?? throw new AutomationRefusedException($"Unknown quantity '{quantity}'. Quantities: Illuminance, Ugr, OutdoorGlare.");
            if (r.Remove && (r.Area.Length > 0 || r.Mode != null || quantity.Length > 0 || r.ZonesOnly))
                throw new AutomationRefusedException("'remove' takes away all that LightCalcs drew in the view: give only 'view' with it.");
            if (r.ZonesOnly && quantity.Length > 0) throw new AutomationRefusedException("Give either 'zonesOnly' or 'quantity'.");
            return r;
        }

        /// <summary>
        /// What the area's results look like in a plan. <paramref name="area"/> has the lighting to draw shown. Refuses when nothing
        /// would be drawn.
        /// </summary>
        public DrawnResults Results(AnalysisArea area, CalculationJobOutput output)
        {
            bool current = area.ResultStatus == AreaResultStatus.Current;
            // As in the window: normal lighting has task areas instead of zones, and an area changed since gets no verdicts
            List<FigureZone> zones = area.Mode == CalculationMode.Normal
                ? PlanFigureBuilder.TaskAreas(area.Normal.TaskAreas, current ? En12464.TaskAreas(output, area.Normal, null, true, new ReportText(ReportLanguage.English)) : null)
                : area.Mode == CalculationMode.Exterior
                ? PlanFigureBuilder.TaskAreas(area.Exterior.TaskAreas, current ? En12464Part2.TaskAreas(output, area.Exterior, null, true, new ReportText(ReportLanguage.English)) : null)
                : area.Zones.Count > 0 ? PlanFigureBuilder.Zones(area.Zones, current ? En1838.Assess(output) : new List<ZoneAssessment>()) : new List<FigureZone>();
            var d = new DrawnResults
            {
                Output = output, Current = current,
                Zones = zones,
                Luminaires = area.LuminaireGroups.Where(g => g.Mapping?.IsLeftOut != true).SelectMany(g => g.Instances).Select(l => new Vec2(l.Position.X, l.Position.Y)).ToList()
            };
            if (ZonesOnly)
            {
                if (d.Zones.Count == 0) throw new AutomationRefusedException($"The area '{area.Name}' has no zones or task areas to draw.");
                return d;
            }
            if (!output.Has(Quantity)) throw new AutomationRefusedException($"The results of '{area.Name}' have no {Quantity}: only {(Quantity == ResultQuantity.OutdoorGlare ? "Exterior" : "Normal")} lighting has it.");
            d.Threshold = area.Settings.UseMinValueThreshold ? area.Settings.MinValueThreshold : (double?)null;
            d.Heatmap = HeatmapMath.PlanFilledRegions(output, Quantity, d.Threshold)
                ?? throw new AutomationRefusedException($"No value reaches {d.Threshold} lx, below which the area's Grid page hides points. Nothing would be drawn.");
            return d;
        }
    }

    /// <summary>An area's results ready to be drawn in a plan view.</summary>
    public class DrawnResults
    {
        public CalculationJobOutput Output { get; set; }
        public bool Current { get; set; }

        /// <summary>The coloured squares; null when only zones are drawn.</summary>
        public FilledRegionPlan Heatmap { get; set; }
        public double? Threshold { get; set; }
        public List<FigureZone> Zones { get; set; }

        /// <summary>Places the labels keep clear of.</summary>
        public List<Vec2> Luminaires { get; set; }

        /// <summary>The zone drawing at a view's scale and turn; null without zones.</summary>
        public ZoneDrawingPlan ZonesAt(int scale, Vec2 right, ReportLanguage language) =>
            Zones.Count == 0 ? null : ZoneDrawing.Plan(Zones, scale, new ReportText(language), Luminaires, right, Heatmap != null);

        public JObject Row()
        {
            var row = new JObject { ["results"] = (Current ? AreaResultStatus.Current : AreaResultStatus.Outdated).ToString() };
            if (Heatmap != null)
            {
                QuantityInfo info = QuantityRegistry.Get(Heatmap.Quantity);
                row["quantity"] = Heatmap.Quantity.ToString();
                row["points"] = Heatmap.Results.Count;
                row["regions"] = Heatmap.Strips.Values.Sum(s => s.Count);
                if (Threshold != null) row["hiddenBelowLx"] = Threshold;
                row["colours"] = new JArray(HeatmapMath.GetLegendBands(Heatmap.MinVal, Heatmap.MaxVal, info)
                    .Select(b => new JObject { ["colour"] = b.ColorHex, ["values"] = b.Label }));
            }
            row["zones"] = new JArray(Zones.Select(z => new JObject { ["zone"] = z.Name, ["verdict"] = z.Outcome.ToString() }));
            return row;
        }
    }
}
