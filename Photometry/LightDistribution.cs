using System;
using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Photometry
{
    /// <summary>
    /// Luminous intensity in candela at any direction of a <see cref="PhotometricData"/>: expands the declared symmetry
    /// and interpolates linearly in C and γ between the given angles. γ angles outside a file that covers only one half
    /// give 0, because the formats leave out a half that emits no light. Copies the data, so it is immutable and
    /// thread-safe; build one per photometric file, outside the per-point loop.
    /// </summary>
    public sealed class LightDistribution
    {
        readonly PhotometricSymmetry _symmetry;
        readonly double[] _planes;
        readonly double[] _gammas;
        readonly double[][] _cd;

        /// <exception cref="ArgumentException">The data is inconsistent or declares no symmetry.</exception>
        public LightDistribution(PhotometricData data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            List<string> problems = data.Validate();
            if (problems.Count > 0) throw new ArgumentException(problems[0], nameof(data));
            if (data.Symmetry == PhotometricSymmetry.Unknown) throw new ArgumentException("The symmetry of the distribution is not known.", nameof(data));

            double scale = data.IntensityScale;
            _symmetry = data.Symmetry;
            _gammas = data.GammaAnglesDeg.ToArray();
            List<double> planes = data.CPlaneAnglesDeg.ToList();
            List<double[]> rows = data.Intensities.Select(r => r.Select(v => v * scale).ToArray()).ToList();
            if (_symmetry == PhotometricSymmetry.None && planes[planes.Count - 1] < 360)
            {
                planes.Add(360);          // close the circle
                rows.Add(rows[0]);
            }
            _planes = planes.ToArray();
            _cd = rows.ToArray();
        }

        /// <summary>
        /// Intensity in cd towards C-plane angle <paramref name="cDeg"/> (any value, taken modulo 360) and
        /// <paramref name="gammaDeg"/> (0 = straight down the luminaire's axis, 180 = opposite).
        /// </summary>
        public double IntensityAt(double cDeg, double gammaDeg)
        {
            if (double.IsNaN(cDeg) || double.IsInfinity(cDeg)) throw new ArgumentOutOfRangeException(nameof(cDeg));
            if (!(gammaDeg >= 0 && gammaDeg <= 180)) throw new ArgumentOutOfRangeException(nameof(gammaDeg));
            const double tol = PhotometricData.AngleToleranceDeg;
            if (gammaDeg < _gammas[0] - tol || gammaDeg > _gammas[_gammas.Length - 1] + tol) return 0;

            Locate(_gammas, gammaDeg, out int g, out double tg);
            Locate(_planes, Fold(cDeg), out int c, out double tc);
            double a = Lerp(_cd[c], g, tg);
            return tc == 0 ? a : a + (Lerp(_cd[c + 1], g, tg) - a) * tc;
        }

        /// <summary>
        /// The highest intensity (cd) between two γ angles over all C-planes. Exact for the interpolated distribution, whose
        /// highest values lie at the given angles or at the ends of the range.
        /// </summary>
        public double MaxIntensity(double gammaFromDeg, double gammaToDeg)
        {
            double max = 0;
            foreach (double gamma in _gammas.Where(g => g > gammaFromDeg && g < gammaToDeg).Concat(new[] { gammaFromDeg, gammaToDeg }))
                foreach (double c in _planes) max = Math.Max(max, IntensityAt(c, gamma));
            return max;
        }

        /// <summary>The luminous flux of the distribution, lm: the integral of the interpolated intensity over all directions.</summary>
        public double FluxLm()
        {
            double[] perPlane = _cd.Select(PlaneIntegral).ToArray();
            if (perPlane.Length == 1) return 2 * Math.PI * perPlane[0];
            double sum = 0;
            for (int i = 1; i < perPlane.Length; i++)
                sum += (perPlane[i] + perPlane[i - 1]) / 2 * (_planes[i] - _planes[i - 1]);
            return 2 * Math.PI * sum / (_planes[_planes.Length - 1] - _planes[0]);
        }

        /// <summary>Integral of I(γ) sin γ dγ, exact for the piecewise linear I.</summary>
        double PlaneIntegral(double[] row)
        {
            double sum = 0;
            for (int i = 1; i < _gammas.Length; i++)
            {
                double a = _gammas[i - 1] * Math.PI / 180, b = _gammas[i] * Math.PI / 180;
                double slope = (row[i] - row[i - 1]) / (b - a);
                sum += row[i - 1] * Math.Cos(a) - row[i] * Math.Cos(b) + slope * (Math.Sin(b) - Math.Sin(a));
            }
            return sum;
        }

        /// <summary>The angle within the stored planes that has the same intensities as <paramref name="c"/>.</summary>
        double Fold(double c)
        {
            c %= 360;
            if (c < 0) c += 360;
            switch (_symmetry)
            {
                case PhotometricSymmetry.Rotational: return _planes[0];
                case PhotometricSymmetry.AboutC0C180: return c > 180 ? 360 - c : c;
                case PhotometricSymmetry.AboutC90C270: return c < 90 ? 180 - c : c > 270 ? 540 - c : c;
                case PhotometricSymmetry.AboutBothPlanes:
                    if (c > 180) c = 360 - c;
                    return c > 90 ? 180 - c : c;
                default: return c;
            }
        }

        static double Lerp(double[] row, int i, double t) => t == 0 ? row[i] : row[i] + (row[i + 1] - row[i]) * t;

        /// <summary>The interval of <paramref name="angles"/> that holds <paramref name="x"/>, clamped to the ends.</summary>
        static void Locate(double[] angles, double x, out int index, out double t)
        {
            int last = angles.Length - 1;
            t = 0;
            if (x <= angles[0]) { index = 0; return; }
            if (x >= angles[last]) { index = last; return; }
            int i = Array.BinarySearch(angles, x);
            if (i >= 0) { index = i; return; }
            index = ~i - 1;
            t = (x - angles[index]) / (angles[index + 1] - angles[index]);
        }
    }
}
