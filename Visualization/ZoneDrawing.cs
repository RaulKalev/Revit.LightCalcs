using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Report;

namespace LightCalcs.Visualization
{
    /// <summary>Which side of its anchor point a label's text is on.</summary>
    public enum ZoneLabelAlign { Left, Center, Right }

    /// <summary>A straight line of a zone, metres.</summary>
    public class ZoneLine
    {
        public Vec2 A { get; set; }
        public Vec2 B { get; set; }
        public RoomOutcome Outcome { get; set; }

        /// <summary>A centre line: thin. Not dashed, because the line the route was picked from shows through the gaps.</summary>
        public bool IsCentre { get; set; }
    }

    /// <summary>A ring around a luminaire over its intensity limit, metres.</summary>
    public class ZoneRing
    {
        public Vec2 Center { get; set; }
        public double Radius { get; set; }
        public RoomOutcome Outcome { get; set; }
    }

    /// <summary>Solid squares of one zone that make one filled region; they never overlap each other.</summary>
    public class ZoneFill
    {
        public List<List<Vec2>> Squares { get; set; } = new List<List<Vec2>>();
        public RoomOutcome Outcome { get; set; }
    }

    /// <summary>A label: <see cref="At"/> is the middle of the text's height, on the side <see cref="Align"/> says.</summary>
    public class ZoneLabel
    {
        public string Text { get; set; } = "";
        public Vec2 At { get; set; }
        public ZoneLabelAlign Align { get; set; }
        public RoomOutcome Outcome { get; set; }

        /// <summary>The space kept for the text, along the view's right and up directions, metres.</summary>
        public double Left { get; set; }
        public double Bottom { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
    }

    /// <summary>Everything the Revit renderer draws for an area's zones, in drawing order.</summary>
    public class ZoneDrawingPlan
    {
        /// <summary>White areas under the lines and markers on a heatmap, each a filled region: its outline, and a hole for a ring.</summary>
        public List<List<List<Vec2>>> Halos { get; } = new List<List<List<Vec2>>>();
        public List<ZoneLine> Lines { get; } = new List<ZoneLine>();
        public List<ZoneRing> Rings { get; } = new List<ZoneRing>();
        public List<ZoneFill> Fills { get; } = new List<ZoneFill>();
        public List<ZoneLabel> Labels { get; } = new List<ZoneLabel>();
        public bool IsEmpty => Lines.Count == 0 && Rings.Count == 0 && Fills.Count == 0 && Labels.Count == 0;
    }

    /// <summary>
    /// Decides how escape routes, open areas, places and equipment are drawn in a Revit plan view: what the viewer and the report
    /// show, with sizes on paper turned into metres by the view's scale. No Revit types, so the harness and the tests run it.
    /// </summary>
    public static class ZoneDrawing
    {
        // Sizes on paper, mm
        public const double TextMm = 2.0;
        const double MarkerMm = 1.6, DotMm = 0.5, RingMm = 3.5, GapMm = 1.0, LineHaloMm = 1.4, CentreHaloMm = 0.9;

        /// <summary>Line width, height and character width of the labels, in text sizes (Arial bold, estimated on the wide side).</summary>
        public const double RowHeight = 1.7, CharWidth = 0.85;

        /// <summary>Lines shorter than this are left out: Revit refuses curves under 0.8 mm.</summary>
        const double MinLineM = 0.002;

        static readonly RoomOutcome[] Outcomes = { RoomOutcome.Pass, RoomOutcome.Fail, RoomOutcome.NotAssessed };

        /// <summary>The verdict's colour, as in the report.</summary>
        public static Rgba Ink(RoomOutcome o) =>
            o == RoomOutcome.Pass ? new Rgba(0x10, 0x7C, 0x10) : o == RoomOutcome.Fail ? new Rgba(0xC4, 0x2B, 0x1C) : new Rgba(0x20, 0x20, 0x20);

        /// <summary>Name of the white filled-region type under the lines on a heatmap.</summary>
        public const string HaloStyleName = HeatmapMath.RegionTypePrefix + "Zone Edge";

        /// <summary>
        /// Name of the line style, text type and filled-region type of a verdict, e.g. "LightCalcs_Zone Pass". Everything the
        /// plugin draws has a style or type with <see cref="HeatmapMath.RegionTypePrefix"/>, which is how it finds its own again.
        /// </summary>
        public static string StyleName(RoomOutcome o, bool centre = false) =>
            HeatmapMath.RegionTypePrefix + "Zone " + (o == RoomOutcome.Pass ? "Pass" : o == RoomOutcome.Fail ? "Fail" : "Not assessed") + (centre ? " centre line" : "");

