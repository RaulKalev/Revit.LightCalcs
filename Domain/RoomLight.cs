using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Domain
{
    /// <summary>Average and lowest illuminance of a surface or a set of points, lx.</summary>
    public class LightLevel
    {
        public double AverageLx { get; set; }
        public double LowestLx { get; set; }

        /// <summary>Lowest : average; NaN in the dark.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public double Uniformity => AverageLx > 0 ? LowestLx / AverageLx : double.NaN;

        /// <summary>Null when there are no points.</summary>
        public static LightLevel Of(IReadOnlyCollection<double> lux) =>
            lux.Count == 0 ? null : new LightLevel { AverageLx = lux.Average(), LowestLx = lux.Min() };
    }

    /// <summary>
    /// What normal lighting gives a room besides the values at the grid's points. All with the job's maintenance factor; null
    /// where the room has no such surface.
    /// </summary>
    public class RoomLight
    {
        public int RoomIndex { get; set; }

        /// <summary>Cylindrical illuminance: the mean on vertical planes all around, at the grid's places and the observers' eye height.</summary>
        public LightLevel Cylindrical { get; set; }

        /// <summary>All the room's walls together, without glazing; the lowest is of a piece of about 0.25 m.</summary>
        public LightLevel Walls { get; set; }
        public LightLevel Ceiling { get; set; }
    }

    /// <summary>The illuminance on one <see cref="TaskArea"/> and on the 0.5 m around it, and on the floor farther out.</summary>
    public class TaskAreaResult
    {
        public string TaskAreaId { get; set; } = "";
        public int RoomIndex { get; set; } = -1;
        public double HeightM { get; set; }
        public int PointCount { get; set; }
        public int SurroundingPointCount { get; set; }
        public LightLevel Task { get; set; }

        /// <summary>Points of a stair that were not calculated, because they are above the room's ceiling.</summary>
        public int LeftOutCount { get; set; }

        /// <summary>Null when nothing of the room is left around it, and for calculation surfaces and stairs.</summary>
        public LightLevel Surrounding { get; set; }

        /// <summary>Points of the background area on the floor (<see cref="TaskAreaGeometry.Background"/>); null when it was not calculated: outdoors, and in results of older versions.</summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public int? BackgroundPointCount { get; set; }

        /// <summary>Null when the room ends before the background area begins, and where it was not calculated.</summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public LightLevel Background { get; set; }

        /// <summary>The places of the points of the task area, then of those around it, then of the background area; only in a job with luminaire groups.</summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public List<Vec2> Points { get; set; }

        /// <summary>Where the lowest value of the task area is.</summary>
        public Vec2 LowestAt { get; set; }
    }
}
