using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;

namespace LightCalcs.Harness
{
    /// <summary>A detail line drawn in the plan view, assigned a wall type.</summary>
    public class WallSpec
    {
        public double X1 { get; set; }
        public double Y1 { get; set; }
        public double X2 { get; set; }
        public double Y2 { get; set; }

        /// <summary>WallTypeCatalog key ("solid", "glazing", "door", "partition", "open"), as assigned to the line style.</summary>
        public string WallType { get; set; } = "solid";

        /// <summary>Wall height in metres; 0 = full height (as the Height column in the plugin).</summary>
        public double HeightM { get; set; }

        public WallTypeInfo CatalogType() => WallTypeCatalog.FindByKey(WallType);

        /// <summary>SelectBoundary assigns 0.1 m to every picked detail line.</summary>
        public double ThicknessM { get; set; } = 0.1;
    }

    /// <summary>A placed (picked) family instance.</summary>
    public class LuminaireSpec
    {
        public double X { get; set; }
        public double Y { get; set; }

        /// <summary>Height above the level (ElevationFromLevelM). Ceiling-mounted elements also set the ceiling height.</summary>
        public double HeightM { get; set; } = 3.0;

        /// <summary>Horizontal aim for wall-mounted elements (per-instance drag line).</summary>
        public double FacingX { get; set; } = 1.0;
        public double FacingY { get; set; }

        public LuminaireTypeMapping Mapping { get; set; } = new LuminaireTypeMapping();
    }

    /// <summary>
    /// Everything a user sets up in the plugin UI before pressing Run, in plain data, plus the synthetic field the
    /// harness engine writes. Built-in scenarios are C#; custom ones can be loaded from JSON.
    /// </summary>
    public class ScenarioSpec
    {
        public string Name { get; set; } = "scenario";
        public string Description { get; set; } = "";

        public List<WallSpec> Walls { get; set; } = new List<WallSpec>();
        public List<LuminaireSpec> Luminaires { get; set; } = new List<LuminaireSpec>();

        /// <summary>
        /// Analysis boundary. Null = as the plugin's "Select Boundary" builds it: the walls' outline when they
        /// close around themselves, else the convex hull of their endpoints.
        /// </summary>
        public List<Vec2> Boundary { get; set; }

        /// <summary>
        /// Rooms as the plugin reads them from Revit; they replace <see cref="Boundary"/>. Their edges are the walls
        /// (<see cref="UseModelRooms"/>).
        /// </summary>
        public List<RoomPolygon> ModelRoomPolygons { get; set; } = new List<RoomPolygon>();

        /// <summary>Sets the boundary and the walls from Revit rooms, as ticking them on the Model page does.</summary>
        public void UseModelRooms(params ModelRoom[] rooms)
        {
            ModelRoomPolygons = rooms.Select(r => r.ToPolygon()).ToList();
            Walls = ModelRooms.WallGroups(rooms).SelectMany(g => g.Segments.Select(s => new WallSpec
            {
                X1 = s.Start.X, Y1 = s.Start.Y, X2 = s.End.X, Y2 = s.End.Y, WallType = g.WallType.Key, ThicknessM = s.ThicknessM
            })).ToList();
        }

        /// <summary>Escape routes and open areas, and the maintenance factor (null = not entered).</summary>
        public List<CalculationZone> Zones { get; set; } = new List<CalculationZone>();
        public double? MaintenanceFactor { get; set; }

        /// <summary>What the area calculates, and the settings of normal lighting.</summary>
        public CalculationMode Mode { get; set; }
        public NormalLighting Normal { get; set; } = new NormalLighting();

        public double LevelElevationM { get; set; }
        public double GridSpacingM { get; set; } = 0.5;
        public double ReceiverHeightM { get; set; } = 0.0;
        public double BoundaryOffsetM { get; set; } = 0.5;
        public CalculationQuality Quality { get; set; } = CalculationQuality.Full;

        /// <summary>
        /// True = the plugin's own engine calculates the scene from the luminaires' photometric files; false = the
        /// harness engine fills in <see cref="Field"/>.
        /// </summary>
        public bool RealEngine { get; set; }

