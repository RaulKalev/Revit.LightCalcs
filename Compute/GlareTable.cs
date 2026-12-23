using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using LightCalcs.Domain;
using LightCalcs.Photometry;

namespace LightCalcs.Compute
{
    /// <summary>
    /// UGR of one luminaire type in a standard room (the tabular method of CIE 117 / CIE 190, which the limits of EN 12464-1 are
    /// meant for): the whole ceiling is filled with this luminaire at a spacing of a quarter of its height above the eyes, and
    /// the observer sits at the middle of a wall and looks straight across the room. Room sizes are in multiples of
    /// that height H. Revit-free and thread-safe.
    /// </summary>
    public sealed class GlareTable
    {
        /// <summary>Luminaire spacing over H.</summary>
        public const double SpacingToHeight = 0.25;

        /// <summary>Room sizes of the printed table: X across the line of sight, Y along it, in multiples of H.</summary>
        public static readonly (int X, int Y)[] Rooms =
        {
            (2, 2), (3, 2), (4, 2), (6, 2), (8, 2), (12, 2),
            (2, 4), (3, 4), (4, 4), (6, 4), (8, 4), (12, 4),
            (4, 8), (6, 8), (8, 8), (12, 8),
            (4, 12), (6, 12), (8, 12)
        };

        /// <summary>Reflectances of the printed table: ceiling, walls, floor.</summary>
        public static readonly (double Ceiling, double Walls, double Floor)[] Reflectances =
        {
            (0.7, 0.5, 0.2), (0.7, 0.3, 0.2), (0.5, 0.5, 0.2), (0.5, 0.3, 0.2), (0.3, 0.3, 0.2)
        };

        const int GammaSteps = 90, CSteps = 36, Positions = 8;

        readonly LightDistribution _light;
        readonly PhotometricData _data;
        readonly double[,] _cd = new double[GammaSteps, CSteps];     // at the middle of each step
        readonly double _down, _up;

        /// <summary>The table of a luminaire, or null when its file gives no size of the luminous opening (its luminance is then not known).</summary>
        public static GlareTable For(LoadedPhotometry photometry) =>
            photometry?.Distribution == null ? null : Tables.GetValue(photometry.Distribution, _ => new Slot { Table = Create(photometry) }).Table;

        sealed class Slot { public GlareTable Table; }

        static readonly ConditionalWeakTable<LightDistribution, Slot> Tables = new ConditionalWeakTable<LightDistribution, Slot>();

        static GlareTable Create(LoadedPhotometry photometry)
        {
            PhotometricData d = photometry?.Result?.Data;
            if (photometry?.Distribution == null || d == null || d.C0Orientation == C0PlaneOrientation.Unknown) return null;
            if (!(d.LuminousLengthM > 0 && d.LuminousWidthM > 0)) return null;
            return new GlareTable(photometry.Distribution, d);
        }

        GlareTable(LightDistribution light, PhotometricData data)
        {
            _light = light;
            _data = data;
            for (int g = 0; g < GammaSteps; g++)
                for (int c = 0; c < CSteps; c++)
                {
                    _cd[g, c] = light.IntensityAt((c + 0.5) * 360 / CSteps, (g + 0.5) * 180 / GammaSteps);
                    double flux = _cd[g, c] * SolidAngle(g);
                    if (g < GammaSteps / 2) _down += flux; else _up += flux;
                }
        }

        static double SolidAngle(int g) =>
            2 * Math.PI / CSteps * (Math.Cos(g * Math.PI / GammaSteps) - Math.Cos((g + 1) * Math.PI / GammaSteps));

        /// <summary>
        /// UGR in a room <paramref name="x"/> · H wide (across the line of sight) and <paramref name="y"/> · H deep.
        /// <paramref name="crosswise"/>: the luminaires' length lies across the line of sight; otherwise the observer looks along it.
        /// Not cut off at 10. NaN when no light is reflected.
        /// </summary>
        public double Ugr(double x, double y, double ceiling, double walls, double floor, bool crosswise)
        {
            if (!(x > 0 && y > 0)) return double.NaN;
            Room room = _rooms.GetOrAdd((x, y, crosswise), k => Measure(k.X, k.Y, k.Crosswise));
            double background = WallIndirect(x, y, room.Luminaires, ceiling, walls, floor, room.OnFloor) / Math.PI;
            if (background <= 0) return double.NaN;
            return room.Sum <= 0 ? 0 : 8 * Math.Log10(0.25 / background * room.Sum);
        }

        /// <summary>What does not depend on the reflectances: the luminaires' glare sum and the light that reaches the lower plane directly.</summary>
        sealed class Room { public int Luminaires; public double Sum, OnFloor; }

        readonly ConcurrentDictionary<(double X, double Y, bool Crosswise), Room> _rooms = new ConcurrentDictionary<(double X, double Y, bool Crosswise), Room>();

