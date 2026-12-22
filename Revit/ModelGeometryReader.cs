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
    /// Reads the building around a room, with its links and materials, for a photorealistic picture. It makes a 3D view cut to
    /// the room, exports it and takes the view back, so the model stays as it was.
    /// </summary>
    public class ModelGeometryReader
    {
        readonly Document _doc;

        public ModelGeometryReader(Document doc) => _doc = doc;

        /// <param name="min">The part of the model to read, metres.</param>
        /// <param name="luminaires">Elements that are the calculation's luminaires.</param>
        /// <param name="like">The view whose phase is shown; may be null.</param>
        public PhotoModel Read(Vec3 min, Vec3 max, ICollection<int> luminaires, View like)
        {
            if (_doc.IsReadOnly) throw new InvalidOperationException("The model is read-only.");
            if (_doc.IsModifiable) throw new InvalidOperationException("Revit is in the middle of a change.");
            using (var group = new TransactionGroup(_doc, "LightCalcs: read the model"))
            {
                group.Start();
                try
                {
                    View3D view = TemporaryView(min, max, like);
                    var context = new Reader(_doc, new HashSet<int>(luminaires));
                    using (var exporter = new CustomExporter(_doc, context) { IncludeGeometricObjects = false, ShouldStopOnError = false }) exporter.Export(view);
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
            readonly HashSet<int> _luminaires;
            readonly Stack<Transform> _at = new Stack<Transform>(new[] { Transform.Identity });
            readonly Stack<Document> _docs = new Stack<Document>();
            readonly Stack<(PhotoPartKind Kind, int Id)> _what = new Stack<(PhotoPartKind, int)>(new[] { (PhotoPartKind.Other, 0) });
            readonly Dictionary<(string, PhotoPartKind, int), PhotoMesh> _meshes = new Dictionary<(string, PhotoPartKind, int), PhotoMesh>();
            string _material = "";

            public PhotoModel Model { get; } = new PhotoModel();

            public Reader(Document host, HashSet<int> luminaires) { _host = host; _luminaires = luminaires; _docs.Push(host); }

            public bool Start() => true;
            public void Finish() { }
            public bool IsCanceled() => false;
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
                Category category = doc.GetElement(id)?.Category;
                int kind = category == null ? 0 : RevitCompat.GetIdValue(category.Id);
                // Inside a luminaire of the calculation its nested parts belong to it
                if (_what.Peek().Kind == PhotoPartKind.Luminaire) _what.Push(_what.Peek());
                else if (ReferenceEquals(doc, _host) && _luminaires.Contains(value)) _what.Push((PhotoPartKind.Luminaire, value));
                else _what.Push((RoomCategories.Contains(kind) ? PhotoPartKind.RoomSurface : PhotoPartKind.Other, 0));
                return RenderNodeAction.Proceed;
            }

            static readonly HashSet<int> RoomCategories = new HashSet<int>(new[]
            {
                BuiltInCategory.OST_Walls, BuiltInCategory.OST_Floors, BuiltInCategory.OST_Ceilings, BuiltInCategory.OST_Roofs, BuiltInCategory.OST_Columns,
                BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_StructuralFraming, BuiltInCategory.OST_Stairs
            }.Select(c => (int)c));

            public void OnElementEnd(ElementId id) { if (_what.Count > 1) _what.Pop(); }

            public RenderNodeAction OnInstanceBegin(InstanceNode node) { _at.Push(_at.Peek().Multiply(node.GetTransform())); return RenderNodeAction.Proceed; }
            public void OnInstanceEnd(InstanceNode node) => _at.Pop();

            public RenderNodeAction OnLinkBegin(LinkNode node)
            {
                _at.Push(_at.Peek().Multiply(node.GetTransform()));
                _docs.Push(node.GetDocument() ?? _docs.Peek());
                return RenderNodeAction.Proceed;
            }
            public void OnLinkEnd(LinkNode node) { _at.Pop(); _docs.Pop(); }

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
                (PhotoPartKind kind, int id) = _what.Peek();
                var key = (_material, kind, id);
                if (!_meshes.TryGetValue(key, out PhotoMesh m))
                {
                    _meshes[key] = m = new PhotoMesh { Material = _material, Kind = kind, ElementId = id };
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
