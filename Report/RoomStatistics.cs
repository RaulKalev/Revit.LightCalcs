using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Visualization;

namespace LightCalcs.Report
{
    /// <summary>Distribution of one result quantity over a set of receivers.</summary>
    public class ModeStatistics
    {
        public ResultQuantity Mode { get; set; }
        public int Count { get; set; }

        /// <summary>Arithmetic mean of the values.</summary>
        public double Mean { get; set; }
        public double Min { get; set; }
        public double Max { get; set; }

        /// <summary>Max − min.</summary>
        public double Spread => Max - Min;

        public double P10 { get; set; }
        public double Median { get; set; }
        public double P90 { get; set; }

        /// <summary>Population standard deviation.</summary>
        public double StdDev { get; set; }

        /// <summary>Uniformity U0 = min / mean; NaN when the mean is not positive.</summary>
        public double UniformityMinToMean() => Mean > 0 ? Min / Mean : double.NaN;

        /// <summary>Max / min ratio; +∞ when the minimum is not positive, NaN without values.</summary>
        public double MaxToMinRatio() => Count == 0 ? double.NaN : Min > 0 ? Max / Min : double.PositiveInfinity;
    }

    /// <summary>Per-room numbers of one calculated job: geometry and result statistics.</summary>
    public class RoomStatistics
    {
        /// <summary>Index into the job's rooms; -1 for receivers that lie in no room.</summary>
        public int RoomIndex { get; set; }
        public string Name { get; set; } = "";

        public double AreaM2 { get; set; }
        public double CeilingHeightM { get; set; }
        public double VolumeM3 { get; set; }
        public double EnclosureRatio { get; set; } = 1.0;

        public int ReceiverCount { get; set; }

        /// <summary>Luminaires whose position lies in this room.</summary>
        public int LuminaireCount { get; set; }

        /// <summary>UGR by the tabular method (<see cref="TabularGlare"/>), not rounded; null for emergency lighting and when it cannot be calculated.</summary>
        public double? TabularUgr { get; set; }

        /// <summary>Cylindrical illuminance and the light on walls and ceiling; null for emergency lighting and in older results.</summary>
        public RoomLight Light { get; set; }

        public Dictionary<ResultQuantity, ModeStatistics> Modes { get; set; } =
            new Dictionary<ResultQuantity, ModeStatistics>();

        /// <summary>
        /// Receivers per category, for every quantity of the job with categories (<see cref="QuantityInfo.CategoryLimits"/>).
        /// </summary>
        public Dictionary<ResultQuantity, int[]> CategoryCounts { get; set; } = new Dictionary<ResultQuantity, int[]>();

        /// <summary>Indices into the job output's results of this room's receivers.</summary>
        public List<int> ResultIndices { get; set; } = new List<int>();

        public ModeStatistics this[ResultQuantity mode] =>
            Modes.TryGetValue(mode, out ModeStatistics s) ? s : null;
    }

    /// <summary>Computes <see cref="RoomStatistics"/> from a job's input and output. Revit-free.</summary>
    public static class RoomStatisticsCalculator
    {
        /// <summary>
        /// The room of a result: its recorded room index, else (results written before rooms were recorded) the
        /// first room that contains it, else -1.
        /// </summary>
        public static int RoomOf(ReceiverResult r, IList<RoomPolygon> rooms)
        {
            if (rooms == null || rooms.Count == 0) return -1;
            if (r.RoomIndex >= 0 && r.RoomIndex < rooms.Count) return r.RoomIndex;
            var p = new Vec2(r.Position.X, r.Position.Y);
            for (int i = 0; i < rooms.Count; i++)
                if (rooms[i].ContainsPoint(p)) return i;
            return -1;
        }

