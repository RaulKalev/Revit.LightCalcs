using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LightCalcs.Domain;

namespace LightCalcs.Dialux
{
    public enum DialuxChangeKind { Moved, Added, Removed }

    /// <summary>One luminaire that is not in DIALux as it was sent.</summary>
    public class DialuxChange
    {
        public DialuxChangeKind Kind { get; set; }

        /// <summary>The luminaire as it was sent; null for an added one.</summary>
        public SentLuminaire Sent { get; set; }
        /// <summary>The luminaire in DIALux; null for a removed one.</summary>
        public EvoLuminaire Now { get; set; }

        public string Room { get; set; } = "";

        /// <summary>How far the light is from where it was sent, metres, and how much it is turned, degrees. Zero when it is not.</summary>
        public Vec3 MoveBy { get; set; }
        public double TurnBy { get; set; }

        /// <summary>Set when the product in DIALux is not the one the luminaire's type has there.</summary>
        public bool IsOtherProduct { get; set; }

        public bool IsMoved => MoveBy.Length > 0;
        public bool IsTurned => TurnBy != 0;

        /// <summary>The luminaire is in a linked model, which cannot be changed from the open one.</summary>
        public bool IsLinked => Sent != null && LuminaireKeys.LinkOf(Sent.Key).Length > 0;

        /// <summary>What changed, in words for the user.</summary>
        public string Text => string.Join(", ", Texts);

        /// <summary>The same one by one, so that the window can translate each.</summary>
        public List<string> Texts
        {
            get
            {
                if (Kind == DialuxChangeKind.Added) return new List<string> { "Added, " + M(Now.Light.Z) + " above the floor" };
                if (Kind == DialuxChangeKind.Removed) return new List<string> { "Removed" };
                var parts = new List<string>();
                double plan = Math.Sqrt(MoveBy.X * MoveBy.X + MoveBy.Y * MoveBy.Y);
                if (plan > 0) parts.Add("Moved " + M(plan));
                if (MoveBy.Z != 0) parts.Add(MoveBy.Z > 0 ? "Raised " + M(MoveBy.Z) : "Lowered " + M(-MoveBy.Z));
                if (TurnBy != 0) parts.Add("Turned " + Math.Round(TurnBy, 1).ToString("0.#", CultureInfo.InvariantCulture) + "°");
                if (IsOtherProduct) parts.Add("Other luminaire");
                return parts;
            }
        }

        static string M(double v) => v.ToString("0.00", CultureInfo.InvariantCulture) + " m";
    }

    /// <summary>A product in the DIALux project and the Revit types it stands for.</summary>
    public class DialuxProduct
    {
        public EvoProduct Product { get; set; }
        public int Count { get; set; }

        /// <summary>The types that went over and now have this product. Empty for one that is new: the user says which type it is.</summary>
        public List<string> TypeKeys { get; set; } = new List<string>();
    }

    /// <summary>
    /// A DIALux project beside the area it was made from: which of its luminaires are the ones that were sent, and what is different.
    /// Which luminaire is which does not change where they end up, only which element of the model goes there.
    /// </summary>
    public class DialuxComparison
    {
        /// <summary>A luminaire this near to where it was, or this little turned, has not been touched.</summary>
        public const double SamePlaceM = 0.01, SameTurnDeg = 0.5;

        /// <summary>
        /// A real product's light is not as deep in its body as the stand-in's, so it is a little higher or lower once DIALux has put the product
        /// on the ceiling. Up to this it is the product and not a move: the luminaire stays on its ceiling in Revit.
        /// </summary>
        public const double SameHeightOfProductM = 0.05;

        public DialuxExport Sent { get; private set; }
        public EvoProject Project { get; private set; }
        public List<DialuxProduct> Products { get; } = new List<DialuxProduct>();
        public List<DialuxChange> Changes { get; } = new List<DialuxChange>();
        public int Unchanged { get; private set; }

        /// <summary>What is different in the rooms, in words for the user. Walls stay as they are in Revit.</summary>
        public List<string> RoomNotes { get; } = new List<string>();

        readonly Dictionary<SentLuminaire, EvoLuminaire> _pairs = new Dictionary<SentLuminaire, EvoLuminaire>();

