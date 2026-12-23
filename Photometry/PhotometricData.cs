using System;
using System.Collections.Generic;
using System.Globalization;

namespace LightCalcs.Photometry
{
    /// <summary>The file format photometric data was read from. Append-only.</summary>
    public enum PhotometricFormat
    {
        Unknown = 0,
        /// <summary>IES LM-63 (.ies).</summary>
        Ies = 1,
        /// <summary>EULUMDAT (.ldt).</summary>
        Eulumdat = 2
    }

    /// <summary>The unit of <see cref="PhotometricData.Intensities"/>. Append-only.</summary>
    public enum IntensityUnit
    {
        /// <summary>Absolute luminous intensity, cd.</summary>
        Candela = 0,
        /// <summary>Relative intensity per 1000 lm of lamp flux, cd/klm (as EULUMDAT stores it).</summary>
        CandelaPerKilolumen = 1
    }

    /// <summary>
    /// The symmetry the file declares, so a reader can store only the C-planes it was given. A hint only: the data
    /// holds exactly the planes in <see cref="PhotometricData.CPlaneAnglesDeg"/>; <see cref="LightDistribution"/>
    /// expands it. Append-only.
    /// </summary>
    public enum PhotometricSymmetry
    {
        Unknown = 0,
        /// <summary>No symmetry: the planes cover the full circle from C0 (a closing C360 plane may be present or not).</summary>
        None = 1,
        /// <summary>Rotationally symmetric about the vertical axis: one C-plane.</summary>
        Rotational = 2,
        /// <summary>Symmetric about the C0–C180 plane: the planes cover C0–C180.</summary>
        AboutC0C180 = 3,
        /// <summary>Symmetric about the C90–C270 plane: the planes cover C90–C270 (EULUMDAT's C270–C0–C90 is mirrored onto it).</summary>
        AboutC90C270 = 4,
        /// <summary>Symmetric about both the C0–C180 and C90–C270 planes: the planes cover C0–C90.</summary>
        AboutBothPlanes = 5
    }

    /// <summary>
    /// How the C0 plane lies relative to the luminaire's length axis. The two formats differ by 90°, so whoever places
    /// the luminaire in the model must look at this before turning C-angles into plan directions. Append-only.
    /// </summary>
    public enum C0PlaneOrientation
    {
        Unknown = 0,
        /// <summary>C0 is parallel to the length (IES LM-63).</summary>
        AlongLength = 1,
        /// <summary>C0 is perpendicular to the length (EULUMDAT).</summary>
        AcrossLength = 2
    }

    /// <summary>The shape of the luminous opening seen from below. Append-only.</summary>
    public enum LuminousShape
    {
        Unknown = 0,
        /// <summary>No size given.</summary>
        Point = 1,
        Rectangular = 2,
        /// <summary>Width and length both hold the diameter.</summary>
        Circular = 3,
        Elliptical = 4,
        /// <summary>A shape the file describes that is none of the above (sphere, lying cylinder, ...); the sizes are its extents.</summary>
        Other = 5
    }

    /// <summary>One lamp set of a EULUMDAT file. Several sets are alternative equipment for the same luminaire.</summary>
    public class PhotometricLampSet
    {
        public int LampCount { get; set; } = 1;
        public string LampType { get; set; } = "";
        /// <summary>Total flux of all lamps of the set, lm (the luminaire's flux for absolute photometry).</summary>
        public double TotalFluxLm { get; set; }
        public string ColorTemperature { get; set; } = "";
        public string ColorRendering { get; set; } = "";
        /// <summary>Power including ballast, W; null when the file gives none.</summary>
        public double? PowerW { get; set; }
        /// <summary>True when the file marks the set as absolute photometry (a negative lamp count).</summary>
        public bool IsAbsolute { get; set; }
    }

