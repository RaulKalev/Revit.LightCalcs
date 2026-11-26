using System.Collections.Generic;
using LightCalcs.Domain;

namespace LightCalcs.Tests
{
    /// <summary>
    /// Builds made-up results of <see cref="ResultQuantity.SyntheticTest"/> (one value per point), in the shape an
    /// engine writes them. Test data only: never a lighting result.
    /// </summary>
    internal static class TestResults
    {
        public static ReceiverResult Point(Vec3 position, double value, int index = 0, int room = -1) =>
            new ReceiverResult { ReceiverIndex = index, Position = position, RoomIndex = room, Values = new[] { value } };

        /// <summary>An output holding <paramref name="results"/> as the synthetic quantity, with its summary.</summary>
        public static CalculationJobOutput Output(List<ReceiverResult> results, List<RoomPolygon> rooms = null)
        {
            var o = new CalculationJobOutput
            {
                Engine = "synthetic-test",
                Quantities = new List<ResultQuantity> { ResultQuantity.SyntheticTest },
                Results = results,
                ReceiverCount = results.Count,
                Rooms = rooms ?? new List<RoomPolygon>()
            };
            o.ComputeSummaries();
            return o;
        }

        public static double Get(this ReceiverResult r) => r.ValueAt(0);

        public static void Set(this ReceiverResult r, double value) => r.Values[0] = value;
    }
}
