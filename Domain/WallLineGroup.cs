using System;
using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Domain
{
    /// <summary>
    /// What a wall line is, as far as the geometry is concerned. Persisted as an integer: append-only.
    /// </summary>
    public enum WallKind
    {
        /// <summary>An opaque wall (masonry, concrete, studs, any construction).</summary>
        Solid = 0,
        /// <summary>Glazing: windows, glazed partitions, curtain walls, glazed doors.</summary>
        Glazing = 1,
        /// <summary>A door leaf.</summary>
        Door = 2,
        /// <summary>A light partition, screen or curtain.</summary>
        Partition = 3,
        /// <summary>Not a wall: the line marks an opening. It neither blocks nor encloses a room.</summary>
        Open = 4
    }

    /// <summary>
    /// A wall type the user assigns to a group of wall lines. It only says what kind of element the line is; no
    /// optical or other material values are attached yet.
    /// </summary>
    public class WallTypeInfo
    {
        public string Key { get; }
        public string DisplayName { get; }
        public WallKind Kind { get; }

        /// <summary>True for "Open (no wall)": the line neither blocks, encloses nor bounds anything.</summary>
        public bool IsOpening => Kind == WallKind.Open;

        public WallTypeInfo(string key, string displayName, WallKind kind)
        {
            Key = key;
            DisplayName = displayName;
            Kind = kind;
        }

        public override string ToString() => DisplayName;
        public override bool Equals(object obj) => obj is WallTypeInfo other && Key == other.Key;
        public override int GetHashCode() => Key.GetHashCode();
    }

    /// <summary>
    /// The wall types offered in the walls table. Keys are persisted: never change or reuse one.
    /// </summary>
    public static class WallTypeCatalog
    {
        public static readonly List<WallTypeInfo> All = new List<WallTypeInfo>
        {
            new WallTypeInfo("solid",     "Solid wall",          WallKind.Solid),
            new WallTypeInfo("glazing",   "Glazing",             WallKind.Glazing),
            new WallTypeInfo("door",      "Door",                WallKind.Door),
            new WallTypeInfo("partition", "Partition / screen",  WallKind.Partition),
            new WallTypeInfo("open",      "Open (No Wall)",      WallKind.Open),
        };

        public static WallTypeInfo Default => All[0];

        /// <summary>The catalog entry with this key; <see cref="Default"/> for an unknown key.</summary>
        public static WallTypeInfo FindByKey(string key)
        {
            foreach (var w in All)
                if (w.Key == key) return w;
            return Default;
        }

        /// <summary>The first catalog entry of this kind.</summary>
        public static WallTypeInfo FindByKind(WallKind kind)
        {
            foreach (var w in All)
                if (w.Kind == kind) return w;
            return Default;
        }
    }

    /// <summary>
    /// Groups detail lines by their Revit line style, allowing the user
    /// to assign a wall type per line style.
    /// </summary>
    public class WallLineGroup
    {
        /// <summary>A copy with its own segments (the wall type is a shared catalog entry).</summary>
        public WallLineGroup Clone()
        {
            var c = (WallLineGroup)MemberwiseClone();
            c.Segments = (Segments ?? new List<WallSegment2D>()).Select(s => s.Clone()).ToList();
            return c;
        }


        /// <summary>Name of the Revit line style (e.g. "Lines", "Wide Lines", custom styles).</summary>
        public string LineStyleName { get; set; } = "";

        /// <summary>Number of detail line segments with this style.</summary>
        public int SegmentCount { get; set; }

        /// <summary>Total length of segments in meters.</summary>
        public double TotalLengthM { get; set; }

        /// <summary>
        /// Wall height in metres; 0 = full height (floor to ceiling). Use for screens and
        /// low partitions: below <see cref="JobInputBuilder.EnclosingHeightM"/> they don't enclose a room.
        /// </summary>
        public double HeightM { get; set; }

        /// <summary>Assigned wall type.</summary>
        public WallTypeInfo WallType { get; set; } = WallTypeCatalog.Default;

        /// <summary>
        /// Columns and other small free-standing solids: their outlines close the gaps partitions leave at them,
        /// but they don't shape the analysis boundary.
        /// </summary>
        public bool IsObstacle { get; set; }

        /// <summary>
        /// True once the user set the wall type or height; false while they are the detection's guess (detecting
        /// again may replace them). Null in settings saved by older versions:
        /// treated as the user's.
        /// </summary>
        public bool? UserEdited { get; set; }

        /// <summary>The wall segments belonging to this group.</summary>
        public List<WallSegment2D> Segments { get; set; } = new List<WallSegment2D>();
    }
}
