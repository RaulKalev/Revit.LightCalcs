using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;

namespace LightCalcs.Visualization
{
    /// <summary>
    /// Numbers and capital letters drawn as lines, like DIALux evo writes values on isolines and value charts. Lines can be turned and laid on a surface
    /// in the 3D view, where no font is at hand. Lengths are in heights of a digit; the start of the base line is (0, 0).
    /// </summary>
    public static class StrokeFont
    {
        const double Digit = 0.6, Gap = 0.28, Point = 0.06;

        static readonly Dictionary<char, double[][]> Glyphs = new Dictionary<char, double[][]>
        {
            ['0'] = new[] { new[] { 0.1, 0, 0.5, 0, 0.6, 0.12, 0.6, 0.88, 0.5, 1, 0.1, 1, 0, 0.88, 0, 0.12, 0.1, 0 } },
            ['1'] = new[] { new[] { 0.1, 0.78, 0.35, 1, 0.35, 0 } },
            ['2'] = new[] { new[] { 0, 0.88, 0.1, 1, 0.5, 1, 0.6, 0.88, 0.6, 0.62, 0.5, 0.5, 0.1, 0.42, 0, 0.3, 0, 0, 0.6, 0 } },
            ['3'] = new[] { new[] { 0, 1, 0.5, 1, 0.6, 0.88, 0.6, 0.64, 0.5, 0.53, 0.18, 0.53 }, new[] { 0.5, 0.53, 0.6, 0.42, 0.6, 0.12, 0.5, 0, 0, 0 } },
            ['4'] = new[] { new[] { 0.45, 0, 0.45, 1, 0, 0.32, 0.6, 0.32 } },
            ['5'] = new[] { new[] { 0.58, 1, 0, 1, 0, 0.56, 0.5, 0.56, 0.6, 0.45, 0.6, 0.12, 0.5, 0, 0, 0 } },
            ['6'] = new[] { new[] { 0.55, 1, 0.1, 1, 0, 0.88, 0, 0.12, 0.1, 0, 0.5, 0, 0.6, 0.12, 0.6, 0.43, 0.5, 0.55, 0, 0.55 } },
            ['7'] = new[] { new[] { 0, 1, 0.6, 1, 0.2, 0 } },
            ['8'] = new[] { new[] { 0.1, 0.53, 0, 0.64, 0, 0.88, 0.1, 1, 0.5, 1, 0.6, 0.88, 0.6, 0.64, 0.5, 0.53, 0.1, 0.53, 0, 0.42, 0, 0.12, 0.1, 0, 0.5, 0, 0.6, 0.12, 0.6, 0.42, 0.5, 0.53 } },
            ['9'] = new[] { new[] { 0.05, 0, 0.5, 0, 0.6, 0.12, 0.6, 0.88, 0.5, 1, 0.1, 1, 0, 0.88, 0, 0.57, 0.1, 0.45, 0.6, 0.45 } },
            ['-'] = new[] { new[] { 0.05, 0.5, 0.55, 0.5 } },
            ['–'] = new[] { new[] { 0.05, 0.5, 0.55, 0.5 } },
            ['.'] = new[] { new[] { 0, 0, Point, 0, Point, Point, 0, Point, 0, 0 } },
            ['A'] = new[] { new[] { 0.0, 0, 0, 0.7, 0.3, 1, 0.6, 0.7, 0.6, 0 }, new[] { 0.0, 0.4, 0.6, 0.4 } },
            ['B'] = new[] { new[] { 0.0, 0, 0, 1, 0.45, 1, 0.58, 0.88, 0.58, 0.65, 0.45, 0.53, 0, 0.53 }, new[] { 0.45, 0.53, 0.6, 0.4, 0.6, 0.13, 0.47, 0, 0, 0 } },
            ['C'] = new[] { new[] { 0.6, 0.85, 0.48, 1, 0.12, 1, 0, 0.85, 0, 0.15, 0.12, 0, 0.48, 0, 0.6, 0.15 } },
            ['D'] = new[] { new[] { 0.0, 0, 0, 1, 0.4, 1, 0.6, 0.8, 0.6, 0.2, 0.4, 0, 0, 0 } },
            ['E'] = new[] { new[] { 0.6, 0, 0, 0, 0, 1, 0.6, 1 }, new[] { 0.0, 0.53, 0.45, 0.53 } },
            ['F'] = new[] { new[] { 0.0, 0, 0, 1, 0.6, 1 }, new[] { 0.0, 0.53, 0.45, 0.53 } },
            ['G'] = new[] { new[] { 0.6, 0.85, 0.48, 1, 0.12, 1, 0, 0.85, 0, 0.15, 0.12, 0, 0.48, 0, 0.6, 0.15, 0.6, 0.45, 0.35, 0.45 } },
            ['H'] = new[] { new[] { 0.0, 0, 0, 1 }, new[] { 0.6, 0, 0.6, 1 }, new[] { 0.0, 0.53, 0.6, 0.53 } },
            ['I'] = new[] { new[] { 0.3, 0, 0.3, 1 } },
            ['J'] = new[] { new[] { 0.0, 0.15, 0.12, 0, 0.42, 0, 0.54, 0.15, 0.54, 1 } },
            ['K'] = new[] { new[] { 0.0, 0, 0, 1 }, new[] { 0.6, 1, 0, 0.45 }, new[] { 0.18, 0.6, 0.6, 0 } },
            ['L'] = new[] { new[] { 0.0, 1, 0, 0, 0.6, 0 } },
            ['M'] = new[] { new[] { 0.0, 0, 0, 1, 0.3, 0.5, 0.6, 1, 0.6, 0 } },
            ['N'] = new[] { new[] { 0.0, 0, 0, 1, 0.6, 0, 0.6, 1 } },
            ['O'] = new[] { new[] { 0.12, 0, 0.48, 0, 0.6, 0.15, 0.6, 0.85, 0.48, 1, 0.12, 1, 0, 0.85, 0, 0.15, 0.12, 0 } },
            ['P'] = new[] { new[] { 0.0, 0, 0, 1, 0.48, 1, 0.6, 0.88, 0.6, 0.6, 0.48, 0.47, 0, 0.47 } },
            ['Q'] = new[] { new[] { 0.12, 0, 0.48, 0, 0.6, 0.15, 0.6, 0.85, 0.48, 1, 0.12, 1, 0, 0.85, 0, 0.15, 0.12, 0 }, new[] { 0.36, 0.24, 0.62, -0.06 } },
            ['R'] = new[] { new[] { 0.0, 0, 0, 1, 0.48, 1, 0.6, 0.88, 0.6, 0.6, 0.48, 0.47, 0, 0.47 }, new[] { 0.3, 0.47, 0.6, 0 } },
            ['S'] = new[] { new[] { 0.6, 0.86, 0.48, 1, 0.12, 1, 0, 0.88, 0, 0.65, 0.12, 0.53, 0.48, 0.47, 0.6, 0.35, 0.6, 0.12, 0.48, 0, 0.12, 0, 0, 0.14 } },
            ['T'] = new[] { new[] { 0.0, 1, 0.6, 1 }, new[] { 0.3, 1, 0.3, 0 } },
            ['U'] = new[] { new[] { 0.0, 1, 0, 0.15, 0.12, 0, 0.48, 0, 0.6, 0.15, 0.6, 1 } },
            ['V'] = new[] { new[] { 0.0, 1, 0.3, 0, 0.6, 1 } },
            ['W'] = new[] { new[] { 0.0, 1, 0.13, 0, 0.3, 0.6, 0.47, 0, 0.6, 1 } },
            ['X'] = new[] { new[] { 0.0, 0, 0.6, 1 }, new[] { 0.0, 1, 0.6, 0 } },
            ['Y'] = new[] { new[] { 0.0, 1, 0.3, 0.5, 0.6, 1 }, new[] { 0.3, 0.5, 0.3, 0 } },
            ['Z'] = new[] { new[] { 0.0, 1, 0.6, 1, 0, 0, 0.6, 0 } },
            ['('] = new[] { new[] { 0.4, 1.05, 0.2, 0.8, 0.2, 0.2, 0.4, -0.05 } },
            [')'] = new[] { new[] { 0.2, 1.05, 0.4, 0.8, 0.4, 0.2, 0.2, -0.05 } },
            ['/'] = new[] { new[] { 0.0, 0, 0.6, 1 } },
            ['_'] = new[] { new[] { 0.0, 0, 0.6, 0 } },
            ['+'] = new[] { new[] { 0.05, 0.5, 0.55, 0.5 }, new[] { 0.3, 0.25, 0.3, 0.75 } },
            [':'] = new[] { new[] { 0.28, 0.2, 0.34, 0.2 }, new[] { 0.28, 0.7, 0.34, 0.7 } },
            [','] = new[] { new[] { 0.32, 0.08, 0.24, -0.12 } }
        };

