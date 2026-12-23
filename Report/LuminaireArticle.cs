using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Photometry;

namespace LightCalcs.Report
{
    /// <summary>
    /// A luminaire type as the report lists it: what its photometric file says about the product, and what follows from its light
    /// distribution. Values the file does not give stay empty; nothing is assumed.
    /// </summary>
    public class LuminaireArticle
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Family and type in the model, and the photometric file.</summary>
        public string TypeName { get; private set; } = "";
        public string FilePath { get; private set; } = "";
        public LoadedPhotometry Photometry { get; private set; }

        public string Manufacturer { get; private set; } = "";
        public string ArticleNumber { get; private set; } = "";
        public string Name { get; private set; } = "";
        public string Lamp { get; private set; } = "";
        public string ColorTemperature { get; private set; } = "";
        public string ColorRendering { get; private set; } = "";

        /// <summary>Input power, W; null when the file gives none.</summary>
        public double? PowerW { get; private set; }

        /// <summary>Luminous flux of the whole luminaire, lm; null without photometry.</summary>
        public double? FluxLm { get; private set; }
        public double? Efficacy => PowerW > 0 && FluxLm > 0 ? FluxLm / PowerW : null;
        public string ImagePath { get; private set; } = "";
        public GlareTable Glare { get; private set; }

        PhotometricData Data => Photometry?.Result?.Data;
        public bool IsWallMounted { get; private set; }

        /// <summary>Sources of one type and file are one article.</summary>
        public static string KeyOf(ComputeSource s) =>
            (string.IsNullOrEmpty(s.TypeName) ? s.Mapping?.TypeKey ?? "" : s.TypeName) + "\n" + (s.Mapping?.PhotometricFilePath ?? "");

        public static LuminaireArticle Of(ComputeSource s)
        {
            string path = s.Mapping?.PhotometricFilePath ?? "", type = string.IsNullOrEmpty(s.TypeName) ? s.Mapping?.TypeKey ?? "" : s.TypeName;
            LuminaireArticle a = Of(path, path.Length == 0 ? null : PhotometryLibrary.Load(path), type);
            a.TypeName = type;
            a.IsWallMounted = s.Mapping?.Mounting == MountingType.WallMounted;
            if (!a.IsWallMounted && a.Photometry?.Distribution != null) a.Glare = GlareTable.For(a.Photometry);
            return a;
        }

        /// <summary>The product of a light file alone, without a type in the model; its name is the file's when the file gives none.</summary>
        /// <param name="withGlare">Also works out UGR, which takes much longer than the rest.</param>
        public static LuminaireArticle OfFile(string path, LoadedPhotometry photometry, bool withGlare)
        {
            LuminaireArticle a = Of(path, photometry, Path.GetFileNameWithoutExtension(LightFileParts.First(path)));
            if (withGlare && photometry?.Distribution != null) a.Glare = GlareTable.For(photometry);
            return a;
        }

        static LuminaireArticle Of(string path, LoadedPhotometry photometry, string fallbackName)
        {
            var a = new LuminaireArticle { FilePath = path, Photometry = photometry };
            PhotometricData d = a.Data;
            if (d == null || a.Photometry.Distribution == null) { a.Name = fallbackName; return a; }

            string Meta(params string[] keys) => keys.Select(k => d.Metadata.TryGetValue(k, out string v) ? Given(v) : "").FirstOrDefault(v => v.Length > 0) ?? "";
            a.Manufacturer = Meta("MANUFAC");
            // Written by a maker's export program, not a part of the name
            const string export = "Export from ";
            if (a.Manufacturer.StartsWith(export, StringComparison.OrdinalIgnoreCase)) a.Manufacturer = a.Manufacturer.Substring(export.Length);
            a.ArticleNumber = Meta("LUMCAT");
            a.Name = Meta("LUMINAIRE");
            if (a.Name.Length == 0) a.Name = fallbackName;
            PhotometricLampSet set = d.LampSets?.FirstOrDefault();
            a.Lamp = set != null ? OneLine((set.LampCount > 1 ? set.LampCount.ToString(Inv) + " × " : "") + Given(set.LampType)) : Meta("LAMP");
            (a.ColorTemperature, a.ColorRendering) = ColourOf(set?.ColorTemperature, set?.ColorRendering);
            a.PowerW = d.InputPowerW > 0 ? d.InputPowerW : null;
            a.FluxLm = a.Photometry.Distribution.FluxLm();
            a.ImagePath = PictureBeside(LightFileParts.First(path));
            return a;
        }

