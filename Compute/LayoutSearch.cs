using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LightCalcs.Domain;
using LightCalcs.Report;

namespace LightCalcs.Compute
{
    /// <summary>What a layout is looked for: a room, the luminaire type and how it hangs. Nothing in it is assumed.</summary>
    public class LayoutRequest
    {
        /// <summary>The area with the luminaires that stay; the search works on copies.</summary>
        public AnalysisArea Area { get; set; }

        /// <summary>Index of the room among the rooms the area is calculated in (<see cref="LayoutSearch.RoomsOf"/>).</summary>
        public int RoomIndex { get; set; }

        /// <summary>The type to place, without instances, with its light file.</summary>
        public LuminaireTypeGroup Type { get; set; }

        /// <summary>Height of the insertion points above the room's floor, metres.</summary>
        public double MountingHeightM { get; set; }

        /// <summary>Turn of every luminaire from the room's longest wall, degrees; at 0 the family's own X runs along the wall.</summary>
        public double TurnDeg { get; set; }

        /// <summary>How far a luminaire of the type reaches below its insertion point; null when none was placed yet.</summary>
        public double? BodyBelowM { get; set; }
        public string LevelName { get; set; } = "";
    }

    /// <summary>One calculated layout: what it was calculated from, the results and the verdict of a run.</summary>
    public class LayoutOption
    {
        public int Columns { get; internal set; }
        public int Rows { get; internal set; }
        public LayoutPlaces Places { get; internal set; }

        /// <summary>Turn of the luminaires in plan, degrees counter-clockwise from the way the family is drawn.</summary>
        public double RotationDeg { get; internal set; }
        public int Count => Places.At.Count;

        /// <summary>The area with the layout's luminaires (negative element ids); it is stored nowhere.</summary>
        public AnalysisArea Area { get; internal set; }
        public CalculationJobInput Input { get; internal set; }
        public CalculationJobOutput Output { get; internal set; }
        public RoomStatistics Room { get; internal set; }
        public RoomAssessment Assessment { get; internal set; }

        /// <summary>Whether everything the layout can change is met: all but the tabular UGR, which depends on the luminaire and the room only.</summary>
        public bool Meets { get; internal set; }

        /// <summary>The room's tabular UGR is over the limit.</summary>
        public bool GlareTooHigh => Input.Normal.HighestUgr is double limit && Room.TabularUgr is double ugr && En12464.Whole(ugr) > limit + 1e-9;

        /// <summary>The averages that are required, as value : required; the lowest tells how much light is missing.</summary>
        internal List<double> Shares = new List<double>();
        internal double LowestShare => Shares.Count == 0 ? 0 : Shares.Min();
    }

    public class LayoutSearchResult
    {
        /// <summary>The layouts to choose from, fewest luminaires first: those that meet the requirements, or the closest ones when none does.</summary>
        public List<LayoutOption> Options { get; } = new List<LayoutOption>();
        public bool Found => Options.Any(o => o.Meets);

        /// <summary>The luminaires that stay meet the requirements without new ones.</summary>
        public bool EnoughAlready { get; internal set; }

        /// <summary>The room's tabular UGR is over the limit with this luminaire at this height, whatever the layout.</summary>
        public bool GlareTooHigh { get; internal set; }

        /// <summary>The user stopped the search; the options are what was found until then.</summary>
        public bool Stopped { get; internal set; }

        /// <summary>Why nothing could be calculated, or null.</summary>
        public string Error { get; internal set; }
        public int Calculated { get; internal set; }
    }

    /// <summary>
    /// Looks for the fewest luminaires, in columns and rows, that give a room the values the user requires for it (normal lighting).
    /// Every layout is calculated by the engine and judged as a run is; nothing is estimated except which layouts are worth
    /// calculating: the averages grow almost evenly with the number of luminaires, so one layout tells about how many are needed.
    /// Revit-free; it stores nothing.
    /// </summary>
    public class LayoutSearch
    {
        /// <summary>Most luminaires in a layout, layouts calculated in one search, and layouts offered.</summary>
        public const int MaxLuminaires = 500, MaxCalculated = 30, MaxOptions = 3;

        /// <summary>One step of the grid is at most this many times the other, unless the room is too narrow for more rows.</summary>
        public const double MaxStepRatio = 2.5;

        /// <summary>Layouts expected to give less than this share of a required average are not calculated.</summary>
        const double WorthTrying = 0.93;

