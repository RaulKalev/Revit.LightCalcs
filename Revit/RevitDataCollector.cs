using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using LightCalcs.Domain;

namespace LightCalcs.Revit
{
    /// <summary>
    /// Collects luminaires, linked model info, rooms, and geometry from the Revit model.
    /// All methods must be called on the Revit API thread (inside ExternalEvent or command context).
    /// </summary>
    public class RevitDataCollector
    {
        private readonly Document _doc;

        public RevitDataCollector(Document doc)
        {
            _doc = doc;
        }

        // -----------------------------------------------------------------
        // Luminaires
        // -----------------------------------------------------------------

        /// <summary>
        /// Read the given luminaires (<see cref="LuminaireInstance.Key"/>) of the open model and its links as they are now:
        /// position, type, level, group and the aim correction stored by the viewer. Ids that are deleted or not point-placed
        /// family instances are left out, and so are those of a link that is not loaded, which are in
        /// <paramref name="notLoaded"/>. When <paramref name="groupParameterName"/> is non-empty, the value of that instance
        /// parameter is stored in <see cref="LuminaireInstance.Group"/>.
        /// </summary>
        public List<LuminaireInstance> CollectLuminairesById(IEnumerable<string> keys, string groupParameterName, out List<string> notLoaded)
        {
            var luminaires = new List<LuminaireInstance>();
            notLoaded = new List<string>();
            Dictionary<string, ModelSource> sources = ModelSource.All(_doc).ToDictionary(s => s.LinkUniqueId);
            var levelsOf = new Dictionary<string, List<Level>>();

            foreach (string key in keys.Distinct())
            {
                if (!LuminaireKeys.TryParse(key, out string link, out int id) || !sources.TryGetValue(link, out ModelSource source)) continue;
                if (!source.IsLoaded) { notLoaded.Add(key); continue; }
                FamilyInstance fi = source.Doc.GetElement(RevitCompat.ToElementId(id)) as FamilyInstance;
                if (fi == null) continue;
                if (!levelsOf.TryGetValue(link, out List<Level> levels))
                    using (var levelCollector = new FilteredElementCollector(source.Doc))
                        levelsOf[link] = levels = levelCollector.OfClass(typeof(Level)).Cast<Level>()
                            .OrderBy(l => l.ProjectElevation).ToList();
                LuminaireInstance luminaire = ReadLuminaire(source, fi, levels, groupParameterName);
                if (luminaire != null) luminaires.Add(luminaire);
            }

            Debug.WriteLine($"[LightCalcs] Read {luminaires.Count} luminaires by id");
            return luminaires;
        }

        /// <summary>
        /// Where the luminaires of a category are, by <see cref="LuminaireInstance.Key"/>, in the open model and its loaded links. Left out: demolished ones, those of a secondary design
        /// option, and parts of a luminaire (nested in a family of the same category).
        /// </summary>
        public Dictionary<string, Vec3> LuminairePositions(string categoryName)
        {
            BuiltInCategory category = ParseCategory(categoryName);
            var positions = new Dictionary<string, Vec3>();
            foreach (ModelSource source in ModelSource.All(_doc).Where(s => s.IsLoaded))
                foreach (FamilyInstance f in LuminairesIn(source.Doc, category))
                    positions[LuminaireKeys.Of(source.LinkUniqueId, RevitCompat.GetIdValue(f.Id))] =
                        UnitConversion.XyzToVec3(source.ToHost.OfPoint(((LocationPoint)f.Location).Point));
            return positions;
        }

        /// <summary>The model's links, loaded or not. Links with the same name are numbered: "Lighting", "Lighting (2)".</summary>
        public List<LuminaireLink> Links()
        {
            List<LuminaireLink> links = ModelSource.All(_doc).Where(s => s.IsLink).Select(s => new LuminaireLink { Id = s.LinkUniqueId, Name = s.Name, IsLoaded = s.IsLoaded }).ToList();
            foreach (var same in links.GroupBy(l => l.Name).ToList())
                foreach (var (link, i) in same.Select((l, i) => (l, i)).Skip(1)) link.Name += $" ({i + 1})";
            return links;
        }

        // Never safety equipment, and there are thousands of them
        private static readonly HashSet<int> NotEquipment = new HashSet<int>(new[]
        {
            BuiltInCategory.OST_Doors, BuiltInCategory.OST_Windows, BuiltInCategory.OST_CurtainWallPanels, BuiltInCategory.OST_CurtainWallMullions,
            BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_Columns, BuiltInCategory.OST_StructuralFraming, BuiltInCategory.OST_StructuralFoundation,
            BuiltInCategory.OST_LightingFixtures, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctAccessory, BuiltInCategory.OST_DuctTerminal, BuiltInCategory.OST_PipeFitting,
            BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_CableTrayFitting, BuiltInCategory.OST_ConduitFitting, BuiltInCategory.OST_Planting
        }.Select(c => (int)c));

        /// <summary>The family instances that stand in the model by themselves and may be equipment; drawn-only ones (detail items) are left out.</summary>
        private static IEnumerable<FamilyInstance> EquipmentIn(Document doc)
        {
            using (var collector = new FilteredElementCollector(doc))
                return collector.OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>()
                    .Where(f => f.Location is LocationPoint && !f.ViewSpecific && f.Category?.CategoryType == CategoryType.Model && !NotEquipment.Contains(RevitCompat.GetIdValue(f.Category.Id))
                        && f.SuperComponent == null && f.DesignOption?.IsPrimary != false && f.DemolishedPhaseId == ElementId.InvalidElementId)
                    .ToList();
        }

        private static string TypeKeyOf(FamilyInstance fi) => $"{fi.Symbol?.Family?.Name ?? "Unknown"} : {fi.Symbol?.Name ?? "Unknown"}";

