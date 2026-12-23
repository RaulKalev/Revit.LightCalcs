using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Visual;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Rendering;

namespace LightCalcs.Revit
{
    /// <summary>
    /// Reads the building around a room, with its links and materials, for a photorealistic picture or the 3D view. It makes a 3D view cut to
    /// the room, exports it and takes the view back, so the model stays as it was.
    /// </summary>
    public class ModelGeometryReader
    {
        readonly Document _doc;

        public ModelGeometryReader(Document doc) => _doc = doc;

        /// <param name="min">The part of the model to read, metres.</param>
        /// <param name="luminaires">The luminaires to mark, the calculation's and for the 3D view all of the area's (<see cref="LuminaireInstance.Key"/>).</param>
        /// <param name="like">The view whose phase is shown; may be null.</param>
        /// <param name="wanted">For the 3D view: whether something between two corners (metres) is needed. Fewer triangles are read then; null reads all of it finely.</param>
        public PhotoModel Read(Vec3 min, Vec3 max, ICollection<string> luminaires, View like, Func<Vec3, Vec3, bool> wanted = null)
        {
            if (_doc.IsReadOnly) throw new InvalidOperationException("The model is read-only.");
            if (_doc.IsModifiable) throw new InvalidOperationException("Revit is in the middle of a change.");
            using (var group = new TransactionGroup(_doc, "LightCalcs: read the model"))
            {
                group.Start();
                try
                {
                    View3D view = TemporaryView(min, max, like);
                    var context = new Reader(_doc, new HashSet<string>(luminaires), wanted);
                    using (var exporter = new CustomExporter(_doc, context) { IncludeGeometricObjects = false, ShouldStopOnError = false }) exporter.Export(view);
                    int twice = context.Model.RemoveDuplicates();
                    FileLogger.Log($"Read from the model: {context.Elements} elements; left out {twice} that stand twice in one place and {context.Spaces} IFC rooms; {context.Voids} IFC openings");
                    return context.Model;
                }
                finally { group.RollBack(); }
            }
        }

        View3D TemporaryView(Vec3 min, Vec3 max, View like)
        {
            ViewFamilyType type = new FilteredElementCollector(_doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional) ?? throw new InvalidOperationException("The model has no 3D view type.");
            using (var tx = new Transaction(_doc, "LightCalcs: temporary 3D view"))
            {
                tx.Start();
                View3D view = View3D.CreateIsometric(_doc, type.Id);
                view.ViewTemplateId = ElementId.InvalidElementId;
                view.DetailLevel = ViewDetailLevel.Fine;
                view.AreAnnotationCategoriesHidden = true;
                foreach (BuiltInParameter p in new[] { BuiltInParameter.VIEW_PHASE, BuiltInParameter.VIEW_PHASE_FILTER })
                {
                    ElementId id = like?.get_Parameter(p)?.AsElementId();
                    Parameter own = view.get_Parameter(p);
                    if (id != null && id != ElementId.InvalidElementId && own != null && !own.IsReadOnly) own.Set(id);
                }
                view.SetSectionBox(new BoundingBoxXYZ { Min = UnitConversion.Vec3ToXyz(min), Max = UnitConversion.Vec3ToXyz(max) });
                tx.Commit();
                return view;
            }
        }

        /// <summary>Receives the view's triangles from Revit.</summary>
        class Reader : IExportContext
        {
            readonly Document _host;
            readonly HashSet<string> _luminaires;
            // The link instance the elements are in: empty in the open model, null in a link of a link
            readonly Stack<string> _links = new Stack<string>(new[] { "" });
            readonly Stack<Transform> _at = new Stack<Transform>(new[] { Transform.Identity });
            readonly Stack<Document> _docs = new Stack<Document>();
            readonly Func<Vec3, Vec3, bool> _wanted;
            readonly Stack<(PhotoPartKind Kind, string Id, PhotoRole Role, int Opening, int Element, int Number)> _what =
                new Stack<(PhotoPartKind, string, PhotoRole, int, int, int)>(new[] { (PhotoPartKind.Other, "", PhotoRole.Object, 0, 0, 0) });
            readonly Dictionary<(string, int), PhotoMesh> _meshes = new Dictionary<(string, int), PhotoMesh>();
            readonly HashSet<int> _things = new HashSet<int>();
            int _openings;
            string _material = "";

            public PhotoModel Model { get; } = new PhotoModel();
            public int Elements { get; private set; }
            public int Spaces { get; private set; }
            public int Voids { get; private set; }

            public Reader(Document host, HashSet<string> luminaires, Func<Vec3, Vec3, bool> wanted) { _host = host; _luminaires = luminaires; _wanted = wanted; _docs.Push(host); }

