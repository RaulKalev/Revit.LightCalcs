using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Visualization;

namespace LightCalcs.Report
{
    /// <summary>Builds the plan figures of a report from a job: the same picture as the viewer's.</summary>
    public static class PlanFigureBuilder
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>The range of the colours of a quantity without a fixed scale (P2–P98); illuminance has one (<see cref="FalseColourScale"/>).</summary>
        public static (double Min, double Max) Range(CalculationJobOutput output, ResultQuantity mode)
        {
            return HeatmapMath.ComputeViewerRange(output.ValuesOf(mode), mode);
        }

        /// <summary>
        /// The whole area: every room, wall and luminaire, rooms labelled, optional contour lines. The legend of synthetic
        /// test data carries the notice in <paramref name="language"/>.
        /// </summary>
        public static PlanFigure ForArea(CalculationJobInput input, CalculationJobOutput output, ResultQuantity mode, bool isolines,
            ReportLanguage language = ReportLanguage.English)
        {
            PlanFigure f = Base(input, output, mode, language);
            var extent = new Extent();
            foreach (RoomPolygon r in output.Rooms ?? new List<RoomPolygon>())
                foreach (Vec2 v in r.Vertices) extent.Add(v);
            foreach (ReceiverResult r in output.Results) extent.Add(new Vec2(r.Position.X, r.Position.Y));
            foreach (ComputeSource s in input.Sources) extent.Add(new Vec2(s.Position.X, s.Position.Y));
            extent.Apply(f, 0.6);
            AddRooms(f, output, -1);
            Show(f, PlanPicture.Of(output, mode, null, null, Range(output, mode)), isolines);
            return f;
        }

        /// <summary>
        /// One room, cropped to it with a margin: its false colours, the walls and luminaires around it,
        /// optional contour lines and optional grid values (a value chart, without colours).
        /// <paramref name="range"/> is the range of the colours of a quantity without a fixed scale.
        /// </summary>
        public static PlanFigure ForRoom(CalculationJobInput input, CalculationJobOutput output, RoomStatistics room,
            ResultQuantity mode, (double Min, double Max) range, bool values, bool isolines,
            ReportLanguage language = ReportLanguage.English)
        {
            PlanFigure f = Base(input, output, mode, language);
            RoomPolygon poly = room.RoomIndex >= 0 && room.RoomIndex < output.Rooms.Count ? output.Rooms[room.RoomIndex] : null;
            var extent = new Extent();
            if (poly != null)
                foreach (Vec2 v in poly.Vertices) extent.Add(v);
            foreach (int i in room.ResultIndices)
                extent.Add(new Vec2(output.Results[i].Position.X, output.Results[i].Position.Y));
            extent.Apply(f, 1.0);
            AddRooms(f, output, room.RoomIndex);
            Show(f, PlanPicture.Of(output, mode, null, room.RoomIndex, range), isolines);

            if (values && f.Picture.Surfaces.Count > 0)
            {
                f.ShowColours = false;
                f.Legend.Clear();
                double xMin = room.ResultIndices.Min(i => output.Results[i].Position.X), yMin = room.ResultIndices.Min(i => output.Results[i].Position.Y);
                int k = output.IndexOf(mode);
                ReceiverResult min = null, max = null;
                foreach (int i in room.ResultIndices)
                {
                    ReceiverResult r = output.Results[i];
                    double v = r.ValueAt(k);
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    if (min == null || v < min.ValueAt(k)) min = r;
                    if (max == null || v > max.ValueAt(k)) max = r;
                }
                foreach (int i in room.ResultIndices)
                {
                    ReceiverResult r = output.Results[i];
                    f.Values.Add(new FigureValue
                    {
                        Position = new Vec2(r.Position.X, r.Position.Y),
                        Text = ReportText.Format(mode, r.ValueAt(k)),
                        Col = HeatmapMath.Quantise(r.Position.X, xMin, f.Spacing),
                        Row = HeatmapMath.Quantise(r.Position.Y, yMin, f.Spacing),
                        IsMin = ReferenceEquals(r, min),
                        IsMax = ReferenceEquals(r, max) && !ReferenceEquals(r, min)
                    });
                }
            }
            return f;
        }