        /// <summary>The export a project was made from: the one with the most rooms of the same section and name, the newest of equals. Null when none has any.</summary>
        public static DialuxExport SourceOf(EvoProject project, IEnumerable<DialuxExport> exports)
        {
            double Alike(DialuxExport e)
            {
                List<SentRoom> found = e.Rooms.Where(r => project.Rooms.Any(p => p.Section == r.Section && p.Name == r.Name)).ToList();
                // The same rooms may have gone over more than once: with other luminaires
                int there = e.Luminaires.Count(l => project.Luminaires.Any(p => p.Id == l.DialuxId || IsAt(p, l, e.Shift)));
                return e.Rooms.Count == 0 ? 0 : (double)found.Count / Math.Max(e.Rooms.Count, project.Rooms.Count(p => p.Section.Length > 0)) * (1 + (double)there / (e.Luminaires.Count + 1));
            }
            return exports.Select(e => (Export: e, Alike: Alike(e))).Where(e => e.Alike > 0).OrderByDescending(e => e.Alike).ThenByDescending(e => e.Export.SentUtc).Select(e => e.Export).FirstOrDefault();
        }

        /// <summary>From where the luminaire was sent to where it is, and the turn; zero for what is within the tolerances.</summary>
        static (Vec3 Move, double Turn) Difference(EvoLuminaire now, SentLuminaire sent, Vec2 shift)
        {
            double x = now.Light.X + shift.X - sent.Light.X, y = now.Light.Y + shift.Y - sent.Light.Y, z = HeightDifference(now, sent);
            if (Math.Sqrt(x * x + y * y) <= SamePlaceM) x = y = 0;
            double turn = now.TurnDeg == null ? 0 : LuminaireAim.Normalize(now.TurnDeg.Value - sent.TurnDeg);
            return (new Vec3(x, y, z), Math.Abs(turn) <= SameTurnDeg ? 0 : turn);
        }

        /// <summary>How much higher the light is than where <paramref name="sent"/> had it, metres; zero for what is within the tolerance.</summary>
        public static double HeightDifference(EvoLuminaire now, SentLuminaire sent)
        {
            double z = now.Light.Z - sent.Light.Z;
            return Math.Abs(z) <= (now.Product.Placeholder > 0 ? SamePlaceM : SameHeightOfProductM) ? 0 : z;
        }

        static bool IsAt(EvoLuminaire now, SentLuminaire sent, Vec2 shift)
        {
            Vec3 d = Difference(now, sent, shift).Move;
            return d.X == 0 && d.Y == 0;
        }

        static string KeyOf(EvoProduct p) => p.Manufacturer + "\n" + p.Name;

        public static DialuxComparison Of(DialuxExport sent, EvoProject project)
        {
            var c = new DialuxComparison { Sent = sent, Project = project };
            c.Pair();
            c.FindProducts();
            c.FindChanges();
            c.FindRoomNotes();
            return c;
        }

        void Pair()
        {
            var left = new List<EvoLuminaire>(Project.Luminaires);
            var open = new List<SentLuminaire>(Sent.Luminaires);
            void Is(SentLuminaire s, EvoLuminaire e) { _pairs[s] = e; open.Remove(s); left.Remove(e); }

            // Known from the last time
            foreach (SentLuminaire s in open.Where(s => s.DialuxId.Length > 0).ToList())
                if (left.FirstOrDefault(e => e.Id == s.DialuxId) is EvoLuminaire same) Is(s, same);
            // Where it was
            foreach (SentLuminaire s in open.ToList())
                if (left.Where(e => IsAt(e, s, Sent.Shift)).OrderBy(e => Math.Abs(e.Light.Z - s.Light.Z)).FirstOrDefault() is EvoLuminaire there) Is(s, there);
            if (open.Count == 0 || left.Count == 0) return;

            // The rest in the order they were made, which is the order they were sent in: some may be gone, and new ones come last
            var types = new HashSet<string>(_pairs.Select(p => KeyOf(p.Value.Product) + "\n" + p.Key.TypeKey));
            var known = new HashSet<string>(_pairs.Select(p => KeyOf(p.Value.Product)));
            // Between which two each is by that order, from the ones that are known
            var between = new Dictionary<SentLuminaire, (long From, long To)>();
            foreach (SentLuminaire s in open)
            {
                int at = Sent.Luminaires.IndexOf(s);
                SentLuminaire before = Sent.Luminaires.Take(at).LastOrDefault(_pairs.ContainsKey), after = Sent.Luminaires.Skip(at + 1).FirstOrDefault(_pairs.ContainsKey);
                long from = before == null ? long.MinValue : _pairs[before].Order, to = after == null ? long.MaxValue : _pairs[after].Order;
                between[s] = from < to ? (from, to) : (long.MinValue, long.MaxValue);
            }
            double Cost(SentLuminaire s, EvoLuminaire e)
            {
                if (e.Order < between[s].From || e.Order > between[s].To) return 2;
                double x = e.Light.X + Sent.Shift.X - s.Light.X, y = e.Light.Y + Sent.Shift.Y - s.Light.Y;
                bool other = e.Product.Placeholder > 0 ? NumberOf(s) != e.Product.Placeholder : known.Contains(KeyOf(e.Product)) && !types.Contains(KeyOf(e.Product) + "\n" + s.TypeKey);
                return Math.Min(1, Math.Sqrt(x * x + y * y) / 20) + (other ? 0.5 : 0);
            }
            const double alone = 0.8;                       // one removed and one added cost more than a luminaire carried far
            int n = open.Count, m = left.Count;
            var best = new double[n + 1, m + 1];
            for (int i = 0; i <= n; i++)
                for (int k = 0; k <= m; k++)
                    best[i, k] = i == 0 ? k * alone : k == 0 ? i * alone
                        : Math.Min(best[i - 1, k - 1] + Cost(open[i - 1], left[k - 1]), Math.Min(best[i - 1, k], best[i, k - 1]) + alone);
            var found = new List<(SentLuminaire, EvoLuminaire)>();
            for (int i = n, k = m; i > 0 && k > 0;)
                if (best[i, k] == best[i - 1, k - 1] + Cost(open[i - 1], left[k - 1])) found.Add((open[--i], left[--k]));
                else if (best[i, k] == best[i - 1, k] + alone) i--;
                else k--;
            foreach ((SentLuminaire s, EvoLuminaire e) in found) _pairs[s] = e;
        }

