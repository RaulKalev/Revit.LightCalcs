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
    /// holds exactly the planes in <see cref="PhotometricData.CPlaneAnglesDeg"/>, and nothing here expands it.
    /// Append-only.
    /// </summary>
    public enum PhotometricSymmetry
    {
        Unknown = 0,
        /// <summary>No symmetry: the planes cover 0–360°.</summary>
        None = 1,
        /// <summary>Rotationally symmetric about the vertical axis: one C-plane.</summary>
        Rotational = 2,
        /// <summary>Symmetric about the C0–C180 plane.</summary>
        AboutC0C180 = 3,
        /// <summary>Symmetric about the C90–C270 plane.</summary>
        AboutC90C270 = 4,
        /// <summary>Symmetric about both the C0–C180 and C90–C270 planes: one quadrant.</summary>
        AboutBothPlanes = 5
    }

    /// <summary>
    /// A luminaire's light distribution as read from a photometric file, in one neutral form that both IES LM-63 and
    /// EULUMDAT/LDT map to: the C-γ system (C-plane angles around the vertical axis, γ angles from straight down) and
    /// one intensity per (C, γ) pair. Plain data, Revit- and Skia-free.
    /// <para>
    /// Deliberately no interpolation, symmetry expansion or intensity lookup: those belong to the calculation engine
    /// that will use this, together with the readers that fill it.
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
        /// γ angle (in the order of <see cref="GammaAnglesDeg"/>), in <see cref="Unit"/>.
        /// </summary>
        public List<List<double>> Intensities { get; set; } = new List<List<double>>();

        /// <summary>The unit of <see cref="Intensities"/>.</summary>
        public IntensityUnit Unit { get; set; } = IntensityUnit.Candela;

        /// <summary>Rated luminous flux of one lamp, lm, as the file gives it; 0 when the file gives none (absolute photometry).</summary>
        public double RatedLumensPerLamp { get; set; }

        /// <summary>Number of lamps the rated flux applies to.</summary>
        public int LampCount { get; set; } = 1;

        /// <summary>Luminous opening (the light-emitting area) in metres; 0 = a point source / not given.</summary>
        public double LuminousWidthM { get; set; }
        public double LuminousLengthM { get; set; }
        public double LuminousHeightM { get; set; }

        /// <summary>The symmetry the file declares.</summary>
        public PhotometricSymmetry Symmetry { get; set; } = PhotometricSymmetry.Unknown;

        /// <summary>
        /// Free-text information from the file (manufacturer, luminaire name, catalogue number, test report, ...), by
        /// the file's own keys (e.g. "MANUFAC" for IES keywords).
        /// </summary>
        public Dictionary<string, string> Metadata { get; set; } = new Dictionary<string, string>();

        /// <summary>
        /// Checks the shape of the data: both angle lists present, ascending and in range, one intensity row per
        /// C-plane with one finite, non-negative value per γ angle, a positive lamp count and a non-negative flux.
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
            return problems;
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
