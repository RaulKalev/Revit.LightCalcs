using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace LightCalcs.Photometry
{
    /// <summary>Shared low-level text handling of the photometric file readers.</summary>
    internal static class PhotometricText
    {
        /// <summary>Photometric files are a few hundred kB at most; anything far larger is not one.</summary>
        const int MaxBytes = 32 * 1024 * 1024;

        /// <summary>
        /// All lines of the stream. The formats name no encoding: UTF-8 when the bytes are valid UTF-8, otherwise
        /// Latin-1, which older luminaire databases write.
        /// </summary>
        public static List<string> ReadLines(Stream stream)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            byte[] bytes;
            using (var copy = new MemoryStream())
            {
                var buffer = new byte[81920];
                int n;
                while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    copy.Write(buffer, 0, n);
                    if (copy.Length > MaxBytes) throw new InvalidDataException("the file is too large to be a photometric file.");
                }
                bytes = copy.ToArray();
            }

            string text;
            try { text = new UTF8Encoding(false, true).GetString(bytes); }
            catch (ArgumentException) { text = Encoding.GetEncoding(28591).GetString(bytes); }
            text = text.TrimStart('\uFEFF').TrimEnd('\u001A', '\0');   // byte order mark; DOS end-of-file mark
            if (text.Trim().Length == 0) throw new InvalidDataException("the file is empty.");
            return new List<string>(text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'));
        }

        /// <summary>A finite number with a decimal point.</summary>
        public static bool TryNumber(string token, out double value) =>
            double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
            !double.IsNaN(value) && !double.IsInfinity(value);

        /// <summary>A whole number, also when written as "24.0".</summary>
        public static bool TryWhole(string token, out int value)
        {
            value = 0;
            if (!TryNumber(token, out double d) || d != Math.Floor(d) || Math.Abs(d) > 1e6) return false;
            value = (int)d;
            return true;
        }

        public static string Format(string format, params object[] args) => string.Format(CultureInfo.InvariantCulture, format, args);
    }
}