        /// <summary>The made-up field the harness engine fills in (no lighting result).</summary>
        public SyntheticField Field { get; set; } = SyntheticField.GradientWithBumps;

        public ScenarioSpec Clone(string nameSuffix = "")
        {
            string json = Newtonsoft.Json.JsonConvert.SerializeObject(this);
            var copy = Newtonsoft.Json.JsonConvert.DeserializeObject<ScenarioSpec>(json);
            copy.Name = Name + nameSuffix;
            return copy;
        }

        /// <summary>Walls as the plugin's WallSegment2D (before end extension).</summary>
        public List<WallSegment2D> WallSegments() => Walls.Select(w => new WallSegment2D
        {
            Start = new Vec2(w.X1, w.Y1),
            End = new Vec2(w.X2, w.Y2),
            BaseElevationM = LevelElevationM,
            HeightM = 3.0,
            ThicknessM = w.ThicknessM
        }).ToList();

        /// <summary>The picked elements as the plugin's instances.</summary>
        public List<LuminaireInstance> Instances() => Luminaires.Select((s, i) => new LuminaireInstance
        {
            ElementId = 1000 + i,
            TypeKey = s.Mapping.TypeKey,
            Position = new Vec3(s.X, s.Y, LevelElevationM + s.HeightM),
            FacingDirection = new Vec3(s.FacingX, s.FacingY, 0),
            LevelName = "Level 1",
            LevelElevationM = LevelElevationM,
            ElevationFromLevelM = s.HeightM
        }).ToList();

        /// <summary>
        /// Build the job input with the same steps and order as
        /// MainViewModel.SelectBoundary + StartJob.
        /// </summary>
        public CalculationJobInput BuildInput()
        {
            var segments = WallSegments();

            // --- Sources (MainViewModel: "Build sources") ---
            var instances = Instances();
            var sources = new List<ComputeSource>();
            for (int i = 0; i < Luminaires.Count; i++)
            {
                sources.Add(JobInputBuilder.BuildSource(instances[i], Luminaires[i].Mapping, LuminaireTypeName(Luminaires[i])));
            }

            // --- Boundary (MainViewModel.SelectBoundary) ---
            List<Vec2> boundary = ModelRoomPolygons.Count > 0 ? ModelRoomPolygons[0].Vertices : Boundary;
            if (boundary == null)
                boundary = JobInputBuilder.BoundaryFromWalls(segments);
            if (boundary.Count < 3)
                throw new InvalidOperationException(
                    $"Scenario '{Name}' has no usable boundary (need ≥3 wall endpoints or an explicit Boundary).");

            var rooms = new List<RoomPolygon>
            {
                new RoomPolygon
                {
                    Vertices = boundary.ToList(),
                    FloorElevationM = LevelElevationM,
                    Name = "Boundary"
                }
            };

            if (ModelRoomPolygons.Count > 0) rooms = ModelRoomPolygons.Select(r => r.Clone()).ToList();

            // --- Rooms, receivers, enclosure, ceiling height (MainViewModel.StartJob) ---
            var enclosingSegs = segments.Where((seg, i) =>
                JobInputBuilder.IsEnclosing(Walls[i].CatalogType(), Walls[i].HeightM)).ToList();
            var settings = new AnalysisSettings
            {
                GridSpacingM = GridSpacingM,
                ReceiverHeightM = ReceiverHeightM,
                BoundaryOffsetM = BoundaryOffsetM
            };
            var built = JobInputBuilder.BuildRoomsAndReceivers(rooms, enclosingSegs, settings);
            rooms = built.Rooms;
            var receivers = built.Receivers;
            RoomDetector.ComputeEnclosureRatios(rooms, enclosingSegs);

            JobInputBuilder.ApplyCeilingHeights(rooms, instances.Where((inst, i) =>
                !JobInputBuilder.IsAimAdjustable(Luminaires[i].Mapping.Mounting)));

            var walls = new List<ComputeWall>();
            for (int i = 0; i < segments.Count; i++)
                walls.Add(JobInputBuilder.ToComputeWall(segments[i], Walls[i].CatalogType(), Walls[i].HeightM));

            var input = new CalculationJobInput
            {
                JobId = "harness_" + Name,
                AreaId = Name,
                AreaName = Name,
                Settings = new AnalysisSettings
                {
                    GridSpacingM = GridSpacingM, ReceiverHeightM = ReceiverHeightM, BoundaryOffsetM = BoundaryOffsetM
                },
                Sources = sources,
                Receivers = receivers,
                Rooms = rooms,
                Walls = walls,
                Quality = Quality
            };
            // As MainViewModel.StartJob: the area's mode, maintenance factor and zones
            JobInputBuilder.ApplyAreaState(input, new AnalysisArea { Name = Name, Zones = Zones, MaintenanceFactor = MaintenanceFactor, Mode = Mode, Normal = Normal });
            return input;
        }