        /// <summary>The family types placed in the open model and its loaded links that could be safety equipment, by name.</summary>
        public List<PlacedType> PlacedTypes(out List<string> unloadedLinks)
        {
            var types = new Dictionary<string, PlacedType>();
            List<ModelSource> sources = ModelSource.All(_doc);
            unloadedLinks = sources.Where(s => !s.IsLoaded).Select(s => s.Name).Distinct().ToList();
            foreach (ModelSource source in sources.Where(s => s.IsLoaded))
                foreach (FamilyInstance fi in EquipmentIn(source.Doc))
                {
                    string key = TypeKeyOf(fi);
                    if (!types.TryGetValue(key, out PlacedType type)) types[key] = type = new PlacedType { TypeKey = key, Category = fi.Category.Name };
                    type.Count++;
                    if (!type.Models.Contains(source.Name)) type.Models.Add(source.Name);
                }
            return types.Values.OrderBy(t => t.TypeKey, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>The placed pieces of these types, of the open model and its loaded links. <paramref name="notLoaded"/>: the links that could not be read.</summary>
        public List<SafetyDevice> SafetyDevices(IEnumerable<string> typeKeys, out List<string> notLoaded)
        {
            var wanted = new HashSet<string>(typeKeys);
            var devices = new List<SafetyDevice>();
            List<ModelSource> sources = ModelSource.All(_doc);
            notLoaded = sources.Where(s => !s.IsLoaded).Select(s => s.LinkUniqueId).ToList();
            if (wanted.Count == 0) return devices;
            var options = new Options { DetailLevel = ViewDetailLevel.Fine };
            foreach (ModelSource source in sources.Where(s => s.IsLoaded))
                foreach (FamilyInstance fi in EquipmentIn(source.Doc).Where(f => wanted.Contains(TypeKeyOf(f))))
                {
                    var corners = new List<Vec3>();
                    foreach (Element e in WithParts(fi))
                        EachVertex(source.Doc, e.get_Geometry(options), source.ToHost, v => corners.Add(UnitConversion.XyzToVec3(v)));
                    Vec3 at = UnitConversion.XyzToVec3(source.ToHost.OfPoint(((LocationPoint)fi.Location).Point));
                    double Middle(Func<Vec3, double> of) => (corners.Min(of) + corners.Max(of)) / 2;
                    // A family placed on a wall's face looks away from it with its own upward axis
                    XYZ up = fi.GetTransform().BasisZ, front = Math.Abs(up.Z) < 0.5 ? up : fi.FacingOrientation;
                    Vec3 facing = UnitConversion.DirectionToVec3(source.ToHost.OfVector(front));
                    devices.Add(new SafetyDevice
                    {
                        Key = LuminaireKeys.Of(source.LinkUniqueId, RevitCompat.GetIdValue(fi.Id)), TypeKey = TypeKeyOf(fi),
                        Centre = corners.Count == 0 ? at : new Vec3(Middle(v => v.X), Middle(v => v.Y), Middle(v => v.Z)),
                        Outline = JobInputBuilder.ConvexHull(corners.Select(v => new Vec2(v.X, v.Y)).ToList()),
                        Front = new Vec2(facing.X, facing.Y)
                    });
                }
            return devices;
        }

        private static List<FamilyInstance> LuminairesIn(Document doc, BuiltInCategory category)
        {
            using (var collector = new FilteredElementCollector(doc))
                return collector.OfClass(typeof(FamilyInstance)).OfCategory(category).Cast<FamilyInstance>()
                    .Where(f => f.Location is LocationPoint && f.DesignOption?.IsPrimary != false && f.DemolishedPhaseId == ElementId.InvalidElementId
                        && !(f.SuperComponent?.Category is Category c && RevitCompat.GetIdValue(c.Id) == (int)category))
                    .ToList();
        }

        /// <summary>The luminaire types loaded in the model, placed or not, by name.</summary>
        public List<LoadedLuminaireType> LoadedTypes(string categoryName)
        {
            using (var collector = new FilteredElementCollector(_doc))
                return collector.OfClass(typeof(FamilySymbol)).OfCategory(ParseCategory(categoryName)).Cast<FamilySymbol>()
                    .Select(s => new LoadedLuminaireType
                    {
                        TypeId = RevitCompat.GetIdValue(s.Id), FamilyName = s.Family.Name, TypeName = s.Name, PlacementType = s.Family.FamilyPlacementType.ToString()
                    })
                    .OrderBy(t => t.TypeKey, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>How far luminaires of a type reach below their insertion points, for the first few in the model; empty when none is placed.</summary>
        public List<double> BodiesBelowM(int typeId)
        {
            List<string> ids;
            using (var collector = new FilteredElementCollector(_doc))
                ids = collector.OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>()
                    .Where(f => f.Symbol != null && RevitCompat.GetIdValue(f.Symbol.Id) == typeId).Take(10).Select(f => LuminaireKeys.Of("", RevitCompat.GetIdValue(f.Id))).ToList();
            return CollectLuminairesById(ids, "", out _).Where(l => l.BodyBelowM != null).Select(l => l.BodyBelowM.Value).ToList();
        }

        /// <summary>The open model's level nearest to an elevation (that of a room, which may be in a link), to place luminaires on.</summary>
        public Automation.TrialPlacing PlacingOn(double elevationM)
        {
            using (var collector = new FilteredElementCollector(_doc))
            {
                Level level = collector.OfClass(typeof(Level)).Cast<Level>()
                    .OrderBy(l => Math.Abs(UnitConversion.FtToM(l.ProjectElevation) - elevationM)).FirstOrDefault();
                return new Automation.TrialPlacing { LevelName = level?.Name ?? "", LevelElevationM = level == null ? 0 : UnitConversion.FtToM(level.ProjectElevation) };
            }
        }

        private LuminaireInstance ReadLuminaire(ModelSource source, FamilyInstance fi, List<Level> levels, string groupParameterName)
        {
            LocationPoint locPt = fi.Location as LocationPoint;
            if (locPt == null) return null;

            XYZ position = locPt.Point;
            Vec3 posM = UnitConversion.XyzToVec3(source.ToHost.OfPoint(position));
            Vec3 facing = UnitConversion.DirectionToVec3(source.ToHost.OfVector(fi.FacingOrientation));

            // Determine level name and elevation. ProjectElevation is in the same
            // internal coordinates as the location point; Level.Elevation is relative
            // to the level type's Elevation Base (project base / survey point).
            // Face-hosted families (e.g. on a ceiling or a linked host) often have no
            // LevelId: use the reference-level parameter, else the level just below.
            Level level = ResolveLevel(fi, position.Z, levels);
            string levelName = level?.Name ?? "";
            double levelElevM = level != null ? UnitConversion.FtToM(source.ToHost.OfPoint(new XYZ(0, 0, level.ProjectElevation)).Z) : 0;

            string familyName = fi.Symbol?.Family?.Name ?? "Unknown";
            string typeName = fi.Symbol?.Name ?? "Unknown";

            // Read the group (A/B) from the configured parameter, if any
            string groupValue = "";
            if (!string.IsNullOrEmpty(groupParameterName))
            {
                Parameter groupParam = fi.LookupParameter(groupParameterName);
                if (groupParam != null)
                    groupValue = groupParam.AsString() ?? groupParam.AsValueString() ?? "";
            }

            Body body = BodyInPlan(source, fi);
            var luminaire = new LuminaireInstance
            {
                ElementId = RevitCompat.GetIdValue(fi.Id),
                LinkId = source.IsLink ? source.LinkUniqueId : null,
                TypeKey = $"{familyName} : {typeName}",
                Position = posM,
                BodyBelowM = BodyBelowM(fi, position.Z),
                BodyAcrossM = body.Across,
                BodyAlongM = body.Along,
                LuminousFaces = LuminousFacesOf(source, fi, body),
                FacingDirection = facing,
                LevelName = levelName,
                LevelElevationM = levelElevM,
                ElevationFromLevelM = posM.Z - levelElevM,
                Group = groupValue,
                ModelAimDeg = LuminaireAim.HorizontalAngleDeg(facing)
            };

            // Facing straight down (or up), only the hand direction tells how the luminaire is turned in plan
            if (luminaire.ModelAimDeg == null)
                luminaire.ModelHandDeg = LuminaireAim.HorizontalAngleDeg(UnitConversion.DirectionToVec3(source.ToHost.OfVector(fi.HandOrientation)));

            // Turn by any aim correction the user made in the viewer
            if (LuminaireRotationStorage.TryReadOffset(fi, luminaire.ModelAimDeg, out double offsetDeg))
            {
                luminaire.AimOffsetDeg = offsetDeg;
                LuminaireAim.ApplyOffset(luminaire);
            }
            return luminaire;
        }

        /// <summary>The visible body of a luminaire: its size, and its luminous surfaces from the insertion point along the family's own directions.</summary>
        private sealed class Body
        {
            public double? Across, Along;
            public List<LuminousFace> Faces = new List<LuminousFace>();
        }

        private readonly Dictionary<string, Body> _bodies = new Dictionary<string, Body>();

        /// <summary>The family's right-hand side in plan; null when it is not level.</summary>
        private static XYZ RightOf(FamilyInstance fi) =>
            Math.Abs(fi.HandOrientation.Z) > 0.5 ? null : new XYZ(fi.HandOrientation.X, fi.HandOrientation.Y, 0).Normalize();

        /// <summary>The family's luminous surfaces as this instance has them, in the open model's directions; null when there are none.</summary>
        private static List<LuminousFace> LuminousFacesOf(ModelSource source, FamilyInstance fi, Body body)
        {
            XYZ right = RightOf(fi);
            if (body.Faces.Count == 0 || right == null) return null;
            Vec3 x = UnitConversion.DirectionToVec3(source.ToHost.OfVector(right)), y = UnitConversion.DirectionToVec3(source.ToHost.OfVector(new XYZ(-right.Y, right.X, 0)));
            Vec2 Turn(Vec2 p) => new Vec2(x.X, x.Y) * p.X + new Vec2(y.X, y.Y) * p.Y;
            return body.Faces.Select(f => new LuminousFace { Offset = Turn(f.Offset), Along = Turn(f.Along), WidthM = f.WidthM }).ToList();
        }

        /// <summary>
        /// Size of the visible body and its nested parts along the family's right-hand side and along its front, metres, and its
        /// lowest faces, which are what gives light. Measured once per type; none when the right-hand side is not level or nothing is drawn.
        /// </summary>
        private Body BodyInPlan(ModelSource source, FamilyInstance fi)
        {
            XYZ right = RightOf(fi);
            if (right == null) return new Body();
            // A flipped instance has its body the other way round
            string key = $"{source.LinkUniqueId}|{fi.Symbol?.UniqueId}|{fi.Mirrored}|{fi.HandFlipped}|{fi.FacingFlipped}";
            if (_bodies.TryGetValue(key, out Body known)) return known;
            XYZ front = new XYZ(-right.Y, right.X, 0), at = ((LocationPoint)fi.Location).Point;

            double x0 = double.PositiveInfinity, x1 = double.NegativeInfinity, y0 = double.PositiveInfinity, y1 = double.NegativeInfinity, lowest = double.PositiveInfinity;
            var down = new List<DownwardFace>();
            var options = new Options { DetailLevel = ViewDetailLevel.Fine };
            Vec2 InPlan(XYZ v) => new Vec2(UnitConversion.FtToM((v - at).DotProduct(right)), UnitConversion.FtToM((v - at).DotProduct(front)));
            foreach (Element e in WithParts(fi))
                EachVertex(fi.Document, e.get_Geometry(options), Transform.Identity, v =>
                {
                    double x = v.DotProduct(right), y = v.DotProduct(front);
                    lowest = Math.Min(lowest, v.Z);
                    x0 = Math.Min(x0, x); x1 = Math.Max(x1, x);
                    y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                }, (face, turn) =>
                {
                    if (!(face is PlanarFace flat) || turn.OfVector(flat.FaceNormal).Normalize().Z > -0.999) return;
                    // The outline is the loop around all others; the rest are holes
                    List<List<Vec2>> loops = flat.GetEdgesAsCurveLoops()
                        .Select(l => l.SelectMany(c => c.Tessellate()).Select(p => InPlan(turn.OfPoint(p))).ToList()).Where(l => l.Count > 2)
                        .OrderByDescending(l => (l.Max(p => p.X) - l.Min(p => p.X)) * (l.Max(p => p.Y) - l.Min(p => p.Y))).ToList();
                    if (loops.Count > 0)
                        down.Add(new DownwardFace { HeightM = UnitConversion.FtToM(turn.OfPoint(flat.Origin).Z), Outline = loops[0], Holes = loops.Skip(1).ToList() });
                });
            var body = new Body();
            if (x1 > x0 && y1 > y0)
            {
                body.Across = UnitConversion.FtToM(x1 - x0);
                body.Along = UnitConversion.FtToM(y1 - y0);
                body.Faces = LuminousFaces.Find(down, UnitConversion.FtToM(lowest));
            }
            return _bodies[key] = body;
        }

        /// <summary>The luminaire and the families nested in it.</summary>
        private static List<Element> WithParts(FamilyInstance fi)
        {
            var parts = new List<Element> { fi };
            for (int i = 0; i < parts.Count; i++)
                if (parts[i] is FamilyInstance part)
                    parts.AddRange(part.GetSubComponentIds().Select(id => fi.Document.GetElement(id)).Where(e => e != null));
            return parts;
        }

        /// <summary>
        /// How far the visible body of a luminaire and its nested parts reaches below its insertion point, metres (0 when it does
        /// not). The light source symbol of the family is left out: its size says nothing about the luminaire.
        /// </summary>
        private static double BodyBelowM(FamilyInstance fi, double insertionFt)
        {
            List<Element> parts = WithParts(fi);

            // The box holds all the family draws, so when even that is short there is nothing to look for in the geometry
            var boxes = parts.Select(e => e.get_BoundingBox(null)).Where(b => b != null).ToList();
            if (boxes.Count == 0) return 0;
            double box = UnitConversion.FtToM(insertionFt - boxes.Min(b => b.Min.Z));
            if (box <= JobInputBuilder.PendantFromM) return Math.Max(0, box);

            double lowest = double.PositiveInfinity;
            var options = new Options { DetailLevel = ViewDetailLevel.Fine };
            foreach (Element e in parts) EachVertex(fi.Document, e.get_Geometry(options), Transform.Identity, v => lowest = Math.Min(lowest, v.Z));
            return double.IsInfinity(lowest) ? 0 : Math.Max(0, UnitConversion.FtToM(insertionFt - lowest));
        }

        /// <summary>The corners, and the faces when asked, of the visible geometry; the light source symbol is left out.</summary>
        private static void EachVertex(Document doc, GeometryElement geometry, Transform at, Action<XYZ> visit, Action<Face, Transform> visitFace = null)
        {
            if (geometry == null) return;
            void Add(Mesh mesh)
            {
                if (mesh == null) return;
                foreach (XYZ v in mesh.Vertices) visit(at.OfPoint(v));
            }
            foreach (GeometryObject o in geometry)
            {
                if (o is GeometryInstance nested)
                {
                    EachVertex(doc, nested.GetSymbolGeometry(), at.Multiply(nested.Transform), visit, visitFace);
                    continue;
                }
                if (IsLightSource(doc, o)) continue;
                if (o is Solid solid)
                    foreach (Face face in solid.Faces)
                    {
                        Add(face.Triangulate());
                        visitFace?.Invoke(face, at);
                    }
                else Add(o as Mesh);
            }
        }

        private static bool IsLightSource(Document doc, GeometryObject o) =>
            o.GraphicsStyleId is ElementId id && id != ElementId.InvalidElementId && doc.GetElement(id) is GraphicsStyle style &&
            style.GraphicsStyleCategory is Category c && RevitCompat.GetIdValue(c.Id) == (int)BuiltInCategory.OST_LightingFixtureSource;

        /// <summary>
        /// The level a family instance belongs to: its LevelId, else its schedule /
        /// reference level parameter, else the highest level at or below its elevation.
        /// </summary>
        private static Level ResolveLevel(FamilyInstance fi, double zFt, List<Level> levelsByElevation)
        {
            if (fi.LevelId != null && fi.LevelId != ElementId.InvalidElementId &&
                fi.Document.GetElement(fi.LevelId) is Level direct)
                return direct;

            foreach (BuiltInParameter bip in new[]
                     { BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM, BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM })
            {
                Parameter p = fi.get_Parameter(bip);
                ElementId id = p?.AsElementId();
                if (id != null && id != ElementId.InvalidElementId && fi.Document.GetElement(id) is Level fromParam)
                    return fromParam;
            }

            const double toleranceFt = 0.01;
            Level below = null;
            foreach (Level l in levelsByElevation)
            {
                if (l.ProjectElevation <= zFt + toleranceFt) below = l;
                else break;
            }
            return below ?? levelsByElevation.FirstOrDefault();
        }

        // -----------------------------------------------------------------
        // Boundary lines
        // -----------------------------------------------------------------

        /// <summary>
        /// Read the given detail / model lines as wall segments in meters, one group per line style.
        /// Ids that are deleted or not curve elements are left out of <paramref name="foundIds"/>.
        /// <paramref name="lineZ"/> is the elevation of the lines (0 when none were read).
        /// </summary>
        public List<WallLineGroup> ReadBoundaryLines(IEnumerable<int> elementIds, out List<int> foundIds, out double lineZ)
        {
            var groups = new Dictionary<string, WallLineGroup>();
            foundIds = new List<int>();
            lineZ = 0;

            foreach (int id in elementIds.Distinct())
            {
                CurveElement curveElem = _doc.GetElement(RevitCompat.ToElementId(id)) as CurveElement;
                Curve curve = curveElem?.GeometryCurve;
                if (curve == null) continue;
                foundIds.Add(id);

                string styleName = "Unknown";
                try
                {
                    if (curveElem.LineStyle is GraphicsStyle gs) styleName = gs.Name;
                }
                catch { }

                if (!groups.TryGetValue(styleName, out WallLineGroup grp))
                    groups[styleName] = grp = new WallLineGroup { LineStyleName = styleName, UserEdited = false };

                IList<XYZ> pts = curve.Tessellate();
                for (int i = 0; i < pts.Count - 1; i++)
                {
                    XYZ p0 = pts[i];
                    XYZ p1 = pts[i + 1];
                    lineZ = UnitConversion.FtToM(p0.Z);

                    var seg = new WallSegment2D
                    {
                        Start = new Vec2(UnitConversion.FtToM(p0.X), UnitConversion.FtToM(p0.Y)),
                        End = new Vec2(UnitConversion.FtToM(p1.X), UnitConversion.FtToM(p1.Y)),
                        BaseElevationM = lineZ,
                        HeightM = 3.0,
                        ThicknessM = 0.1
                    };
                    grp.Segments.Add(seg);
                    grp.SegmentCount++;
                    grp.TotalLengthM += seg.Length;
                }
            }

            return groups.Values.ToList();
        }

        // -----------------------------------------------------------------
        // Linked Models
        // -----------------------------------------------------------------

        /// <summary>
        /// Get all RevitLinkInstances in the host model.
        /// Returns (ElementId, display name, file path).
        /// </summary>
        public List<LinkSelection> GetAvailableLinks()
        {
            var links = new List<LinkSelection>();

            using (var collector = new FilteredElementCollector(_doc))
            {
                var linkInstances = collector
                    .OfClass(typeof(RevitLinkInstance))
                    .ToElements();

                foreach (Element elem in linkInstances)
                {
                    RevitLinkInstance linkInst = elem as RevitLinkInstance;
                    if (linkInst == null) continue;

                    RevitLinkType linkType = _doc.GetElement(linkInst.GetTypeId()) as RevitLinkType;
                    string name = linkType?.Name ?? linkInst.Name;

                    // Try to get file path from ExternalFileReference
                    string filePath = "";
                    if (linkType != null)
                    {
                        try
                        {
                            ExternalFileReference extRef = linkType.GetExternalFileReference();
                            if (extRef != null)
                            {
                                ModelPath modelPath = extRef.GetAbsolutePath();
                                if (modelPath != null)
                                    filePath = ModelPathUtils.ConvertModelPathToUserVisiblePath(modelPath);
                            }
                        }
                        catch { /* May not be available */ }
                    }

                    // An IFC link is a converted "<file>.ifc.RVT" copy; the original .ifc sits next to it
                    string linkDocPath = "";
                    try { linkDocPath = linkInst.GetLinkDocument()?.PathName ?? ""; } catch { }
                    string ifcPath;
                    bool isIfc = LinkSelection.DetectIfc(filePath, out ifcPath) ||
                                 LinkSelection.DetectIfc(linkDocPath, out ifcPath) ||
                                 LinkSelection.DetectIfc(name, out _);

                    links.Add(new LinkSelection
                    {
                        LinkInstanceId = RevitCompat.GetIdValue(linkInst.Id),
                        LinkName = name,
                        FilePath = filePath,
                        IsIfc = isIfc,
                        IfcFilePath = ifcPath ?? ""
                    });
                }
            }

            Debug.WriteLine($"[LightCalcs] Found {links.Count} linked models");
            return links;
        }

        // -----------------------------------------------------------------
        // Geometry from Linked Model
        // -----------------------------------------------------------------

        /// <summary>
        /// Extract simplified surfaces (walls, floors, ceilings) from a linked model
        /// as coarse polygons in meters.
        /// </summary>
        public List<Domain.Polygon> ExtractSurfacesFromLink(int linkInstanceId)
        {
            var surfaces = new List<Domain.Polygon>();

            Element linkElem = _doc.GetElement(RevitCompat.ToElementId(linkInstanceId));
            RevitLinkInstance linkInstance = linkElem as RevitLinkInstance;
            if (linkInstance == null)
            {
                Debug.WriteLine("[LightCalcs] Link instance not found");
                return surfaces;
            }

            Document linkDoc = linkInstance.GetLinkDocument();
            if (linkDoc == null)
            {
                Debug.WriteLine("[LightCalcs] Link document not loaded");
                return surfaces;
            }

            Transform linkTransform = linkInstance.GetTotalTransform();

            // Collect walls, floors, ceilings
            var categories = new[]
            {
                BuiltInCategory.OST_Walls,
                BuiltInCategory.OST_Floors,
                BuiltInCategory.OST_Ceilings
            };

            foreach (BuiltInCategory cat in categories)
            {
                using (var collector = new FilteredElementCollector(linkDoc))
                {
                    var elements = collector
                        .OfCategory(cat)
                        .WhereElementIsNotElementType()
                        .ToElements();

                    foreach (Element elem in elements)
                    {
                        ExtractElementFaces(elem, linkTransform, surfaces);
                    }
                }
            }

            Debug.WriteLine($"[LightCalcs] Extracted {surfaces.Count} surfaces from link");
            return surfaces;
        }

        private void ExtractElementFaces(Element elem, Transform transform, List<Domain.Polygon> output)
        {
            try
            {
                Options geomOptions = new Options
                {
                    ComputeReferences = false,
                    DetailLevel = ViewDetailLevel.Coarse
                };

                GeometryElement geomElem = elem.get_Geometry(geomOptions);
                if (geomElem == null) return;

                ExtractFacesFromGeometry(geomElem, transform, output);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LightCalcs] Geometry extraction failed for {elem.Id}: {ex.Message}");
            }
        }

        private void ExtractFacesFromGeometry(GeometryElement geomElem, Transform transform, List<Domain.Polygon> output)
        {
            foreach (GeometryObject geomObj in geomElem)
            {
                if (geomObj is Solid solid && solid.Faces.Size > 0)
                {
                    foreach (Face face in solid.Faces)
                    {
                        if (face is PlanarFace planar)
                        {
                            ExtractPlanarFace(planar, transform, output);
                        }
                    }
                }
                else if (geomObj is GeometryInstance geomInst)
                {
                    GeometryElement instGeom = geomInst.GetInstanceGeometry(transform);
                    if (instGeom != null)
                    {
                        // Pass Identity because GetInstanceGeometry already applied the transform
                        ExtractFacesFromGeometry(instGeom, Transform.Identity, output);
                    }
                }
            }
        }

        private void ExtractPlanarFace(PlanarFace face, Transform transform, List<Domain.Polygon> output)
        {
            // Use the outer edge loop
            IList<CurveLoop> loops = face.GetEdgesAsCurveLoops();
            if (loops.Count == 0) return;

            CurveLoop outerLoop = loops[0];
            var polygon = new Domain.Polygon();

            foreach (Curve curve in outerLoop)
            {
                XYZ point = transform.OfPoint(curve.GetEndPoint(0));
                polygon.Vertices.Add(UnitConversion.XyzToVec3(point));
            }

            if (polygon.Vertices.Count >= 3)
            {
                output.Add(polygon);
            }
        }

        /// <summary>
        /// Parse a BuiltInCategory name string to the enum value.
        /// </summary>
        public static BuiltInCategory ParseCategory(string categoryName)
        {
            if (Enum.TryParse(categoryName, out BuiltInCategory cat))
                return cat;

            return BuiltInCategory.OST_LightingFixtures;
        }

        /// <summary>
        /// Extract wall centerline segments from a linked model as 2D segments in meters.
        /// Used for virtual room detection when the host model has no Room elements.
        /// </summary>
        public List<Domain.WallSegment2D> GetWallSegmentsFromLink(int linkInstanceId)
        {
            var segments = new List<Domain.WallSegment2D>();

            Element linkElem = _doc.GetElement(RevitCompat.ToElementId(linkInstanceId));
            RevitLinkInstance linkInstance = linkElem as RevitLinkInstance;
            if (linkInstance == null)
            {
                Debug.WriteLine("[LightCalcs] Link instance not found for wall extraction.");
                return segments;
            }

            Document linkDoc = linkInstance.GetLinkDocument();
            if (linkDoc == null)
            {
                Debug.WriteLine("[LightCalcs] Link document not loaded.");
                return segments;
            }

            Debug.WriteLine($"[LightCalcs] Extracting walls from linked doc: '{linkDoc.Title}'");
            Transform linkTransform = linkInstance.GetTotalTransform();

            using (var collector = new FilteredElementCollector(linkDoc))
            {
                var walls = collector
                    .OfCategory(BuiltInCategory.OST_Walls)
                    .WhereElementIsNotElementType()
                    .ToElements();

                Debug.WriteLine($"[LightCalcs] Found {walls.Count} wall elements in link.");

                int skippedLocation = 0;
                int skippedCurve = 0;
                int valid = 0;

                foreach (Element elem in walls)
                {
                    Wall wall = elem as Wall;
                    if (wall == null) continue;

                    // Some walls (like curtain walls or stacked walls) might not have a simple LocationCurve
                    LocationCurve locCurve = wall.Location as LocationCurve;
                    if (locCurve == null) 
                    {
                        skippedLocation++;
                        continue;
                    }

                    Curve curve = locCurve.Curve;
                    if (curve == null) 
                    {
                        skippedCurve++;
                        continue;
                    }

                    // Get start/end in host coords
                    XYZ startPt = linkTransform.OfPoint(curve.GetEndPoint(0));
                    XYZ endPt = linkTransform.OfPoint(curve.GetEndPoint(1));

                    // Convert to meters and project to 2D
                    double startX = UnitConversion.FtToM(startPt.X);
                    double startY = UnitConversion.FtToM(startPt.Y);
                    double endX = UnitConversion.FtToM(endPt.X);
                    double endY = UnitConversion.FtToM(endPt.Y);

                    // Get wall properties
                    double baseElev = UnitConversion.FtToM(startPt.Z);
                    
                    // Try get height parameter, fallback to 3m
                    double height = 3.0;
                    Parameter heightParam = wall.get_Parameter(BuiltInParameter.WALL_USER_HEIGHT_PARAM);
                    if (heightParam != null && heightParam.HasValue)
                    {
                        height = UnitConversion.FtToM(heightParam.AsDouble());
                    }
                    else
                    {
                        // Fallback logic for unconnected height
                        BoundingBoxXYZ bb = wall.get_BoundingBox(null);
                        if (bb != null)
                            height = UnitConversion.FtToM(bb.Max.Z - bb.Min.Z);
                    }

                    double thickness = UnitConversion.FtToM(wall.Width);

                    segments.Add(new Domain.WallSegment2D
                    {
                        Start = new Domain.Vec2(startX, startY),
                        End = new Domain.Vec2(endX, endY),
                        BaseElevationM = baseElev,
                        HeightM = height,
                        ThicknessM = thickness
                    });
                    valid++;
                }
                
                Debug.WriteLine($"[LightCalcs] Extracted {valid} segments. Skipped: {skippedLocation} (no loc), {skippedCurve} (no curve).");
            }

            return segments;
        }

        // -----------------------------------------------------------------
        // Walls of a linked IFC (shapes only: Revit rebuilds IFC walls as DirectShapes)
        // -----------------------------------------------------------------

        static readonly string[] IfcEntityParams = { "IfcExportAs", "Export to IFC As", "IfcEntity", "IFC Entity", "IfcType" };
        static readonly string[] ObjectTypeParams = { "IfcObjectType", "ObjectType", "Object Type" };

        /// <summary>
        /// Read the walls of a linked IFC: each wall's top face outlines and vertices in host coordinates
        /// (metres), its IfcGUID, type name and materials. Walls are the Walls category, plus
        /// Generic Models exported as IfcWall* or whose IFC object type names a wall (IfcBuildingElementProxy).
        /// </summary>
        public List<IfcLinkWall> ReadIfcLinkWalls(int linkInstanceId)
        {
            var result = new List<IfcLinkWall>();
            RevitLinkInstance linkInstance = _doc.GetElement(RevitCompat.ToElementId(linkInstanceId)) as RevitLinkInstance;
            Document linkDoc = linkInstance?.GetLinkDocument();
            if (linkDoc == null) return result;
            Transform xform = linkInstance.GetTotalTransform();

            var elements = new List<Element>();
            using (var walls = new FilteredElementCollector(linkDoc))
                elements.AddRange(walls.OfCategory(BuiltInCategory.OST_Walls).WhereElementIsNotElementType().ToElements());
            using (var generic = new FilteredElementCollector(linkDoc))
                elements.AddRange(generic.OfCategory(BuiltInCategory.OST_GenericModel).WhereElementIsNotElementType()
                    .ToElements().Where(IsIfcWallProxy));
            // Doors and windows: the glass of a curtain wall comes as window / door panels, and a door fills its
            // wall's gap (without it the rooms either side are one)
            var kinds = new Dictionary<ElementId, IfcElementKind>();
            foreach (var (cat, kind) in new[]
            {
                (BuiltInCategory.OST_Doors, IfcElementKind.Door), (BuiltInCategory.OST_Windows, IfcElementKind.Window),
                (BuiltInCategory.OST_Columns, IfcElementKind.Column), (BuiltInCategory.OST_StructuralColumns, IfcElementKind.Column)
            })
                using (var openings = new FilteredElementCollector(linkDoc))
                    foreach (Element e in openings.OfCategory(cat).WhereElementIsNotElementType().ToElements())
                    {
                        elements.Add(e);
                        kinds[e.Id] = kind;
                    }
            // Curtain wall glass exported as IfcPlate comes in as Structural Framing (with the mullions, which
            // are left out)
            using (var framing = new FilteredElementCollector(linkDoc))
                foreach (Element e in framing.OfCategory(BuiltInCategory.OST_StructuralFraming).WhereElementIsNotElementType().ToElements())
                    if (IsIfcPlate(linkDoc, e))
                    {
                        elements.Add(e);
                        kinds[e.Id] = IfcElementKind.Window;
                    }

            var options = new Options { ComputeReferences = false, DetailLevel = ViewDetailLevel.Fine };
            foreach (Element elem in elements)
            {
                try
                {
                    IfcElementKind kind = kinds.TryGetValue(elem.Id, out IfcElementKind k) ? k : IfcElementKind.Wall;
                    string mark = ParamString(elem, "IfcName");
                    var wall = new IfcLinkWall
                    {
                        Kind = kind,
                        ElementId = RevitCompat.GetIdValue(elem.Id),
                        IfcGuid = IfcGuid(elem),
                        GroupName = kind == IfcElementKind.Wall || kind == IfcElementKind.Column ? IfcGroupName(linkDoc, elem)
                            : IfcWallBuilder.OpeningGroupName(kind, mark.Length > 0 ? mark : elem.Name)
                    };
                    foreach (ElementId mid in elem.GetMaterialIds(false))
                        if (linkDoc.GetElement(mid) is Material m && !wall.Materials.Contains(m.Name)) wall.Materials.Add(m.Name);

                    var geom = new IfcGeometry();
                    GeometryElement ge = elem.get_Geometry(options);
                    if (ge != null) CollectIfcGeometry(ge, xform, geom);
                    if (geom.Points.Count < 3) continue;

                    wall.Points = geom.Points;
                    wall.BaseZ = geom.MinZ;
                    wall.TopZ = geom.MaxZ;
                    wall.Outlines = geom.Outlines();
                    result.Add(wall);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[LightCalcs] IFC wall {elem.Id} skipped: {ex.Message}");
                }
            }
            return result;
        }

        /// <summary>An IfcPlate (a curtain wall panel), by its IFC entity or its type name ("Distinct Panel …").</summary>
        private static bool IsIfcPlate(Document linkDoc, Element elem)
        {
            foreach (string name in IfcEntityParams)
            {
                string v = ParamString(elem, name);
                if (v.StartsWith("IfcPlate", StringComparison.OrdinalIgnoreCase)) return true;
                if (v.StartsWith("IfcMember", StringComparison.OrdinalIgnoreCase)) return false;
            }
            string type = linkDoc.GetElement(elem.GetTypeId())?.Name ?? "";
            return type.IndexOf("panel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   type.IndexOf("plate", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsIfcWallProxy(Element elem)
        {
            foreach (string name in IfcEntityParams)
            {
                string v = ParamString(elem, name);
                if (v.StartsWith("IfcWall", StringComparison.OrdinalIgnoreCase) ||
                    v.StartsWith("IfcCurtainWall", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            foreach (string name in ObjectTypeParams)
                if (WallTypeEstimator.NamesAWall(ParamString(elem, name))) return true;
            return false;
        }

        private static string IfcGuid(Element elem)
        {
            string guid = "";
            try { guid = elem.get_Parameter(BuiltInParameter.IFC_GUID)?.AsString() ?? ""; } catch { }
            return guid.Length > 0 ? guid : ParamString(elem, "IfcGUID");
        }

        /// <summary>The walls-table row name: the IFC type, else object type, else the IFC name without its id.</summary>
        private static string IfcGroupName(Document linkDoc, Element elem)
        {
            string typeName = linkDoc.GetElement(elem.GetTypeId())?.Name ?? "";
            if (typeName.Length > 0 && !typeName.StartsWith("Ifc", StringComparison.OrdinalIgnoreCase)) return typeName;
            foreach (string name in ObjectTypeParams)
            {
                string v = ParamString(elem, name);
                if (v.Length > 0) return v;
            }
            string ifcName = ParamString(elem, "IfcName");
            if (ifcName.Length == 0) ifcName = elem.Name ?? "";
            // Revit-exported IFC names end with the element id: "Basic Wall:Generic - 200mm:123456"
            int colon = ifcName.LastIndexOf(':');
            if (colon > 0 && ifcName.Substring(colon + 1).All(char.IsDigit)) ifcName = ifcName.Substring(0, colon);
            return ifcName.Length > 0 ? ifcName : (elem.Category?.Name ?? "Wall");
        }

        private static string ParamString(Element elem, string name)
        {
            Parameter p = elem?.LookupParameter(name);
            if (p == null || !p.HasValue) return "";
            return (p.StorageType == StorageType.String ? p.AsString() : p.AsValueString()) ?? "";
        }

        /// <summary>Plan geometry of one wall: vertices, and its top faces per solid / mesh.</summary>
        private class IfcGeometry
        {
            public readonly List<Vec2> Points = new List<Vec2>();
            public double MinZ = double.MaxValue, MaxZ = double.MinValue;
            // Per solid or mesh: upward faces (height, outline) and upward triangles (height, triangle)
            public readonly List<List<(double Z, List<Vec2> Loop)>> SolidTops = new List<List<(double, List<Vec2>)>>();
            public readonly List<List<(double Z, Vec2 A, Vec2 B, Vec2 C)>> MeshTops = new List<List<(double, Vec2, Vec2, Vec2)>>();

            public void Add(XYZ p)
            {
                Points.Add(new Vec2(UnitConversion.FtToM(p.X), UnitConversion.FtToM(p.Y)));
                double z = UnitConversion.FtToM(p.Z);
                MinZ = Math.Min(MinZ, z);
                MaxZ = Math.Max(MaxZ, z);
            }

            /// <summary>
            /// Every upward face of each solid, and of each mesh per height, as outlines: a stepped or partly sloped
            /// top has faces at several heights, and only all of them cover the wall's length. Overlaps (window
            /// sills under the top) are merged by <see cref="IfcWallBuilder"/>.
            /// </summary>
            public List<List<Vec2>> Outlines()
            {
                var result = new List<List<Vec2>>();
                foreach (var tops in SolidTops)
                    result.AddRange(tops.Select(t => t.Loop));
                foreach (var tris in MeshTops.Where(t => t.Count > 0))
                    foreach (var level in tris.GroupBy(t => Math.Round(t.Z, 2)))
                    {
                        List<Vec2> loop = WallFootprint.OutlineFromTriangles(level.Select(t => (t.A, t.B, t.C)));
                        if (loop.Count >= 3) result.Add(loop);
                    }
                return result;
            }
        }

        /// <summary>
        /// The level, upward faces of an element the user clicked, in the open model or a link: height in the model and outline in plan, metres.
        /// A Revit stair gives those of all its runs and landings, whichever of them was clicked. A linked drawing gives none.
        /// </summary>
        public List<(double Z, List<Vec2> Outline)> UpwardFaces(Reference picked)
        {
            var faces = new List<(double, List<Vec2>)>();
            Element element = _doc.GetElement(picked.ElementId);
            Transform xform = Transform.Identity;
            if (element is RevitLinkInstance link)
            {
                xform = link.GetTotalTransform();
                element = link.GetLinkDocument()?.GetElement(picked.LinkedElementId);
            }
            if (element == null) return faces;
            if (element is Autodesk.Revit.DB.Architecture.StairsRun run) element = run.GetStairs();
            else if (element is Autodesk.Revit.DB.Architecture.StairsLanding landing) element = landing.GetStairs();
            // In a plan the arrow of the way up and the railing are as easy to click as the stair they belong to
            else if (element is Autodesk.Revit.DB.Architecture.StairsPath path) element = StairOf(path.StairsId.HostElementId) ?? element;
            else if (element is Autodesk.Revit.DB.Architecture.Railing railing) element = StairOf(railing.HostId) ?? element;

            Element StairOf(ElementId id) => element.Document.GetElement(id) as Autodesk.Revit.DB.Architecture.Stairs;
            // A linked drawing holds a whole floor in one element, and what is drawn in one view has no height
            if (element is ImportInstance || element.ViewSpecific) return faces;
            return UpwardFaces(element, xform);
        }

        /// <summary>
        /// The upward faces of every element of these categories that stands at a place of the plan, element by element, in the open model
        /// and its loaded links. In many plans the user sees and clicks a linked drawing, while the element itself is hidden in the view.
        /// </summary>
        public List<List<(double Z, List<Vec2> Outline)>> UpwardFacesAt(Vec2 at, double fromM, double toM, params BuiltInCategory[] categories)
        {
            var found = new List<List<(double, List<Vec2>)>>();
            foreach (ModelSource source in ModelSource.All(_doc).Where(s => s.IsLoaded))
                using (var collector = new FilteredElementCollector(source.Doc))
                using (var wanted = new ElementMulticategoryFilter(categories))
                    foreach (Element e in collector.WherePasses(wanted).WhereElementIsNotElementType())
                    {
                        if (!(e.get_BoundingBox(null) is BoundingBoxXYZ box)) continue;
                        List<Vec3> corners = (from x in new[] { box.Min.X, box.Max.X } from y in new[] { box.Min.Y, box.Max.Y } from z in new[] { box.Min.Z, box.Max.Z }
                                              select UnitConversion.XyzToVec3(source.ToHost.OfPoint(box.Transform.OfPoint(new XYZ(x, y, z))))).ToList();
                        const double near = StairGeometry.ClickM;
                        if (corners.Min(c => c.X) > at.X + near || corners.Max(c => c.X) < at.X - near || corners.Min(c => c.Y) > at.Y + near || corners.Max(c => c.Y) < at.Y - near
                            || corners.Min(c => c.Z) > toM || corners.Max(c => c.Z) < fromM) continue;
                        List<(double, List<Vec2>)> faces = UpwardFaces(e, source.ToHost);
                        if (faces.Count > 0) found.Add(faces);
                    }
            return found;
        }

        private static List<(double Z, List<Vec2> Outline)> UpwardFaces(Element element, Transform xform)
        {
            var faces = new List<(double, List<Vec2>)>();
            void Read(Element e)
            {
                try
                {
                    var geom = new IfcGeometry();
                    using (var options = new Options { DetailLevel = ViewDetailLevel.Fine, ComputeReferences = false })
                        if (e.get_Geometry(options) is GeometryElement ge) CollectIfcGeometry(ge, xform, geom);
                    faces.AddRange(geom.SolidTops.SelectMany(t => t).Select(t => (t.Z, t.Loop)));
                    foreach (var tris in geom.MeshTops)
                        foreach (var level in tris.GroupBy(t => Math.Round(t.Z, 2)))
                        {
                            List<Vec2> loop = WallFootprint.OutlineFromTriangles(level.Select(t => (t.A, t.B, t.C)));
                            if (loop.Count >= 3) faces.Add((level.Max(t => t.Z), loop));
                        }
                }
                catch (Exception ex) { Debug.WriteLine($"[LightCalcs] Faces of element {RevitCompat.GetIdValue(e.Id)} could not be read: {ex.Message}"); }
            }
            if (element is Autodesk.Revit.DB.Architecture.Stairs stairs)
                foreach (ElementId id in stairs.GetStairsRuns().Concat(stairs.GetStairsLandings()))
                    if (stairs.Document.GetElement(id) is Element part) Read(part);
            if (faces.Count == 0) Read(element);
            return faces;
        }

        /// <summary>Height of the next storey's level in the open model, metres: the first at least 2 m above <paramref name="floorM"/>; null when there is none.</summary>
        public double? NextLevelM(double floorM)
        {
            using (var collector = new FilteredElementCollector(_doc))
                return collector.OfClass(typeof(Level)).Cast<Level>().Select(l => (double?)UnitConversion.FtToM(l.ProjectElevation))
                    .Where(z => z >= floorM + 2).OrderBy(z => z).FirstOrDefault();
        }

        private static void CollectIfcGeometry(GeometryElement ge, Transform xform, IfcGeometry geom)
        {
            foreach (GeometryObject obj in ge)
            {
                if (obj is Solid solid && solid.Faces.Size > 0)
                {
                    var tops = new List<(double, List<Vec2>)>();
                    foreach (Face face in solid.Faces)
                    {
                        foreach (EdgeArray loop in face.EdgeLoops)
                            foreach (Edge edge in loop)
                                foreach (XYZ p in edge.Tessellate()) geom.Add(xform.OfPoint(p));

                        if (!(face is PlanarFace pf) || xform.OfVector(pf.FaceNormal).Z < 0.99) continue;
                        List<Vec2> outer = null;
                        double outerArea = 0, z = 0;
                        foreach (CurveLoop cl in pf.GetEdgesAsCurveLoops())
                        {
                            var pts = new List<Vec2>();
                            foreach (Curve c in cl)
                            {
                                IList<XYZ> tess = c.Tessellate();
                                for (int i = 0; i < tess.Count - 1; i++)
                                {
                                    XYZ q = xform.OfPoint(tess[i]);
                                    pts.Add(new Vec2(UnitConversion.FtToM(q.X), UnitConversion.FtToM(q.Y)));
                                    z = UnitConversion.FtToM(q.Z);
                                }
                            }
                            double area = Math.Abs(SignedArea(pts));
                            if (area > outerArea) { outerArea = area; outer = pts; }
                        }
                        if (outer != null && outer.Count >= 3) tops.Add((z, outer));
                    }
                    geom.SolidTops.Add(tops);
                }
                else if (obj is Mesh mesh)
                {
                    var tris = new List<(double, Vec2, Vec2, Vec2)>();
                    foreach (XYZ v in mesh.Vertices) geom.Add(xform.OfPoint(v));
                    for (int i = 0; i < mesh.NumTriangles; i++)
                    {
                        MeshTriangle t = mesh.get_Triangle(i);
                        XYZ a = xform.OfPoint(t.get_Vertex(0)), b = xform.OfPoint(t.get_Vertex(1)), c = xform.OfPoint(t.get_Vertex(2));
                        XYZ n = (b - a).CrossProduct(c - a);
                        if (n.GetLength() < 1e-12 || Math.Abs(n.Normalize().Z) < 0.99) continue;
                        // Horizontal in either winding (meshes are not reliably oriented): the bottom gives the same
                        // plan outline as the top, and is merged with it
                        Vec2 A = new Vec2(UnitConversion.FtToM(a.X), UnitConversion.FtToM(a.Y));
                        Vec2 B = new Vec2(UnitConversion.FtToM(b.X), UnitConversion.FtToM(b.Y));
                        Vec2 C = new Vec2(UnitConversion.FtToM(c.X), UnitConversion.FtToM(c.Y));
                        tris.Add((UnitConversion.FtToM((a.Z + b.Z + c.Z) / 3), A, B, C));
                    }
                    geom.MeshTops.Add(tris);
                }
                else if (obj is GeometryInstance gi)
                {
                    GeometryElement inst = gi.GetInstanceGeometry(xform);
                    if (inst != null) CollectIfcGeometry(inst, Transform.Identity, geom);
                }
            }
        }

        private static double SignedArea(List<Vec2> pts)
        {
            double a = 0;
            for (int i = 0; i < pts.Count; i++)
            {
                Vec2 p = pts[i], q = pts[(i + 1) % pts.Count];
                a += p.X * q.Y - q.X * p.Y;
            }
            return a / 2;
        }

        // -----------------------------------------------------------------
        // Auto wall detection from Revit wall elements
        // -----------------------------------------------------------------

        /// <summary>
        /// The floor a plan view shows: its level (name, elevation in metres) and the absolute elevation of its
        /// view range's cut plane (metres). False for any other kind of view.
        /// </summary>
        public static bool TryGetPlanCut(View view, out string levelName, out double levelElevM, out double cutElevM)
        {
            levelName = null;
            levelElevM = cutElevM = 0;
            if (!(view is ViewPlan plan) || plan.GenLevel == null) return false;
            Level level = plan.GenLevel;
            levelName = level.Name;
            levelElevM = UnitConversion.FtToM(level.ProjectElevation);
            cutElevM = levelElevM + 1.2;
            try
            {
                PlanViewRange range = plan.GetViewRange();
                // The cut plane's offset is from its own level (usually the view's, but it can be set to another)
                Level cutLevel = plan.Document.GetElement(range.GetLevelId(PlanViewPlane.CutPlane)) as Level ?? level;
                cutElevM = UnitConversion.FtToM(cutLevel.ProjectElevation + range.GetOffset(PlanViewPlane.CutPlane));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[LightCalcs] View range of '{plan.Name}' unreadable: {ex.Message}");
            }
            return true;
        }

        /// <summary>
        /// Collect the Wall elements of the host document, grouped by wall type name. Each group gets a wall
        /// type estimated from the wall type name. With <paramref name="cutElevM"/>, only the
        /// walls that elevation (metres) passes through: those a plan cut there shows.
        /// </summary>
        public List<Domain.WallLineGroup> GetHostWallGroups(double? cutElevM = null)
        {
            return BuildWallGroupsFromDoc(_doc, Transform.Identity, cutElevM);
        }

        /// <summary>
        /// Collect the Wall elements of the specified linked model, grouped by wall type name.
        /// </summary>
        public List<Domain.WallLineGroup> GetLinkWallGroups(int linkInstanceId, double? cutElevM = null)
        {
            Element linkElem = _doc.GetElement(RevitCompat.ToElementId(linkInstanceId));
            RevitLinkInstance linkInstance = linkElem as RevitLinkInstance;
            if (linkInstance == null) return new List<Domain.WallLineGroup>();

            Document linkDoc = linkInstance.GetLinkDocument();
            if (linkDoc == null) return new List<Domain.WallLineGroup>();

            Transform xform = linkInstance.GetTotalTransform();
            return BuildWallGroupsFromDoc(linkDoc, xform, cutElevM);
        }

        private static List<Domain.WallLineGroup> BuildWallGroupsFromDoc(
            Document doc, Transform xform, double? cutElevM)
        {
            Func<XYZ, XYZ> transformPt = xform.OfPoint;
            var groups = new Dictionary<string, Domain.WallLineGroup>();

            using (var collector = new FilteredElementCollector(doc))
            {
                IList<Element> walls = collector
                    .OfCategory(BuiltInCategory.OST_Walls)
                    .WhereElementIsNotElementType()
                    .ToElements();

                foreach (Element elem in walls)
                {
                    Wall wall = elem as Wall;
                    if (wall == null) continue;

                    LocationCurve locCurve = wall.Location as LocationCurve;
                    if (locCurve?.Curve == null) continue;

                    Curve curve = locCurve.Curve;
                    XYZ s = transformPt(curve.GetEndPoint(0));
                    XYZ e = transformPt(curve.GetEndPoint(1));

                    // Vertical extent from the bounding box (base offset, top constraint, attached tops)
                    double baseM = UnitConversion.FtToM(s.Z), heightM = 3.0;
                    BoundingBoxXYZ bb = wall.get_BoundingBox(null);
                    if (bb != null)
                    {
                        double z0 = transformPt(bb.Min).Z, z1 = transformPt(bb.Max).Z;
                        baseM = UnitConversion.FtToM(Math.Min(z0, z1));
                        heightM = UnitConversion.FtToM(Math.Abs(z1 - z0));
                    }
                    if (cutElevM is double cut && !JobInputBuilder.StandsAt(baseM, baseM + heightM, cut)) continue;

                    string typeName = wall.WallType?.Name ?? "Unknown";
                    double thicknessM = UnitConversion.FtToM(wall.Width);

                    if (!groups.TryGetValue(typeName, out Domain.WallLineGroup grp))
                    {
                        grp = new Domain.WallLineGroup
                        {
                            LineStyleName = typeName,
                            WallType = WallTypeEstimator.Estimate(typeName),
                            UserEdited = false
                        };
                        groups[typeName] = grp;
                    }

                    var seg = new Domain.WallSegment2D
                    {
                        Start = new Domain.Vec2(UnitConversion.FtToM(s.X), UnitConversion.FtToM(s.Y)),
                        End   = new Domain.Vec2(UnitConversion.FtToM(e.X), UnitConversion.FtToM(e.Y)),
                        BaseElevationM = baseM,
                        HeightM = heightM > 0.01 ? heightM : 3.0,
                        ThicknessM = thicknessM
                    };
                    grp.Segments.Add(seg);
                    grp.SegmentCount++;
                    grp.TotalLengthM += seg.Length;
                }
            }

            AddColumns(doc, xform, cutElevM, groups);
            return new List<Domain.WallLineGroup>(groups.Values);
        }

        /// <summary>
        /// The columns (architectural and structural) of <paramref name="doc"/> that the cut plane passes
        /// through, one obstacle group per column type, placed and tied to the walls already in
        /// <paramref name="groups"/> like an IFC link's (<see cref="IfcWallBuilder.PlaceColumn"/>).
        /// </summary>
        private static void AddColumns(Document doc, Transform xform, double? cutElevM, Dictionary<string, Domain.WallLineGroup> groups)
        {
            var walls = groups.Values.SelectMany(g => g.Segments)
                .Select(sg => new WallPiece { Start = sg.Start, End = sg.End, ThicknessM = sg.ThicknessM }).ToList();
            var options = new Options { ComputeReferences = false, DetailLevel = ViewDetailLevel.Coarse };
            foreach (BuiltInCategory cat in new[] { BuiltInCategory.OST_Columns, BuiltInCategory.OST_StructuralColumns })
                using (var collector = new FilteredElementCollector(doc))
                    foreach (Element col in collector.OfCategory(cat).WhereElementIsNotElementType().ToElements())
                    {
                        try
                        {
                            BoundingBoxXYZ bb = col.get_BoundingBox(null);
                            if (bb == null) continue;
                            double za = xform.OfPoint(bb.Min).Z, zb = xform.OfPoint(bb.Max).Z;
                            double baseM = UnitConversion.FtToM(Math.Min(za, zb)), topM = UnitConversion.FtToM(Math.Max(za, zb));
                            if (cutElevM is double cut && !JobInputBuilder.StandsAt(baseM, topM, cut)) continue;

                            var geom = new IfcGeometry();
                            GeometryElement ge = col.get_Geometry(options);
                            if (ge != null) CollectIfcGeometry(ge, xform, geom);
                            List<WallPiece> pieces = IfcWallBuilder.PlaceColumn(geom.Points, walls, out ColumnPlacement how);
                            if (how != ColumnPlacement.Placed) continue;

                            string typeName = doc.GetElement(col.GetTypeId())?.Name ?? "Column";
                            string name = "Column " + typeName;
                            if (!groups.TryGetValue(name, out Domain.WallLineGroup grp))
                            {
                                var materials = col.GetMaterialIds(false).Select(id => (doc.GetElement(id) as Material)?.Name)
                                    .Where(m => m != null && !WallTypeEstimator.IsInsulation(m));
                                grp = new Domain.WallLineGroup
                                {
                                    LineStyleName = name,
                                    WallType = WallTypeEstimator.Estimate(typeName + " " + string.Join(" ", materials)),
                                    IsObstacle = true,
                                    UserEdited = false
                                };
                                groups[name] = grp;
                            }
                            foreach (WallPiece p in pieces)
                            {
                                var seg = new Domain.WallSegment2D
                                {
                                    Start = p.Start, End = p.End, BaseElevationM = baseM,
                                    HeightM = topM - baseM > 0.01 ? topM - baseM : 3.0, ThicknessM = p.ThicknessM
                                };
                                grp.Segments.Add(seg);
                                grp.SegmentCount++;
                                grp.TotalLengthM += seg.Length;
                            }
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"[LightCalcs] Column {col.Id} skipped: {ex.Message}");
                        }
                    }
        }
    }

}
