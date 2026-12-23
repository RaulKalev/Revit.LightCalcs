using System;
using System.Collections.Generic;
using System.Globalization;

namespace LightCalcs.Domain
{
    /// <summary>How the Results page summarises a quantity over the whole area.</summary>
    public enum QuantitySummaryStyle
    {
        /// <summary>Not shown in the summary.</summary>
        None,
        /// <summary>Min – max.</summary>
        Range,
        /// <summary>The average.</summary>
        Average
    }

    /// <summary>
    /// Everything the viewer, the Revit renderer, the report and the harness need to know about a
    /// <see cref="ResultQuantity"/>: names, unit, number format, colour-range rules, legend, contour levels and
    /// categories. Plain data, Revit- and WPF-free. Instances come from <see cref="QuantityRegistry"/>.
    /// </summary>
    public sealed class QuantityInfo
    {
        public ResultQuantity Quantity { get; set; }

        /// <summary>
        /// Stable identifier (letters, digits, '_'): file names, <c>RenderedMode</c>, filled-region type names, command-line
        /// arguments. Never change it for an existing quantity.
        /// </summary>
        public string Key { get; set; } = "";

        /// <summary>Name with unit for captions and headings, e.g. "Illuminance E (lx)".</summary>
        public string Name { get; set; } = "";
        public string NameEt { get; set; } = "";

        /// <summary>Short name for table cells, CSV headers and legends, e.g. "E lx".</summary>
        public string ShortName { get; set; } = "";

        /// <summary>Unit symbol ("lx"); empty for dimensionless quantities.</summary>
        public string Unit { get; set; } = "";

        /// <summary>Decimals in tables, CSV, value charts and the summary.</summary>
        public int Decimals { get; set; } = 1;

        // ── Results page ──────────────────────────────────────────────────────

        /// <summary>Whether the quantity can be picked for the heatmap (when the job produced it).</summary>
        public bool Selectable { get; set; } = true;

        /// <summary>Text in the heatmap quantity picker.</summary>
        public string DisplayName { get; set; } = "";

        /// <summary>Heading above the legend.</summary>
        public string Title { get; set; } = "";

        /// <summary>What the quantity means and how to read it; shown next to the legend.</summary>
        public string Description { get; set; } = "";

        /// <summary>Name used in the status line after drawing the heatmap in Revit.</summary>
        public string RenderLabel { get; set; } = "";

        public QuantitySummaryStyle SummaryStyle { get; set; } = QuantitySummaryStyle.None;
        public string SummaryLabel { get; set; } = "";
        public string SummaryToolTip { get; set; }

        /// <summary>Whether a probe pin in the plan viewer prints this quantity.</summary>
        public bool ShowInProbe { get; set; }

        // ── Colour range ──────────────────────────────────────────────────────

        /// <summary>A viewer range narrower than this is widened around its midpoint ...</summary>
        public double MinSpan { get; set; } = 1.0;

        /// <summary>... to midpoint ± this.</summary>
        public double HalfSpanWhenFlat { get; set; } = 5.0;

        /// <summary>
        /// Lowest value the quantity can have (0 for illuminance), or null when it has no lower bound. A widened or padded
        /// colour range is shifted up rather than going below it, and no contour level is drawn below it.
        /// </summary>
        public double? MinValue { get; set; }

        /// <summary>Whether high values are good (drawn green); the gradient runs red (low) → green (high).</summary>
        public bool HigherIsBetter { get; set; } = true;

        /// <summary>
        /// The Revit heatmap's "hide points below" threshold is compared with this quantity's value; null when the
        /// threshold does not apply.
        /// </summary>
        public ResultQuantity? ThresholdQuantity { get; set; }

        // ── Legends ───────────────────────────────────────────────────────────

        /// <summary>Header of the plan viewer's legend.</summary>
        public string LegendTitle { get; set; } = "";

        /// <summary>Suffix of the panel / Revit legend band labels ("12.0 – 15.0" + suffix).</summary>
        public string LegendSuffix { get; set; } = "";

        /// <summary>Suffix of the plan viewer's legend labels.</summary>
        public string ViewerLegendSuffix { get; set; } = "";

        /// <summary>
        /// Fixed decimals of the plan viewer's legend labels; -1 = one decimal for bands narrower than 2 units, else
        /// none.
        /// </summary>
        public int ViewerLegendDecimals { get; set; } = -1;

        // ── Contours ──────────────────────────────────────────────────────────

        /// <summary>Contour levels drawn when they fall inside the range; null = round steps.</summary>
        public double[] FixedContourLevels { get; set; }

        /// <summary>Contour levels as DIALux evo's "Standard" chooses them, five for each room (<c>StandardIsolines</c>).</summary>
        public bool HasStandardIsolines { get; set; }