        int NumberOf(SentLuminaire s) => Sent.Types.FirstOrDefault(t => t.TypeKey == s.TypeKey)?.Number ?? 0;

        void FindProducts()
        {
            foreach (IGrouping<string, EvoLuminaire> p in Project.Luminaires.GroupBy(l => KeyOf(l.Product)))
                Products.Add(new DialuxProduct { Product = p.First().Product, Count = p.Count() });
            foreach (SentType type in Sent.Types)
            {
                // What most of the type's luminaires are there; when two products are as many, the user says which is which
                List<IGrouping<string, EvoLuminaire>> are = _pairs.Where(p => p.Key.TypeKey == type.TypeKey).Select(p => p.Value).GroupBy(e => KeyOf(e.Product)).ToList();
                foreach (DialuxProduct p in Products)
                    if (p.Product.Placeholder == type.Number || are.Any(a => a.Key == KeyOf(p.Product) && are.All(o => o == a || o.Count() < a.Count()))) p.TypeKeys.Add(type.TypeKey);
            }
        }

        public DialuxProduct ProductOf(EvoLuminaire l) => Products.First(p => KeyOf(p.Product) == KeyOf(l.Product));

        void FindChanges()
        {
            foreach (SentLuminaire s in Sent.Luminaires)
            {
                string room = s.Room >= 0 && s.Room < Sent.Rooms.Count ? Sent.Rooms[s.Room].Name : "";
                if (!_pairs.TryGetValue(s, out EvoLuminaire now)) { Changes.Add(new DialuxChange { Kind = DialuxChangeKind.Removed, Sent = s, Room = room }); continue; }
                (Vec3 move, double turn) = Difference(now, s, Sent.Shift);
                var change = new DialuxChange
                {
                    Kind = DialuxChangeKind.Moved, Sent = s, Now = now, Room = Project.RoomAt(now.Light.X, now.Light.Y)?.Name ?? room, MoveBy = move, TurnBy = turn,
                    IsOtherProduct = !ProductOf(now).TypeKeys.Contains(s.TypeKey)
                };
                if (change.IsMoved || change.IsTurned || change.IsOtherProduct) Changes.Add(change); else Unchanged++;
            }
            var paired = new HashSet<EvoLuminaire>(_pairs.Values);
            foreach (EvoLuminaire e in Project.Luminaires.Where(e => !paired.Contains(e)))
                Changes.Add(new DialuxChange { Kind = DialuxChangeKind.Added, Now = e, Room = Project.RoomAt(e.Light.X, e.Light.Y)?.Name ?? "" });
        }

        void FindRoomNotes()
        {
            string N(double v, string format) => v.ToString(format, CultureInfo.InvariantCulture);
            foreach (SentRoom r in Sent.Rooms)
            {
                EvoRoom now = Project.Rooms.FirstOrDefault(p => p.Section == r.Section);
                if (now == null) { RoomNotes.Add($"{r.Name}: the room is not in the DIALux project."); continue; }
                double was = Math.Abs(RoomPolygon.SignedAreaOf(r.Outline)), area = Math.Abs(RoomPolygon.SignedAreaOf(now.Outline));
                if (now.Outline.Count >= 3 && !SameOutline(r.Outline, now.Outline))
                    RoomNotes.Add($"{r.Name}: the walls are in other places in DIALux ({N(was, "0.0")} → {N(area, "0.0")} m²).");
                if (now.HeightM > 0 && Math.Abs(now.HeightM - r.HeightM) > SamePlaceM)
                    RoomNotes.Add($"{r.Name}: the room is {N(now.HeightM, "0.00")} m high in DIALux, {N(r.HeightM, "0.00")} m when it was sent.");
            }
            foreach (EvoRoom p in Project.Rooms.Where(p => Sent.Rooms.All(r => r.Section != p.Section)))
                RoomNotes.Add($"{(p.Name.Length > 0 ? p.Name : "A room")}: drawn in DIALux, not in Revit.");
        }