        readonly LayoutRequest _request;
        readonly ICalculationEngine _engine;
        readonly RoomPolygon _room;
        readonly HashSet<int> _with;
        readonly List<Vec2> _outline;

        public LayoutSearch(LayoutRequest request, ICalculationEngine engine = null)
        {
            _request = request;
            _engine = engine ?? JobRunner.DefaultEngine();
            CalculationJobInput whole = JobInputBuilder.FromArea(request.Area, "layout", "", "", CalculationQuality.Full);
            _room = whole.Rooms[request.RoomIndex];
            // Rooms without a wall between them light each other, the others need no calculation
            _with = new HashSet<int>(new RoomRadiosity(whole.Rooms, RoomRadiosity.AtCorners(whole.Walls.Where(w => !w.IsOpening), whole.Rooms),
                whole.Normal ?? new NormalLighting(), i => 3).GroupOf(request.RoomIndex)?.Rooms ?? new List<int>()) { request.RoomIndex };
            _outline = OutlineAtOrigin();
        }

        /// <summary>The rooms the area is calculated in: the boundaries, or what their walls divide them into.</summary>
        public static List<RoomPolygon> RoomsOf(AnalysisArea area) =>
            JobInputBuilder.BuildRoomsAndReceivers(area.BoundaryRooms, area.WallGroups.Where(JobInputBuilder.IsEnclosing).SelectMany(g => g.Segments).ToList(), area.Settings).Rooms;

        public double RotationDeg => LuminaireAim.Normalize(RoomLayout.DirectionDeg(_room) + _request.TurnDeg);

        /// <summary>The luminaire's luminous opening in plan as it is turned, around its insertion point; one point when the light file has no size.</summary>
        List<Vec2> OutlineAtOrigin()
        {
            var one = new LuminaireInstance { Position = new Vec3(0, 0, 0), ModelHandDeg = RotationDeg };
            return LuminaireArticle.OutlineOrPlace(JobInputBuilder.BuildSource(one, _request.Type.Mapping, ""));
        }

        /// <summary>Size of the luminaire along (X) and across (Y) the longest wall.</summary>
        Vec2 LuminaireSize()
        {
            double a = RoomLayout.DirectionDeg(_room) * Math.PI / 180;
            Vec2 along = new Vec2(Math.Cos(a), Math.Sin(a)), across = new Vec2(-along.Y, along.X);
            double Size(Vec2 d) => _outline.Max(p => Vec2.Dot(p, d)) - _outline.Min(p => Vec2.Dot(p, d));
            return new Vec2(Size(along), Size(across));
        }

        LayoutPlaces Places(int columns, int rows) => RoomLayout.Grid(_room, columns, rows, p => _outline.All(v => _room.ContainsPoint(p + v)));

        /// <summary>Why this layout cannot be calculated, or null.</summary>
        public string Problem(int columns, int rows)
        {
            if (columns < 1 || rows < 1 || columns * rows > MaxLuminaires) return $"Enter columns and rows of at most {MaxLuminaires} luminaires in all.";
            Vec2 room = RoomLayout.Extent(_room), size = LuminaireSize();
            if (size.X > room.X / columns + 1e-6 || size.Y > room.Y / rows + 1e-6) return $"{columns} × {rows} luminaires do not fit in the room.";
            return Places(columns, rows).At.Count == 0 ? $"No luminaire of {columns} × {rows} is inside the room." : null;
        }

        /// <summary>Layouts worth considering, fewest luminaires first and the most even spacing first among equals.</summary>
        internal List<(int Columns, int Rows, int Count)> Candidates()
        {
            Vec2 room = RoomLayout.Extent(_room), size = LuminaireSize();
            var list = new List<(int Columns, int Rows, int Count, double Ratio)>();
            for (int c = 1; c <= MaxLuminaires && size.X <= room.X / c + 1e-6; c++)
                for (int r = 1; c * r <= MaxLuminaires && size.Y <= room.Y / r + 1e-6; r++)
                {
                    double u = room.X / c, v = room.Y / r, ratio = Math.Max(u / v, v / u);
                    // A corridor's single row cannot be spaced more evenly with few luminaires
                    bool narrow = u > v ? r == 1 : c == 1;
                    if (ratio > MaxStepRatio && !narrow) continue;
                    int n = Places(c, r).At.Count;
                    if (n > 0) list.Add((c, r, n, ratio));
                }
            return list.OrderBy(l => l.Count).ThenBy(l => l.Ratio).ThenByDescending(l => l.Columns).Select(l => (l.Columns, l.Rows, l.Count)).ToList();
        }

