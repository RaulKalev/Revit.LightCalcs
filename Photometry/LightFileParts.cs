using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LightCalcs.Photometry
{
    /// <summary>
    /// A luminaire with several light parts, such as a pendant that lights up and down, can have a light file for each part.
    /// The type then names all of them in one text, with a <see cref="Separator"/> no file name can hold, and
    /// <see cref="PhotometryLibrary.Load"/> gives their light together. The same file twice means two equal parts.
    /// </summary>
    public static class LightFileParts
    {
        public const char Separator = '|';

        /// <summary>The files a type names, in order; one for most luminaires, none for an empty text.</summary>
        public static List<string> Split(string path) =>
            (path ?? "").Split(Separator).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();

        public static string Join(IEnumerable<string> paths) => string.Join(Separator.ToString(), paths);

        public static bool IsSeveral(string path) => (path ?? "").IndexOf(Separator) >= 0;

        /// <summary>The first file: the one that says what product it is.</summary>
        public static string First(string path) => IsSeveral(path) ? Split(path).FirstOrDefault() ?? "" : path ?? "";

        /// <summary>The files' names without their folders, "a.ldt + b.ldt" or "2 × a.ldt"; a Windows path is understood anywhere.</summary>
        public static string Names(string path) => string.Join(" + ", Split(path).Select(p => p.Substring(p.LastIndexOfAny(new[] { '\\', '/' }) + 1))
            .GroupBy(n => n).Select(g => g.Count() > 1 ? $"{g.Count()} × {g.Key}" : g.Key));

        /// <summary>
        /// Files beside the chosen one that are named as its next parts ("Name (2).ldt", as DIALux and the makers' downloads
        /// have them) and are of the same product, but are not chosen. It can also be only a copy: the user decides.
        /// </summary>
        public static List<string> NotChosenBeside(string path)
        {
            var found = new List<string>();
            List<string> chosen = Split(path);
            if (chosen.Count != 1) return found;                          // several: the user has been here
            string ext, dir, name;
            try { ext = Path.GetExtension(chosen[0]); dir = Path.GetDirectoryName(chosen[0]) ?? ""; name = Path.GetFileNameWithoutExtension(chosen[0]); }
            catch (ArgumentException) { return found; }
            for (int i = 1; i <= 3; i++)
                if (name.EndsWith($" ({i})", StringComparison.Ordinal)) { name = name.Substring(0, name.Length - 4); break; }
            string product = null;
            foreach (string other in new[] { name, name + " (1)", name + " (2)", name + " (3)" }.Select(n => Path.Combine(dir, n + ext)))
            {
                if (string.Equals(other, chosen[0], StringComparison.OrdinalIgnoreCase) || !File.Exists(other)) continue;
                product = product ?? Product(chosen[0]);
                if (product.Length > 0 && product == Product(other)) found.Add(other);
            }
            return found;
        }

        static string Product(string path)
        {
            PhotometricData d = PhotometryLibrary.Load(path).Distribution == null ? null : PhotometryLibrary.Load(path).Result.Data;
            return d != null && d.Metadata.TryGetValue("LUMINAIRE", out string name) ? name.Trim() : "";
        }

        static bool IsSameLight(PhotometricData a, PhotometricData b) =>
            ReferenceEquals(a, b) ||
            a.GammaAnglesDeg.SequenceEqual(b.GammaAnglesDeg) && a.IntensityScale == b.IntensityScale && a.Unit == b.Unit &&
            a.RatedLumensPerLamp * a.LampCount == b.RatedLumensPerLamp * b.LampCount &&
            a.LuminousLengthM == b.LuminousLengthM && a.LuminousWidthM == b.LuminousWidthM &&
            a.Intensities.Count == b.Intensities.Count && a.Intensities.Zip(b.Intensities, (x, y) => x.SequenceEqual(y)).All(same => same);

        /// <summary>
        /// The light of all parts as one distribution, in candela, as if they shone from one place; the engine puts equal parts
        /// where they are (<see cref="PhotometricData.EqualParts"/>). Null with a <paramref name="problem"/> when the files do not go together.
        /// </summary>
        internal static PhotometricData Combine(IReadOnlyList<PhotometricData> parts, out string problem)
        {
            problem = null;
            PhotometricData first = parts[0];
            // The formats turn C0 differently, so the parts would lie across each other
            if (parts.Any(p => p.C0Orientation != first.C0Orientation))
            {
                problem = "The light parts are in different formats. Choose IES files or LDT files for all of them.";
                return null;
            }

            var light = parts.Select(p => new LightDistribution(p)).ToList();
            bool alike = parts.All(p => p.Symmetry == first.Symmetry && p.CPlaneAnglesDeg.SequenceEqual(first.CPlaneAnglesDeg));
            List<double> planes = alike ? first.CPlaneAnglesDeg.ToList()
                : parts.SelectMany(p => p.CPlaneAnglesDeg).Concat(Enumerable.Range(0, 72).Select(i => i * 5.0)).Where(c => c < 360).Distinct().OrderBy(c => c).ToList();
            List<double> gammas = parts.SelectMany(p => p.GammaAnglesDeg).Distinct().OrderBy(g => g).ToList();
            double? power = parts.All(p => p.InputPowerW > 0) ? parts.Sum(p => p.InputPowerW) : null;
            double rated = parts.Sum(p => p.RatedLumensPerLamp * p.LampCount);

            var all = new PhotometricData
            {
                SourceFormat = first.SourceFormat, FormatVersion = first.FormatVersion, FileName = string.Join(" + ", parts.Select(p => p.FileName)),
                CPlaneAnglesDeg = planes, GammaAnglesDeg = gammas,
                Intensities = planes.Select(c => gammas.Select(g => light.Sum(l => l.IntensityAt(c, g))).ToList()).ToList(),
                Unit = IntensityUnit.Candela, RatedLumensPerLamp = rated, IsAbsolute = first.IsAbsolute, InputPowerW = power,
                Symmetry = alike ? first.Symmetry : PhotometricSymmetry.None,
                C0Orientation = first.C0Orientation, LuminousShape = first.LuminousShape,
                LuminousWidthM = parts.Max(p => p.LuminousWidthM), LuminousLengthM = parts.Max(p => p.LuminousLengthM), LuminousHeightM = parts.Max(p => p.LuminousHeightM),
                HousingLengthM = parts.Max(p => p.HousingLengthM), HousingWidthM = parts.Max(p => p.HousingWidthM), HousingHeightM = parts.Max(p => p.HousingHeightM),
                EqualParts = alike && parts.All(p => IsSameLight(p, first)) ? parts.Count : 1,
                Metadata = new Dictionary<string, string>(first.Metadata), Warnings = parts.SelectMany(p => p.Warnings).Distinct().ToList()
            };
            if (first.LampSets.Count > 0)
            {
                PhotometricLampSet s = first.LampSets[0];
                all.LampSets.Add(new PhotometricLampSet
                {
                    LampCount = s.LampCount, LampType = s.LampType, ColorTemperature = s.ColorTemperature, ColorRendering = s.ColorRendering, IsAbsolute = s.IsAbsolute,
                    TotalFluxLm = rated, PowerW = power
                });
            }
            return all;
        }
    }
}