    /// <summary>
    /// A luminaire's light distribution as read from a photometric file, in one neutral form that both IES LM-63 and
    /// EULUMDAT/LDT map to: the C-γ system (C-plane angles around the vertical axis, γ angles from straight down) and
    /// one intensity per (C, γ) pair. Plain data, Revit- and Skia-free.
    /// <para>
    /// The intensities are the file's own numbers; the factors the file gives are kept beside them and combined in
    /// <see cref="IntensityScale"/>. Interpolation, symmetry expansion and lookup in candela are in
    /// <see cref="LightDistribution"/>.
    /// </para>
    /// </summary>
    public class PhotometricData
    {
        /// <summary>The format the data was read from.</summary>
        public PhotometricFormat SourceFormat { get; set; } = PhotometricFormat.Unknown;

        /// <summary>File name (without folder) the data was read from; empty when not from a file.</summary>
        public string FileName { get; set; } = "";

        /// <summary>C-plane angles in degrees, ascending, within 0–360.</summary>
        public List<double> CPlaneAnglesDeg { get; set; } = new List<double>();

        /// <summary>γ (vertical) angles in degrees, ascending, within 0–180 (0 = straight down, nadir).</summary>
        public List<double> GammaAnglesDeg { get; set; } = new List<double>();

        /// <summary>
        /// Intensities: one row per C-plane (in the order of <see cref="CPlaneAnglesDeg"/>), each with one value per
        /// γ angle (in the order of <see cref="GammaAnglesDeg"/>), in <see cref="Unit"/>, before <see cref="IntensityScale"/>.
        /// </summary>
        public List<List<double>> Intensities { get; set; } = new List<List<double>>();

        /// <summary>The unit of <see cref="Intensities"/>.</summary>
        public IntensityUnit Unit { get; set; } = IntensityUnit.Candela;

        /// <summary>Rated luminous flux of one lamp, lm, as the file gives it; 0 when the file gives none (absolute photometry).</summary>
        public double RatedLumensPerLamp { get; set; }

        /// <summary>Number of lamps the rated flux applies to.</summary>
        public int LampCount { get; set; } = 1;

        /// <summary>True for absolute photometry: the luminaire was measured as a whole, without a rated lamp flux.</summary>
        public bool IsAbsolute { get; set; }

        /// <summary>IES candela multiplier, or the EULUMDAT conversion factor for luminous intensities.</summary>
        public double IntensityMultiplier { get; set; } = 1;

        /// <summary>IES ballast factor; 1 for EULUMDAT.</summary>
        public double BallastFactor { get; set; } = 1;

        /// <summary>
        /// IES ballast-lamp photometric factor. Only LM-63-1995 and older define it; 1 for later versions, which use the
        /// field for something else, and for EULUMDAT.
        /// </summary>
        public double BallastLampFactor { get; set; } = 1;

        /// <summary>
        /// What a value of <see cref="Intensities"/> is multiplied by to give candela: the factors above and, for cd/klm,
        /// the rated flux of all lamps in klm. No maintenance or emergency (battery) factor.
        /// </summary>
        [Newtonsoft.Json.JsonIgnore]
        public double IntensityScale => IntensityMultiplier * BallastFactor * BallastLampFactor *
            (Unit == IntensityUnit.CandelaPerKilolumen ? RatedLumensPerLamp * LampCount / 1000.0 : 1.0);

        /// <summary>Input power, W; null when the file gives none.</summary>
        public double? InputPowerW { get; set; }

        /// <summary>
        /// The lamp sets of a EULUMDAT file, in file order; empty for IES. The first one is also in
        /// <see cref="RatedLumensPerLamp"/>, <see cref="LampCount"/>, <see cref="IsAbsolute"/> and <see cref="InputPowerW"/>.
        /// </summary>
        public List<PhotometricLampSet> LampSets { get; set; } = new List<PhotometricLampSet>();

        /// <summary>EULUMDAT light output ratio of the luminaire (LORL), %; null when not given. Already contained in the intensities.</summary>
        public double? LightOutputRatioPercent { get; set; }

        /// <summary>EULUMDAT downward flux fraction (DFF), %; null when not given.</summary>
        public double? DownwardFluxFractionPercent { get; set; }

