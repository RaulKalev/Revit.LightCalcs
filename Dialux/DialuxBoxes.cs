using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Rendering;

namespace LightCalcs.Dialux
{
    /// <summary>Columns and furniture of the model as plain boxes, the only form in which an STF file takes things into a room.</summary>
    public static class DialuxBoxes
    {
        /// <summary>Smaller than this in height and in plan, a thing hardly changes the light, metres.</summary>
        public const double LeastM = 0.2;

        /// <summary>A structural element thicker than this in both directions is a stair or a slab, not a column or a beam, metres.</summary>
        public const double ThickestColumnM = 1.5;

        /// <summary>So many boxes are written at most, the largest first.</summary>
        public const int Most = 500;

        public static List<SentBox> Of(PhotoModel model, CalculationJobInput input, bool columns, bool furniture)
        {
            var boxes = new List<SentBox>();
            double[] heights = RoomLightingEngine.Heights(input);
            // As the export numbers them
            List<int> rooms = Enumerable.Range(0, input.Rooms.Count).Where(i => input.Rooms[i].Vertices.Count >= 3).ToList();
            foreach (IGrouping<int, PhotoMesh> element in model.Meshes.Where(m => m.Element != 0 && m.Triangles.Count > 0 && m.Kind == PhotoPartKind.Other).GroupBy(m => m.Element))
            {
                bool column = element.All(m => m.Role == PhotoRole.Structure), thing = element.All(m => m.Role == PhotoRole.Object);
                if (!(column && columns) && !(thing && furniture)) continue;
                List<Vec3> points = element.SelectMany(m => m.Triangles.Select(i => m.Points[i])).ToList();
                SentBox box = DialuxExport.Box(points.Select(p => new Vec2(p.X, p.Y)).ToList());
                if (box == null || Math.Max(box.WidthM, box.DepthM) < LeastM || (column && Math.Min(box.WidthM, box.DepthM) > ThickestColumnM)) continue;
                double bottom = points.Min(p => p.Z), top = points.Max(p => p.Z);
                int k = rooms.FindIndex(i => input.Rooms[i].ContainsPoint(new Vec2(box.Middle.X, box.Middle.Y)) && top > input.Rooms[i].FloorElevationM && bottom < input.Rooms[i].FloorElevationM + heights[i]);
                if (k < 0) continue;
                double floor = input.Rooms[rooms[k]].FloorElevationM;
                bottom = Math.Max(0, bottom - floor);
                top = Math.Min(heights[rooms[k]], top - floor);
                if (top - bottom < LeastM) continue;
                box.Name = column ? "Column" : "Furniture";
                box.Room = k;
                box.HeightM = top - bottom;
                box.Middle = new Vec3(box.Middle.X, box.Middle.Y, (bottom + top) / 2);
                boxes.Add(box);
            }
            return boxes.OrderByDescending(b => b.WidthM * b.DepthM * b.HeightM).Take(Most).ToList();
        }
    }
}
