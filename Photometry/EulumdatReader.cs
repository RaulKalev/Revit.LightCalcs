using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LightCalcs.Photometry
{
    /// <summary>
    /// Reads EULUMDAT (.ldt) files. The first 26 lines are fixed; the lamp sets, the direct ratios, the angles and the
    /// intensities follow. Accepts a decimal comma, which some national exports write.
    /// </summary>
    public sealed class EulumdatReader : IPhotometricFileReader
    {
        const int FixedLines = 26;
        const int LampFields = 6;
        const int DirectRatios = 10;

        public PhotometricFormat Format => PhotometricFormat.Eulumdat;
        public IReadOnlyList<string> FileExtensions { get; } = new[] { ".ldt" };

        public PhotometricData Read(Stream stream, string fileName)
        {
            List<string> lines = PhotometricText.ReadLines(stream);
            if (lines.Count < FixedLines) throw new InvalidDataException("the file ends inside the header, so this is not a EULUMDAT file.");

            int isym = Whole(lines, 3, "symmetry");
            int mc = Whole(lines, 4, "number of C-planes");
            int ng = Whole(lines, 6, "number of intensities per C-plane");
            if (isym < 0 || isym > 4) throw new InvalidDataException($"the symmetry is {isym}; it must be 0 to 4.");
            if (mc < 1 || ng < 1) throw new InvalidDataException("the number of C-planes and of intensities per plane must be at least 1.");

            var data = new PhotometricData
            {
                Unit = IntensityUnit.CandelaPerKilolumen,
                C0Orientation = C0PlaneOrientation.AcrossLength,
                DownwardFluxFractionPercent = Optional(lines, 22, "downward flux fraction"),
                LightOutputRatioPercent = Optional(lines, 23, "light output ratio"),
                MeasurementTiltDeg = Optional(lines, 25, "tilt during measurement") ?? 0
            };
            ReadMetadata(lines, data);
            ReadOpening(lines, data);

            double factor = Optional(lines, 24, "conversion factor") ?? 0;
            if (factor == 0)
            {
                factor = 1;
                data.Warnings.Add("The conversion factor for the intensities is not set; the intensities are used as they are.");
            }
            else if (factor != 1)
            {
                data.Warnings.Add(PhotometricText.Format("The intensities are multiplied by the file's conversion factor {0}.", factor));
            }
            data.IntensityMultiplier = factor;
            if (data.MeasurementTiltDeg != 0)
                data.Warnings.Add(PhotometricText.Format("The luminaire was measured with a tilt of {0}°; the intensities are not corrected for it.", data.MeasurementTiltDeg));

            int sets = Whole(lines, 26, "number of lamp sets");
            if (sets < 1) throw new InvalidDataException($"the number of lamp sets is {sets}; it must be at least 1.");
            if (lines.Count < FixedLines + (long)sets * LampFields) throw new InvalidDataException("the file ends inside the lamp sets.");
            ReadLampSets(lines, sets, data);
            ReadDistribution(lines, FixedLines + sets * LampFields, isym, mc, ng, data);
            return data;
        }

        static void ReadMetadata(List<string> lines, PhotometricData data)
        {
            void Keep(string key, int line)
            {
                string v = lines[line - 1].Trim();
                if (v.Length > 0) data.Metadata[key] = v;
            }
            Keep("MANUFAC", 1); Keep("TEST", 8); Keep("LUMINAIRE", 9); Keep("LUMCAT", 10); Keep("FILENAME", 11); Keep("DATE", 12);
        }

        static void ReadOpening(List<string> lines, PhotometricData data)
        {
            double length = Optional(lines, 16, "length of the luminous area") ?? 0;
            double width = Optional(lines, 17, "width of the luminous area") ?? 0;
            double height = 0;
            for (int line = 18; line <= 21; line++)   // the C0, C90, C180 and C270 sides
                height = Math.Max(height, Optional(lines, line, "height of the luminous area") ?? 0);
            if (length < 0 || width < 0) throw new InvalidDataException("the luminous area has a negative size.");

            if (length == 0 && width == 0) data.LuminousShape = LuminousShape.Point;
            else if (width == 0) { data.LuminousShape = LuminousShape.Circular; width = length; }   // width 0 = the length is a diameter
            else data.LuminousShape = LuminousShape.Rectangular;
            data.LuminousLengthM = length / 1000.0;
            data.LuminousWidthM = width / 1000.0;
            data.LuminousHeightM = height / 1000.0;

            // The luminaire's own size is only shown, so a wrong one does not spoil the file
            double Size(int line) => PhotometricText.TryNumber(Dot(lines[line - 1].Trim()), out double mm) && mm > 0 ? mm / 1000.0 : 0;
            data.HousingLengthM = Size(13);
            data.HousingWidthM = Size(14);
            data.HousingHeightM = Size(15);
        }

        /// <summary>
        /// Each set has six values, one per line. The format description lists them field by field (all counts, then all
        /// types, ...), but files with the sets one after the other exist too, so the layout whose numbers fit is taken.
        /// </summary>
        static void ReadLampSets(List<string> lines, int sets, PhotometricData data)
        {
            List<PhotometricLampSet> byField = LampSets(lines, sets, (set, field) => field * sets + set);
            List<PhotometricLampSet> bySet = sets == 1 ? null : LampSets(lines, sets, (set, field) => set * LampFields + field);
            if (byField == null && bySet == null)
                throw new InvalidDataException("the lamp sets cannot be read: each needs a lamp count, a flux and a power as numbers.");
            if (byField != null && bySet != null)
                throw new InvalidDataException("the lamp sets can be read in two ways, so the lamp flux is not certain.");

            data.LampSets = byField ?? bySet;
            PhotometricLampSet first = data.LampSets[0];
            data.LampCount = first.LampCount;
            data.RatedLumensPerLamp = first.TotalFluxLm / first.LampCount;
            data.IsAbsolute = first.IsAbsolute;
            data.InputPowerW = first.PowerW;
            if (sets > 1) data.Warnings.Add($"The file has {sets} lamp sets; the first one is used.");
        }

        /// <summary>The sets in one layout, or null when a value that must be a number is not.</summary>
        static List<PhotometricLampSet> LampSets(List<string> lines, int sets, Func<int, int, int> offset)
        {
            var result = new List<PhotometricLampSet>();
            for (int s = 0; s < sets; s++)
            {
                string Field(int f) => lines[FixedLines + offset(s, f)].Trim();
                if (!PhotometricText.TryWhole(Dot(Field(0)), out int count) || count == 0) return null;
                if (!PhotometricText.TryNumber(Dot(Field(2)), out double flux) || flux < 0) return null;
                double watts = 0;
                if (Field(5).Length > 0 && !PhotometricText.TryNumber(Dot(Field(5)), out watts)) return null;
                result.Add(new PhotometricLampSet
                {
                    LampCount = Math.Abs(count),
                    IsAbsolute = count < 0,
                    LampType = Field(1),
                    TotalFluxLm = flux,
                    ColorTemperature = Field(3),
                    ColorRendering = Field(4),
                    PowerW = watts > 0 ? watts : (double?)null
                });
            }
            return result;
        }

        static void ReadDistribution(List<string> lines, int start, int isym, int mc, int ng, PhotometricData data)
        {
            if ((isym == 2 && mc % 2 != 0) || (isym >= 3 && mc % 4 != 0))
                throw new InvalidDataException($"{mc} C-planes do not fit the declared symmetry ({isym}).");
            int stored = isym == 0 ? mc : isym == 1 ? 1 : isym == 4 ? mc / 4 + 1 : mc / 2 + 1;
            long needed = mc + ng + (long)stored * ng;

            // The direct ratios are not used. They normally take a line each, but may be blank or share a line.
            List<string> all = Tokens(lines, start);
            List<string> afterTen = Tokens(lines, start + DirectRatios);
            List<string> t;
            if (all.Count == needed + DirectRatios) t = all.Skip(DirectRatios).ToList();
            else if (afterTen.Count >= needed) t = afterTen;
            else if (all.Count > needed + DirectRatios) t = all.Skip(DirectRatios).ToList();
            else throw new InvalidDataException($"the file ends too early: {needed} angles and intensities expected, {afterTen.Count} found.");
            if (t.Count > needed)
                data.Warnings.Add($"The file has {t.Count - needed} more values than it declares; they are ignored.");

            int next = 0;
            List<double> Take(int count, string what) => Enumerable.Range(0, count).Select(_ =>
            {
                string token = t[next++];
                if (!PhotometricText.TryNumber(token, out double v)) throw new InvalidDataException($"'{token}' is not a number ({what}).");
                return v;
            }).ToList();

            List<double> planes = Take(mc, "C-plane angle");
            data.GammaAnglesDeg = Take(ng, "gamma angle");
            for (int c = 0; c < stored; c++) data.Intensities.Add(Take(ng, "intensity"));

            switch (isym)
            {
                case 0:
                    data.Symmetry = PhotometricSymmetry.None;
                    data.CPlaneAnglesDeg = planes;
                    break;
                case 1:
                    data.Symmetry = PhotometricSymmetry.Rotational;
                    data.CPlaneAnglesDeg = new List<double> { 0 };
                    break;
                case 2:
                case 4:
                    data.Symmetry = isym == 2 ? PhotometricSymmetry.AboutC0C180 : PhotometricSymmetry.AboutBothPlanes;
                    data.CPlaneAnglesDeg = planes.Take(stored).ToList();
                    break;
                case 3:
                    // Stored from C270 through C0 to C90. The mirror image of plane C is 180 - C, which gives the same
                    // half as C90 to C270 in ascending order.
                    data.Symmetry = PhotometricSymmetry.AboutC90C270;
                    data.CPlaneAnglesDeg = Enumerable.Range(0, stored).Select(i =>
                    {
                        double c = planes[(3 * mc / 4 + i) % mc];
                        return 180 - (c > 180 ? c - 360 : c);
                    }).Reverse().ToList();
                    data.Intensities.Reverse();
                    break;
            }
        }

        static List<string> Tokens(List<string> lines, int start) =>
            lines.Skip(start).SelectMany(l => l.Split(new[] { ' ', '\t', ';' }, StringSplitOptions.RemoveEmptyEntries)).Select(Dot).ToList();

        static string Dot(string s) => s.Replace(',', '.');

        /// <summary>A number that may be blank in the file. <paramref name="line"/> counts from 1, as in the format description.</summary>
        static double? Optional(List<string> lines, int line, string what)
        {
            string s = lines[line - 1].Trim();
            if (s.Length == 0) return null;
            if (!PhotometricText.TryNumber(Dot(s), out double v))
                throw new InvalidDataException($"line {line}: '{s}' is not a number ({what}).");
            return v;
        }

        static int Whole(List<string> lines, int line, string what)
        {
            string s = lines[line - 1].Trim();
            if (!PhotometricText.TryWhole(Dot(s), out int v))
                throw new InvalidDataException($"line {line}: '{s}' is not a whole number ({what}).");
            return v;
        }
    }
}
