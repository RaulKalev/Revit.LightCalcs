using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Report;

namespace LightCalcs.Visualization
{
    /// <summary>What a plan shows of a result, the same choices as in DIALux evo. Stored with the user's view: append-only.</summary>
    public enum PlanDisplay
    {
        /// <summary>Isolines on a pale surface.</summary>
        Isolines = 0,
        /// <summary>The false colours in steps, with the isolines on them.</summary>
        FalseColours = 1,
        /// <summary>The values themselves, with the isolines.</summary>
        ValueChart = 2,
        /// <summary>Only the plan.</summary>
        None = 3
    }

    /// <summary>Colours for bands of values: band i goes from <see cref="From"/>[i] to the next one's start, the last has no end.</summary>
    public class ColourBands
    {
        public double[] From { get; protected set; }
        public Rgba[] Colours { get; protected set; }

        /// <summary>The band a value is in; values below the first band are in the first.</summary>
        public int BandOf(double value)
        {
            int band = 0;
            while (band + 1 < From.Length && value >= From[band + 1] * (1 - 1e-9)) band++;
            return band;
        }

        public Rgba ColourOf(double value) => Colours[BandOf(value)];

        /// <summary>Whether black lines and letters cannot be read on a colour.</summary>
        public static bool IsDark(Rgba c)
        {
            double Linear(byte v) { double x = v / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B) < 0.1;
        }

        /// <summary>
        /// The bands a quantity is drawn in: illuminance in the false colours of <paramref name="scale"/>, any other quantity
        /// (UGR) in equal parts of <paramref name="range"/>.
        /// </summary>
        public static ColourBands Of(ResultQuantity quantity, (double Min, double Max) range, FalseColourScale scale)
        {
            if (quantity == ResultQuantity.Illuminance) return scale ?? FalseColourScale.Standard;
            Rgba[] colours = HeatmapMath.ViewerLegendColors(QuantityRegistry.Get(quantity));
            return new ColourBands { Colours = colours, From = colours.Select((c, i) => range.Min + (range.Max - range.Min) * i / colours.Length).ToArray() };
        }
    }

    /// <summary>
    /// The false colours of DIALux evo: 27 fixed colours, each for the illuminance from its value up. The same colour means the
    /// same illuminance in every room and every project. As there, two handles (at 1 and 3000 lx) can be moved to other
    /// colours; the values between them are then spread evenly in the logarithm. A scale does not change once made.
    /// </summary>
    public sealed class FalseColourScale : ColourBands
    {
        public const double LowValue = 1, HighValue = 3000;
        public const int StandardLow = 5, StandardHigh = 22;

        static readonly double[] StandardValues =
        {
            0.1, 0.2, 0.3, 0.5, 0.75, 1, 2, 3, 5, 7.5, 10, 20, 30, 50, 75, 100, 200, 300, 500, 750, 1000, 2000, 3000, 5000, 7500, 10000, 15000
        };

        static readonly Rgba[] StandardColours = new[]
        {
            0x000000, 0x1A0026, 0x00003B, 0x3C003E, 0x650038, 0x7D0084, 0x863DFF, 0x982E9C, 0x6E60FF, 0x0042FF, 0x3490FF, 0x71A9FF, 0x00FFFF, 0x00C4A8,
            0x13FFAA, 0x00FF00, 0x72DC00, 0x52DF76, 0xDDFF51, 0xFFFF00, 0xFDDD88, 0xFFB41B, 0xFE8900, 0xFF0000, 0xFF5643, 0xFE9498, 0xE1E3E2
        }.Select(c => new Rgba((byte)(c >> 16), (byte)(c >> 8), (byte)c)).ToArray();

        /// <summary>The surface under isolines and value charts.</summary>
        public static readonly Rgba Paper = new Rgba(0xFD, 0xFD, 0xDE);

        public static readonly FalseColourScale Standard = new FalseColourScale(StandardLow, StandardHigh);

        /// <summary>Index of the colour that starts at <see cref="LowValue"/>, and at <see cref="HighValue"/>.</summary>
        public int Low { get; }
        public int High { get; }

        public FalseColourScale(int low, int high)
        {
            int n = StandardValues.Length;
            Low = Math.Max(1, Math.Min(n - 3, low));
            High = Math.Max(Low + 1, Math.Min(n - 2, high));
            Colours = StandardColours;
            From = (double[])StandardValues.Clone();
            if (Low == StandardLow && High == StandardHigh) return;
            double first = StandardValues[0], last = StandardValues[n - 1];
            double Between(double a, double b, int i, int from, int to) => a * Math.Pow(b / a, (double)(i - from) / (to - from));
            for (int i = 0; i < n; i++)
                if (i >= Low && i <= High) From[i] = Between(LowValue, HighValue, i, Low, High);
                else if (i < Low && Low != StandardLow) From[i] = Between(first, LowValue, i, 0, Low);
                else if (i > High && High != StandardHigh) From[i] = Between(HighValue, last, i, High, n - 1);
        }

        public bool IsStandard => Low == StandardLow && High == StandardHigh;

        /// <summary>The scale with one of its handles at another colour.</summary>
        public FalseColourScale WithLow(int low) => new FalseColourScale(Math.Min(low, High - 1), High);
        public FalseColourScale WithHigh(int high) => new FalseColourScale(Low, Math.Max(high, Low + 1));