        // Letters with a mark on top: the letter, and the lines of the mark
        static readonly Dictionary<char, (char Letter, double[][] Mark)> Marked = new Dictionary<char, (char, double[][])>
        {
            ['Ä'] = ('A', Dots), ['Ö'] = ('O', Dots), ['Ü'] = ('U', Dots), ['Õ'] = ('O', Tilde), ['Š'] = ('S', Caron), ['Ž'] = ('Z', Caron)
        };
        static double[][] Dots => new[] { new[] { 0.12, 1.15, 0.18, 1.15 }, new[] { 0.42, 1.15, 0.48, 1.15 } };
        static double[][] Tilde => new[] { new[] { 0.08, 1.12, 0.2, 1.2, 0.4, 1.12, 0.52, 1.2 } };
        static double[][] Caron => new[] { new[] { 0.12, 1.24, 0.3, 1.1, 0.48, 1.24 } };

        static double Advance(char c) => (c == '.' ? Point : Digit) + Gap;

        public static double Width(string text)
        {
            double w = 0;
            foreach (char c in text ?? "") w += Advance(c);
            return w > 0 ? w - Gap : 0;
        }

        /// <summary>The lines of a text, small letters as capitals; a sign it does not know leaves a gap.</summary>
        public static List<List<Vec2>> Strokes(string text)
        {
            var lines = new List<List<Vec2>>();
            double x = 0;
            foreach (char c in text ?? "")
            {
                char upper = char.ToUpperInvariant(c);
                double[][] mark = null;
                if (Marked.TryGetValue(upper, out var marked)) { upper = marked.Letter; mark = marked.Mark; }
                if (Glyphs.TryGetValue(upper, out double[][] glyph))
                    foreach (double[] g in mark == null ? glyph : glyph.Concat(mark))
                    {
                        var line = new List<Vec2>();
                        for (int i = 0; i < g.Length; i += 2) line.Add(new Vec2(x + g[i], g[i + 1]));
                        lines.Add(line);
                    }
                x += Advance(c);
            }
            return lines;
        }
    }
}