        Room Measure(double x, double y, bool crosswise)
        {
            // The observer sits in the middle of the wall y = 0 and looks along +Y; H = 1
            // C0 lies across the length, so an observer looking across the length looks in the C0 plane
            Vec3 view = new Vec3(0, 1, 0), right = new Vec3(1, 0, 0);
            Vec3 c0 = crosswise ? view : right, c90 = crosswise ? right : view;
            if (_data.C0Orientation == C0PlaneOrientation.AlongLength) (c0, c90) = (c90, c0);
            bool along = _data.C0Orientation == C0PlaneOrientation.AlongLength;
            var opening = new DirectIlluminanceEngine.Emitter
            {
                Axis = new Vec3(0, 0, -1), C0 = c0, C90 = c90,
                AlongC0 = along ? _data.LuminousLengthM : _data.LuminousWidthM,
                AlongC90 = along ? _data.LuminousWidthM : _data.LuminousLengthM,
                HeightM = _data.LuminousHeightM, Openings = _data.EqualParts,
                Round = _data.LuminousShape == LuminousShape.Circular || _data.LuminousShape == LuminousShape.Elliptical
            };

            int nx = Math.Max(1, (int)Math.Round(x / SpacingToHeight)), ny = Math.Max(1, (int)Math.Round(y / SpacingToHeight));
            double sum = 0;
            for (int i = 0; i < nx; i++)
                for (int j = 0; j < ny; j++)
                {
                    var fromEye = new Vec3((i + 0.5) * x / nx - x / 2, (j + 0.5) * y / ny, 1);
                    double p = GlareRating.PositionIndex(fromEye, view);
                    if (double.IsInfinity(p)) continue;
                    Vec3 toEye = fromEye * (-1 / fromEye.Length);
                    double gamma = Math.Acos(Math.Max(-1, Math.Min(1, -toEye.Z))) * 180 / Math.PI;
                    double c = Math.Atan2(Vec3.Dot(toEye, c90), Vec3.Dot(toEye, c0)) * 180 / Math.PI;
                    sum += GlareRating.Source(_light.IntensityAt(c, gamma), opening.ProjectedM2(toEye), fromEye, view);
                }

            // Lumens of one luminaire that reach the lower plane before a wall
            double onFloor = 0;
            for (int i = 0; i < Positions; i++)
                for (int j = 0; j < Positions; j++)
                {
                    double px = (i + 0.5) / Positions * x, py = (j + 0.5) / Positions * y;
                    for (int g = 0; g < GammaSteps / 2; g++)
                    {
                        double r = Math.Tan((g + 0.5) * Math.PI / GammaSteps), solid = SolidAngle(g);
                        for (int c = 0; c < CSteps; c++)
                        {
                            double a = (c + 0.5) * 2 * Math.PI / CSteps;
                            Vec3 d = c0 * Math.Cos(a) + c90 * Math.Sin(a);
                            double fx = px + d.X * r, fy = py + d.Y * r;
                            if (fx >= 0 && fx <= x && fy >= 0 && fy <= y) onFloor += _cd[g, c] * solid;
                        }
                    }
                }
            return new Room { Luminaires = nx * ny, Sum = sum, OnFloor = onFloor / (Positions * Positions) };
        }

        /// <summary>
        /// Mean reflected illuminance on the walls between the luminaires and the eyes: light exchange between the ceiling, the walls
        /// and the plane at eye height, which reflects like the floor.
        /// </summary>
        double WallIndirect(double x, double y, int luminaires, double rc, double rw, double rf, double onFloor)
        {
            double plane = x * y, wallArea = 2 * (x + y);
            double directCeiling = luminaires * _up / plane, directFloor = luminaires * onFloor / plane, directWall = luminaires * (_down - onFloor) / wallArea;
            double cf = ParallelRectangles(x, y), cw = 1 - cf, wc = plane * cw / wallArea, ww = 1 - 2 * wc;
            double ec = directCeiling, ew = directWall, ef = directFloor;
            for (int k = 0; k < 200; k++)
            {
                double c = directCeiling + cf * rf * ef + cw * rw * ew;
                double f = directFloor + cf * rc * c + cw * rw * ew;
                double w = directWall + wc * (rc * c + rf * f) + ww * rw * ew;
                bool done = Math.Abs(c - ec) + Math.Abs(f - ef) + Math.Abs(w - ew) < 1e-9 * (c + f + w);
                ec = c; ef = f; ew = w;
                if (done) break;
            }
            return ew - directWall;
        }

        /// <summary>View factor between two equal rectangles facing each other at distance 1.</summary>
        internal static double ParallelRectangles(double x, double y)
        {
            double a = 1 + x * x, b = 1 + y * y, ra = Math.Sqrt(a), rb = Math.Sqrt(b);
            return 2 / (Math.PI * x * y) * (Math.Log(Math.Sqrt(a * b / (a + b - 1))) + x * rb * Math.Atan(x / rb) + y * ra * Math.Atan(y / ra)
                                            - x * Math.Atan(x) - y * Math.Atan(y));
        }
    }
}