        /// <summary>EULUMDAT tilt of the luminaire during measurement, degrees. Not applied to the intensities.</summary>
        public double MeasurementTiltDeg { get; set; }

        /// <summary>
        /// IES TILT=INCLUDE data: output factor (<see cref="TiltFactors"/>) by the luminaire's tilt from its measured
        /// position. Empty for TILT=NONE. Not part of <see cref="IntensityScale"/>, because it depends on the installation.
        /// </summary>
        public List<double> TiltAnglesDeg { get; set; } = new List<double>();
        public List<double> TiltFactors { get; set; } = new List<double>();

        /// <summary>How the C0 plane lies relative to <see cref="LuminousLengthM"/>.</summary>
        public C0PlaneOrientation C0Orientation { get; set; } = C0PlaneOrientation.Unknown;

        /// <summary>The shape of the luminous opening.</summary>
        public LuminousShape LuminousShape { get; set; } = LuminousShape.Unknown;

        /// <summary>Luminous opening (the light-emitting area) in metres; 0 = a point source / not given.</summary>
        public double LuminousWidthM { get; set; }
        public double LuminousLengthM { get; set; }
        public double LuminousHeightM { get; set; }

        /// <summary>
        /// How many equal light parts the light is of (<see cref="LightFileParts"/>); each has a luminous opening of the size given
        /// here, and they lie side by side. 1 for one file and for parts that differ.
        /// </summary>
        public int EqualParts { get; set; } = 1;

        /// <summary>Outer size of the luminaire in metres, only to be shown; 0 = not given (IES files have none). Width 0 with a length = a diameter.</summary>
        public double HousingLengthM { get; set; }
        public double HousingWidthM { get; set; }
        public double HousingHeightM { get; set; }

        /// <summary>The symmetry the file declares.</summary>
        public PhotometricSymmetry Symmetry { get; set; } = PhotometricSymmetry.Unknown;

        /// <summary>
        /// Free-text information from the file (manufacturer, luminaire name, catalogue number, test report, ...), by
        /// the file's own keys (e.g. "MANUFAC" for IES keywords).
        /// </summary>
        public Dictionary<string, string> Metadata { get; set; } = new Dictionary<string, string>();

        /// <summary>The format version the file declares ("IESNA:LM-63-2002"); empty when it declares none.</summary>
        public string FormatVersion { get; set; } = "";

        /// <summary>Things the user should know about how the file was read (one sentence each); empty when nothing is unusual.</summary>
        public List<string> Warnings { get; set; } = new List<string>();

        /// <summary>
        /// Checks the shape of the data: both angle lists present, ascending and in range, one intensity row per
        /// C-plane with one finite, non-negative value per γ angle, a positive lamp count and a non-negative flux, factors
        /// above 0, planes that cover what the declared symmetry needs, and γ angles that cover the lower half (0–90°),
        /// the upper half (90–180°) or both, so nothing has to be guessed between or beyond the given angles.
        /// Returns the problems found; empty when the data is consistent. Says nothing about whether the values are
        /// photometrically plausible.
        /// </summary>
        public List<string> Validate()
        {
            var problems = new List<string>();
            CheckAngles(CPlaneAnglesDeg, "C-plane", 360.0, problems);
            CheckAngles(GammaAnglesDeg, "Gamma", 180.0, problems);

            int planes = CPlaneAnglesDeg?.Count ?? 0;
            int gammas = GammaAnglesDeg?.Count ?? 0;
            if (Intensities == null)
            {
                problems.Add("No intensities.");
            }
            else
            {
                if (Intensities.Count != planes)
                    problems.Add(Format("{0} intensity rows for {1} C-planes.", Intensities.Count, planes));
                for (int c = 0; c < Intensities.Count; c++)
                {
                    List<double> row = Intensities[c];
                    if (row == null) { problems.Add(Format("Intensity row {0} is missing.", c)); continue; }
                    if (row.Count != gammas)
                        problems.Add(Format("Intensity row {0} has {1} values for {2} gamma angles.", c, row.Count, gammas));
                    for (int g = 0; g < row.Count; g++)
                        if (double.IsNaN(row[g]) || double.IsInfinity(row[g]) || row[g] < 0)
                        {
                            problems.Add(Format("Intensity row {0} value {1} is not a finite, non-negative number.", c, g));
                            break;
                        }
                }
            }

            if (LampCount < 1) problems.Add("Lamp count must be at least 1.");
            if (double.IsNaN(RatedLumensPerLamp) || double.IsInfinity(RatedLumensPerLamp) || RatedLumensPerLamp < 0)
                problems.Add("Rated lumens must be a finite, non-negative number.");
            else if (Unit == IntensityUnit.CandelaPerKilolumen && RatedLumensPerLamp == 0)
                problems.Add("The intensities are per 1000 lm, but no lamp flux is given.");
            if (!(IntensityMultiplier > 0) || !(BallastFactor > 0) || !(BallastLampFactor > 0) || double.IsInfinity(IntensityScale))
                problems.Add("The intensity multiplier and ballast factors must be above 0.");
            if (problems.Count == 0) CheckCoverage(problems);
            return problems;
        }

