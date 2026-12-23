using System;
using System.Linq;

namespace LightCalcs.Rendering
{
    /// <summary>Persisted as an integer: append-only.</summary>
    public enum PhotoShape { AsView = 0, Wide16To9 = 1, Classic4To3 = 2 }

    /// <summary>Persisted as an integer: append-only.</summary>
    public enum PhotoDevice { CardWhenPossible = 0, Processor = 1 }

    /// <summary>Persisted as an integer: append-only.</summary>
    public enum PhotoFormat { Png = 0, Jpeg = 1 }

    /// <summary>
    /// How photorealistic pictures are made on this computer. Kept with the user's preferences, not with a project: the same for
    /// every project, and another computer with another graphics card has its own. Nothing here changes a calculated value.
    /// </summary>
    public sealed class PhotoSettings
    {
        public static readonly int[] Sizes = { 1280, 1920, 2560, 3840 };
        public static readonly int[] Qualities = { 64, 256, 1024 };
        const double MostStops = 2;

        /// <summary>The picture's longer side, pixels.</summary>
        public int LongSidePx { get; set; } = 1920;
        /// <summary>Light paths per pixel: fewer are quicker, more keep fine detail and leave less for the noise filter.</summary>
        public int Samples { get; set; } = 256;
        public PhotoShape Shape { get; set; } = PhotoShape.AsView;
        /// <summary>Brighter (+) or darker (-) than the camera's own choice, in stops.</summary>
        public double BrightnessStops { get; set; }
        public PhotoFormat Format { get; set; } = PhotoFormat.Png;
        public PhotoDevice Device { get; set; } = PhotoDevice.CardWhenPossible;

        public PhotoSettings Clone() => (PhotoSettings)MemberwiseClone();

        /// <summary>Usable settings from what the preferences file holds: a value this version does not offer becomes the default.</summary>
        public static PhotoSettings Usable(PhotoSettings stored)
        {
            PhotoSettings s = stored ?? new PhotoSettings(), standard = new PhotoSettings();
            if (!Sizes.Contains(s.LongSidePx)) s.LongSidePx = standard.LongSidePx;
            if (!Qualities.Contains(s.Samples)) s.Samples = standard.Samples;
            if (!Enum.IsDefined(typeof(PhotoShape), s.Shape)) s.Shape = standard.Shape;
            if (!Enum.IsDefined(typeof(PhotoFormat), s.Format)) s.Format = standard.Format;
            if (!Enum.IsDefined(typeof(PhotoDevice), s.Device)) s.Device = standard.Device;
            if (!(Math.Abs(s.BrightnessStops) <= MostStops)) s.BrightnessStops = 0;
            return s;
        }

        /// <summary>The picture's size for a view that is <paramref name="viewAspect"/> times as wide as high.</summary>
        public (int Width, int Height) SizeFor(double viewAspect)
        {
            double aspect = Shape == PhotoShape.Wide16To9 ? 16 / 9.0 : Shape == PhotoShape.Classic4To3 ? 4 / 3.0 : viewAspect;
            if (!(aspect > 0) || double.IsInfinity(aspect)) aspect = 16 / 9.0;
            int Short(double share) => Math.Max(200, (int)Math.Round(LongSidePx * share));
            return aspect >= 1 ? (LongSidePx, Short(1 / aspect)) : (Short(aspect), LongSidePx);
        }
    }
}
