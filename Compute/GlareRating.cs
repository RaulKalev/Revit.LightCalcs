using System;
using LightCalcs.Domain;

namespace LightCalcs.Compute
{
    /// <summary>
    /// Unified Glare Rating of the CIE (publication 117): UGR = 8 log10(0.25 / Lb · Σ L² ω / p²). The background luminance Lb is
    /// the reflected (indirect) vertical illuminance at the eye divided by π; p is Guth's position index.
    /// </summary>
    internal static class GlareRating
    {
        /// <summary>Below 10 glare is not noticed, and a lower number means nothing: it is given as 10.</summary>
        public const double Lowest = 10;

        /// <summary>
        /// Smallest luminous area seen from the eye, m²: an opening seen edge-on would otherwise count as infinitely bright.
        /// CIE 147 rates sources under 0.005 m² by their intensity alone, which gives up to 6 less for small emergency
        /// luminaires. DIALux evo 13.2 does not use that rule, so LightCalcs does not either (docs/roadmap.md section 8).
        /// </summary>
        public const double LeastProjectedM2 = 0.0001;

        public static double Ugr(double sum, double backgroundCdM2) =>
            sum <= 0 ? Lowest
            : backgroundCdM2 <= 0 ? double.NaN
            : Math.Max(Lowest, 8 * Math.Log10(0.25 / backgroundCdM2 * sum));

        /// <summary>L² ω / p² of a source: intensity towards the eye (cd), luminous area seen from the eye (m²) and the ray from the eye.</summary>
        public static double Source(double cd, double projectedM2, Vec3 fromEye, Vec3 view)
        {
            double p = PositionIndex(fromEye, view);
            // L = I / A and ω = A / r², so L² ω = I² / (A r²)
            return double.IsInfinity(p) || cd <= 0 ? 0
                : cd * cd / (Math.Max(projectedM2, LeastProjectedM2) * fromEye.LengthSquared * p * p);
        }

        /// <summary>
        /// Guth's position index of a source at <paramref name="fromEye"/> for an observer looking level along
        /// <paramref name="view"/> (unit vector): 1 straight ahead, more to the sides. Infinite, so not counted, for
        /// sources outside the table of CIE 117: behind the observer, below the line of sight, higher than 2 or farther to the
        /// side than 3 times the distance ahead. DIALux leaves out the same ones.
        /// </summary>
        public static double PositionIndex(Vec3 fromEye, Vec3 view)
        {
            double ahead = Vec3.Dot(fromEye, view);
            if (ahead <= 1e-9) return double.PositiveInfinity;
            double up = fromEye.Z, side = Math.Abs(Vec3.Dot(fromEye, Vec3.Cross(view, Vec3.UnitZ)));
            double off = Math.Sqrt(up * up + side * side);
            if (off < 1e-9) return 1;
            if (up < 0 || up > 2 * ahead || side > 3 * ahead) return double.PositiveInfinity;
            double alpha = Math.Atan2(side, up) * 180 / Math.PI;           // from the vertical, about the line of sight
            double beta = Math.Atan2(off, ahead) * 180 / Math.PI;          // from the line of sight
            return Math.Exp((35.2 - 0.31889 * alpha - 1.22 * Math.Exp(-2 * alpha / 9)) * 1e-3 * beta +
                            (21 + 0.26667 * alpha - 0.002963 * alpha * alpha) * 1e-5 * beta * beta);
        }
    }
}
