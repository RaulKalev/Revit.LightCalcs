using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LightCalcs.Photometry
{
    /// <summary>
    /// Reads IES LM-63 files (1986, 1991, 1995, 2002 and 2019 headers), type C photometry only. Types A and B, which
    /// floodlights and car headlamps use, have other axes and are refused instead of being read as C-planes.
    /// </summary>
    public sealed class IesReader : IPhotometricFileReader
    {
        const double MetresPerFoot = 0.3048;

        public PhotometricFormat Format => PhotometricFormat.Ies;
        public IReadOnlyList<string> FileExtensions { get; } = new[] { ".ies" };

        public PhotometricData Read(Stream stream, string fileName)
        {
            List<string> lines = PhotometricText.ReadLines(stream);
            var data = new PhotometricData
            {
                Unit = IntensityUnit.Candela,
                C0Orientation = C0PlaneOrientation.AlongLength
            };

            int tiltLine = lines.FindIndex(l => l.TrimStart().StartsWith("TILT", StringComparison.OrdinalIgnoreCase) && l.Contains("="));
            if (tiltLine < 0) throw new InvalidDataException("there is no TILT= line, so this is not an IES LM-63 file.");
            ReadHeader(lines, tiltLine, data);

            var numbers = new NumberReader(lines, tiltLine + 1);
            string tilt = lines[tiltLine].Substring(lines[tiltLine].IndexOf('=') + 1).Trim();
            if (tilt.Equals("INCLUDE", StringComparison.OrdinalIgnoreCase))
            {
                numbers.Whole("lamp-to-luminaire geometry");
                int pairs = numbers.Count("number of tilt angles");
                data.TiltAnglesDeg = numbers.List(pairs, "tilt angle");
                data.TiltFactors = numbers.List(pairs, "tilt factor");
                data.Warnings.Add("The file has output factors for a tilted luminaire (TILT=INCLUDE); they are not applied.");
            }
            else if (!tilt.Equals("NONE", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"the tilt data is in a separate file ('{tilt}'), which is not supported.");
            }

            int lampCount = numbers.Whole("number of lamps");
            double lumens = numbers.Next("lumens per lamp");
            data.IntensityMultiplier = numbers.Next("candela multiplier");
            int gammaCount = numbers.Count("number of vertical angles");
            int planeCount = numbers.Count("number of horizontal angles");
            int type = numbers.Whole("photometric type");
            int units = numbers.Whole("units type");
            double width = numbers.Next("luminous width");
            double length = numbers.Next("luminous length");
            double height = numbers.Next("luminous height");
            data.BallastFactor = numbers.Next("ballast factor");
            double secondFactor = numbers.Next("ballast-lamp factor");
            double watts = numbers.Next("input watts");

            if (type == 2 || type == 3)
                throw new InvalidDataException($"it holds type {(type == 2 ? "B" : "A")} photometry; only type C is supported.");
            if (type != 1) throw new InvalidDataException($"the photometric type is {type}; it must be 1 (type C).");
            if (units != 1 && units != 2) throw new InvalidDataException($"the units type is {units}; it must be 1 (feet) or 2 (metres).");

            data.LampCount = lampCount;
            // -1 marks absolute photometry
            data.IsAbsolute = lumens < 0;
            data.RatedLumensPerLamp = data.IsAbsolute ? 0 : lumens;
            if (watts > 0) data.InputPowerW = watts;

            // The second field is a photometric factor up to 1995, "future use" in 2002 and a file generation code in 2019
            if (!IsVersionWithoutBallastLampFactor(data.FormatVersion))
                data.BallastLampFactor = secondFactor;
            else if (data.FormatVersion.Contains("2002") && secondFactor != 1)
                data.Warnings.Add(PhotometricText.Format("The field that LM-63-2002 reserves for future use is {0} instead of 1; it is not applied.", secondFactor));

            SetOpening(data, width, length, height, units == 1 ? MetresPerFoot : 1.0);

            data.GammaAnglesDeg = numbers.List(gammaCount, "vertical angle");
            data.CPlaneAnglesDeg = numbers.List(planeCount, "horizontal angle");
            data.Symmetry = SymmetryOf(data.CPlaneAnglesDeg);
            numbers.Need((long)gammaCount * planeCount, "candela values");
            for (int c = 0; c < planeCount; c++) data.Intensities.Add(numbers.List(gammaCount, "candela value"));

            if (numbers.Remaining > 0)
                data.Warnings.Add($"The file has {numbers.Remaining} more values than it declares; they are ignored.");
            return data;
        }

        static bool IsVersionWithoutBallastLampFactor(string version) =>
            version.StartsWith("IES:", StringComparison.OrdinalIgnoreCase) || version.Contains("2002") || version.Contains("2019");

        static void ReadHeader(List<string> lines, int tiltLine, PhotometricData data)
        {
            string lastKey = null;
            for (int i = 0; i < tiltLine; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0) continue;
                if (i == 0 && line.StartsWith("IES", StringComparison.OrdinalIgnoreCase))
                {
                    data.FormatVersion = line.ToUpperInvariant();
                    continue;
                }

                int close = line.IndexOf(']');
                string key, value;
                if (line[0] == '[' && close > 1)
                {
                    key = line.Substring(1, close - 1).Trim().ToUpperInvariant();
                    value = line.Substring(close + 1).Trim();
                    if (key == "MORE") key = lastKey ?? "DESCRIPTION";   // continues the keyword before it
                }
                else
                {
                    key = "DESCRIPTION";                                 // free text, as in files before 1991
                    value = line;
                }
                lastKey = key;
                data.Metadata[key] = data.Metadata.TryGetValue(key, out string before) && before.Length > 0 ? before + "\n" + value : value;
            }
        }

        /// <summary>
        /// The luminous opening. Negative sizes mark round shapes: a circle is width = length = -diameter (2002 on) or
        /// width = -diameter with length 0 (before).
        /// </summary>
        static void SetOpening(PhotometricData data, double w, double l, double h, double toMetres)
        {
            LuminousShape shape;
            if (w == 0 && l == 0 && h == 0) shape = LuminousShape.Point;
            else if (h < 0) shape = LuminousShape.Other;
            else if (w < 0 && l == 0) { shape = LuminousShape.Circular; l = w; }
            else if (w < 0 && l < 0) shape = Math.Abs(w - l) < 1e-6 ? LuminousShape.Circular : LuminousShape.Elliptical;
            else if (w < 0 || l < 0) shape = LuminousShape.Other;
            else shape = LuminousShape.Rectangular;

            data.LuminousShape = shape;
            data.LuminousWidthM = Math.Abs(w) * toMetres;
            data.LuminousLengthM = Math.Abs(l) * toMetres;
            data.LuminousHeightM = Math.Abs(h) * toMetres;
        }

        /// <summary>In LM-63 the first and last horizontal angle declare the symmetry.</summary>
        static PhotometricSymmetry SymmetryOf(List<double> planes)
        {
            double first = planes[0], last = planes[planes.Count - 1];
            bool Near(double a, double b) => Math.Abs(a - b) <= PhotometricData.AngleToleranceDeg;
            if (planes.Count == 1 && Near(first, 0)) return PhotometricSymmetry.Rotational;
            if (Near(first, 0) && Near(last, 90)) return PhotometricSymmetry.AboutBothPlanes;
            if (Near(first, 0) && Near(last, 180)) return PhotometricSymmetry.AboutC0C180;
            if (Near(first, 90) && Near(last, 270)) return PhotometricSymmetry.AboutC90C270;
            return PhotometricSymmetry.None;   // Validate refuses it when the planes do not cover the full circle
        }

        /// <summary>The numbers after the TILT line: free format, split by blanks, commas and line ends.</summary>
        sealed class NumberReader
        {
            readonly List<KeyValuePair<string, int>> _tokens = new List<KeyValuePair<string, int>>();
            int _next;

            public NumberReader(List<string> lines, int firstLine)
            {
                for (int i = firstLine; i < lines.Count; i++)
                    foreach (string t in lines[i].Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries))
                        _tokens.Add(new KeyValuePair<string, int>(t, i + 1));
            }

            public int Remaining => _tokens.Count - _next;

            public void Need(long count, string what)
            {
                if (count > Remaining)
                    throw new InvalidDataException($"the file ends too early: {count} {what} expected, {Remaining} found.");
            }

            public double Next(string what)
            {
                if (Remaining == 0) throw new InvalidDataException($"the file ends before the {what}.");
                KeyValuePair<string, int> t = _tokens[_next++];
                if (!PhotometricText.TryNumber(t.Key, out double v))
                    throw new InvalidDataException($"line {t.Value}: '{t.Key}' is not a number ({what}).");
                return v;
            }

            public int Whole(string what)
            {
                double v = Next(what);
                if (v != Math.Floor(v) || Math.Abs(v) > 1e6)
                    throw new InvalidDataException(PhotometricText.Format("the {0} is {1}; it must be a whole number.", what, v));
                return (int)v;
            }

            public int Count(string what)
            {
                int n = Whole(what);
                if (n < 1) throw new InvalidDataException($"the {what} is {n}; it must be at least 1.");
                return n;
            }

            public List<double> List(int count, string what)
            {
                Need(count, what + "s");
                return Enumerable.Range(0, count).Select(_ => Next(what)).ToList();
            }
        }
    }
}