        /// <summary>Tolerance for comparing angles that files give with one or two decimals, degrees.</summary>
        internal const double AngleToleranceDeg = 0.05;

        static bool Near(double a, double b) => Math.Abs(a - b) <= AngleToleranceDeg;

        void CheckCoverage(List<string> problems)
        {
            double g0 = GammaAnglesDeg[0], g1 = GammaAnglesDeg[GammaAnglesDeg.Count - 1];
            if (GammaAnglesDeg.Count < 2 || !(Near(g0, 0) || Near(g0, 90)) || !(Near(g1, 90) || Near(g1, 180)))
                problems.Add(Format("Gamma angles run from {0}° to {1}°; they must cover 0–90°, 90–180° or 0–180°.", g0, g1));

            List<double> planes = CPlaneAnglesDeg;
            double c0 = planes[0], c1 = planes[planes.Count - 1];
            switch (Symmetry)
            {
                case PhotometricSymmetry.Rotational:
                    if (planes.Count != 1) problems.Add("A rotationally symmetric distribution must have one C-plane.");
                    break;
                case PhotometricSymmetry.AboutC0C180: NeedPlanes(0, 180); break;
                case PhotometricSymmetry.AboutC90C270: NeedPlanes(90, 270); break;
                case PhotometricSymmetry.AboutBothPlanes: NeedPlanes(0, 90); break;
                case PhotometricSymmetry.None:
                    double widest = 0;
                    for (int i = 1; i < planes.Count; i++) widest = Math.Max(widest, planes[i] - planes[i - 1]);
                    // The step from the last plane back to C360 may be no wider than the others, or planes are missing
                    if (!Near(c0, 0) || planes.Count < 3 || 360 - c1 > widest + AngleToleranceDeg)
                        problems.Add(Format("C-planes run from {0}° to {1}° and do not cover the full circle.", c0, c1));
                    break;
            }

            void NeedPlanes(double from, double to)
            {
                if (!Near(c0, from) || !Near(c1, to))
                    problems.Add(Format("C-planes run from {0}° to {1}°; the declared symmetry needs {2}° to {3}°.", c0, c1, from, to));
            }
        }

        static void CheckAngles(List<double> angles, string name, double max, List<string> problems)
        {
            if (angles == null || angles.Count == 0) { problems.Add(name + " angles are missing."); return; }
            for (int i = 0; i < angles.Count; i++)
            {
                double a = angles[i];
                if (double.IsNaN(a) || a < 0 || a > max)
                {
                    problems.Add(Format("{0} angle {1} is outside 0–{2}°.", name, a, max));
                    return;
                }
                if (i > 0 && a <= angles[i - 1])
                {
                    problems.Add(name + " angles are not ascending.");
                    return;
                }
            }
        }

        static string Format(string format, params object[] args) => string.Format(CultureInfo.InvariantCulture, format, args);
    }
}
