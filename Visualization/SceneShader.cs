using System;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;

namespace LightCalcs.Visualization
{
    /// <summary>
    /// The colours of a scene as linear light, 0..1, the same for the processor's pictures (<see cref="SceneRenderer"/>) and the
    /// graphics card's (<see cref="SceneGeometry"/>). A place (0..1) stands for the light a surface reflects: 1 is infinitely much.
    /// </summary>
    sealed class SceneShader
    {
        readonly SceneStyle _style;
        readonly double _exposure;
        readonly double[] _background;
        readonly double[][] _bands;

        // How the surfaces are tinted. Only a look: the calculation knows one reflectance and no colour
        static readonly double[] FloorTint = { 1.00, 0.90, 0.78 }, WallTint = { 1.00, 0.985, 0.955 }, CeilingTint = { 1, 1, 1 }, GlassTint = { 0.10, 0.16, 0.20 },
            BodyTint = { 0.42, 0.43, 0.45 }, LitTint = { 1.0, 0.985, 0.94 }, PlainTint = { 0.5, 0.5, 0.5 }, FaintTint = { 0.22, 0.22, 0.22 };

        /// <summary>Furniture is never quite black, so that its shape shows also in direct light only.</summary>
        const double Fill = 0.03;

        public SceneShader(SurfaceScene scene, SceneStyle style)
        {
            _style = style;
            _background = Linear(style.Background);
            double light = 0, area = 0;
            foreach (ScenePiece p in scene.Pieces.Where(p => p.Lux != null && p.Part != ScenePart.Glazing && p.Part != ScenePart.Ceiling))
            {
                light += p.Reflectance * p.MeanLux * p.AreaM2; area += p.AreaM2;
            }
            _exposure = light > 0 ? 0.62 * style.Brightness * area / light : 0;
            _bands = style.Scale.Colours.Select(Linear).ToArray();
        }

        public void Background(float[] to, int at) => Put(_background, to, at);

        public void Of(ScenePiece p, double s, double t, float[] to, int at)
        {
            double lux = p.LuxAt(s, t);
            Put(p.Lux != null && _style.Shading == SceneShading.FalseColours ? FalseColour(ValueOf(p, lux), IsSeamless(p.Part)) : Surface(p.Part, PlaceOf(p, lux)), to, at);
        }

        static void Put(double[] c, float[] to, int at) { to[at] = (float)c[0]; to[at + 1] = (float)c[1]; to[at + 2] = (float)c[2]; }

        /// <summary>What the false colours show of a piece: its illuminance, or the luminance of the light it reflects.</summary>
        public double ValueOf(ScenePiece p, double lux) => _style.IsLuminance ? lux * p.Reflectance / Math.PI : lux;

        /// <summary>A calculation surface always has steps, as its isolines lie between them.</summary>
        public bool IsSeamless(ScenePart part) => _style.IsSeamless && part != ScenePart.CalculationSurface;

        double[] FalseColour(double value, bool seamless) => seamless ? Linear(_style.Scale.ColourOf(value, true)) : _bands[_style.Scale.BandOf(value)];

        public double PlaceOf(ScenePiece p, double lux) => p.Lux == null ? 0.5 : 1 - Math.Exp(-_exposure * p.Reflectance * lux);

        public double PlaceOf(SceneObject o, double lux) => 1 - Math.Exp(-_exposure * lux - Fill);

        public double[] Surface(ScenePart part, double place) =>
            part == ScenePart.LuminousOpening ? LitTint : part == ScenePart.Luminaire ? BodyTint : part == ScenePart.Glazing ? GlassTint
            : Lit(part == ScenePart.Floor ? FloorTint : part == ScenePart.Ceiling ? CeilingTint : WallTint, place);

        /// <summary>In false colours the furniture is grey: a colour there would look like a value. A luminaire of the other lighting is the same grey in any light.</summary>
        public double[] ObjectColour(SceneObject o, double place) => o.IsFaint ? FaintTint : Lit(_style.Shading == SceneShading.FalseColours ? PlainTint : o.Colour, place);

        // Bright spots run into white softly, as on film
        static double[] Lit(double[] colour, double place)
        {
            double x = -Math.Log(Math.Max(1e-9, 1 - place));
            return new[] { 1 - Math.Exp(-x * colour[0]), 1 - Math.Exp(-x * colour[1]), 1 - Math.Exp(-x * colour[2]) };
        }

        public static double[] Linear(Rgba c) => new[] { Linear(c.R), Linear(c.G), Linear(c.B) };

        static double Linear(byte v) { double c = v / 255.0; return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
    }
}