            public bool Start() => true;
            public void Finish() { }
            public bool IsCanceled() => false;
            // Any coarser and the two sides of a thin lampshade go through each other
            public RenderNodeAction OnViewBegin(ViewNode node) { node.LevelOfDetail = 8; return RenderNodeAction.Proceed; }
            public void OnViewEnd(ElementId id) { }
            public RenderNodeAction OnFaceBegin(FaceNode node) => RenderNodeAction.Proceed;
            public void OnFaceEnd(FaceNode node) { }
            public void OnRPC(RPCNode node) { }
            public void OnLight(LightNode node) { }

            public RenderNodeAction OnElementBegin(ElementId id)
            {
                Document doc = _docs.Peek();
                int value = RevitCompat.GetIdValue(id);
                Element element = doc.GetElement(id);
                Category category = element?.Category;
                int kind = category == null ? 0 : RevitCompat.GetIdValue(category.Id);
                Roles.TryGetValue(kind, out PhotoRole role);
                // The layers of a wall. A slab's parts may be a desk's top, so the 3D view looks at where they are
                if (element is Part part && Roles.TryGetValue(RevitCompat.GetIdValue(part.OriginalCategoryId), out PhotoRole of) && (of == PhotoRole.Wall || of == PhotoRole.Structure)) role = of;
                if (!IsWanted(element, role)) return RenderNodeAction.Skip;
                if (role == PhotoRole.Object && kind == (int)BuiltInCategory.OST_GenericModel)
                {
                    // An IFC file has its rooms and the openings in its walls as bodies: they are not things one can see
                    if (IsIfc(element, "IfcSpace") || IsIfc(element, "IfcSpatialZone")) { Spaces++; return RenderNodeAction.Skip; }
                    if (IsIfc(element, "IfcOpening")) { Voids++; role = PhotoRole.Void; }
                }
                int number = ++Elements;
                if (Things.Contains(kind)) _things.Add(number);
                var within = _what.Peek();
                string luminaire = _links.Peek() == null ? "" : LuminaireKeys.Of(_links.Peek(), value);
                // Inside a luminaire of the calculation its nested parts belong to it
                if (within.Kind == PhotoPartKind.Luminaire && (within.Id.Length > 0 || !_luminaires.Contains(luminaire))) _what.Push((within.Kind, within.Id, within.Role, within.Opening, value, number));
                else if (_luminaires.Contains(luminaire)) _what.Push((PhotoPartKind.Luminaire, luminaire, PhotoRole.Object, 0, value, number));
                // One that is not the area's, such as one in a linked model: known as a luminaire, so that it is not shown as if it were lit
                else if (kind == (int)BuiltInCategory.OST_LightingFixtures || role == PhotoRole.Object && kind == (int)BuiltInCategory.OST_GenericModel && IsIfc(element, "IfcLightFixture"))
                    _what.Push((PhotoPartKind.Luminaire, "", PhotoRole.Object, 0, value, number));
                else if (role == PhotoRole.Opening || within.Role == PhotoRole.Opening)
                    _what.Push((PhotoPartKind.Other, "", PhotoRole.Opening, within.Role == PhotoRole.Opening ? within.Opening : ++_openings, value, number));
                else _what.Push((role == PhotoRole.Object ? PhotoPartKind.Other : PhotoPartKind.RoomSurface, "", role, 0, value, number));
                return RenderNodeAction.Proceed;
            }

            static readonly string[] IfcNames = { "IfcExportAs", "Export to IFC As", "Export Type to IFC As", "IfcEntity", "IFC Entity", "ClassificationCode" };
            readonly Dictionary<(string, ElementId, string), bool> _types = new Dictionary<(string, ElementId, string), bool>();

            /// <summary>Whether an element was an object of this class in an IFC file: a linked one says it on the element or on its type.</summary>
            bool IsIfc(Element element, string ifcClass)
            {
                bool Says(Element e) => e != null && (IfcNames.Select(n => e.LookupParameter(n)).Any(p => Has(p)) ||
                    Has(e.get_Parameter(BuiltInParameter.IFC_EXPORT_ELEMENT_AS)) || Has(e.get_Parameter(BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS)));
                bool Has(Parameter p) => p != null && p.HasValue && ((p.StorageType == StorageType.String ? p.AsString() : p.AsValueString()) ?? "").IndexOf(ifcClass, StringComparison.OrdinalIgnoreCase) >= 0;
                if (Says(element)) return true;
                ElementId type = element.GetTypeId();
                if (type == ElementId.InvalidElementId) return false;
                var key = (_links.Count + "|" + _docs.Peek().PathName + "|" + _docs.Peek().Title, type, ifcClass);
                if (!_types.TryGetValue(key, out bool says)) _types[key] = says = Says(_docs.Peek().GetElement(type));
                return says;
            }

