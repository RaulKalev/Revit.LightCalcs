using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Photometry;

namespace LightCalcs.Dialux
{
    /// <summary>A luminaire type as it went to DIALux.</summary>
    public class SentType
    {
        public string TypeKey { get; set; } = "";

        /// <summary>DIALux shows the type as "STF placeholder n" until its light file is given to it; this is n.</summary>
        public int Number { get; set; }

        /// <summary>The type's light files as chosen here, <see cref="LightFileParts"/>; empty when none.</summary>
        public string LightFile { get; set; } = "";
    }

    public class SentRoom
    {
        /// <summary>Name of the room's section in the STF file. DIALux keeps it in the project, also when the room is renamed there.</summary>
        public string Section { get; set; } = "";
        public string Name { get; set; } = "";
        public List<Vec2> Outline { get; set; } = new List<Vec2>();
        public double HeightM { get; set; }
        public double FloorM { get; set; }
        public double LevelM { get; set; }
    }

    /// <summary>A luminaire as it went to DIALux, and where it was in Revit then.</summary>
    public class SentLuminaire
    {
        public string Key { get; set; } = "";
        public string TypeKey { get; set; } = "";
        public int Room { get; set; }

        /// <summary>The luminaire's light: in plan in the model's coordinates, its height above the room's floor, metres.</summary>
        public Vec3 Light { get; set; }

        /// <summary>Direction of the light file's C0 plane in plan, degrees counter-clockwise from +X.</summary>
        public double TurnDeg { get; set; }

        /// <summary>The family's insertion point and the direction of its front.</summary>
        public Vec3 Insertion { get; set; }
        public double? FrontDeg { get; set; }

        /// <summary>The luminaire's own id in DIALux, once a project was read back; it stays when the product is changed there.</summary>
        public string DialuxId { get; set; } = "";

        public SentLuminaire Copy() => (SentLuminaire)MemberwiseClone();
    }

    /// <summary>A plain box in a room: a column, a piece of furniture. <see cref="Middle"/>'s height is above the floor.</summary>
    public class SentBox
    {
        public string Name { get; set; } = "";
        public int Room { get; set; }
        public Vec3 Middle { get; set; }
        public double WidthM { get; set; }
        public double DepthM { get; set; }
        public double HeightM { get; set; }
        public double TurnDeg { get; set; }
    }

    /// <summary>
    /// An area as it was written for DIALux. It is kept with the project, because the DIALux project that comes back is compared
    /// with it: what differs was changed there.
    /// </summary>
    public class DialuxExport
    {
        public string AreaId { get; set; } = "";
        public string AreaName { get; set; } = "";
        public DateTime SentUtc { get; set; }
        public string File { get; set; } = "";

        /// <summary>What was taken off the model's coordinates, metres: DIALux is not made for buildings kilometres from the origin.</summary>
        public Vec2 Shift { get; set; }

        public List<SentRoom> Rooms { get; set; } = new List<SentRoom>();
        public List<SentType> Types { get; set; } = new List<SentType>();
        public List<SentLuminaire> Luminaires { get; set; } = new List<SentLuminaire>();

        /// <summary>The same as it was before the last changes were made in Revit, for when they are undone there. Null when none were.</summary>
        public DialuxExport Before { get; set; }

        /// <summary>This and the ones before it, the newest first.</summary>
        public IEnumerable<DialuxExport> Versions()
        {
            for (DialuxExport e = this; e != null; e = e.Before) yield return e;
        }

        /// <summary>How many times changes can be undone in Revit and still be known.</summary>
        public const int KeptBefore = 5;

        /// <summary>Keeps what this says now as the one before it.</summary>
        public void KeepBefore()
        {
            var was = (DialuxExport)MemberwiseClone();
            was.Types = Types.ToList();
            was.Luminaires = Luminaires.Select(l => l.Copy()).ToList();
            Before = was;
            DialuxExport last = Versions().Skip(KeptBefore).FirstOrDefault();
            if (last != null) last.Before = null;
        }