        /// <summary>
        /// The zones as drawn on plans (viewer and report): the evaluated part of each, its verdict and its lowest value.
        /// Zones without a verdict in <paramref name="assessed"/> are drawn as not assessed.
        /// </summary>
        public static List<FigureZone> Zones(IEnumerable<CalculationZone> zones, IEnumerable<ZoneAssessment> assessed)
        {
            var byId = (assessed ?? new List<ZoneAssessment>()).ToDictionary(z => z.Zone.ZoneId);
            var list = new List<FigureZone>();
            foreach (CalculationZone z in zones ?? new List<CalculationZone>())
            {
                byId.TryGetValue(z.Id, out ZoneAssessment a);
                var f = new FigureZone { Name = z.Name, Outcome = a?.Outcome ?? RoomOutcome.NotAssessed };
                bool point = ZoneResult.IsPoint(z.Kind);
                List<Vec2> part = point || z.Kind == ZoneKind.Stairs ? new List<Vec2>() : z.Kind == ZoneKind.EscapeRoute
                    ? ZoneGeometry.Strip(z.CentreLine, ZoneGeometry.EvaluatedHalfWidth(z.WidthM))
                    : z.Kind == ZoneKind.HighRiskTaskArea || z.Kind == ZoneKind.General ? new List<Vec2>(z.Outline) : ZoneGeometry.CoreOutline(z.Outline);
                if (z.Kind == ZoneKind.Stairs) f.Evaluated.AddRange(z.Treads.Select(t => new List<Vec2>(t.Outline)));
                else if (part.Count >= 3) f.Evaluated.Add(part);
                if (z.Kind == ZoneKind.EscapeRoute) f.CentreLine = new List<Vec2>(z.CentreLine);
                // Equipment gets a short line towards where it faces
                if (point && z.CentreLine.Count > 0) f.CentreLine.Add(z.CentreLine[0]);
                if (z.Kind == ZoneKind.Equipment && z.CentreLine.Count > 1)
                    f.CentreLine.Add(z.CentreLine[0] + (z.CentreLine[1] - z.CentreLine[0]).Normalized() * 0.5);
                if (point && z.CentreLine.Count > 0) f.MinAt = z.CentreLine[0];
                if (a?.Zone.Summary?.Count > 0)
                {
                    f.MinAt = new Vec2(a.Zone.MinAt.X, a.Zone.MinAt.Y);
                    f.MinText = z.Kind == ZoneKind.General ? "Ē " + En1838.Lux(a.Zone.Summary.Avg) + " lx" : En1838.Lux(a.Zone.Summary.Min) + " lx";
                }
                if (a?.SecondLuminaire?.Passed == false) f.Dark = a.Zone.DarkWithoutStrongest;
                if (a != null) f.Glaring = a.Glaring.Select(l => new Vec2(l.Position.X, l.Position.Y)).ToList();
                list.Add(f);
            }
            return list;
        }

        /// <summary>Task areas as drawn on plans: the outline in the verdict's colour, the average and the place of the lowest value.</summary>
        public static List<FigureZone> TaskAreas(IEnumerable<TaskArea> areas, IEnumerable<TaskAreaAssessment> assessed)
        {
            List<TaskAreaAssessment> known = (assessed ?? new List<TaskAreaAssessment>()).ToList();
            return (areas ?? new List<TaskArea>()).Where(x => x.Outline.Count >= 3).Select(x =>
            {
                TaskAreaAssessment a = known.FirstOrDefault(k => k.Area.Id == x.Id);
                var f = new FigureZone { Name = x.Name, Outcome = a?.Outcome ?? RoomOutcome.NotAssessed, Evaluated = Rings(x) };
                if (a == null) return f;
                f.MinAt = a.Result.LowestAt;
                f.MinText = "Ē " + En12464.Lux(a.Result.Task.AverageLx, a.RequiredLx) + " lx";
                return f;
            }).ToList();
        }

