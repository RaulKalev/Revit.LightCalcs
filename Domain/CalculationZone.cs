using System;
using System.Collections.Generic;

namespace LightCalcs.Domain
{
    /// <summary>
    /// What a calculation zone is for. Persisted as an integer: append-only, never reorder.
    /// </summary>
    public enum ZoneKind
    {
        /// <summary>A calculation surface the user drew (<see cref="CalculationZone.Outline"/>), at its own height: values only, no verdict.</summary>
        General = 0,
        /// <summary>An escape route: a centre line with a width (<see cref="CalculationZone.CentreLine"/>).</summary>
        EscapeRoute = 1,
        /// <summary>An open (anti-panic) area: a polygon (<see cref="CalculationZone.Outline"/>).</summary>
        OpenArea = 2,
        /// <summary>A high-risk task area: a polygon (<see cref="CalculationZone.Outline"/>) at the height of the work.</summary>
        HighRiskTaskArea = 3,
        /// <summary>A place that has to be lit, such as an exit, stairs or a turn: one point on the floor.</summary>
        Place = 4,
        /// <summary>First-aid or fire-fighting equipment, a call point or the like: one point on a vertical surface.</summary>
        Equipment = 5,
        /// <summary>A stair on an escape route, on its treads and landings (<see cref="CalculationZone.Treads"/>).</summary>
        Stairs = 6
    }

    /// <summary>
    /// Which kind of lighting an area is calculated for. Persisted as an integer: append-only. Stored on
    /// <see cref="AnalysisArea.Mode"/>.
    /// </summary>
    public enum CalculationMode
    {
        /// <summary>Emergency lighting (escape routes, open areas, high-risk task areas).</summary>
        Emergency = 0,
        /// <summary>Normal (general) lighting.</summary>
        Normal = 1,
        /// <summary>Lighting of an outdoor area: work places and car parks (EN 12464-2).</summary>
        Exterior = 2
    }

    /// <summary>
    /// A part of an area that is judged on its own, such as an escape route or an open area. Plain data, stored with
    /// the area (<see cref="AnalysisArea.Zones"/>) and hashed in <see cref="AreaFingerprint"/>.
    /// <para>
    /// Places and equipment (EN 1838, 4.2) are points: <see cref="CentreLine"/> holds the point and, for equipment, a second
    /// point in front of it that gives the direction its surface faces; <see cref="HeightM"/> is its height.
    /// The others have two shapes: a polygon (<see cref="Outline"/>) for open and task areas, and a centre line with a width
    /// (<see cref="CentreLine"/>, <see cref="WidthM"/>) for escape routes. The geometry is a copy in project
    /// coordinates (metres): a route traced by hand or taken from linked DWG geometry stays valid when the DWG
    /// changes or is unloaded; <see cref="Source"/> only records where it came from.
    /// </para>
    /// <para>
    /// <see cref="ZoneGeometry"/> places its calculation points and <c>Report.En1838</c> judges escape routes and open
    /// areas, high-risk task areas, places and equipment.
    /// </para>
    /// </summary>
    public class CalculationZone
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public ZoneKind Kind { get; set; } = ZoneKind.General;

        /// <summary>Closed outline (the last vertex joins the first), metres. Used by polygon zones; empty otherwise.</summary>
        public List<Vec2> Outline { get; set; } = new List<Vec2>();

        /// <summary>Centre line of an escape route as a polyline, metres. Empty for polygon zones.</summary>
        public List<Vec2> CentreLine { get; set; } = new List<Vec2>();

        /// <summary>Width of an escape route across its centre line, metres; 0 = not set.</summary>
        public double WidthM { get; set; }

        /// <summary>Height of equipment above the floor, metres; 0 = not set.</summary>
        public double HeightM { get; set; }

        /// <summary>
        /// Height of a high-risk task area's working surface or of a calculation surface above the floor, metres (0 = the floor); null = not
        /// entered, which is the floor for a calculation surface.
        /// </summary>
        public double? TaskHeightM { get; set; }

        /// <summary>
        /// Average illuminance the task of a high-risk area needs in normal lighting, lx; null = not entered. EN 1838 takes its
        /// limit from it.
        /// </summary>
        public double? TaskLx { get; set; }

        /// <summary>The treads and landings of a stair; null for the others.</summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public List<StairTread> Treads { get; set; }

        /// <summary>Where the geometry came from, for information only (e.g. "Traced", or a DWG link's name).</summary>
        public string Source { get; set; } = "";

        /// <summary>
        /// The Revit room the zone covers (<see cref="ModelRooms.Key"/>): its outline follows the room. Empty for the others.
        /// </summary>
        public string RoomKey { get; set; } = "";

        /// <summary>
        /// The placed family equipment was read from, as <see cref="LuminaireKeys"/> (link and element id): the zone follows it
        /// (<see cref="SafetyEquipment"/>). Empty for zones the user made.
        /// </summary>
        [System.ComponentModel.DefaultValue(""), Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public string ModelKey { get; set; } = "";

        /// <summary>Its "Family : Type"; empty for zones the user made.</summary>
        [System.ComponentModel.DefaultValue(""), Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public string ModelType { get; set; } = "";

        /// <summary>Whether <see cref="HeightM"/> was read from the family. False when it draws no body: then the user types it.</summary>
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public bool HeightFromModel { get; set; }

        [Newtonsoft.Json.JsonIgnore]
        public bool IsFromModel => !string.IsNullOrEmpty(ModelKey);

        /// <summary>A copy that shares no lists with this zone.</summary>
        public CalculationZone Clone()
        {
            var c = (CalculationZone)MemberwiseClone();
            c.Outline = new List<Vec2>(Outline ?? new List<Vec2>());
            c.CentreLine = new List<Vec2>(CentreLine ?? new List<Vec2>());
            c.Treads = Treads?.ConvertAll(t => t.Clone());
            return c;
        }

        /// <summary>Fills what a loaded file left out (null lists and texts, a missing id).</summary>
        public void Normalise()
        {
            if (string.IsNullOrEmpty(Id)) Id = Guid.NewGuid().ToString("N");
            if (Name == null) Name = "";
            if (Source == null) Source = "";
            if (RoomKey == null) RoomKey = "";
            if (ModelKey == null) ModelKey = "";
            if (ModelType == null) ModelType = "";
            if (Outline == null) Outline = new List<Vec2>();
            if (CentreLine == null) CentreLine = new List<Vec2>();
            Treads = Kind == ZoneKind.Stairs ? StairTread.Usable(Treads) : null;
            if (double.IsNaN(WidthM) || double.IsInfinity(WidthM) || WidthM < 0) WidthM = 0;
            if (double.IsNaN(HeightM) || double.IsInfinity(HeightM) || HeightM < 0) HeightM = 0;
            if (!(TaskHeightM >= 0 && TaskHeightM <= 10)) TaskHeightM = null;
            if (!(TaskLx > 0 && TaskLx <= 100000)) TaskLx = null;
        }
    }
}