        /// <summary>
        /// The version the model agrees with best, the newest of equals: an earlier one when the changes were undone in Revit.
        /// </summary>
        /// <param name="now">The luminaires of all versions that are in the model, by their key.</param>
        public DialuxExport AsIn(IReadOnlyDictionary<string, LuminaireInstance> now)
        {
            List<string> all = Versions().SelectMany(v => v.Luminaires).Select(l => l.Key).Distinct().ToList();
            int Differs(DialuxExport v)
            {
                Dictionary<string, SentLuminaire> then = v.Luminaires.GroupBy(l => l.Key).ToDictionary(g => g.Key, g => g.First());
                return all.Count(k => then.TryGetValue(k, out SentLuminaire was)
                    ? !now.TryGetValue(k, out LuminaireInstance here) || here.TypeKey != was.TypeKey || DialuxComparison.IsMovedSince(was, here)
                    : now.ContainsKey(k));
            }
            return Versions().OrderBy(Differs).First();
        }

        /// <summary>Only for writing the file.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public List<SentBox> Boxes { get; set; } = new List<SentBox>();
        [Newtonsoft.Json.JsonIgnore]
        public NormalLighting Surfaces { get; set; } = new NormalLighting();
        [Newtonsoft.Json.JsonIgnore]
        public double WorkingPlaneM { get; set; }

        /// <summary>What did not go over as it is, in words for the user.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public List<string> Notes { get; set; } = new List<string>();

        /// <summary>Farther from the origin than this the building is moved nearer to it, metres.</summary>
        public const double FarM = 1000;

        /// <summary>The light of a luminaire that is on the ceiling goes this far under it, metres, so that the ceiling is not in its way.</summary>
        public const double UnderCeilingM = 0.01;

        /// <summary>The rooms and luminaires of a job as it would be calculated here. Throws with words for the user when there is nothing to send.</summary>
        public static DialuxExport Of(CalculationJobInput input, IEnumerable<SentBox> boxes = null)
        {
            if (input.Mode == CalculationMode.Exterior) throw new InvalidOperationException("Only rooms go to DIALux this way. This area is outdoors.");
            double[] heights = input.Rooms.Count == 0 ? new double[0] : RoomLightingEngine.Heights(input);
            var export = new DialuxExport
            {
                AreaId = input.AreaId, AreaName = input.AreaName, SentUtc = DateTime.UtcNow, Surfaces = input.Normal ?? new NormalLighting(),
                WorkingPlaneM = input.Settings?.ReceiverHeightM ?? 0
            };
            var rooms = new List<RoomPolygon>();
            for (int i = 0; i < input.Rooms.Count; i++)
            {
                RoomPolygon r = input.Rooms[i];
                List<Vec2> outline = Outline(r.Vertices);
                if (outline.Count < 3) continue;
                rooms.Add(r);
                export.Rooms.Add(new SentRoom
                {
                    Section = "ROOM.R" + rooms.Count, Name = r.Name, Outline = outline, HeightM = Math.Round(heights[i], 3), FloorM = r.FloorElevationM, LevelM = r.LevelElevationM ?? r.FloorElevationM
                });
            }
            if (rooms.Count == 0) throw new InvalidOperationException("There is no room to send. Read the rooms and tick them on the Model page first.");

            double x = rooms.Min(r => r.BoundsMin.X), y = rooms.Min(r => r.BoundsMin.Y);
            if (Math.Max(Math.Abs(x), Math.Abs(y)) > FarM) export.Shift = new Vec2(Math.Floor(x / 10) * 10, Math.Floor(y / 10) * 10);

            int outside = 0, tilted = 0;
            foreach (ComputeSource s in input.Sources)
            {
                int room = Enumerable.Range(0, rooms.Count).Where(i => RoomLuminaires.IsOver(rooms[i], s.Position) && s.Position.Z <= rooms[i].FloorElevationM + export.Rooms[i].HeightM + 1).DefaultIfEmpty(-1).First();
                if (room < 0) { outside++; continue; }
                string file = s.Mapping?.PhotometricFilePath ?? "", type = string.IsNullOrEmpty(s.Mapping?.TypeKey) ? s.TypeName ?? "" : s.Mapping.TypeKey;
                SentType sent = export.Types.FirstOrDefault(t => t.TypeKey == type);
                if (sent == null) export.Types.Add(sent = new SentType { TypeKey = type, Number = export.Types.Count + 1, LightFile = file });
                if (s.FacingDirection.Z > -0.999) tilted++;

                double floor = rooms[room].FloorElevationM;
                Vec2 middle = LuminousFaces.Middle(s.LuminousFaces);
                double height = Math.Min(s.Position.Z - floor, export.Rooms[room].HeightM - UnderCeilingM);
                export.Luminaires.Add(new SentLuminaire
                {
                    Key = s.LuminaireKey, TypeKey = type, Room = room,
                    Light = new Vec3(Math.Round(s.Position.X + middle.X, 4), Math.Round(s.Position.Y + middle.Y, 4), Math.Round(height, 4)),
                    TurnDeg = Math.Round(LuminaireAim.Normalize((s.RotationDeg ?? 90) - 90 + (s.Mapping?.PhotometryTurnDeg ?? 0)), 2),
                    Insertion = s.Position, FrontDeg = s.RotationDeg
                });
            }
            // In the file's order, which DIALux keeps
            export.Luminaires = export.Luminaires.OrderBy(l => l.Room).ToList();

            foreach (RoomPolygon r in rooms)
                foreach (List<Vec2> hole in r.Holes)
                    if (Box(hole) is SentBox shaft && Math.Abs(RoomPolygon.SignedAreaOf(hole)) > 0.9 * shaft.WidthM * shaft.DepthM)
                    {
                        int k = rooms.IndexOf(r);
                        shaft.Name = "Shaft"; shaft.Room = k; shaft.HeightM = export.Rooms[k].HeightM;
                        shaft.Middle = new Vec3(shaft.Middle.X, shaft.Middle.Y, shaft.HeightM / 2);
                        export.Boxes.Add(shaft);
                    }
                    else export.Notes.Add($"The part cut out of {r.Name} is not a rectangle, so it did not go over. Draw it in DIALux.");
            export.Boxes.AddRange(boxes ?? Enumerable.Empty<SentBox>());

            if (outside > 0) export.Notes.Add($"{outside} luminaire(s) are not in any of the rooms, so they did not go over.");
            if (tilted > 0) export.Notes.Add($"{tilted} luminaire(s) on a wall or tilted go over facing down. Tilt them in DIALux.");
            foreach (SentType t in export.Types)
                if (t.LightFile.Length == 0) export.Notes.Add($"{t.TypeKey} has no light file yet.");
                else if (LightFileParts.IsSeveral(t.LightFile)) export.Notes.Add($"{t.TypeKey} has several light files, one for each light part. DIALux has one luminaire for it: use the maker’s own DIALux file (ULD) for the whole luminaire.");
            return export;
        }