        static List<List<Vec2>> Rings(TaskArea area) => area.Kind == TaskAreaKind.Stairs && area.Treads != null
            ? area.Treads.Select(t => new List<Vec2>(t.Outline)).ToList() : new List<List<Vec2>> { new List<Vec2>(area.Outline) };

        /// <summary>Adds the job's zones to an area figure.</summary>
        public static void AddZones(PlanFigure f, CalculationJobInput input, List<ZoneAssessment> assessed) =>
            f.Zones.AddRange(Zones(input.Zones, assessed).Where(z => assessed.Count > 0));

        static PlanFigure Base(CalculationJobInput input, CalculationJobOutput output, ResultQuantity mode, ReportLanguage language)
        {
            // Synthetic test data says so in the legend of every figure, in the report's language
            string legend = QuantityRegistry.Get(mode).IsSyntheticTestData ? new ReportText(language).SyntheticNotice : ReportText.ModeShort(mode);
            var f = new PlanFigure { Mode = mode, LegendTitle = legend };
            if (output.Results.Count > 0) f.Spacing = HeatmapMath.ViewerGridSpacing(output.Results);

            foreach (ComputeWall w in input.Walls ?? new List<ComputeWall>())
                f.Walls.Add(new FigureWall
                {
                    A = w.Start, B = w.End, IsObstacle = w.IsObstacle,
                    IsOpening = w.IsOpening
                });

            for (int i = 0; i < input.Sources.Count; i++)
            {
                ComputeSource s = input.Sources[i];
                double hx = s.FacingDirection.X, hy = s.FacingDirection.Y, h = Math.Sqrt(hx * hx + hy * hy);
                f.Luminaires.Add(new FigureLuminaire
                {
                    Position = new Vec2(s.Position.X, s.Position.Y),
                    Aim = h > 0.5 ? new Vec2(hx / h, hy / h) : (Vec2?)null,
                    Label = LuminaireLabel(i)
                });
            }

            return f;
        }

        static void Show(PlanFigure f, PlanPicture picture, bool isolines)
        {
            f.Picture = picture;
            f.Legend.AddRange(picture.Legend());
            if (isolines) f.Isolines.AddRange(picture.Isolines());
        }

        /// <summary>Label of the luminaire at index <paramref name="i"/> in the job (L1, L2, ...), used in figures and tables.</summary>
        public static string LuminaireLabel(int i) => "L" + (i + 1).ToString(Inv);