        /// <summary>A label's text: the name, the lowest value and the verdict in words, since a print may be black and white.</summary>
        public static string LabelText(FigureZone z, ReportText t) =>
            z.Label + (z.Outcome == RoomOutcome.Pass ? ", " + t.Pass.ToLowerInvariant() : z.Outcome == RoomOutcome.Fail ? ", " + t.Fail.ToLowerInvariant() : "");

        /// <summary>
        /// The drawing of <paramref name="zones"/> at 1:<paramref name="scale"/>. <paramref name="keepClear"/> are points labels should not
        /// cover (luminaires), <paramref name="right"/> is the view's right direction in the plan (a rotated view turns the texts).
        /// <paramref name="onHeatmap"/> puts a white edge under the lines: a failed zone's red would vanish on the red of the lowest values.
        /// </summary>
        public static ZoneDrawingPlan Plan(IEnumerable<FigureZone> zones, double scale, ReportText text, IEnumerable<Vec2> keepClear = null, Vec2? right = null, bool onHeatmap = false)
        {
            var plan = new ZoneDrawingPlan();
            List<FigureZone> all = (zones ?? new List<FigureZone>()).ToList();
            double mm = Math.Max(1, scale) / 1000;
            Vec2 r = (right ?? new Vec2(1, 0)).Normalized();
            if (r.Length < 0.5) r = new Vec2(1, 0);
            var up = new Vec2(-r.Y, r.X);

            void Halo(params List<Vec2>[] loops)
            {
                if (onHeatmap) plan.Halos.Add(loops.ToList());
            }
            List<Vec2> Circle(Vec2 c, double radius) =>
                Enumerable.Range(0, 24).Select(i => c + new Vec2(Math.Cos(i * Math.PI / 12), Math.Sin(i * Math.PI / 12)) * radius).ToList();
            void Line(Vec2 a, Vec2 b, RoomOutcome o, bool centre)
            {
                if (Vec2.Distance(a, b) < MinLineM) return;
                plan.Lines.Add(new ZoneLine { A = a, B = b, Outcome = o, IsCentre = centre });
                double half = (centre ? CentreHaloMm : LineHaloMm) * mm / 2;
                Vec2 x = (b - a).Normalized() * half, y = new Vec2(-x.Y, x.X);
                Halo(new List<Vec2> { a - x - y, b + x - y, b + x + y, a - x + y });
            }
            List<Vec2> Square(Vec2 c, double side)
            {
                Vec2 x = r * (side / 2), y = up * (side / 2);
                return new List<Vec2> { c - x - y, c + x - y, c + x + y, c - x + y };
            }

            foreach (FigureZone z in all)
            {
                foreach (List<Vec2> ring in z.Evaluated)
                    for (int i = 0; i < ring.Count; i++) Line(ring[i], ring[(i + 1) % ring.Count], z.Outcome, false);
                for (int i = 1; i < z.CentreLine.Count; i++) Line(z.CentreLine[i - 1], z.CentreLine[i], z.Outcome, true);
                foreach (Vec2 g in z.Glaring)
                {
                    plan.Rings.Add(new ZoneRing { Center = g, Radius = RingMm * mm, Outcome = z.Outcome });
                    Halo(Circle(g, (RingMm + LineHaloMm / 2) * mm), Circle(g, (RingMm - LineHaloMm / 2) * mm));
                }

                // The points are at most 0.25 m apart, closer at bends: small squares, without those that would touch another
                double side = Math.Max(0.005, Math.Min(DotMm * mm, 0.1));
                var kept = new List<Vec2>();
                foreach (Vec2 d in z.Dark)
                    if (!kept.Any(k => Vec2.Distance(k, d) < side * 1.5)) kept.Add(d);
                if (kept.Count > 0) plan.Fills.Add(new ZoneFill { Outcome = z.Outcome, Squares = kept.Select(d => Square(d, side)).ToList() });
            }

            // Markers and labels last, so no other zone's lines cover them
            double gap = 0.2 * mm;                                 // kept between a label and anything else
            var taken = new List<double[]>();                      // left, bottom, right, top in the view's directions
            double[] Around(Vec2 p, double half)
            {
                double u = Vec2.Dot(p, r), v = Vec2.Dot(p, up);
                return new[] { u - half, v - half, u + half, v + half };
            }
            bool Hits(double[] a, IEnumerable<double[]> others) =>
                others.Any(b => a[0] < b[2] + gap && b[0] < a[2] + gap && a[1] < b[3] + gap && b[1] < a[3] + gap);

            var anchors = new List<(FigureZone Zone, Vec2 At)>();
            foreach (FigureZone z in all)
            {
                Vec2? at = z.MinAt ?? (z.CentreLine.Count > 0 ? z.CentreLine[0] : z.Evaluated.Count > 0 ? z.Evaluated[0][0] : (Vec2?)null);
                if (at == null) continue;
                if (z.MinAt.HasValue)
                {
                    plan.Fills.Add(new ZoneFill { Outcome = z.Outcome, Squares = { Square(at.Value, Math.Max(0.005, MarkerMm * mm)) } });
                    Halo(Square(at.Value, Math.Max(0.01, (MarkerMm + 0.8) * mm)));
                    taken.Add(Around(at.Value, MarkerMm * mm / 2));
                }
                foreach (Vec2 g in z.Glaring) taken.Add(Around(g, RingMm * mm));
                anchors.Add((z, at.Value));
            }
            foreach (Vec2 p in keepClear ?? new List<Vec2>()) taken.Add(Around(p, 1.5 * mm));

            var labels = new List<double[]>();
            foreach (var (z, at) in anchors)
            {
                string s = LabelText(z, text);
                if (s.Length == 0) continue;
                double w = s.Length * CharWidth * TextMm * mm, h = RowHeight * TextMm * mm;
                double u = Vec2.Dot(at, r), v = Vec2.Dot(at, up), off = (MarkerMm / 2 + GapMm) * mm;

                // Beside the marker, else above or below it; when all are taken, further down to the first free row
                var spots = new List<(double U, double V, ZoneLabelAlign Align)>
                {
                    (u + off, v, ZoneLabelAlign.Left), (u - off, v, ZoneLabelAlign.Right),
                    (u, v + off + h / 2, ZoneLabelAlign.Center), (u, v - off - h / 2, ZoneLabelAlign.Center),
                    (u + off, v + 1.2 * h, ZoneLabelAlign.Left), (u + off, v - 1.2 * h, ZoneLabelAlign.Left),
                    (u - off, v + 1.2 * h, ZoneLabelAlign.Right), (u - off, v - 1.2 * h, ZoneLabelAlign.Right)
                };
                double[] Box((double U, double V, ZoneLabelAlign Align) q)
                {
                    double left = q.Align == ZoneLabelAlign.Left ? q.U : q.Align == ZoneLabelAlign.Right ? q.U - w : q.U - w / 2;
                    return new[] { left, q.V - h / 2, left + w, q.V + h / 2 };
                }
                int free = spots.FindIndex(q => !Hits(Box(q), labels.Concat(taken)));
                var spot = free >= 0 ? spots[free] : spots[0];
                if (free < 0)
                    while (Hits(Box(spot), labels)) spot = (spot.U, spot.V - h / 2, spot.Align);
                double[] box = Box(spot);
                labels.Add(box);
                plan.Labels.Add(new ZoneLabel
                {
                    Text = s, At = r * spot.U + up * spot.V, Align = spot.Align, Outcome = z.Outcome,
                    Left = box[0], Bottom = box[1], Width = w, Height = h
                });
            }
            return plan;
        }

        /// <summary>The status line after drawing zones; says when verdicts are missing because the area changed.</summary>
        public static string Summary(IReadOnlyCollection<FigureZone> zones, bool outdated, string viewName)
        {
            int n = zones?.Count ?? 0;
            if (n == 0) return "";
            string s = $"{n} zone{(n == 1 ? "" : "s")} drawn on '{viewName}'";
            if (outdated) return s + " without verdicts, because the area changed after the calculation.";
            var parts = Outcomes.Select(o => (o, zones.Count(z => z.Outcome == o))).Where(p => p.Item2 > 0)
                .Select(p => p.Item2 + (p.o == RoomOutcome.Pass ? " pass" : p.o == RoomOutcome.Fail ? " fail" : " not assessed"));
            return s + " (" + string.Join(", ", parts) + ").";
        }
    }
}
