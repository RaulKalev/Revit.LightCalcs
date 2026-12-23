using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Photometry;

namespace LightCalcs.Domain
{
    /// <summary>
    /// Which way a long luminaire's light has to be turned so that the luminaire of the light file lies along the family's body.
    /// Families are drawn either way, and only a long body with a long luminaire in the file tells it; everything else gives none.
    /// </summary>
    public sealed class LightDirection
    {
        /// <summary>A body or a luminaire counts as long from this ratio of its sides on.</summary>
        public const double LongFrom = 1.5;

        /// <summary>The turn that makes them match: 0 or 90. The opposite direction matches too.</summary>
        public int TurnDeg { get; private set; }

        public bool Fits(int turnDeg) => (turnDeg - TurnDeg) % 180 == 0;

        /// <summary>
        /// The turn to use: <paramref name="turnDeg"/> as it is when it matches, because which end is the front is not known from the
        /// sizes; else the one that does.
        /// </summary>
        public int Keep(int turnDeg) => Fits(turnDeg) ? turnDeg : TurnDeg;

        /// <summary>Null when the family or the file has no long side, the light is the same all round, or the type is on a wall.</summary>
        public static LightDirection Of(IEnumerable<LuminaireInstance> instances, LuminaireTypeMapping mapping)
        {
            if (mapping == null || mapping.Mounting != MountingType.Ceiling || string.IsNullOrWhiteSpace(mapping.PhotometricFilePath)) return null;
            LuminaireInstance body = instances?.FirstOrDefault(i => i.BodyAcrossM > 0 && i.BodyAlongM > 0);
            LoadedPhotometry light = body == null ? null : PhotometryLibrary.Load(mapping.PhotometricFilePath);
            if (light?.Distribution == null || light.Result.Data.Symmetry == PhotometricSymmetry.Rotational) return null;

            PhotometricData d = light.Result.Data;
            bool housing = d.HousingLengthM > 0 && d.HousingWidthM > 0;
            bool? family = IsLengthwise(body.BodyAlongM.Value, body.BodyAcrossM.Value);
            bool? file = housing ? IsLengthwise(d.HousingLengthM, d.HousingWidthM) : IsLengthwise(d.LuminousLengthM, d.LuminousWidthM);
            if (family == null || file == null) return null;
            // At turn 0 the file's length runs along the family's front (LuminaireTypeMapping.PhotometryTurnDeg)
            return new LightDirection { TurnDeg = family == file ? 0 : 90 };
        }

        static bool? IsLengthwise(double length, double width) =>
            !(length > 0 && width > 0) || Math.Max(length, width) < LongFrom * Math.Min(length, width) ? (bool?)null : length > width;
    }
}