        /// <summary>A room name without the boundary prefix ("Boundary – Room 1" → "Room 1").</summary>
        public static string RoomDisplayName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            int k = name.IndexOf(" – ", StringComparison.Ordinal);
            return k > 0 && k + 3 < name.Length ? name.Substring(k + 3) : name;
        }

        static void AddRooms(PlanFigure f, CalculationJobOutput output, int highlight)
        {
            var rooms = output.Rooms ?? new List<RoomPolygon>();
            for (int i = 0; i < rooms.Count; i++)
            {
                RoomPolygon r = rooms[i];
                if (r.Vertices.Count < 3) continue;
                f.Rooms.Add(new FigureRoom
                {
                    Rings = r.Rings().Select(ring => ring.ToList()).ToList(),
                    Label = RoomDisplayName(r.Name),
                    LabelAt = ClearOfLuminaires(LabelPoint(r, output, i), r, f.Luminaires),
                    Highlight = i == highlight
                });
            }
        }

        /// <summary>
        /// Moves a label point off luminaires: when one is within 1.2 m, the first point up or down the room (at a quarter
        /// and a third of its height) that is inside it and clear of every luminaire.
        /// </summary>
        static Vec2 ClearOfLuminaires(Vec2 at, RoomPolygon room, List<FigureLuminaire> luminaires)
        {
            bool Clear(Vec2 p) => luminaires.All(s => Vec2.Distance(s.Position, p) > 1.2);
            if (Clear(at)) return at;
            double h = room.BoundsMax.Y - room.BoundsMin.Y;
            foreach (double k in new[] { 0.25, -0.25, 0.33, -0.33, 0.15, -0.15 })
            {
                var p = new Vec2(at.X, at.Y + k * h);
                if (room.ContainsPoint(p) && Clear(p)) return p;
            }
            return at;
        }

        /// <summary>Where a room's name goes: its centroid if that lies inside, else the mean of its receivers.</summary>
        public static Vec2 LabelPoint(RoomPolygon r, CalculationJobOutput output, int roomIndex)
        {
            double a = 0, cx = 0, cy = 0;
            var v = r.Vertices;
            for (int i = 0; i < v.Count; i++)
            {
                Vec2 p = v[i], q = v[(i + 1) % v.Count];
                double cr = p.X * q.Y - q.X * p.Y;
                a += cr; cx += (p.X + q.X) * cr; cy += (p.Y + q.Y) * cr;
            }
            if (Math.Abs(a) > 1e-9)
            {
                var c = new Vec2(cx / (3 * a), cy / (3 * a));
                // The middle of an L-shaped room lies outside it or close to a wall: take the place with the most room round it
                Vec2 widest = Widest(r, c, out double clear);
                return r.ContainsPoint(c) && WorkingPlane.ToWalls(r, c) >= clear * 0.6 || clear <= 0 ? c : widest;
            }
            var mine = output.Results.Where(x => RoomStatisticsCalculator.RoomOf(x, output.Rooms) == roomIndex).ToList();
            if (mine.Count > 0)
            {
                var m = new Vec2(mine.Average(x => x.Position.X), mine.Average(x => x.Position.Y));
                // The mean of an L-shaped room's points can fall outside it: take the point nearest the mean
                if (r.ContainsPoint(m)) return m;
                ReceiverResult best = mine.OrderBy(x => (x.Position.X - m.X) * (x.Position.X - m.X) + (x.Position.Y - m.Y) * (x.Position.Y - m.Y)).First();
                return new Vec2(best.Position.X, best.Position.Y);
            }
            return v.Count > 0 ? v[0] : Vec2.Zero;
        }

        /// <summary>The point of a room farthest from its walls; of those about as far, the nearest to <paramref name="middle"/>.</summary>
        static Vec2 Widest(RoomPolygon r, Vec2 middle, out double clear)
        {
            const int steps = 40;
            Vec2 lo = r.BoundsMin, hi = r.BoundsMax;
            var inside = new List<(Vec2 At, double Clear)>();
            for (int i = 1; i < steps; i++)
                for (int k = 1; k < steps; k++)
                {
                    var p = new Vec2(lo.X + (hi.X - lo.X) * i / steps, lo.Y + (hi.Y - lo.Y) * k / steps);
                    if (r.ContainsPoint(p)) inside.Add((p, WorkingPlane.ToWalls(r, p)));
                }
            double most = clear = inside.Count > 0 ? inside.Max(p => p.Clear) : 0;
            return inside.Count == 0 ? middle : inside.Where(p => p.Clear >= most * 0.9).OrderBy(p => Vec2.Distance(p.At, middle)).First().At;
        }

        class Extent
        {
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;

            public void Add(Vec2 p)
            {
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
            }

            public void Apply(PlanFigure f, double margin)
            {
                if (minX > maxX) { minX = minY = 0; maxX = maxY = 1; }
                // At least 2 m across, so a one-point room still reads as a plan
                double cx = (minX + maxX) / 2, cy = (minY + maxY) / 2;
                double hw = Math.Max(1.0, (maxX - minX) / 2 + margin), hh = Math.Max(1.0, (maxY - minY) / 2 + margin);
                f.MinX = cx - hw; f.MaxX = cx + hw; f.MinY = cy - hh; f.MaxY = cy + hh;
            }
        }
    }
}