        /// <summary>The outline as DIALux likes it: counter-clockwise, without points on a line or on each other.</summary>
        static List<Vec2> Outline(IEnumerable<Vec2> points)
        {
            var o = points.Select(p => new Vec2(Math.Round(p.X, 3), Math.Round(p.Y, 3))).ToList();
            bool changed = true;
            while (changed && o.Count >= 3)
            {
                changed = false;
                for (int i = 0; i < o.Count && o.Count >= 3; i++)
                {
                    Vec2 a = o[(i + o.Count - 1) % o.Count], b = o[i], c = o[(i + 1) % o.Count], side = c - a;
                    double off = side.Length < 0.002 ? 0 : Math.Abs(Vec2.Cross(side, b - a)) / side.Length;
                    if (off > 0.0015 && (b - a).Length > 0.002) continue;
                    o.RemoveAt(i--);
                    changed = true;
                }
            }
            if (o.Count >= 3 && RoomPolygon.SignedAreaOf(o) < 0) o.Reverse();
            return o;
        }

        /// <summary>The smallest upright box around points in plan, without a height; null when they have no area.</summary>
        public static SentBox Box(List<Vec2> points)
        {
            List<Vec2> hull = JobInputBuilder.ConvexHull(points);
            SentBox best = null;
            for (int i = 0; i < hull.Count; i++)
            {
                Vec2 side = hull[(i + 1) % hull.Count] - hull[i];
                if (side.Length < 1e-4) continue;
                Vec2 u = side * (1 / side.Length), v = new Vec2(-u.Y, u.X);
                double x0 = hull.Min(p => Vec2.Dot(p, u)), x1 = hull.Max(p => Vec2.Dot(p, u)), y0 = hull.Min(p => Vec2.Dot(p, v)), y1 = hull.Max(p => Vec2.Dot(p, v));
                if (best != null && (x1 - x0) * (y1 - y0) >= best.WidthM * best.DepthM - 1e-9) continue;
                Vec2 m = u * ((x0 + x1) / 2) + v * ((y0 + y1) / 2);
                best = new SentBox { Middle = new Vec3(m.X, m.Y, 0), WidthM = x1 - x0, DepthM = y1 - y0, TurnDeg = LuminaireAim.Normalize(Math.Atan2(u.Y, u.X) * 180 / Math.PI) };
            }
            return best != null && best.WidthM * best.DepthM > 1e-6 ? best : null;
        }
    }
}
