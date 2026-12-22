using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using LightCalcs.Domain;
using LightCalcs.Photometry;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>
    /// The IES and EULUMDAT readers and the intensity lookup. The files are written here from a known intensity function
    /// (made-up numbers, no real product), so what is read back is compared with the function itself.
    /// </summary>
    public class PhotometricFileTests
    {
        static readonly double[] Gammas = Enumerable.Range(0, 19).Select(i => i * 5.0).ToArray();   // 0–90°

        static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        static double Rad(double deg) => deg * Math.PI / 180;

        static PhotometricReadResult Read(string text, string name, Encoding? encoding = null) =>
            PhotometricFileReaders.CreateDefault().Read(new MemoryStream((encoding ?? new UTF8Encoding(false)).GetBytes(text)), name);

        static PhotometricData Ok(PhotometricReadResult r)
        {
            Assert.True(r.Succeeded, r.Message);
            return r.Data;
        }

        /// <summary>A distribution with exactly the given symmetry and no other.</summary>
        static double Field(PhotometricSymmetry s, double c, double g)
        {
            double x = Math.Cos(Rad(c)), y = Math.Sin(Rad(c)), shape;
            switch (s)
            {
                case PhotometricSymmetry.Rotational: shape = 0; break;
                case PhotometricSymmetry.AboutC0C180: shape = 0.3 * x + 0.2 * x * x; break;       // C = -C
                case PhotometricSymmetry.AboutC90C270: shape = 0.3 * y + 0.2 * y * y; break;      // C = 180 - C
                case PhotometricSymmetry.AboutBothPlanes: shape = 0.4 * x * x; break;
                default: shape = 0.3 * x + 0.15 * y + 0.1 * x * y; break;
            }
            return 200 * Math.Cos(Rad(g)) * (1 + shape * Math.Sin(Rad(g)));
        }

        static double[] Range(double from, double to, double step) =>
            Enumerable.Range(0, (int)Math.Round((to - from) / step) + 1).Select(i => from + i * step).ToArray();

        // ---- writers ---------------------------------------------------------------------------------------------

        static string Ies(double[] planes, double[] gammas, Func<double, double, double> cd, string header = "IESNA:LM-63-2002",
            double lumens = 1000, double multiplier = 1, double ballast = 1, double second = 1, int type = 1, int units = 2,
            string size = "0.6 1.2 0", string tilt = "TILT=NONE", string extra = "")
        {
            var sb = new StringBuilder();
            if (header.Length > 0) sb.Append(header).Append("\r\n");
            sb.Append("[TEST] T-1\r\n[MANUFAC] Example\r\n[MORE] Works\r\n").Append(tilt).Append("\r\n");
            sb.Append($"1 {N(lumens)} {N(multiplier)} {gammas.Length} {planes.Length} {type} {units} {size}\r\n{N(ballast)} {N(second)} 12.5\r\n");
            sb.Append(string.Join(" ", gammas.Select(N))).Append("\r\n").Append(string.Join(" ", planes.Select(N))).Append("\r\n");
            foreach (double c in planes)
            {
                // Values may wrap anywhere
                sb.Append(string.Join(" ", gammas.Take(7).Select(g => N(cd(c, g))))).Append("\r\n ");
                sb.Append(string.Join(", ", gammas.Skip(7).Select(g => N(cd(c, g))))).Append("\r\n");
            }
            return sb.Append(extra).ToString();
        }

        /// <summary>A EULUMDAT file as lines, one value per line.</summary>
        static List<string> Ldt(int isym, int mc, Func<double, double, double> perKlm, string[]? lamps = null, int sets = 1,
            string factor = "1", double[]? gammas = null)
        {
            gammas ??= Gammas;
            double step = 360.0 / mc;
            var l = new List<string>
            {
                "Example Works", "2", isym.ToString(), mc.ToString(), N(step), gammas.Length.ToString(), "5", "R-7", "Test luminaire", "TL-1",
                "test.ldt", "2026-12-22", "1230", "320", "80", "1200", "300", "10", "0", "20", "0", "100", "80", factor, "0", sets.ToString()
            };
            l.AddRange(lamps ?? new[] { "2", "LED", "3000", "4000K", "80", "24.5" });
            l.AddRange(Enumerable.Repeat("0.5", 10));
            l.AddRange(Enumerable.Range(0, mc).Select(i => N(i * step)));
            l.AddRange(gammas.Select(N));
            // The planes the format stores for each symmetry (1-based Mc1 to Mc2 in its description)
            int from = isym == 3 ? 3 * mc / 4 : 0;
            int count = isym == 0 ? mc : isym == 1 ? 1 : isym == 4 ? mc / 4 + 1 : mc / 2 + 1;
            for (int i = 0; i < count; i++)
                foreach (double g in gammas) l.Add(N(perKlm((from + i) % mc * step, g)));
            return l;
        }

        static PhotometricReadResult ReadLdt(IEnumerable<string> lines) => Read(string.Join("\r\n", lines), "test.ldt");

        /// <summary>At the given angles the lookup must return the function, all round the circle.</summary>
        static void AssertMatches(LightDistribution d, PhotometricSymmetry s, double scale)
        {
            for (double c = -90; c <= 450; c += 15)
                foreach (double g in Gammas)
                    Assert.Equal(scale * Field(s, c, g), d.IntensityAt(c, g), 6);
        }

        // ---- IES -------------------------------------------------------------------------------------------------

        [Theory]
        [InlineData(PhotometricSymmetry.Rotational, 0, 0)]
        [InlineData(PhotometricSymmetry.AboutBothPlanes, 0, 90)]
        [InlineData(PhotometricSymmetry.AboutC0C180, 0, 180)]
        [InlineData(PhotometricSymmetry.AboutC90C270, 90, 270)]
        [InlineData(PhotometricSymmetry.None, 0, 360)]
        [InlineData(PhotometricSymmetry.None, 0, 345)]
        public void Ies_EverySymmetry_ReadsBackTheFunction(PhotometricSymmetry s, double from, double to)
        {
            PhotometricData d = Ok(Read(Ies(Range(from, to, 15), Gammas, (c, g) => Field(s, c, g)), "a.IES"));
            Assert.Equal(s, d.Symmetry);
            Assert.Equal(PhotometricFormat.Ies, d.SourceFormat);
            Assert.Equal(C0PlaneOrientation.AlongLength, d.C0Orientation);
            Assert.Empty(d.Warnings);
            AssertMatches(new LightDistribution(d), s, 1);
        }

        [Fact]
        public void Ies_HeaderFactorsAndSizes()
        {
            PhotometricData d = Ok(Read(Ies(new[] { 0.0 }, Gammas, (c, g) => 100, "IESNA:LM-63-1995", multiplier: 2, ballast: 0.9,
                second: 0.95, units: 1, size: "2 4 0.5"), "a.ies"));
            Assert.Equal("IESNA:LM-63-1995", d.FormatVersion);
            Assert.Equal("Example\nWorks", d.Metadata["MANUFAC"]);
            Assert.Equal(1000, d.RatedLumensPerLamp);
            Assert.Equal(12.5, d.InputPowerW);
            Assert.Equal(LuminousShape.Rectangular, d.LuminousShape);
            Assert.Equal(0.6096, d.LuminousWidthM, 9);
            Assert.Equal(1.2192, d.LuminousLengthM, 9);
            Assert.Equal(0.1524, d.LuminousHeightM, 9);
            Assert.Equal(100 * 2 * 0.9 * 0.95, new LightDistribution(d).IntensityAt(0, 0), 9);
        }

        [Theory]
        [InlineData("IESNA:LM-63-2002", 1)]      // reserved field: warned about
        [InlineData("IES:LM-63-2019", 0)]        // file generation code
        public void Ies_LaterVersions_DoNotApplyTheSecondFactor(string header, int warnings)
        {
            PhotometricData d = Ok(Read(Ies(new[] { 0.0 }, Gammas, (c, g) => 100, header, second: 1.1), "a.ies"));
            Assert.Equal(100, new LightDistribution(d).IntensityAt(0, 0), 9);
            Assert.Equal(warnings, d.Warnings.Count);
        }

        [Fact]
        public void Ies_WithoutVersionLine_AbsolutePhotometry()
        {
            PhotometricData d = Ok(Read(Ies(new[] { 0.0 }, Gammas, (c, g) => 50, header: "", lumens: -1), "a.ies"));
            Assert.Equal("", d.FormatVersion);
            Assert.True(d.IsAbsolute);
            Assert.Equal(0, d.RatedLumensPerLamp);
            Assert.Equal(50, new LightDistribution(d).IntensityAt(123, 45), 9);
        }

        [Theory]
        [InlineData("0 0 0", LuminousShape.Point, 0, 0)]
        [InlineData("-0.2 -0.2 0", LuminousShape.Circular, 0.2, 0.2)]
        [InlineData("-0.2 0 0", LuminousShape.Circular, 0.2, 0.2)]
        [InlineData("-0.2 -0.4 0", LuminousShape.Elliptical, 0.2, 0.4)]
        [InlineData("-0.2 -0.2 -0.2", LuminousShape.Other, 0.2, 0.2)]
        public void Ies_OpeningShapes(string size, LuminousShape shape, double width, double length)
        {
            PhotometricData d = Ok(Read(Ies(new[] { 0.0 }, Gammas, (c, g) => 50, size: size), "a.ies"));
            Assert.Equal(shape, d.LuminousShape);
            Assert.Equal(width, d.LuminousWidthM, 9);
            Assert.Equal(length, d.LuminousLengthM, 9);
        }

        [Fact]
        public void Ies_TiltIncluded_IsKeptButNotApplied()
        {
            PhotometricData d = Ok(Read(Ies(new[] { 0.0 }, Gammas, (c, g) => 50, tilt: "TILT=INCLUDE\r\n1\r\n3\r\n0 45 90\r\n1 0.95 0.9"), "a.ies"));
            Assert.Equal(new[] { 0.0, 45, 90 }, d.TiltAnglesDeg);
            Assert.Equal(new[] { 1, 0.95, 0.9 }, d.TiltFactors);
            Assert.Equal(50, new LightDistribution(d).IntensityAt(0, 0), 9);
            Assert.Contains(d.Warnings, w => w.Contains("tilted"));
        }

        [Fact]
        public void Ies_BrokenFiles_GiveAMessage()
        {
            string good = Ies(new[] { 0.0 }, Gammas, (c, g) => 50);
            void Fails(string text, PhotometricReadStatus status, string message)
            {
                PhotometricReadResult r = Read(text, "a.ies");
                Assert.Equal(status, r.Status);
                Assert.Null(r.Data);
                Assert.Contains(message, r.Message);
            }
            Fails("", PhotometricReadStatus.ReadFailed, "empty");
            Fails("hello", PhotometricReadStatus.ReadFailed, "TILT=");
            Fails(good.Substring(0, good.Length - 20), PhotometricReadStatus.ReadFailed, "ends too early");
            Fails(good.Replace("12.5", "12.5W"), PhotometricReadStatus.ReadFailed, "'12.5W' is not a number");
            Fails(good.Replace("TILT=NONE", "TILT=lamp.tlt"), PhotometricReadStatus.ReadFailed, "separate file");
            Fails(good.Replace(" 19 1 1 2 ", " 999999 999999 1 2 "), PhotometricReadStatus.ReadFailed, "ends too early");
            Fails(good.Replace(" 19 1 1 2 ", " 0 1 1 2 "), PhotometricReadStatus.ReadFailed, "at least 1");
            Fails(Ies(new[] { 0.0 }, Gammas, (c, g) => 50, type: 2), PhotometricReadStatus.ReadFailed, "type B");
            Fails(Ies(new[] { 0.0 }, Gammas, (c, g) => 50, units: 3), PhotometricReadStatus.ReadFailed, "units type");
            Fails(Ies(new[] { 0.0 }, Gammas, (c, g) => -5), PhotometricReadStatus.Invalid, "non-negative");
            Fails(Ies(new[] { 0.0 }, Gammas, (c, g) => 50, multiplier: 0), PhotometricReadStatus.Invalid, "above 0");
            Fails(Ies(Range(0, 120, 15), Gammas, (c, g) => 50), PhotometricReadStatus.Invalid, "full circle");
            Fails(Ies(new[] { 0.0 }, Range(0, 70, 5), (c, g) => 50), PhotometricReadStatus.Invalid, "Gamma angles run from 0° to 70°");
        }

        // ---- EULUMDAT --------------------------------------------------------------------------------------------

        [Theory]
        [InlineData(0, PhotometricSymmetry.None)]
        [InlineData(1, PhotometricSymmetry.Rotational)]
        [InlineData(2, PhotometricSymmetry.AboutC0C180)]
        [InlineData(3, PhotometricSymmetry.AboutC90C270)]
        [InlineData(4, PhotometricSymmetry.AboutBothPlanes)]
        public void Ldt_EverySymmetry_ReadsBackTheFunction_InCandela(int isym, PhotometricSymmetry s)
        {
            PhotometricData d = Ok(ReadLdt(Ldt(isym, 24, (c, g) => Field(s, c, g))));
            Assert.Equal(s, d.Symmetry);
            Assert.Equal(IntensityUnit.CandelaPerKilolumen, d.Unit);
            Assert.Equal(C0PlaneOrientation.AcrossLength, d.C0Orientation);
            Assert.Empty(d.Warnings);
            AssertMatches(new LightDistribution(d), s, 3.0);      // 3000 lm for both lamps together
        }

        [Fact]
        public void Ldt_HeaderSizesAndLamps()
        {
            PhotometricData d = Ok(ReadLdt(Ldt(1, 1, (c, g) => 100)));
            Assert.Equal("Example Works", d.Metadata["MANUFAC"]);
            Assert.Equal("Test luminaire", d.Metadata["LUMINAIRE"]);
            Assert.Equal(1.2, d.LuminousLengthM, 9);
            Assert.Equal(0.3, d.LuminousWidthM, 9);
            Assert.Equal(0.02, d.LuminousHeightM, 9);
            Assert.Equal(80, d.LightOutputRatioPercent);
            Assert.Equal(100, d.DownwardFluxFractionPercent);
            Assert.Equal(2, d.LampCount);
            Assert.Equal(1500, d.RatedLumensPerLamp);
            Assert.Equal(24.5, d.InputPowerW);
            Assert.False(d.IsAbsolute);

            List<string> round = Ldt(1, 1, (c, g) => 100); round[16] = "0";
            d = Ok(ReadLdt(round));
            Assert.Equal(LuminousShape.Circular, d.LuminousShape);
            Assert.Equal(1.2, d.LuminousWidthM, 9);
        }

        [Fact]
        public void Ldt_AbsolutePhotometry_NegativeLampCount()
        {
            PhotometricData d = Ok(ReadLdt(Ldt(1, 1, (c, g) => 100, new[] { "-1", "LED", "450", "4000K", "80", "5" })));
            Assert.True(d.IsAbsolute);
            Assert.Equal(1, d.LampCount);
            Assert.Equal(45, new LightDistribution(d).IntensityAt(0, 0), 9);
        }

        [Fact]
        public void Ldt_SeveralLampSets_InBothLayouts()
        {
            var byField = new[] { "1", "2", "LED A", "LED B", "1000", "2000", "3000K", "4000K", "80", "90", "10", "20" };
            var bySet = new[] { "1", "LED A", "1000", "3000K", "80", "10", "2", "LED B", "2000", "4000K", "90", "20" };
            foreach (string[] lamps in new[] { byField, bySet })
            {
                PhotometricData d = Ok(ReadLdt(Ldt(1, 1, (c, g) => 100, lamps, 2)));
                Assert.Equal(new[] { 1000.0, 2000 }, d.LampSets.Select(x => x.TotalFluxLm));
                Assert.Equal(new[] { "LED A", "LED B" }, d.LampSets.Select(x => x.LampType));
                Assert.Equal(new double?[] { 10, 20 }, d.LampSets.Select(x => x.PowerW));
                Assert.Equal(100, new LightDistribution(d).IntensityAt(0, 0), 9);
                Assert.Contains(d.Warnings, w => w.Contains("2 lamp sets"));
            }
        }

        [Fact]
        public void Ldt_ConversionFactor_DecimalComma_BlankRatios_Latin1()
        {
            PhotometricData d = Ok(ReadLdt(Ldt(1, 1, (c, g) => 100, factor: "1,5")));
            Assert.Equal(100 * 1.5 * 3, new LightDistribution(d).IntensityAt(0, 0), 9);
            Assert.Contains(d.Warnings, w => w.Contains("1.5"));

            List<string> blank = Ldt(1, 1, (c, g) => 100, factor: "");
            for (int i = 32; i < 42; i++) blank[i] = "";
            d = Ok(ReadLdt(blank));
            Assert.Equal(300, new LightDistribution(d).IntensityAt(0, 0), 9);
            Assert.Contains(d.Warnings, w => w.Contains("conversion factor"));

            List<string> estonian = Ldt(1, 1, (c, g) => 100); estonian[0] = "Näidis OÜ";
            string text = string.Join("\n", estonian);
            Assert.Equal("Näidis OÜ", Ok(Read(text, "a.ldt", Encoding.Latin1)).Metadata["MANUFAC"]);
            Assert.Equal("Näidis OÜ", Ok(Read(text, "a.ldt")).Metadata["MANUFAC"]);
        }

        [Fact]
        public void Ldt_BrokenFiles_GiveAMessage()
        {
            void Fails(Action<List<string>> damage, PhotometricReadStatus status, string message)
            {
                List<string> l = Ldt(4, 24, (c, g) => 100);
                damage(l);
                PhotometricReadResult r = ReadLdt(l);
                Assert.Equal(status, r.Status);
                Assert.Null(r.Data);
                Assert.Contains(message, r.Message);
            }
            Fails(l => l.RemoveRange(10, l.Count - 10), PhotometricReadStatus.ReadFailed, "header");
            Fails(l => l.RemoveAt(l.Count - 1), PhotometricReadStatus.ReadFailed, "ends too early");
            Fails(l => l[2] = "7", PhotometricReadStatus.ReadFailed, "symmetry is 7");
            Fails(l => l[3] = "22", PhotometricReadStatus.ReadFailed, "do not fit");
            Fails(l => l[l.Count - 1] = "x", PhotometricReadStatus.ReadFailed, "'x' is not a number");
            Fails(l => l[28] = "many", PhotometricReadStatus.ReadFailed, "lamp sets cannot be read");
            Fails(l => l[28] = "0", PhotometricReadStatus.Invalid, "no lamp flux");
            Fails(l => l[l.Count - 1] = "-1", PhotometricReadStatus.Invalid, "non-negative");
        }

        // ---- lookup ----------------------------------------------------------------------------------------------

        [Fact]
        public void SameLuminaire_FromBothFormats_GivesTheSameCandela()
        {
            const PhotometricSymmetry s = PhotometricSymmetry.AboutC90C270;
            var ies = new LightDistribution(Ok(Read(Ies(Range(90, 270, 15), Gammas, (c, g) => 3 * Field(s, c, g)), "a.ies")));
            var ldt = new LightDistribution(Ok(ReadLdt(Ldt(3, 24, (c, g) => Field(s, c, g)))));
            for (double c = 0; c < 360; c += 7.3)
                for (double g = 0; g <= 90; g += 3.1)
                    Assert.Equal(ies.IntensityAt(c, g), ldt.IntensityAt(c, g), 6);
            Assert.Equal(ies.FluxLm(), ldt.FluxLm(), 6);
        }

        [Fact]
        public void Lookup_Interpolates_AndIsDarkInTheHalfThatIsNotGiven()
        {
            var d = new LightDistribution(new PhotometricData
            {
                Symmetry = PhotometricSymmetry.AboutBothPlanes,
                CPlaneAnglesDeg = { 0, 90 },
                GammaAnglesDeg = { 0, 90 },
                Intensities = { new List<double> { 100, 0 }, new List<double> { 100, 40 } }
            });
            Assert.Equal(50, d.IntensityAt(0, 45), 9);
            Assert.Equal(70, d.IntensityAt(90, 45), 9);
            Assert.Equal(60, d.IntensityAt(45, 45), 9);
            Assert.Equal(60, d.IntensityAt(225, 45), 9);
            Assert.Equal(40, d.IntensityAt(270, 90), 9);
            Assert.Equal(0, d.IntensityAt(90, 90.5));
            Assert.Equal(0, d.IntensityAt(90, 180));
            Assert.Throws<ArgumentOutOfRangeException>(() => d.IntensityAt(0, -1));
            Assert.Throws<ArgumentOutOfRangeException>(() => d.IntensityAt(double.NaN, 0));
        }

        [Fact]
        public void Flux_MatchesTheClosedForm()
        {
            // A uniform source of I cd gives 4 pi I lm; a Lambertian one gives pi I0 lm (1° steps: interpolation error below 0.01 %)
            var uniform = new LightDistribution(Ok(Read(Ies(new[] { 0.0 }, Range(0, 180, 10), (c, g) => 100), "a.ies")));
            Assert.Equal(4 * Math.PI * 100, uniform.FluxLm(), 6);
            var lambert = new LightDistribution(Ok(Read(Ies(Range(0, 360, 30), Range(0, 90, 1), (c, g) => 100 * Math.Max(0, Math.Cos(Rad(g)))), "a.ies")));
            Assert.InRange(lambert.FluxLm() / (Math.PI * 100), 0.9999, 1.0001);
        }

        [Fact]
        public void Distribution_RefusesDataItWouldHaveToGuessFrom()
        {
            var d = new PhotometricData { CPlaneAnglesDeg = { 0 }, GammaAnglesDeg = { 0, 90 }, Intensities = { new List<double> { 1, 1 } } };
            Assert.Throws<ArgumentException>(() => new LightDistribution(d));     // symmetry not known
            Assert.Throws<ArgumentException>(() => new LightDistribution(new PhotometricData()));
        }

        // ---- file stamp ------------------------------------------------------------------------------------------

        [Fact]
        public void Fingerprint_FollowsTheFilesContent()
        {
            string path = Path.Combine(Path.GetTempPath(), "lightcalcs-" + Guid.NewGuid().ToString("N") + ".ies");
            var area = new AnalysisArea();
            area.LuminaireGroups.Add(new LuminaireTypeGroup { TypeKey = "T", Mapping = new LuminaireTypeMapping { TypeKey = "T", PhotometricFilePath = path } });
            try
            {
                string missing = AreaFingerprint.Compute(area);
                File.WriteAllText(path, "one");
                string one = AreaFingerprint.Compute(area);
                Assert.NotEqual(missing, one);

                File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
                Assert.Equal(one, AreaFingerprint.Compute(area));       // touched, same content

                File.WriteAllText(path, "two");
                File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
                Assert.NotEqual(one, AreaFingerprint.Compute(area));
            }
            finally { File.Delete(path); }
            Assert.Equal("", PhotometricFileStamp.Of(""));
        }
    }
}
