using System.Globalization;

namespace LightCalcs.Domain
{
    /// <summary>
    /// Numbers as typed in the number fields. Both "0.5" and "0,5" are one half, whatever the Windows region: read as a
    /// thousands separator, the comma would silently make it 5.
    /// </summary>
    public static class NumberInput
    {
        public static bool TryParse(string text, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            return double.TryParse(text.Trim().Replace(',', '.'),
                       NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
                && !double.IsNaN(value) && !double.IsInfinity(value);
        }

        public static string Format(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
    }
}
