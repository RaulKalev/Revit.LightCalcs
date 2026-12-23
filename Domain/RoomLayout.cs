using System;
using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Domain
{
    /// <summary>The luminaires' places of a layout in a room.</summary>
    public class LayoutPlaces
    {
        public List<Vec2> At { get; set; } = new List<Vec2>();

        /// <summary>Places of the grid that are outside the room (an L-shape, a shaft) or too close to a wall for the luminaire.</summary>
        public int LeftOut { get; set; }
        public double ColumnStepM { get; set; }
        public double RowStepM { get; set; }

        /// <summary>Direction of the columns' step in plan (0 = East, counter-clockwise); null for given points.</summary>
        public double? DirectionDeg { get; set; }
    }

    /// <summary>
    /// Luminaires in columns along a room's longest wall and rows across it, and the area as it would be with them in the model.
    /// Shared by the window's Layout page and the automation's trial layouts. Revit-free.
    /// </summary>
    public static class RoomLayout
    {
        /// <summary>
        /// Columns and rows stand evenly over the room's extent along and across its longest wall, with half a step to the
        /// walls; places that are not in the room, or that <paramref name="fits"/> refuses, are left out.
        /// </summary>
        public static LayoutPlaces Grid(RoomPolygon room, int columns, int rows, Func<Vec2, bool> fits = null)
        {
            Vec2 along = LongestWall(room), across = new Vec2(-along.Y, along.X);
            double u0 = room.Vertices.Min(v => Vec2.Dot(v, along)), v0 = room.Vertices.Min(v => Vec2.Dot(v, across));
            Vec2 size = Extent(room);
            var places = new LayoutPlaces { ColumnStepM = size.X / columns, RowStepM = size.Y / rows, DirectionDeg = DirectionDeg(room) };
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < columns; c++)
                {
                    Vec2 p = along * (u0 + (c + 0.5) * places.ColumnStepM) + across * (v0 + (r + 0.5) * places.RowStepM);
                    if (room.ContainsPoint(p) && fits?.Invoke(p) != false) places.At.Add(p);
                    else places.LeftOut++;
                }
            return places;
        }

        /// <summary>The room's size along (X) and across (Y) its longest wall, metres.</summary>
        public static Vec2 Extent(RoomPolygon room)
        {
            Vec2 along = LongestWall(room), across = new Vec2(-along.Y, along.X);
            double Size(Vec2 d) => room.Vertices.Max(v => Vec2.Dot(v, d)) - room.Vertices.Min(v => Vec2.Dot(v, d));
            return new Vec2(Size(along), Size(across));
        }

        /// <summary>Direction of the columns' step in plan, degrees (0 = East, counter-clockwise).</summary>
        public static double DirectionDeg(RoomPolygon room)
        {
            Vec2 along = LongestWall(room);
            return LuminaireAim.HorizontalAngleDeg(new Vec3(along.X, along.Y, 0)) ?? 0;
        }

        /// <summary>Direction of the longest wall, turned to point right (or up): 90 is up, never down.</summary>
        private static Vec2 LongestWall(RoomPolygon room)
        {
            var v = room.Vertices;
            Vec2 best = new Vec2(1, 0);
            double length = 0;
            for (int i = 0; i < v.Count; i++)
            {
                Vec2 d = v[(i + 1) % v.Count] - v[i];
                // The first of equally long walls, whatever the last digits say
                if (d.Length > length + 1e-3) { length = d.Length; best = d * (1.0 / d.Length); }
            }
            if (Math.Abs(best.Y) <= 1e-9) return new Vec2(1, 0);
            return best.X < -1e-9 || Math.Abs(best.X) <= 1e-9 && best.Y < 0 ? best * -1.0 : best;
        }

        /// <summary>
        /// The luminaires in <paramref name="room"/> that take part in the calculation. Not the ones of types that are not ticked: they
        /// belong to the other lighting.
        /// </summary>
        public static List<LuminaireInstance> UsedIn(AnalysisArea area, RoomPolygon room) =>
            area.LuminaireGroups.Where(JobInputBuilder.IsUsed).SelectMany(g => g.Instances)
                .Where(l => RoomLuminaires.IsOver(room, l.Position) && (string.IsNullOrEmpty(l.LevelName) || room.IsOfLevel(l.LevelElevationM))).ToList();

        /// <summary>A copy of the area without these luminaires (<see cref="LuminaireInstance.Key"/>).</summary>
        public static AnalysisArea Without(AnalysisArea area, ICollection<string> keys)
        {
            AnalysisArea rest = area.DeepCopy();
            foreach (LuminaireTypeGroup g in rest.LuminaireGroups) g.Instances.RemoveAll(l => keys.Contains(l.Key));
            return rest;
        }

        /// <summary>
        /// A copy of the area with luminaires at the places in <paramref name="room"/>, as they would be read from the model once
        /// placed there.
        /// </summary>
        /// <param name="type">The type to place, without instances.</param>
        /// <param name="heightM">Height of the insertion points above the room's floor.</param>
        /// <param name="rotationDeg">Turn of every luminaire in plan, counter-clockwise from the way the family is drawn.</param>
        /// <param name="bodyBelowM">How far a luminaire of the type reaches below its insertion point; null when none was placed yet.</param>
        public static AnalysisArea Place(AnalysisArea area, RoomPolygon room, LuminaireTypeGroup type, double heightM, double rotationDeg,
            double? bodyBelowM, string levelName, IEnumerable<Vec2> places)
        {
            AnalysisArea trial = area.DeepCopy();
            LuminaireTypeGroup group = trial.LuminaireGroups.FirstOrDefault(g => g.TypeKey == type.TypeKey);
            if (group == null) trial.LuminaireGroups.Add(group = type.Clone());
            // One that is in the list but not ticked is calculated once it is chosen
            if (group.Mapping != null) group.Mapping.IsLeftOut = false;
            double levelM = room.LevelElevationM ?? room.FloorElevationM, z = room.FloorElevationM + heightM;
            group.Instances.AddRange(places.Select((p, i) => new LuminaireInstance
            {
                // No element has these ids
                ElementId = -1 - i, TypeKey = type.TypeKey, Position = new Vec3(p.X, p.Y, z), BodyBelowM = bodyBelowM,
                ModelHandDeg = LuminaireAim.Normalize(rotationDeg), LevelName = levelName ?? "", LevelElevationM = levelM, ElevationFromLevelM = z - levelM
            }));
            return trial;
        }
    }
}