            bool IsWanted(Element element, PhotoRole role)
            {
                if (_wanted == null) return true;
                if (role == PhotoRole.Slab) return false;
                BoundingBoxXYZ box = element?.get_BoundingBox(null);
                if (box == null) return true;
                Transform t = _at.Peek().Multiply(box.Transform);
                double[] x = new double[8], y = new double[8], z = new double[8];
                for (int i = 0; i < 8; i++)
                {
                    XYZ p = t.OfPoint(new XYZ((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z));
                    x[i] = p.X; y[i] = p.Y; z[i] = p.Z;
                }
                return _wanted(UnitConversion.XyzToVec3(new XYZ(x.Min(), y.Min(), z.Min())), UnitConversion.XyzToVec3(new XYZ(x.Max(), y.Max(), z.Max())));
            }

            static readonly Dictionary<int, PhotoRole> Roles = new Dictionary<int, PhotoRole>
            {
                { (int)BuiltInCategory.OST_Walls, PhotoRole.Wall },
                { (int)BuiltInCategory.OST_Floors, PhotoRole.Slab }, { (int)BuiltInCategory.OST_Ceilings, PhotoRole.Slab }, { (int)BuiltInCategory.OST_Roofs, PhotoRole.Slab },
                { (int)BuiltInCategory.OST_Columns, PhotoRole.Structure }, { (int)BuiltInCategory.OST_StructuralColumns, PhotoRole.Structure },
                { (int)BuiltInCategory.OST_StructuralFraming, PhotoRole.Structure }, { (int)BuiltInCategory.OST_Stairs, PhotoRole.Structure },
                { (int)BuiltInCategory.OST_Doors, PhotoRole.Opening }, { (int)BuiltInCategory.OST_Windows, PhotoRole.Opening },
                { (int)BuiltInCategory.OST_CurtainWallPanels, PhotoRole.Opening }, { (int)BuiltInCategory.OST_CurtainWallMullions, PhotoRole.Opening }
            };

            // Never a part of the building, however it lies at a wall or a ceiling
            static readonly HashSet<int> Things = new HashSet<int>(new[]
            {
                BuiltInCategory.OST_Furniture, BuiltInCategory.OST_FurnitureSystems, BuiltInCategory.OST_Casework, BuiltInCategory.OST_PlumbingFixtures, BuiltInCategory.OST_Sprinklers,
                BuiltInCategory.OST_LightingFixtures, BuiltInCategory.OST_LightingDevices, BuiltInCategory.OST_ElectricalFixtures, BuiltInCategory.OST_ElectricalEquipment, BuiltInCategory.OST_DataDevices,
                BuiltInCategory.OST_FireAlarmDevices, BuiltInCategory.OST_SecurityDevices, BuiltInCategory.OST_CommunicationDevices, BuiltInCategory.OST_NurseCallDevices, BuiltInCategory.OST_TelephoneDevices,
                BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_DuctTerminal, BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctAccessory, BuiltInCategory.OST_FlexDuctCurves,
                BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting, BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_FlexPipeCurves,
                BuiltInCategory.OST_CableTray, BuiltInCategory.OST_CableTrayFitting, BuiltInCategory.OST_Conduit, BuiltInCategory.OST_ConduitFitting
            }.Select(c => (int)c));

            // Revit does not say whether this comes for a skipped element, which is not on the stack
            public void OnElementEnd(ElementId id) { if (_what.Count > 1 && _what.Peek().Element == RevitCompat.GetIdValue(id)) _what.Pop(); }

            public RenderNodeAction OnInstanceBegin(InstanceNode node) { _at.Push(_at.Peek().Multiply(node.GetTransform())); return RenderNodeAction.Proceed; }
            public void OnInstanceEnd(InstanceNode node) => _at.Pop();

            public RenderNodeAction OnLinkBegin(LinkNode node)
            {
                _links.Push(_links.Count > 1 ? null : LinkIdOf(node));
                _at.Push(_at.Peek().Multiply(node.GetTransform()));
                _docs.Push(node.GetDocument() ?? _docs.Peek());
                return RenderNodeAction.Proceed;
            }
            public void OnLinkEnd(LinkNode node) { _at.Pop(); _docs.Pop(); _links.Pop(); }

            /// <summary>The unique id of the open model's link instance a node stands for: the element being read, else the one of its model and place.</summary>
            string LinkIdOf(LinkNode node)
            {
                if (_host.GetElement(RevitCompat.ToElementId(_what.Peek().Element)) is RevitLinkInstance own) return own.UniqueId;
                using (var collector = new FilteredElementCollector(_host))
                    return collector.OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>()
                        .FirstOrDefault(l => l.GetLinkDocument()?.Equals(node.GetDocument()) == true && l.GetTotalTransform().AlmostEqual(node.GetTransform()))?.UniqueId;
            }

            public void OnMaterial(MaterialNode node)
            {
                Document doc = _docs.Peek();
                string of = ReferenceEquals(doc, _host) ? "" : doc.PathName + "|" + doc.Title + "|";
                _material = of + (node.MaterialId != ElementId.InvalidElementId ? node.MaterialId.ToString()
                    : node.Color.IsValid ? $"rgb {node.Color.Red},{node.Color.Green},{node.Color.Blue},{node.Transparency:0.00}" : "none");
                if (Model.Materials.ContainsKey(_material)) return;
                var m = new PhotoMaterial
                {
                    Color = node.Color.IsValid ? new int[] { node.Color.Red, node.Color.Green, node.Color.Blue } : null,
                    Transparency = node.Transparency, Smoothness = node.Smoothness / 100.0
                };
                Model.Materials[_material] = m;
                try
                {
                    var material = doc.GetElement(node.MaterialId) as Material;
                    m.Name = material?.Name ?? "";
                    Asset asset = node.HasOverriddenAppearance ? node.GetAppearanceOverride() : node.GetAppearance();
                    if (Empty(asset) && material != null && doc.GetElement(material.AppearanceAssetId) is AppearanceAssetElement e)
                    {
                        asset = e.GetRenderingAsset();
                        // A library appearance nobody has changed comes empty: its values are in the application's list
                        if (Empty(asset)) asset = doc.Application.GetAssets(AssetType.Appearance).FirstOrDefault(a => a.Name == asset?.Name);
                    }
                    if (Empty(asset)) return;
                    m.Schema = (asset.FindByName("BaseSchema") as AssetPropertyString)?.Value ?? asset.Name ?? "";
                    Copy(asset, "", m.Properties, 0);
                }
                catch (Exception ex) { FileLogger.Log($"The appearance of material {m.Name} could not be read: {ex.Message}"); }
            }

            static bool Empty(Asset a) => a == null || a.Size == 0;

            static void Copy(Asset a, string prefix, Dictionary<string, object> to, int depth)
            {
                for (int i = 0; i < a.Size; i++)
                {
                    AssetProperty p = a.Get(i);
                    string name = prefix + p.Name;
                    switch (p)
                    {
                        case AssetPropertyString s: to[name] = s.Value; break;
                        case AssetPropertyDistance q: to[name] = UnitUtils.Convert(q.Value, q.GetUnitTypeId(), UnitTypeId.Meters); break;
                        case AssetPropertyDouble d: to[name] = d.Value; break;
                        case AssetPropertyFloat f: to[name] = (double)f.Value; break;
                        case AssetPropertyInteger k: to[name] = (double)k.Value; break;
                        case AssetPropertyEnum k: to[name] = (double)k.Value; break;
                        case AssetPropertyBoolean b: to[name] = b.Value; break;
                        case AssetPropertyDoubleArray4d c: to[name] = c.GetValueAsDoubles().ToArray(); break;
                    }
                    if (depth < 3)
                        for (int k = 0; k < p.NumberOfConnectedProperties; k++)
                            if (p.GetConnectedProperty(k) is Asset child) Copy(child, name + ">", to, depth + 1);
                }
            }

            public void OnPolymesh(PolymeshTopology mesh)
            {
                (PhotoPartKind kind, string id, PhotoRole role, int opening, _, int number) = _what.Peek();
                var key = (_material, number);
                if (!_meshes.TryGetValue(key, out PhotoMesh m))
                {
                    _meshes[key] = m = new PhotoMesh { Material = _material, Kind = kind, LuminaireKey = id, Role = role, Opening = opening, Element = number, IsThing = _things.Contains(number) };
                    Model.Meshes.Add(m);
                }
                int first = m.Points.Count;
                Transform t = _at.Peek();
                bool uv = mesh.NumberOfUVs == mesh.NumberOfPoints;
                for (int i = 0; i < mesh.NumberOfPoints; i++)
                {
                    m.Points.Add(UnitConversion.XyzToVec3(t.OfPoint(mesh.GetPoint(i))));
                    UV w = uv ? mesh.GetUV(i) : UV.Zero;
                    m.Uv.Add(new Vec2(w.U, w.V));
                }
                bool mirrored = t.Determinant < 0;
                foreach (PolymeshFacet f in mesh.GetFacets())
                {
                    m.Triangles.Add(first + f.V1);
                    m.Triangles.Add(first + (mirrored ? f.V3 : f.V2));
                    m.Triangles.Add(first + (mirrored ? f.V2 : f.V3));
                }
            }
        }
    }
}