        /// <summary>What makers' programs write where nothing was given.</summary>
        static readonly HashSet<string> Placeholders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "null", "(null)", "nil", "none", "n/a", "undefined", "unknown", "0", "-", "--", "---", "–", "?", "luminaire number"
        };

        /// <summary>The text on one line; empty when it only fills the place of a missing value.</summary>
        internal static string Given(string s)
        {
            string line = OneLine(s);
            return Placeholders.Contains(line) ? "" : line;
        }

        /// <summary>
        /// Colour temperature and colour rendering as the report writes them. Some files have the lamp's colour code in place of the
        /// temperature: 840 is a colour rendering of 80 or more and 4000 K. A number that can be neither is left out.
        /// </summary>
        internal static (string Temperature, string Rendering) ColourOf(string temperature, string rendering)
        {
            string k = Given(temperature), ra = Given(rendering);
            if (!int.TryParse(k, NumberStyles.None, Inv, out int n)) return (k, ra);
            if (n >= 1000) return (n.ToString(Inv) + " K", ra);
            int hundreds = n % 100;
            if (n < 600 || hundreds < 18 || hundreds > 80) return ("", ra);
            return ((hundreds * 100).ToString(Inv) + " K", ra.Length > 0 ? ra : "≥ " + (n / 100 * 10).ToString(Inv));
        }

        static string OneLine(string s) => string.Join(" ", (s ?? "").Split(new[] { '\r', '\n', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries));

        /// <summary>A picture with the photometric file's name in the same folder (as the makers' downloads often have), or empty.</summary>
        static string PictureBeside(string path)
        {
            foreach (string ext in new[] { ".png", ".jpg", ".jpeg" })
                try
                {
                    string p = Path.ChangeExtension(path, ext);
                    if (File.Exists(p)) return p;
                }
                catch (ArgumentException) { return ""; }
            return "";
        }

        /// <summary>
        /// UGR of the tabular method in a room <paramref name="sideA"/> by <paramref name="sideB"/> metres, the highest of looking along and
        /// across the luminaires from either pair of walls. Null when it cannot be calculated.
        /// </summary>
        public double? RoomGlare(double sideA, double sideB, double aboveEyesM, NormalLighting n)
        {
            if (Glare == null || !(aboveEyesM > 0.1) || !(sideA > 0 && sideB > 0)) return null;
            double a = Math.Round(sideA / aboveEyesM, 2), b = Math.Round(sideB / aboveEyesM, 2), max = double.NegativeInfinity;
            foreach (bool cross in new[] { true, false })
                foreach ((double x, double y) in new[] { (a, b), (b, a) })
                {
                    double u = Glare.Ugr(x, y, n.CeilingReflectance, n.WallReflectance, n.FloorReflectance, cross);
                    if (double.IsNaN(u)) return null;
                    max = Math.Max(max, u);
                }
            return Math.Max(GlareRating.Lowest, max);
        }

        /// <summary>UGR in the standard room the makers quote: 4H × 8H, reflectances 70 / 50 / 20 %. Null when it cannot be calculated.</summary>
        public double? StandardGlare()
        {
            if (Glare == null) return null;
            double u = Math.Max(Glare.Ugr(4, 8, 0.7, 0.5, 0.2, true), Glare.Ugr(4, 8, 0.7, 0.5, 0.2, false));
            return double.IsNaN(u) ? (double?)null : Math.Max(GlareRating.Lowest, u);
        }

        /// <summary>The luminous opening of a placed luminaire seen in plan, to scale; empty when its size is not known.</summary>
        public static List<Vec2> Outline(ComputeSource s, LoadedPhotometry photometry)
        {
            var ring = new List<Vec2>();
            if (photometry?.Distribution == null || s.Mapping == null) return ring;
            DirectIlluminanceEngine.Emitter e = DirectIlluminanceEngine.BuildEmitter(s, photometry.Result.Data, photometry.Distribution, new List<ComputeWall>());
            if (!(e.AlongC0 > 0 && e.AlongC90 > 0)) return ring;
            if (e.PlaceCount > 1) return AroundPlaces(e, s);
            int n = e.Round ? 24 : 4;
            for (int i = 0; i < n; i++)
            {
                double t = (i + 0.5) * 2 * Math.PI / n, k = e.Round ? 0.5 : Math.Sqrt(0.5);
                Vec3 p = e.Centre + e.C0 * (Math.Cos(t) * k * e.AlongC0) + e.C90 * (Math.Sin(t) * k * e.AlongC90);
                ring.Add(new Vec2(p.X, p.Y));
            }
            return ring;
        }

        /// <summary>One outline around all light parts: the family's own surface, or the parts' places when it has none.</summary>
        static List<Vec2> AroundPlaces(DirectIlluminanceEngine.Emitter e, ComputeSource s)
        {
            Vec2 at, a, b;
            if (s.LuminousFaces?.Count > 0)
            {
                LuminousFace face = LuminousFaces.Around(s.LuminousFaces);
                at = new Vec2(s.Position.X, s.Position.Y) + face.Offset;
                a = face.Along * 0.5;
                b = new Vec2(-a.Y, a.X) * (face.WidthM / face.Along.Length);
            }
            else
            {
                double Reach(Vec3 u, double size) => size / 2 + Enumerable.Range(0, e.PlaceCount).Max(k => Math.Abs(Vec3.Dot(e.Place(k) - e.Centre, u)));
                Vec3 x = e.C0 * Reach(e.C0, e.AlongC0), y = e.C90 * Reach(e.C90, e.AlongC90);
                at = new Vec2(e.Centre.X, e.Centre.Y);
                a = new Vec2(x.X, x.Y);
                b = new Vec2(y.X, y.Y);
            }
            return new List<Vec2> { at + a + b, at - a + b, at - a - b, at + a - b };
        }

        /// <summary>The outline from the luminaire's own light file for a plan; only its place when the file gives no size.</summary>
        public static List<Vec2> OutlineOrPlace(ComputeSource s)
        {
            string path = s.Mapping?.PhotometricFilePath ?? "";
            List<Vec2> ring = path.Length == 0 ? new List<Vec2>() : Outline(s, PhotometryLibrary.Load(path));
            return ring.Count > 0 ? ring : new List<Vec2> { new Vec2(s.Position.X, s.Position.Y) };
        }

        /// <summary>The polar curve of the C0–C180 and C90–C270 planes, in cd per 1000 lm of the luminaire's own flux.</summary>
        public PolarFigure Polar()
        {
            LightDistribution light = Photometry?.Distribution;
            if (light == null || !(FluxLm > 0)) return null;
            double k = 1000 / FluxLm.Value;
            bool round = Data.Symmetry == PhotometricSymmetry.Rotational;
            var f = new PolarFigure { Unit = "cd/klm" };
            foreach (int c in round ? new[] { 0 } : new[] { 0, 90 })
            {
                var curve = new PolarCurve { Label = $"C{c} – C{c + 180}", Dashed = c == 90 };
                for (int g = -180; g <= 180; g += 2)
                    curve.Points.Add((g, light.IntensityAt(g < 0 ? c + 180 : c, Math.Abs(g)) * k));
                f.Curves.Add(curve);
            }
            double max = f.Curves.Max(c => c.Points.Max(p => p.Value));
            double pow = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(max, 1e-6) / 4)));
            f.RingStep = new[] { 1.0, 2, 2.5, 5, 10 }.Select(m => m * pow).First(s => max / s <= 5 + 1e-9);
            f.Rings = Math.Max(1, (int)Math.Ceiling(max / f.RingStep - 1e-9));
            return f;
        }
    }

    /// <summary>Whether luminaires stand in a regular grid along X and Y, for the layout plan's table.</summary>
    public class LuminaireArrangement
    {
        const double ToleranceM = 0.02;
        public int CountX { get; private set; }
        public int CountY { get; private set; }
        public double? SpacingX { get; private set; }
        public double? SpacingY { get; private set; }

        /// <summary>The grid the positions form, or null when they form none (or there is only one).</summary>
        public static LuminaireArrangement Of(List<Vec2> positions)
        {
            if (positions.Count < 2) return null;
            List<double> xs = Lines(positions.Select(p => p.X)), ys = Lines(positions.Select(p => p.Y));
            if (xs.Count * ys.Count != positions.Count) return null;
            if (xs.Any(x => ys.Any(y => positions.Count(p => Math.Abs(p.X - x) <= ToleranceM && Math.Abs(p.Y - y) <= ToleranceM) != 1))) return null;
            var a = new LuminaireArrangement { CountX = xs.Count, CountY = ys.Count };
            return Even(xs, out double? sx) && Even(ys, out double? sy) ? new LuminaireArrangement { CountX = a.CountX, CountY = a.CountY, SpacingX = sx, SpacingY = sy } : null;
        }

        static List<double> Lines(IEnumerable<double> values)
        {
            var lines = new List<double>();
            foreach (double v in values.OrderBy(v => v))
                if (lines.Count == 0 || v - lines[lines.Count - 1] > ToleranceM) lines.Add(v);
            return lines;
        }

        static bool Even(List<double> lines, out double? spacing)
        {
            spacing = null;
            if (lines.Count < 2) return true;
            double step = (lines[lines.Count - 1] - lines[0]) / (lines.Count - 1);
            for (int i = 1; i < lines.Count; i++)
                if (Math.Abs(lines[i] - lines[i - 1] - step) > ToleranceM) return false;
            spacing = step;
            return true;
        }
    }

    /// <summary>The working plane of a room: its outline moved in by the wall zone.</summary>
    public static class WorkingPlane
    {
        public static List<List<Vec2>> Rings(RoomPolygon room, double wallZoneM) =>
            room == null ? new List<List<Vec2>>() : room.Rings().Select((r, i) => Move(r.ToList(), i == 0 ? wallZoneM : -wallZoneM)).Where(r => r.Count >= 3).ToList();

        /// <summary>Area of the working plane, m²; the room's own area without a wall zone.</summary>
        public static double AreaM2(RoomPolygon room, double wallZoneM)
        {
            if (room == null) return double.NaN;
            if (!(wallZoneM > 0)) return room.EffectiveAreaM2;
            double sum = 0;
            int i = 0;
            List<List<Vec2>> rings = Rings(room, wallZoneM);
            // Where the zones of two walls overlap, the moved outline crosses itself and its area means nothing
            if (rings.Count == 0 || rings.SelectMany(r => r).Any(v => !room.ContainsPoint(v) || ToWalls(room, v) < wallZoneM * 0.99)) return double.NaN;
            foreach (List<Vec2> r in rings) sum += i++ == 0 ? Area(r) : -Area(r);
            return sum > 0 && sum <= room.EffectiveAreaM2 + 1e-6 ? sum : double.NaN;
        }

        /// <summary>A point well inside the room, away from its walls and from the given points.</summary>
        public static Vec2 Middle(RoomPolygon room, IReadOnlyList<Vec2> avoid)
        {
            const int n = 40;
            Vec2 lo = room.BoundsMin, hi = room.BoundsMax, best = (lo + hi) * 0.5;
            double top = double.MinValue;
            for (int i = 1; i < n; i++)
                for (int j = 1; j < n; j++)
                {
                    var p = new Vec2(lo.X + (hi.X - lo.X) * i / n, lo.Y + (hi.Y - lo.Y) * j / n);
                    if (!room.ContainsPoint(p)) continue;
                    double d = ToWalls(room, p);
                    foreach (Vec2 v in avoid) d = Math.Min(d, Vec2.Distance(p, v));
                    d -= 0.01 * Vec2.Distance(p, (lo + hi) * 0.5);      // of equal places the most central one
                    if (d > top) { top = d; best = p; }
                }
            return best;
        }

        /// <summary>Distance from a point to the nearest wall of its room, metres.</summary>
        internal static double ToWalls(RoomPolygon room, Vec2 p)
        {
            double d = double.MaxValue;
            foreach (IReadOnlyList<Vec2> ring in room.Rings())
                for (int k = 0; k < ring.Count; k++) d = Math.Min(d, ToSegment(p, ring[k], ring[(k + 1) % ring.Count]));
            return d;
        }

        static double ToSegment(Vec2 p, Vec2 a, Vec2 b)
        {
            Vec2 u = b - a;
            double l = Vec2.Dot(u, u), t = l > 0 ? Math.Max(0, Math.Min(1, Vec2.Dot(p - a, u) / l)) : 0;
            return Vec2.Distance(p, a + u * t);
        }

        static double Area(List<Vec2> r) => Math.Abs(Signed(r));

        static double Signed(List<Vec2> r)
        {
            double a = 0;
            for (int i = 0; i < r.Count; i++) a += Vec2.Cross(r[i], r[(i + 1) % r.Count]);
            return a / 2;
        }

        /// <summary>Every edge moved inwards by <paramref name="d"/> (outwards when negative).</summary>
        static List<Vec2> Move(List<Vec2> ring, double d)
        {
            var clean = new List<Vec2>();
            foreach (Vec2 v in ring)
                if (clean.Count == 0 || Vec2.Distance(clean[clean.Count - 1], v) > 1e-6) clean.Add(v);
            if (clean.Count > 1 && Vec2.Distance(clean[0], clean[clean.Count - 1]) <= 1e-6) clean.RemoveAt(clean.Count - 1);
            if (clean.Count < 3 || d == 0) return clean;
            double side = Signed(clean) > 0 ? 1 : -1;                // counter-clockwise: the inside is on the left
            var moved = new List<Vec2>();
            for (int i = 0; i < clean.Count; i++)
            {
                Vec2 p = clean[i], u = (p - clean[(i + clean.Count - 1) % clean.Count]).Normalized(), v = (clean[(i + 1) % clean.Count] - p).Normalized();
                var nu = new Vec2(-u.Y, u.X) * side;
                var nv = new Vec2(-v.Y, v.X) * side;
                double k = 1 + Vec2.Dot(nu, nv);
                moved.Add(k < 0.05 ? p + nu * d : p + (nu + nv) * (d / k));
            }
            return moved;
        }
    }
}