        /// <summary>The colour of a value: in steps, or with <paramref name="seamless"/> changing evenly from one step's value to the next.</summary>
        public Rgba ColourOf(double value, bool seamless)
        {
            int band = BandOf(value);
            if (!seamless || value <= From[band] || band + 1 == From.Length) return Colours[band];
            double t = (value - From[band]) / (From[band + 1] - From[band]);
            Rgba a = Colours[band], b = Colours[band + 1];
            byte Mix(byte p, byte q) => (byte)Math.Round(p + (q - p) * t);
            return new Rgba(Mix(a.R, b.R), Mix(a.G, b.G), Mix(a.B, b.B));
        }

        /// <summary>The colours values fall in with where each starts and ends, the highest first.</summary>
        public List<LegendEntry> Legend(IEnumerable<double> values)
        {
            var legend = new List<LegendEntry>();
            List<double> v = values.Where(x => !double.IsNaN(x)).ToList();
            if (v.Count == 0) return legend;
            string Text(int i) => From[i].ToString(From[i] < 10 ? "0.##" : From[i] < 100 ? "0.#" : "0", CultureInfo.InvariantCulture);
            for (int i = BandOf(v.Max()), low = BandOf(v.Min()); i >= low; i--)
                legend.Add(new LegendEntry { Color = Colours[i], Label = (i + 1 < From.Length ? Text(i) + " – " + Text(i + 1) : "≥ " + Text(i)) + " lx" });
            return legend;
        }

        /// <summary>A step's value as written on the scale, where DIALux evo cuts it after the third digit.</summary>
        public static string Label(double value)
        {
            double unit = value > 0 ? Math.Pow(10, Math.Min(0, Math.Floor(Math.Log10(value) + 1e-9) - 2)) : 1;
            return ThreeDigits(Math.Floor(value / unit + 1e-6) * unit);
        }

        /// <summary>A value with three digits: 0.50, 12.3, 456.</summary>
        public static string ThreeDigits(double value) => value.ToString(value < 9.995 ? "0.00" : value < 99.95 ? "0.0" : "0", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The values isolines are drawn at, as DIALux evo's "Standard" chooses them: five for each room, the rounder numbers first.
    /// The rule was found from DIALux's own choices for four rooms (see the unit tests), so other rooms may differ from it in a line.
    /// </summary>
    public static class StandardIsolines
    {
        const int Count = 5;

        // The digits a level may have in its decade, the roundest first. Levels of one row that do not all fit: the highest ones
        static readonly double[][] Rows =
        {
            new[] { 1.0, 5 }, new[] { 2.0 }, new[] { 3.0 }, new[] { 7.5 }, new[] { 4.0, 6, 7, 8, 9 }, new[] { 1.5, 2.5 }, new[] { 3.5, 4.5, 5.5, 6.5, 8.5, 9.5 }
        };

        /// <summary>The levels between a room's lowest and highest value, lowest first; none for one value everywhere.</summary>
        public static List<double> Levels(double min, double max)
        {
            var levels = new List<double>();
            if (!(max > min) || !(max > 0) || double.IsInfinity(max)) return levels;
            // Lines for very low values would crowd round the dark corners, but 0.5 and 1 lx matter in emergency lighting
            double least = Math.Max(min, max <= 100 ? Math.Min(max / 100, 0.499) : max / 100);
            bool Fits(double l) => l > least * (1 + 1e-9) && l < max * (1 - 1e-9) && !levels.Any(q => Math.Abs(q - l) < l * 1e-6);
            int first = (int)Math.Floor(Math.Log10(Math.Max(least, max * 1e-6))), last = (int)Math.Floor(Math.Log10(max));
            foreach (double[] row in Rows)
            {
                var fits = new List<double>();
                for (int k = first; k <= last; k++) fits.AddRange(row.Select(d => Math.Round(d * Math.Pow(10, k), 9)).Where(Fits));
                levels.AddRange(fits.OrderByDescending(l => l).Take(Count - levels.Count));
                if (levels.Count >= Count) break;
            }
            // A nearly even room: finer steps, as long as they do not become too many
            for (double step = Math.Pow(10, last) * 0.2; levels.Count < 3 && step > max * 1e-4; step = Finer(step))
            {
                var fits = new List<double>();
                for (double i = Math.Ceiling(least / step); i * step < max && fits.Count <= Count; i++)
                    if (Fits(Math.Round(i * step, 9))) fits.Add(Math.Round(i * step, 9));
                if (fits.Count == 0) continue;
                if (levels.Count + fits.Count > Count) break;
                levels.AddRange(fits);
            }
            levels.Sort();
            return levels;
        }

        // 0.2, 0.1, 0.05, 0.02 ...
        static double Finer(double step)
        {
            double digit = step / Math.Pow(10, Math.Floor(Math.Log10(step) + 1e-9));
            return digit > 4 ? step * 0.4 : step * 0.5;
        }

        /// <summary>A level as written on its line: 0.5, 2.0, 7.5, 150.</summary>
        public static string Label(double level) =>
            level.ToString(level >= 10 ? "0.##" : Math.Abs(level * 10 - Math.Round(level * 10)) < 1e-6 ? "0.0" : "0.0##", CultureInfo.InvariantCulture);
    }
}