        /// <summary>Whether every corner of each outline is on the other one, 2 cm.</summary>
        bool SameOutline(List<Vec2> sent, List<Vec2> now)
        {
            now = now.Select(p => p + Sent.Shift).ToList();
            bool On(List<Vec2> ring, Vec2 p) => Enumerable.Range(0, ring.Count).Any(i =>
            {
                Vec2 a = ring[i], side = ring[(i + 1) % ring.Count] - a;
                double t = side.LengthSquared < 1e-12 ? 0 : Math.Max(0, Math.Min(1, Vec2.Dot(p - a, side) / side.LengthSquared));
                return (a + side * t - p).Length <= 0.02;
            });
            return sent.All(p => On(now, p)) && now.All(p => On(sent, p));
        }

        /// <summary>Floor of the room an added luminaire is in, in the model's heights: of the room there, else of the nearest one sent.</summary>
        public SentRoom RoomFor(EvoLuminaire l)
        {
            Vec2 at = new Vec2(l.Light.X, l.Light.Y) + Sent.Shift;
            return Sent.Rooms.FirstOrDefault(r => new RoomPolygon { Vertices = r.Outline }.ContainsPoint(at)) ??
                   Sent.Rooms.OrderBy(r => r.Outline.Min(p => (p - at).Length)).First();
        }

        /// <summary>
        /// What the export says once the changes were made in Revit: the luminaires as they are in DIALux now, with their ids there, so
        /// that the next project saved there is compared with this state. Changes left out stay differences.
        /// </summary>
        /// <param name="made">The changes made, with the luminaire as it is in Revit now; null for a removed one.</param>
        public void Remember(IReadOnlyDictionary<DialuxChange, LuminaireInstance> made, Func<DialuxChange, string> typeOf)
        {
            foreach (KeyValuePair<SentLuminaire, EvoLuminaire> p in _pairs) p.Key.DialuxId = p.Value.Id;
            if (made.Count > 0) Sent.KeepBefore();
            foreach (KeyValuePair<DialuxChange, LuminaireInstance> m in made)
            {
                DialuxChange c = m.Key;
                if (c.Kind == DialuxChangeKind.Removed) { Sent.Luminaires.Remove(c.Sent); continue; }
                var light = new Vec3(c.Now.Light.X + Sent.Shift.X, c.Now.Light.Y + Sent.Shift.Y, c.Now.Light.Z);
                if (c.Kind == DialuxChangeKind.Added)
                {
                    string type = Known(typeOf(c));
                    Sent.Luminaires.Add(new SentLuminaire
                    {
                        Key = m.Value.Key, TypeKey = type, Room = Sent.Rooms.IndexOf(RoomFor(c.Now)), Light = light, TurnDeg = c.Now.TurnDeg ?? 0, DialuxId = c.Now.Id,
                        Insertion = m.Value.Position, FrontDeg = FrontOf(m.Value)
                    });
                    continue;
                }
                c.Sent.Key = m.Value.Key;
                c.Sent.Insertion = m.Value.Position;
                c.Sent.FrontDeg = FrontOf(m.Value);
                c.Sent.Light = light;
                c.Sent.TurnDeg = c.Now.TurnDeg ?? c.Sent.TurnDeg;
                if (c.IsOtherProduct) c.Sent.TypeKey = Known(typeOf(c));
            }
        }

        /// <summary>Puts a type that did not go over among those of the export, so that its product is known the next time.</summary>
        string Known(string type)
        {
            if (Sent.Types.All(t => t.TypeKey != type)) Sent.Types.Add(new SentType { TypeKey = type, Number = Sent.Types.Max(t => t.Number) + 1 });
            return type;
        }

        /// <summary>Whether a luminaire is elsewhere in Revit, or turned, since it was sent.</summary>
        public static bool IsMovedSince(SentLuminaire was, LuminaireInstance here) =>
            (here.Position - was.Insertion).Length > SamePlaceM || (was.FrontDeg is double front && FrontOf(here) is double now && Math.Abs(LuminaireAim.Normalize(now - front)) > SameTurnDeg);

        /// <summary>The direction of a luminaire's front, as it is sent.</summary>
        public static double? FrontOf(LuminaireInstance l) => JobInputBuilder.BuildSource(l, null, "").RotationDeg;
    }
}
