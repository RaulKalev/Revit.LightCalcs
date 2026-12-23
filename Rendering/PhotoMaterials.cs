using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace LightCalcs.Rendering
{
    /// <summary>Whom a surface is there for.</summary>
    public enum PhotoSeen
    {
        Always,
        /// <summary>The camera only: it takes no light away.</summary>
        ByCamera,
        /// <summary>The light only: the camera looks through it.</summary>
        ByLight,
        /// <summary>The camera looks through it from behind.</summary>
        FromFront
    }

    /// <summary>
    /// Turns Revit's appearance properties into Cycles shaders (XML). Revit's colours are sRGB. Pictures are named relative to
    /// the scene file and must be copied beside it (<see cref="Pictures"/>). Procedural textures cannot be read from Revit, so
    /// such a material shows its plain colour.
    /// </summary>
    public sealed class PhotoMaterials
    {
        const double FootM = 0.3048, InchM = 0.0254;

        readonly Func<string, string> _find;
        readonly Dictionary<string, string> _pictures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <param name="find">Gives the full path of a picture a material names, or null; <see cref="FindPicture"/> by default.</param>
        public PhotoMaterials(Func<string, string> find = null) => _find = find ?? FindPicture;

        /// <summary>Pictures the shaders use: full path and the name beside the scene file.</summary>
        public IReadOnlyDictionary<string, string> Pictures => _pictures;

        /// <summary>Looks for a picture where Revit keeps its library; <paramref name="value"/> may hold several names with "|" between them.</summary>
        public static string FindPicture(string value)
        {
            string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86);
            string root = Path.Combine(common, "Autodesk Shared", "Materials", "Textures");
            string[] roots = { root, Path.Combine(root, "1", "Mats"), Path.Combine(root, "2", "Mats"), Path.Combine(root, "3", "Mats") };
            foreach (string name in (value ?? "").Split('|').Select(n => n.Trim()).Where(n => n.Length > 0))
            {
                try
                {
                    if (Path.IsPathRooted(name)) { if (File.Exists(name)) return name; continue; }
                    string hit = roots.Select(r => Path.Combine(r, name)).FirstOrDefault(File.Exists);
                    if (hit != null) return hit;
                }
                catch (ArgumentException) { }           // not a file name
            }
            return null;
        }

        public static string N(double v) => v.ToString("G7", CultureInfo.InvariantCulture);
        static double Linear(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        static string Rgb(double[] c) => $"{N(c[0])} {N(c[1])} {N(c[2])}";
        static double Unit(double v) => double.IsNaN(v) ? 0 : Math.Max(0, Math.Min(1, v));

        /// <summary>Whether the material says how it looks: an appearance, or a graphics colour that is not grey.</summary>
        public static bool HasOwnLook(PhotoMaterial m) =>
            m != null && (m.Schema.Length > 0 || m.Transparency > 0.05 || m.Color != null && m.Color.Max() - m.Color.Min() > 12);

        /// <summary>The colour of a material without pictures and gloss, as linear light, and how much one sees through it (0..1). For the 3D view.</summary>
        public static (double[] Colour, double Transparency) Plain(PhotoMaterial m)
        {
            m = m ?? new PhotoMaterial();
            Dictionary<string, object> p = m.Properties;
            double Num(string key) => p.TryGetValue(key, out object v) && v is double d ? d : 0;
            string s = m.Schema ?? "";
            string key1 = s.Contains("PrismTransparent") ? "transparent_color" : s.Contains("Glazing") ? "glazing_transmittance_map" : s.Contains("PrismOpaque") ? "opaque_albedo"
                : s.Contains("PrismMetal") ? "metal_f0" : s.Contains("PrismLayered") ? "layered_diffuse" : p.ContainsKey("generic_diffuse") ? "generic_diffuse" : "metal_color";
            // With a picture the plain colour is often only the preset: the model's own shading colour is nearer
            bool picture = p.Keys.Any(k => k.StartsWith(key1 + ">", StringComparison.Ordinal) && k.EndsWith("_Bitmap", StringComparison.Ordinal));
            double[] own = (m.Color ?? new[] { 180, 180, 180 }).Select(v => Linear(v / 255.0)).ToArray();
            double[] colour = !picture && p.TryGetValue(key1, out object value) && value is double[] c && c.Length >= 3 ? c.Take(3).Select(x => Linear(Unit(x))).ToArray() : own;
            double clear = s.Contains("PrismTransparent") || s.Contains("Glazing") ? 0.8 : Math.Max(Unit(m.Transparency), Unit(Num("generic_transparency")));
            return (colour.Select(x => Math.Min(x, 0.9)).ToArray(), Math.Min(0.85, clear));
        }

        public static string Shader(string name, string body, string attributes = "") => $"<shader name=\"{name}\"{attributes}>\n{body}\n</shader>";

        public static string Diffuse(string name, double reflectance, PhotoSeen seen = PhotoSeen.Always) =>
            Shader(name, $"<diffuse_bsdf name=\"b\" color=\"{Rgb(new[] { reflectance, reflectance, reflectance })}\" />\n" + ToOutput("b bsdf", seen));

        /// <summary>A matt grey surface the camera also sees where no light reaches it: a luminaire's top, looked at from above the ceiling.</summary>
        public static string Glowing(string name, double reflectance, double radiance, PhotoSeen seen) =>
            Shader(name, $"<diffuse_bsdf name=\"b\" color=\"{Rgb(new[] { reflectance, reflectance, reflectance })}\" />\n<light_path name=\"ray\" />\n<emission name=\"glow\" color=\"1 1 1\" />\n<add_closure name=\"both\" />\n" +
                         $"<math name=\"seen_only\" math_type=\"multiply\" value2=\"{N(radiance)}\" />\n<connect from=\"ray is_camera_ray\" to=\"seen_only value1\" />\n<connect from=\"seen_only value\" to=\"glow strength\" />\n" +
                         "<connect from=\"b bsdf\" to=\"both closure1\" />\n<connect from=\"glow emission\" to=\"both closure2\" />\n" + ToOutput("both closure", seen));

        /// <summary>The shader of a material.</summary>
        public string Of(string name, PhotoMaterial m, PhotoSeen seen = PhotoSeen.Always)
        {
            var xml = new StringBuilder();
            string closure = Surface(m ?? new PhotoMaterial(), xml);
            return Shader(name, xml + ToOutput(closure, seen));
        }

        /// <summary>The nodes that connect a surface to the shader's output for those it is there for.</summary>
        internal static string ToOutput(string closure, PhotoSeen seen)
        {
            if (seen == PhotoSeen.Always) return $"<connect from=\"{closure}\" to=\"output surface\" />";
            const string none = "none bsdf";
            string nodes = "<light_path name=\"path\" />\n<transparent_bsdf name=\"none\" color=\"1 1 1\" />\n<mix_closure name=\"seen\" />\n", share = "path is_camera_ray";
            if (seen == PhotoSeen.FromFront)
            {
                nodes += "<geometry name=\"side\" />\n<math name=\"behind\" math_type=\"multiply\" />\n<connect from=\"path is_camera_ray\" to=\"behind value1\" />\n<connect from=\"side backfacing\" to=\"behind value2\" />\n";
                share = "behind value";
            }
            bool only = seen == PhotoSeen.ByCamera;
            return nodes + $"<connect from=\"{share}\" to=\"seen fac\" />\n<connect from=\"{(only ? none : closure)}\" to=\"seen closure1\" />\n<connect from=\"{(only ? closure : none)}\" to=\"seen closure2\" />\n" +
                   "<connect from=\"seen closure\" to=\"output surface\" />";
        }

        /// <summary>Writes the nodes of the surface and returns the output to connect.</summary>
        string Surface(PhotoMaterial m, StringBuilder xml)
        {
            Dictionary<string, object> p = m.Properties;
            double Num(string key, double other) => p.TryGetValue(key, out object v) && v is IConvertible && !(v is string)
                ? Convert.ToDouble(v, CultureInfo.InvariantCulture) : other;
            double[] own = (m.Color ?? new[] { 180, 180, 180 }).Select(v => Linear(v / 255.0)).ToArray();
            double[] Colour(string key) => p.TryGetValue(key, out object v) && v is double[] c && c.Length >= 3 ? c.Take(3).Select(x => Linear(Unit(x))).ToArray() : own;
            double Ior(double f0) { double r = Math.Sqrt(Math.Max(0, Math.Min(0.9, f0))); return (1 + r) / (1 - r); }

            double[] colour = own;
            double metallic = 0, roughness = 1 - Unit(m.Smoothness), ior = 1.5, specular = 0.5, bumpM = 0;
            string picture = "", rough = "", bump = "";
            string s = m.Schema ?? "";
            if (s.Contains("PrismTransparent")) return Glass(xml, Colour("transparent_color"), Num("transparent_ior", 1.5), 1);
            if (s.Contains("Glazing"))
                return Glass(xml, p.ContainsKey("glazing_transmittance_map") ? Colour("glazing_transmittance_map") : new[] { 0.8, 0.8, 0.8 }, 1.5, 1);
            if (s.Contains("PrismOpaque"))
            {
                colour = Colour("opaque_albedo"); roughness = Num("surface_roughness", 0.5); ior = Ior(Num("opaque_f0", 0.04));
                picture = Picture(xml, "t", p, "opaque_albedo", true);
            }
            else if (s.Contains("PrismMetal"))
            {
                colour = Colour("metal_f0"); roughness = Num("surface_roughness", 0.3); metallic = 1;
                picture = Picture(xml, "t", p, "metal_f0", true);
                rough = Picture(xml, "r", p, "surface_roughness", false);
            }
            else if (s.Contains("PrismLayered"))
            {
                colour = Colour("layered_diffuse"); roughness = Num("layered_roughness", 0.5); ior = Ior(Num("layered_f0", 0.04));
                picture = Picture(xml, "t", p, "layered_diffuse", true);
            }
            else if (p.ContainsKey("generic_diffuse"))
            {
                colour = Colour("generic_diffuse"); roughness = 1 - Num("generic_glossiness", 0.5); metallic = Num("generic_is_metal", 0) > 0 ? 1 : 0;
                double f0 = Num("generic_reflectivity_at_0deg", 0), clear = Unit(Num("generic_transparency", 0));
                ior = Ior(f0); specular = f0 > 0 ? 0.5 : 0;
                if (clear > 0.01) return Glass(xml, colour, 1.5, clear);
                picture = Picture(xml, "t", p, "generic_diffuse", true);
                bump = Picture(xml, "h", p, "generic_bump_map", false);
                bumpM = Num("generic_bump_amount", 0) / 1000;
            }
            else if (p.ContainsKey("metal_color")) { colour = Colour("metal_color"); metallic = 1; roughness = 0.3; }
            else if (m.Transparency > 0.05) return Glass(xml, colour, 1.5, Unit(m.Transparency));

            if (bump.Length == 0 && Num("surface_normal>bumpmap_Type", 0) == 0)       // 1 = a normal map, which is another thing
            {
                bump = Picture(xml, "h", p, "surface_normal", false);
                bumpM = Num("surface_normal>bumpmap_Depth", 0.001);
            }
            colour = colour.Select(c => Math.Min(c, 0.9)).ToArray();                  // whiter than white would never go dark
            xml.Append($"<principled_bsdf name=\"b\" base_color=\"{Rgb(colour)}\" metallic=\"{N(metallic)}\" roughness=\"{N(Math.Max(0.02, Unit(roughness)))}\" ior=\"{N(ior)}\" specular_ior_level=\"{N(specular)}\" />\n");
            if (picture.Length > 0) xml.Append("<connect from=\"t color\" to=\"b base_color\" />\n");
            if (rough.Length > 0) xml.Append("<connect from=\"r color\" to=\"b roughness\" />\n");
            if (bump.Length > 0 && bumpM > 0)
                xml.Append($"<bump name=\"n\" distance=\"{N(bumpM)}\" strength=\"1\" />\n<connect from=\"h color\" to=\"n height\" />\n<connect from=\"n normal\" to=\"b normal\" />\n");
            return "b bsdf";
        }

        /// <summary>
        /// Glass that lets the rays towards the light through, tinted: light passes a pane without noise. An
        /// <paramref name="amount"/> below 1 mixes in a matt part.
        /// </summary>
        static string Glass(StringBuilder xml, double[] colour, double ior, double amount)
        {
            string half = Rgb(colour.Select(c => Math.Sqrt(Math.Max(0, c))).ToArray());         // a pane has two faces
            xml.Append($"<glass_bsdf name=\"g\" color=\"{half}\" ior=\"{N(Math.Max(1.01, ior))}\" roughness=\"0\" />\n<transparent_bsdf name=\"thru\" color=\"{half}\" />\n<light_path name=\"l\" />\n<mix_closure name=\"m\" />\n")
               .Append("<connect from=\"l is_shadow_ray\" to=\"m fac\" />\n<connect from=\"g bsdf\" to=\"m closure1\" />\n<connect from=\"thru bsdf\" to=\"m closure2\" />\n");
            if (amount >= 0.995) return "m closure";
            xml.Append($"<diffuse_bsdf name=\"d\" color=\"{Rgb(colour)}\" />\n<mix_closure name=\"q\" fac=\"{N(amount)}\" />\n")
               .Append("<connect from=\"d bsdf\" to=\"q closure1\" />\n<connect from=\"m closure\" to=\"q closure2\" />\n");
            return "q closure";
        }

        /// <summary>The picture linked to a property as a node, or "" when there is none or the file is missing.</summary>
        string Picture(StringBuilder xml, string node, Dictionary<string, object> p, string key, bool colour)
        {
            string value = new[] { key + ">unifiedbitmap_Bitmap", key + ">bumpmap_Bitmap" }.Select(k => p.TryGetValue(k, out object v) ? v as string : null).FirstOrDefault(v => !string.IsNullOrEmpty(v));
            string file = value == null ? null : _find(value);
            if (file == null) return "";
            if (!_pictures.TryGetValue(file, out string name))
                _pictures[file] = name = "tex/" + _pictures.Count + Path.GetExtension(file).ToLowerInvariant();

            double Num(string k, double other) => p.TryGetValue(key + ">texture_" + k, out object v) && v is double d ? d : other;
            // One inch is what Revit writes when nobody has set a size: a foot is its own default then
            double Size(string k) { double m = Num(k, 0); return m <= 0 || Math.Abs(m - InchM) < 1e-6 ? FootM : m; }
            string scale = $"{N(FootM / Size("RealWorldScaleX"))} {N(FootM / Size("RealWorldScaleY"))} 1";
            xml.Append($"<texture_coordinate name=\"{node}_c\" />\n<mapping name=\"{node}_m\" scale=\"{scale}\" rotation=\"0 0 {N(Num("WAngle", 0) * Math.PI / 180)}\" />\n")
               // "auto" would leave the colours of a picture as they are in this build of Cycles
               .Append($"<image_texture name=\"{node}\" filename=\"{name}\" colorspace=\"{(colour ? "__builtin_srgb" : "data")}\" />\n")
               .Append($"<connect from=\"{node}_c uv\" to=\"{node}_m vector\" />\n<connect from=\"{node}_m vector\" to=\"{node} vector\" />\n");
            return node;
        }
    }
}