        /// <summary>Number format of contour labels.</summary>
        public string ContourLabelFormat { get; set; } = "0.#";

        // ── Categories ────────────────────────────────────────────────────────

        /// <summary>
        /// Ascending category limits: a value is in category k when it is at least k of them. Null = no categories.
        /// <see cref="CategoryNames"/> has one more entry than this.
        /// </summary>
        public double[] CategoryLimits { get; set; }
        public string[] CategoryNames { get; set; }
        public string[] CategoryNamesEt { get; set; }

        // ── Testing ───────────────────────────────────────────────────────────

        /// <summary>True for fields made up by the harness rather than calculated; never shown as a real result.</summary>
        public bool IsSyntheticTestData { get; set; }

        // ── Helpers ───────────────────────────────────────────────────────────

        public bool HasCategories => CategoryLimits != null && CategoryNames != null;

        /// <summary>.NET number format with <see cref="Decimals"/> decimals ("0.0").</summary>
        public string NumberFormat => Decimals <= 0 ? "0" : "0." + new string('0', Decimals);

        /// <summary>The value with <see cref="Decimals"/> decimals and a dot; "–" for NaN.</summary>
        public string Format(double value) => Format(value, CultureInfo.InvariantCulture);

        public string Format(double value, IFormatProvider culture) =>
            double.IsNaN(value) ? "–" : value.ToString(NumberFormat, culture);

        /// <summary>Formatted value followed by the unit, if any ("12.5 lx").</summary>
        public string FormatWithUnit(double value) =>
            string.IsNullOrEmpty(Unit) ? Format(value) : Format(value) + " " + Unit;

        /// <summary>Category index of a value (0 .. <see cref="CategoryLimits"/>.Length), or -1 without categories.</summary>
        public int CategoryOf(double value)
        {
            if (!HasCategories) return -1;
            int k = 0;
            while (k < CategoryLimits.Length && value >= CategoryLimits[k]) k++;
            return k;
        }

        public string CategoryName(int category, bool estonian = false)
        {
            string[] names = estonian && CategoryNamesEt != null ? CategoryNamesEt : CategoryNames;
            if (names == null || names.Length == 0) return "";
            return names[Math.Max(0, Math.Min(names.Length - 1, category))];
        }

        public string CategoryNameOf(double value, bool estonian = false) =>
            HasCategories ? CategoryName(CategoryOf(value), estonian) : "";

        public override string ToString() => Key;
    }

    /// <summary>The <see cref="QuantityInfo"/> of every <see cref="ResultQuantity"/>.</summary>
    public static class QuantityRegistry
    {
        static readonly Dictionary<ResultQuantity, QuantityInfo> ByQuantity = new Dictionary<ResultQuantity, QuantityInfo>();
        static readonly Dictionary<string, QuantityInfo> ByKey = new Dictionary<string, QuantityInfo>(StringComparer.OrdinalIgnoreCase);
        static readonly List<QuantityInfo> Ordered = new List<QuantityInfo>();

        /// <summary>Every registered quantity, in display order.</summary>
        public static IReadOnlyList<QuantityInfo> All => Ordered;

        /// <summary>The quantity's description; throws for an unregistered value (e.g. an int from a newer file).</summary>
        public static QuantityInfo Get(ResultQuantity q)
        {
            if (ByQuantity.TryGetValue(q, out QuantityInfo info)) return info;
            throw new ArgumentOutOfRangeException(nameof(q), q, "Unregistered result quantity");
        }

        public static bool IsRegistered(ResultQuantity q) => ByQuantity.ContainsKey(q);

        /// <summary>The quantity with this <see cref="QuantityInfo.Key"/> (case-insensitive).</summary>
        public static bool TryGetByKey(string key, out ResultQuantity q)
        {
            if (key != null && ByKey.TryGetValue(key.Trim(), out QuantityInfo info)) { q = info.Quantity; return true; }
            q = default(ResultQuantity);
            return false;
        }

        static void Add(QuantityInfo info)
        {
            ByQuantity.Add(info.Quantity, info);
            ByKey.Add(info.Key, info);
            Ordered.Add(info);
        }

