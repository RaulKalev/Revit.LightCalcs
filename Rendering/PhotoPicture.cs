using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace LightCalcs.Rendering
{
    /// <summary>A picture in linear light, top row first, red, green and blue in turn.</summary>
    public sealed class PhotoPicture
    {
        public int Width { get; private set; }
        public int Height { get; private set; }
        public float[] Rgb { get; private set; }

        /// <summary>How much of each pixel is filled, 0..1; null = all of them. A picture from outside is empty behind the rooms.</summary>
        public float[] Alpha { get; private set; }

        public PhotoPicture(int width, int height, float[] rgb, float[] alpha = null) { Width = width; Height = height; Rgb = rgb; Alpha = alpha; }

        // ------------------------------------------------------------------ reading

        /// <summary>Reads what Cycles writes: OpenEXR in scan lines, 32-bit floats, uncompressed or ZIP.</summary>
        public static PhotoPicture ReadExr(string path)
        {
            byte[] b = File.ReadAllBytes(path);
            if (b.Length < 16 || BitConverter.ToInt32(b, 0) != 20000630) throw new InvalidDataException("not an OpenEXR picture");
            int i = 8;
            string Text(ref int at) { int s = at; while (b[at] != 0) at++; return Encoding.ASCII.GetString(b, s, at++ - s); }
            var header = new Dictionary<string, (int At, int Size)>();
            while (b[i] != 0)
            {
                string name = Text(ref i);
                Text(ref i);
                int size = BitConverter.ToInt32(b, i);
                header[name] = (i + 4, size);
                i += 4 + size;
            }
            i++;
            var channels = new List<string>();
            for (int c = header["channels"].At; b[c] != 0; c += 16)
            {
                channels.Add(Text(ref c));
                if (BitConverter.ToInt32(b, c) != 2) throw new InvalidDataException("the picture is not in 32-bit floats");
            }
            int box = header["dataWindow"].At;
            int x0 = BitConverter.ToInt32(b, box), y0 = BitConverter.ToInt32(b, box + 4), w = BitConverter.ToInt32(b, box + 8) - x0 + 1, h = BitConverter.ToInt32(b, box + 12) - y0 + 1;
            byte compression = b[header["compression"].At];
            if (compression != 0 && compression != 2 && compression != 3) throw new InvalidDataException("the picture's compression is not known");
            int per = compression == 3 ? 16 : 1, row = w * channels.Count * 4;
            int[] rgb = new[] { "R", "G", "B" }.Select(c => channels.IndexOf(c)).ToArray();
            if (rgb.Any(c => c < 0)) throw new InvalidDataException("the picture has no colours");
            var pixels = new float[w * h * 3];
            int clear = channels.IndexOf("A");
            float[] alpha = clear < 0 ? null : new float[w * h];
            for (int block = 0; block < (h + per - 1) / per; block++)
            {
                int at = checked((int)BitConverter.ToInt64(b, i + block * 8)), y = BitConverter.ToInt32(b, at) - y0, size = BitConverter.ToInt32(b, at + 4);
                int rows = Math.Min(per, h - y), full = rows * row, from = at + 8;
                byte[] data = b;
                if (size < full) { data = Unpack(b, from, size, full); from = 0; }
                for (int r = 0; r < rows && alpha != null; r++)
                    for (int x = 0; x < w; x++) alpha[(y + r) * w + x] = BitConverter.ToSingle(data, from + r * row + (clear * w + x) * 4);
                for (int r = 0; r < rows; r++)
                    for (int k = 0; k < 3; k++)
                        for (int x = 0; x < w; x++)
                            pixels[((y + r) * w + x) * 3 + k] = BitConverter.ToSingle(data, from + r * row + (rgb[k] * w + x) * 4);
            }
            return new PhotoPicture(w, h, pixels, alpha);
        }

        static byte[] Unpack(byte[] b, int from, int size, int full)
        {
            var d = new byte[full];
            using (var stream = new DeflateStream(new MemoryStream(b, from + 2, size - 2), CompressionMode.Decompress))     // after the two bytes of the zlib header
                for (int n = 0; n < full;)
                {
                    int got = stream.Read(d, n, full - n);
                    if (got == 0) throw new InvalidDataException("the picture file is cut short");
                    n += got;
                }
            for (int k = 1; k < full; k++) d[k] = (byte)(d[k - 1] + d[k] - 128);
            var result = new byte[full];
            int half = (full + 1) / 2;
            for (int k = 0; k < full; k++) result[k] = d[k % 2 == 0 ? k / 2 : half + k / 2];
            return result;
        }

        // ------------------------------------------------------------------ showing

        // The AgX display transform: into its colour space (rows), and the polynomial fit of its default curve
        static readonly double[] In =
        {
            0.842479062253094, 0.0784335999999992, 0.0792237451477643, 0.0423282422610123, 0.878468636469772, 0.0791661274605434,
            0.0423756549057051, 0.0784336, 0.879142973793104
        };
        static readonly double[] Out = Invert(In);
        const double LowEv = -12.47393, HighEv = 4.026069;

        static double Curve(double v)
        {
            v = Math.Max(0, Math.Min(1, (Math.Log(Math.Max(v, 1e-10), 2) - LowEv) / (HighEv - LowEv)));
            double v2 = v * v, v4 = v2 * v2;
            return 15.5 * v4 * v2 - 40.14 * v4 * v + 31.96 * v4 - 6.868 * v2 * v + 0.4298 * v2 + 0.1191 * v - 0.00232;
        }

        double Luminance(int i) => 0.2126 * Rgb[i * 3] + 0.7152 * Rgb[i * 3 + 1] + 0.0722 * Rgb[i * 3 + 2];

        /// <summary>The mean brightness, with the lamps themselves held back so that they do not darken the rest.</summary>
        public double MeanLuminance()
        {
            double[] y = Enumerable.Range(0, Width * Height).Where(i => Alpha == null || Alpha[i] > 0.5).Select(Luminance).Where(v => !double.IsNaN(v)).ToArray();
            if (y.Length == 0) return 0;
            double[] sorted = y.OrderBy(v => v).ToArray();
            double median = sorted[sorted.Length / 2], most = median > 0 ? 20 * median : double.PositiveInfinity;
            return y.Average(v => Math.Min(v, most));
        }

        /// <summary>
        /// The picture for a screen, blue, green, red, alpha. The brightness is set by the picture's mean, as a camera does, so a dim
        /// room does not look dimmer than a bright one; <paramref name="stops"/> makes it brighter or darker.
        /// <paramref name="behind"/> (blue, green, red) shows where the picture is empty.
        /// </summary>
        public byte[] ToBgra(double stops = 0, byte[] behind = null)
        {
            double mean = MeanLuminance(), gain = mean > 0 ? 0.25 / mean * Math.Pow(2, stops) : 1;
            var bytes = new byte[Width * Height * 4];
            Parallel.For(0, Height, row =>
            {
                for (int i = row * Width; i < (row + 1) * Width; i++)
                {
                    double r = Safe(Rgb[i * 3]) * gain, g = Safe(Rgb[i * 3 + 1]) * gain, b = Safe(Rgb[i * 3 + 2]) * gain;
                    double x = Curve(In[0] * r + In[1] * g + In[2] * b), y = Curve(In[3] * r + In[4] * g + In[5] * b), z = Curve(In[6] * r + In[7] * g + In[8] * b);
                    bytes[i * 4 + 2] = Code(Out[0] * x + Out[1] * y + Out[2] * z);
                    bytes[i * 4 + 1] = Code(Out[3] * x + Out[4] * y + Out[5] * z);
                    bytes[i * 4] = Code(Out[6] * x + Out[7] * y + Out[8] * z);
                    bytes[i * 4 + 3] = 255;
                    if (Alpha == null || behind == null || !(Alpha[i] < 1)) continue;
                    // The light is already weighted with the filled share
                    double empty = 1 - Math.Max(0, Alpha[i]);
                    for (int k = 0; k < 3; k++) bytes[i * 4 + k] = (byte)Math.Min(255, bytes[i * 4 + k] + behind[k] * empty + 0.5);
                }
            });
            return bytes;
        }

        static double Safe(float v) => v > 0 && !float.IsInfinity(v) ? v : 0;

        /// <summary>The fit is made for a display with a gamma of 2.2; the file is sRGB.</summary>
        static byte Code(double v)
        {
            v = Math.Pow(Math.Max(0, Math.Min(1, v)), 2.2);
            v = v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
            return (byte)(v * 255 + 0.5);
        }

        static double[] Invert(double[] m)
        {
            double c0 = m[4] * m[8] - m[5] * m[7], c1 = m[5] * m[6] - m[3] * m[8], c2 = m[3] * m[7] - m[4] * m[6], det = m[0] * c0 + m[1] * c1 + m[2] * c2;
            return new[]
            {
                c0 / det, (m[2] * m[7] - m[1] * m[8]) / det, (m[1] * m[5] - m[2] * m[4]) / det,
                c1 / det, (m[0] * m[8] - m[2] * m[6]) / det, (m[2] * m[3] - m[0] * m[5]) / det,
                c2 / det, (m[1] * m[6] - m[0] * m[7]) / det, (m[0] * m[4] - m[1] * m[3]) / det
            };
        }
    }
}
