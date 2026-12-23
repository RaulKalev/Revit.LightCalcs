using System;

namespace LightCalcs.Domain
{
    /// <summary>A photorealistic picture that was saved to the project's folder, and what it shows.</summary>
    public class PhotoRecord
    {
        public string Path { get; set; } = "";
        public string AreaId { get; set; } = "";
        public string AreaName { get; set; } = "";
        /// <summary>The light scene; empty for full light.</summary>
        public string SceneName { get; set; } = "";
        public string RoomName { get; set; } = "";
        public CalculationMode Mode { get; set; }

        public DateTime MadeUtc { get; set; }
        /// <summary>When the calculation was made whose luminaires the picture shows.</summary>
        public DateTime? CalculatedUtc { get; set; }

        public int Width { get; set; }
        public int Height { get; set; }
        public double Seconds { get; set; }

        /// <summary>"Room 203, Area 1, Evening": what is in the picture.</summary>
        public string Subject => string.Join(", ", Array.FindAll(new[] { RoomName, AreaName, SceneName }, s => !string.IsNullOrWhiteSpace(s)));
    }
}