        /// <summary>Calculates one layout as a run would, for this room only.</summary>
        public LayoutOption Calculate(int columns, int rows, CancellationToken token, IProgress<double> progress = null)
        {
            LayoutPlaces places = Places(columns, rows);
            LayoutOption option = Calculate(RoomLayout.Place(_request.Area, _room, _request.Type, _request.MountingHeightM, RotationDeg, _request.BodyBelowM, _request.LevelName, places.At), token, progress);
            option.Columns = columns;
            option.Rows = rows;
            option.Places = places;
            option.RotationDeg = RotationDeg;
            return option;
        }

        LayoutOption Calculate(AnalysisArea area, CancellationToken token, IProgress<double> progress)
        {
            CalculationJobInput input = OnlyRoom(JobInputBuilder.FromArea(area, "layout", "", "", CalculationQuality.Full));
            input.Normal?.LightGroups.Clear();                      // a copy; the light scenes play no part here
            if (input.Receivers.Count == 0) throw new InvalidOperationException("No calculation points fit in the room. Use a smaller grid spacing or border.");
            CalculationJobOutput output = JobRunner.Compute(_engine, input, token, progress);
            if (output.Status == CalculationStatus.Canceled) throw new OperationCanceledException(token);
            if (!output.IsCompleted()) throw new InvalidOperationException(output.Error ?? "The calculation did not complete.");
            var text = new ReportText(ReportLanguage.English);
            RoomStatistics room = RoomStatisticsCalculator.Compute(input, output).First(r => r.RoomIndex >= 0);
            var option = new LayoutOption { Area = area, Input = input, Output = output, Room = room, Assessment = En12464.Assess(room, output, input.Normal, false, text), Places = new LayoutPlaces() };

            void Need(double? value, double? required) { if (required > 0 && value != null) option.Shares.Add(value.Value / required.Value); }
            List<TaskAreaAssessment> tasks = En12464.TaskAreas(output, input.Normal, room.RoomIndex, true, text);
            if (!tasks.Any(t => t.Area.IsTask)) Need(room[ResultQuantity.Illuminance]?.Mean, input.Normal.RequiredAverageLx);
            foreach (TaskAreaAssessment t in tasks)
            {
                Need(t.Result.Task?.AverageLx, t.RequiredLx);
                Need(t.Result.Surrounding?.AverageLx, t.SurroundingLx);
                Need(t.Result.Background?.AverageLx, t.BackgroundLx);
            }
            Need(room.Light?.Cylindrical?.AverageLx, input.Normal.RequiredCylindricalLx);
            Need(room.Light?.Walls?.AverageLx, input.Normal.RequiredWallLx);
            Need(room.Light?.Ceiling?.AverageLx, input.Normal.RequiredCeilingLx);
            List<CriterionResult> own = option.Assessment.Results.Where(r => r.Name != text.CritUgr).ToList();
            option.Meets = own.Count > 0 && own.All(r => r.Passed);
            return option;
        }

        /// <summary>The job with the points of the chosen room and the rooms that light it.</summary>
        CalculationJobInput OnlyRoom(CalculationJobInput input)
        {
            input.Receivers = input.Receivers.Where(r => r.RoomIndex == _request.RoomIndex).ToList();
            List<int> kept = _with.OrderBy(i => i).ToList();
            for (int i = 0; i < input.Receivers.Count; i++)
            {
                input.Receivers[i].Index = i;
                input.Receivers[i].RoomIndex = kept.IndexOf(_request.RoomIndex);
            }
            input.Rooms = kept.Select(i => input.Rooms[i]).ToList();
            return input;
        }

        /// <summary>Finds the layouts. <paramref name="progress"/> gets the number of layouts calculated so far.</summary>
        public LayoutSearchResult Find(CancellationToken token, IProgress<int> progress = null)
        {
            var result = new LayoutSearchResult();
            var done = new Dictionary<(int, int), LayoutOption>();
            try { Find(result, done, token, progress); }
            catch (OperationCanceledException) { result.Stopped = true; }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException) { result.Error = ex.Message; return result; }