        /// <summary>"Family : Type" the plugin would record for an element of this spec.</summary>
        public static string LuminaireTypeName(LuminaireSpec s) =>
            "Harness element : " + (string.IsNullOrEmpty(s.Mapping.TypeKey) ? s.Mapping.Mounting.ToString() : s.Mapping.TypeKey);

        /// <summary>The walls as the line-style groups the plugin keeps (one group per wall type and height).</summary>
        public List<WallLineGroup> WallGroups()
        {
            var segs = WallSegments();
            return Walls.Select((w, i) => (w, seg: segs[i]))
                .GroupBy(x => x.w.WallType + "|" + x.w.HeightM.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Select(g =>
                {
                    WallSpec w0 = g.First().w;
                    WallTypeInfo type = w0.CatalogType();
                    return new WallLineGroup
                    {
                        LineStyleName = type.DisplayName + (w0.HeightM > 0 ? " (low)" : ""),
                        WallType = type,
                        HeightM = w0.HeightM,
                        SegmentCount = g.Count(),
                        TotalLengthM = g.Sum(x => x.seg.Length),
                        Segments = g.Select(x => x.seg).ToList()
                    };
                }).ToList();
        }

        /// <summary>The picked elements as the type groups the plugin keeps.</summary>
        public List<LuminaireTypeGroup> LuminaireGroups()
        {
            var instances = Instances();
            return Luminaires.Select((s, i) => (s, i)).GroupBy(x => LuminaireTypeName(x.s)).Select(g => new LuminaireTypeGroup
            {
                TypeKey = g.First().s.Mapping.TypeKey,
                FamilyName = "Harness element",
                TypeName = g.Key.Substring("Harness element : ".Length),
                Mapping = g.First().s.Mapping,
                Instances = g.Select(x => instances[x.i]).ToList()
            }).ToList();
        }

        // ---------------------------------------------------------------
        // Convenience builders for scenarios
        // ---------------------------------------------------------------

        public static List<WallSpec> RectangleWalls(double x0, double y0, double x1, double y1, string wallType = "solid")
        {
            return new List<WallSpec>
            {
                new WallSpec { X1 = x0, Y1 = y0, X2 = x1, Y2 = y0, WallType = wallType },
                new WallSpec { X1 = x1, Y1 = y0, X2 = x1, Y2 = y1, WallType = wallType },
                new WallSpec { X1 = x1, Y1 = y1, X2 = x0, Y2 = y1, WallType = wallType },
                new WallSpec { X1 = x0, Y1 = y1, X2 = x0, Y2 = y0, WallType = wallType },
            };
        }

        public static List<Vec2> Rectangle(double x0, double y0, double x1, double y1) =>
            new List<Vec2> { new Vec2(x0, y0), new Vec2(x1, y0), new Vec2(x1, y1), new Vec2(x0, y1) };

        public static LuminaireTypeMapping Ceiling() => new LuminaireTypeMapping
        {
            TypeKey = "Test : Ceiling",
            Mounting = MountingType.Ceiling
        };

        public static LuminaireTypeMapping WallMount() => new LuminaireTypeMapping
        {
            TypeKey = "Test : Wall",
            Mounting = MountingType.WallMounted
        };
    }
}