        static QuantityRegistry()
        {
            // ── Lighting ──────────────────────────────────────────────────────
            Add(new QuantityInfo
            {
                Quantity = ResultQuantity.Illuminance,
                Key = "E",
                Name = "Illuminance E (lx)",
                NameEt = "Valgustustihedus E (lx)",
                ShortName = "E lx",
                Unit = "lx",
                Decimals = 1,
                DisplayName = "Illuminance (lx)",
                Title = "E — Horizontal illuminance",
                Description = "Horizontal illuminance on the calculation plane (lux). The plan and the 3D view use DIALux evo's false " +
                              "colours, a fixed scale: the same colour means the same illuminance in every room.",
                RenderLabel = "Illuminance",
                SummaryStyle = QuantitySummaryStyle.Range,
                SummaryLabel = "Illuminance",
                ShowInProbe = true,
                MinSpan = 0.5,
                HalfSpanWhenFlat = 0.5,
                MinValue = 0.0,
                HigherIsBetter = true,
                ThresholdQuantity = ResultQuantity.Illuminance,
                LegendTitle = "E lx",
                LegendSuffix = " lx",
                ViewerLegendSuffix = " lx",
                HasStandardIsolines = true,
                ContourLabelFormat = "0.#"
            });

            Add(new QuantityInfo
            {
                Quantity = ResultQuantity.Ugr,
                Key = "UGR",
                Name = "Glare UGR",
                NameEt = "Räigus UGR",
                ShortName = "UGR",
                Unit = "",
                Decimals = 1,
                DisplayName = "Glare (UGR)",
                Title = "UGR — Unified glare rating",
                Description = "Glare of the luminaires for an observer at each point who looks along or across the room; the highest " +
                              "of the four directions. Lower is better: low values are drawn green, high values red. 10 means 10 or less.",
                RenderLabel = "UGR",
                SummaryStyle = QuantitySummaryStyle.Range,
                SummaryLabel = "UGR",
                ShowInProbe = true,
                MinSpan = 2.0,
                HalfSpanWhenFlat = 1.5,
                MinValue = 0.0,
                HigherIsBetter = false,
                LegendTitle = "UGR",
                FixedContourLevels = new[] { 13.0, 16.0, 19.0, 22.0, 25.0, 28.0 },
                ContourLabelFormat = "0.#"
            });

            Add(new QuantityInfo
            {
                Quantity = ResultQuantity.OutdoorGlare,
                Key = "RG",
                Name = "Glare rating RG",
                NameEt = "Räigustegur RG",
                ShortName = "RG",
                Unit = "",
                Decimals = 1,
                DisplayName = "Glare rating (RG)",
                Title = "RG — Glare rating outdoors",
                Description = "Glare of the luminaires for an observer at each point who looks slightly downwards; the highest " +
                              "of eight directions. Lower is better: low values are drawn green, high values red. 10 means 10 or less.",
                RenderLabel = "RG",
                SummaryStyle = QuantitySummaryStyle.Range,
                SummaryLabel = "RG",
                ShowInProbe = true,
                MinSpan = 5.0,
                HalfSpanWhenFlat = 2.5,
                MinValue = 0.0,
                HigherIsBetter = false,
                LegendTitle = "RG",
                FixedContourLevels = new[] { 30.0, 35.0, 40.0, 45.0, 50.0, 55.0 },
                ContourLabelFormat = "0.#"
            });

            // ── Test data ─────────────────────────────────────────────────────
            // Never produced by the plugin; filled in only by the harness and the unit tests to exercise the pipeline.
            Add(new QuantityInfo
            {
                Quantity = ResultQuantity.SyntheticTest,
                Key = "TEST",
                Name = SyntheticTestLabel + " (test units)",
                NameEt = SyntheticTestLabelEt + " (testühikud)",
                ShortName = "TEST",
                Unit = "test units",
                Decimals = 1,
                DisplayName = "Synthetic test data",
                Title = SyntheticTestLabel,
                Description = "Values made up by the test harness to check the drawing and the report. " +
                              "They are not the result of any calculation.",
                RenderLabel = "Synthetic test data",
                SummaryStyle = QuantitySummaryStyle.Range,
                SummaryLabel = "Synthetic test data",
                ShowInProbe = true,
                MinSpan = 1.0,
                HalfSpanWhenFlat = 5.0,
                HigherIsBetter = true,
                ThresholdQuantity = ResultQuantity.SyntheticTest,
                LegendTitle = SyntheticTestLabel,
                LegendSuffix = " test units",
                ViewerLegendSuffix = "",
                IsSyntheticTestData = true
            });
        }

        /// <summary>The notice every display of synthetic test data carries.</summary>
        public const string SyntheticTestLabel = "SYNTHETIC TEST DATA – NOT A LIGHTING RESULT";
        public const string SyntheticTestLabelEt = "SÜNTEETILISED TESTANDMED – MITTE VALGUSTUSE TULEMUS";

        /// <summary>Whether any of <paramref name="quantities"/> is synthetic test data.</summary>
        public static bool AnySynthetic(IEnumerable<ResultQuantity> quantities)
        {
            if (quantities == null) return false;
            foreach (ResultQuantity q in quantities)
                if (IsRegistered(q) && Get(q).IsSyntheticTestData) return true;
            return false;
        }
    }
}