            List<LayoutOption> meet = done.Values.Where(o => o.Meets).OrderBy(o => o.Count).ThenByDescending(Evenness).ToList();
            // When nothing meets the values: the ones with enough light but too uneven first, the most even of them, else the brightest
            if (meet.Count == 0)
                meet = done.Values.OrderByDescending(o => Math.Min(1, o.LowestShare)).ThenByDescending(Evenness).Take(MaxOptions).OrderBy(o => o.Count).ToList();
            result.Options.AddRange(meet.Take(MaxOptions));
            result.Calculated = done.Count;
            result.GlareTooHigh = done.Values.Any(o => o.GlareTooHigh);
            return result;
        }

        static double Evenness(LayoutOption o)
        {
            double u = o.Room[ResultQuantity.Illuminance]?.UniformityMinToMean() ?? 0;
            return double.IsNaN(u) ? 0 : u;
        }

        void Find(LayoutSearchResult result, Dictionary<(int, int), LayoutOption> done, CancellationToken token, IProgress<int> progress)
        {
            var candidates = Candidates();
            if (candidates.Count == 0) throw new InvalidOperationException("The luminaire does not fit in the room.");

            // What stays gives this much without new luminaires
            List<double> before = null;
            if (_request.Area.LuminaireGroups.Any(g => JobInputBuilder.IsUsed(g) && g.Count > 0))
            {
                LayoutOption now = Calculate(_request.Area.DeepCopy(), token, null);
                before = now.Shares;
                if (now.Meets) { result.EnoughAlready = true; return; }
            }

            LayoutOption Try((int Columns, int Rows, int Count) c)
            {
                if (done.TryGetValue((c.Columns, c.Rows), out LayoutOption known)) return known;
                LayoutOption o = Calculate(c.Columns, c.Rows, token);
                done[(c.Columns, c.Rows)] = o;
                progress?.Report(done.Count);
                return o;
            }

            // How many times the new luminaires of a calculated layout are needed for the averages
            double Needed(LayoutOption o)
            {
                double most = 0;
                for (int i = 0; i < o.Shares.Count; i++)
                {
                    double had = before != null && i < before.Count ? before[i] : 0, gain = (o.Shares[i] - had) / o.Count;
                    if (had < 1) most = Math.Max(most, gain > 0 ? (1 - had) / gain : double.PositiveInfinity);
                }
                return most;
            }

            // About one luminaire for 6 m², only to start somewhere
            double guess = Math.Max(1, _room.EffectiveAreaM2 / 6);
            LayoutOption first = Try(candidates.OrderBy(c => Math.Abs(Math.Log(c.Count / guess))).First());
            if (first.Shares.Count == 0) throw new InvalidOperationException("No average illuminance is required in this room.");
            double needed = Needed(first);
            if (double.IsPositiveInfinity(needed) || needed * WorthTrying > candidates.Last().Count)
            {
                Try(candidates.Last());         // shows how far the most luminaires get
                needed = Math.Min(Needed(done.Values.Last()), candidates.Last().Count);
            }

            int failedInARow = 0, from = 0, lastFailed = 0;
            var skipped = new List<(int Columns, int Rows, int Count)>();
            int Meeting() => done.Values.Count(o => o.Meets);
            for (int i = 0; i < candidates.Count && done.Count < MaxCalculated && Meeting() < MaxOptions; i++)
            {
                var c = candidates[i];
                if (c.Count < needed * WorthTrying) continue;
                if (c.Count < from) { skipped.Add(c); continue; }
                LayoutOption o = Try(c);
                if (o.Meets)
                {
                    // Fewer luminaires were passed over to get here: they come first now
                    foreach (var s in skipped.Where(s => s.Count > lastFailed && s.Count < c.Count).ToList())
                        if (done.Count < MaxCalculated && Meeting() < MaxOptions) Try(s);
                    skipped.Clear();
                    from = 0;
                    continue;
                }
                lastFailed = c.Count;
                needed = Math.Max(needed, o.LowestShare < 1 ? Math.Min(Needed(o), c.Count * 1.5) * 0.98 : 0);
                // Enough light but too uneven again and again: more luminaires at a time
                if (o.LowestShare >= 1 && ++failedInARow >= 4) from = (int)Math.Ceiling(c.Count * 1.1);
            }

            // The first layout can overstate how many are needed: look below the best one with what it tells
            LayoutOption best = done.Values.Where(o => o.Meets).OrderBy(o => o.Count).FirstOrDefault();
            if (best != null)
                foreach (var c in candidates.Where(c => c.Count < best.Count && c.Count >= Needed(best) * WorthTrying && !done.ContainsKey((c.Columns, c.Rows))).Reverse().ToList())
                    if (done.Count < MaxCalculated) Try(c);
        }
    }
}