        /// <summary>
        /// One entry per room that has receivers, in the job's room order, then one for receivers in no room
        /// (named <paramref name="outsideName"/>) if there are any.
        /// </summary>
        public static List<RoomStatistics> Compute(CalculationJobInput input, CalculationJobOutput output,
            string outsideName = "Outside rooms")
        {
            var rooms = output?.Rooms != null && output.Rooms.Count > 0 ? output.Rooms : input?.Rooms ?? new List<RoomPolygon>();
            var results = output?.Results ?? new List<ReceiverResult>();

            var byRoom = new Dictionary<int, List<int>>();
            for (int i = 0; i < results.Count; i++)
            {
                int ri = RoomOf(results[i], rooms);
                if (!byRoom.TryGetValue(ri, out List<int> list)) byRoom[ri] = list = new List<int>();
                list.Add(i);
            }

            var stats = new List<RoomStatistics>();
            foreach (int ri in byRoom.Keys.OrderBy(k => k < 0 ? int.MaxValue : k))
            {
                List<int> idx = byRoom[ri];
                RoomPolygon room = ri >= 0 ? rooms[ri] : null;
                double h = room != null && room.CeilingHeightM > 0.5 ? room.CeilingHeightM : RoomPolygon.DefaultCeilingHeightM;
                var s = new RoomStatistics
                {
                    RoomIndex = ri,
                    Name = room?.Name ?? outsideName,
                    AreaM2 = room?.EffectiveAreaM2 ?? 0,
                    CeilingHeightM = h,
                    VolumeM3 = (room?.EffectiveAreaM2 ?? 0) * h,
                    EnclosureRatio = room?.EnclosureRatio ?? 0,
                    ReceiverCount = idx.Count,
                    ResultIndices = idx
                };
                if (room != null && input?.Sources != null)
                    s.LuminaireCount = input.Sources.Count(src => room.ContainsLuminairePosition(src.Position));
                if (En12464.Applies(output)) s.TabularUgr = TabularGlare.OfRoom(input, room);
                s.Light = output?.RoomLights?.FirstOrDefault(l => l.RoomIndex == ri);

                // Every quantity the job produced, in the job's order
                var quantities = output?.Quantities ?? new List<ResultQuantity>();
                for (int k = 0; k < quantities.Count; k++)
                {
                    ResultQuantity q = quantities[k];
                    int col = k;
                    s.Modes[q] = ForValues(q, idx.Select(i => results[i].ValueAt(col)));
                    QuantityInfo info = QuantityRegistry.IsRegistered(q) ? QuantityRegistry.Get(q) : null;
                    if (info != null && info.HasCategories)
                    {
                        var counts = new int[info.CategoryLimits.Length + 1];
                        foreach (int i in idx)
                        {
                            double v = results[i].ValueAt(col);
                            if (!double.IsNaN(v)) counts[info.CategoryOf(v)]++;
                        }
                        s.CategoryCounts[q] = counts;
                    }
                }
                stats.Add(s);
            }
            return stats;
        }

        /// <summary>Statistics of a set of values; Count = 0 (and NaN numbers) when it is empty.</summary>
        public static ModeStatistics ForValues(ResultQuantity mode, IEnumerable<double> values)
        {
            double[] v = values.Where(x => !double.IsNaN(x) && !double.IsInfinity(x)).ToArray();
            Array.Sort(v);
            var s = new ModeStatistics { Mode = mode, Count = v.Length };
            if (v.Length == 0)
            {
                s.Mean = s.Min = s.Max = s.P10 = s.Median = s.P90 = s.StdDev = double.NaN;
                return s;
            }
            s.Min = v[0];
            s.Max = v[v.Length - 1];
            s.Mean = v.Average();
            double mean = s.Mean;
            s.StdDev = Math.Sqrt(v.Sum(x => (x - mean) * (x - mean)) / v.Length);
            s.P10 = Percentile(v, 0.10);
            s.Median = Percentile(v, 0.50);
            s.P90 = Percentile(v, 0.90);
            return s;
        }

        /// <summary>Linear-interpolated percentile of sorted values (p in 0..1).</summary>
        public static double Percentile(double[] sorted, double p)
        {
            if (sorted.Length == 0) return double.NaN;
            if (sorted.Length == 1) return sorted[0];
            double pos = p * (sorted.Length - 1);
            int lo = (int)Math.Floor(pos);
            int hi = Math.Min(sorted.Length - 1, lo + 1);
            return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
        }

        /// <summary>Share (0..1) of the room's receivers whose value is at least <paramref name="threshold"/>.</summary>
        public static double ShareAtLeast(RoomStatistics room, CalculationJobOutput output, ResultQuantity mode, double threshold)
        {
            if (room.ResultIndices.Count == 0) return double.NaN;
            int k = output.IndexOf(mode);
            int n = room.ResultIndices.Count(i => output.Results[i].ValueAt(k) >= threshold - 1e-9);
            return n / (double)room.ResultIndices.Count;
        }
    }
}
