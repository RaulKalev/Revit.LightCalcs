using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Photometry;
using LightCalcs.Report;

namespace LightCalcs.Revit
{
    /// <summary>What <see cref="TypeParameterStorage.Write"/> did.</summary>
    public class TypeWriteResult
    {
        public List<string> Written { get; } = new List<string>();

        /// <summary>Why a type was not written, one line each.</summary>
        public List<string> Problems { get; } = new List<string>();

        /// <summary>How many parameters were added to the project.</summary>
        public int Added { get; set; }
    }

    /// <summary>
    /// The light file of a luminaire family type and its product data, kept in shared parameters of the type
    /// (<see cref="TypeParameter"/>). Missing parameters are added to the project; no family is changed or loaded.
    /// Call on the Revit API thread.
    /// </summary>
    public class TypeParameterStorage
    {
        private readonly Document _doc;
        private readonly BuiltInCategory _category;

        public TypeParameterStorage(Document doc, string categoryName)
        {
            _doc = doc;
            _category = RevitDataCollector.ParseCategory(categoryName);
        }

        /// <summary>
        /// What the luminaire types of the open model and its loaded links say, the open model's first. A type without a light
        /// file is listed too.
        /// </summary>
        /// <param name="folder">The linked folder of light files.</param>
        public List<TypeLightFile> Read(string folder)
        {
            var all = new List<TypeLightFile>();
            foreach (ModelSource source in ModelSource.All(_doc).Where(s => s.IsLoaded))
                foreach (FamilySymbol s in TypesIn(source.Doc))
                {
                    string stored = s.get_Parameter(TypeParameter.LightFile.Guid)?.AsString() ?? "";
                    if (source.IsLink && stored.Length == 0) continue;
                    all.Add(new TypeLightFile
                    {
                        TypeKey = KeyOf(s), Stored = stored, FilePath = TypeLightFile.Locate(stored, folder), IsInOpenModel = !source.IsLink,
                        TurnDeg = TypeLightFile.ToTurn(s.get_Parameter(TypeParameter.Turn.Guid)?.AsInteger() ?? 0)
                    });
                }
            return all;
        }

        /// <summary>Whether the project keeps light files on its types: then a new choice is saved there by itself.</summary>
        public bool IsUsed() => SharedParameterElement.Lookup(_doc, TypeParameter.LightFile.Guid) is SharedParameterElement p && Categories(p.GetDefinition())?.Contains(CategoryOf()) == true;

        /// <summary>
        /// Writes the chosen light files and their products on the types, as one step to undo, adding the parameters the project
        /// lacks. Types that are not in the open model are passed over; a file that cannot be read is not written.
        /// </summary>
        public TypeWriteResult Write(IEnumerable<LuminaireTypeMapping> chosen, string folder)
        {
            var result = new TypeWriteResult();
            if (_doc.IsReadOnly) { result.Problems.Add("The model is read-only."); return result; }
            Dictionary<string, FamilySymbol> types = TypesIn(_doc).GroupBy(KeyOf).ToDictionary(g => g.Key, g => g.First());
            var wanted = new List<(LuminaireTypeMapping Chosen, FamilySymbol Type, LuminaireArticle Product)>();
            foreach (LuminaireTypeMapping m in chosen.Where(m => !string.IsNullOrWhiteSpace(m.PhotometricFilePath)))
            {
                if (!types.TryGetValue(m.TypeKey, out FamilySymbol type)) continue;
                LoadedPhotometry photometry = PhotometryLibrary.Load(m.PhotometricFilePath);
                if (photometry.Problem != null) result.Problems.Add($"{m.TypeKey}: {photometry.Problem}");
                else if (_doc.IsWorkshared && WorksharingUtils.GetCheckoutStatus(_doc, type.Id) == CheckoutStatus.OwnedByOtherUser)
                    result.Problems.Add($"{m.TypeKey}: the type is borrowed by another user.");
                else wanted.Add((m, type, LuminaireArticle.OfFile(m.PhotometricFilePath, photometry, false)));
            }
            if (wanted.Count == 0) return result;

            using (var tx = new Transaction(_doc, "LightCalcs: light files on luminaire types"))
            {
                tx.Start();
                result.Added = AddMissing();
                if (result.Added > 0) _doc.Regenerate();
                foreach (var (m, type, product) in wanted)
                {
                    var refused = new List<string>();
                    foreach (KeyValuePair<TypeParameter, object> v in TypeParameter.ValuesOf(m, product, folder))
                        if (!Set(type.get_Parameter(v.Key.Guid), v.Key.Kind, v.Value)) refused.Add(v.Key.Name);
                    if (refused.Count == 0) result.Written.Add(m.TypeKey);
                    else result.Problems.Add($"{m.TypeKey}: could not write {string.Join(", ", refused)}. The project may have the parameter as an instance parameter.");
                }
                if (result.Written.Count == 0) { tx.RollBack(); result.Added = 0; }
                else if (tx.Commit() != TransactionStatus.Committed)
                {
                    result.Written.Clear();
                    result.Added = 0;
                    result.Problems.Add("Revit did not accept the change.");
                }
            }
            FileLogger.Log($"Light files on types: {result.Written.Count} written, {result.Added} parameter(s) added; {string.Join(" ", result.Problems)}");
            return result;
        }

        private static bool Set(Parameter p, TypeParameterKind kind, object value)
        {
            if (p == null || p.IsReadOnly) return false;
            switch (kind)
            {
                case TypeParameterKind.Text: return p.StorageType == StorageType.String && (p.AsString() ?? "") == (string)value || p.Set((string)value);
                case TypeParameterKind.Integer: return p.Set((int)(double)value);
                case TypeParameterKind.LuminousFlux: return p.Set(UnitUtils.ConvertToInternalUnits((double)value, UnitTypeId.Lumens));
                default: return p.Set(UnitUtils.ConvertToInternalUnits((double)value, UnitTypeId.Watts));
            }
        }

        // ---- The project's parameters

        /// <summary>Binds the parameters the category's types lack. Call in a transaction.</summary>
        private int AddMissing()
        {
            Category category = CategoryOf();
            var toCreate = new List<TypeParameter>();
            int added = 0;
            foreach (TypeParameter p in TypeParameter.All)
            {
                // In the model already (another category uses it, or a loaded family has it): its definition is kept
                if (!(SharedParameterElement.Lookup(_doc, p.Guid) is SharedParameterElement known)) { toCreate.Add(p); continue; }
                InternalDefinition definition = known.GetDefinition();
                CategorySet categories = Categories(definition);
                if (categories?.Contains(category) == true) continue;
                bool bound = categories != null, instance = _doc.ParameterBindings.get_Item(definition) is InstanceBinding;
                if (instance) continue;                                   // made so by the user; writing then says so
                categories = categories ?? _doc.Application.Create.NewCategorySet();
                categories.Insert(category);
                TypeBinding binding = _doc.Application.Create.NewTypeBinding(categories);
                if (bound ? _doc.ParameterBindings.ReInsert(definition, binding, GroupTypeId.LightPhotometrics) : _doc.ParameterBindings.Insert(definition, binding, GroupTypeId.LightPhotometrics)) added++;
            }
            if (toCreate.Count > 0) added += Create(toCreate, category);
            return added;
        }

        /// <summary>
        /// Adds new shared parameters to the project. Revit takes them only from the application's shared parameter file, so a
        /// temporary one is used and the user's own is set back; that one is neither read nor changed.
        /// </summary>
        private int Create(List<TypeParameter> parameters, Category category)
        {
            Autodesk.Revit.ApplicationServices.Application app = _doc.Application;
            string users = app.SharedParametersFilename, temporary = Path.Combine(Path.GetTempPath(), $"LightCalcs_{Guid.NewGuid():N}.txt");
            int added = 0;
            try
            {
                File.WriteAllText(temporary, "");
                app.SharedParametersFilename = temporary;
                DefinitionGroup group = app.OpenSharedParameterFile().Groups.Create("LightCalcs");
                CategorySet categories = app.Create.NewCategorySet();
                categories.Insert(category);
                foreach (TypeParameter p in parameters)
                {
                    Definition definition = group.Definitions.Create(new ExternalDefinitionCreationOptions(p.Name, SpecOf(p.Kind)) { GUID = p.Guid, Description = p.Description });
                    if (_doc.ParameterBindings.Insert(definition, app.Create.NewTypeBinding(categories), GroupTypeId.LightPhotometrics)) added++;
                }
            }
            finally
            {
                try { app.SharedParametersFilename = users; }
                catch (Exception ex) { FileLogger.Log($"The user's shared parameter file '{users}' could not be set back: {ex.Message}"); }
                try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            return added;
        }

        private static ForgeTypeId SpecOf(TypeParameterKind kind)
        {
            switch (kind)
            {
                case TypeParameterKind.Integer: return SpecTypeId.Int.Integer;
                case TypeParameterKind.LuminousFlux: return SpecTypeId.LuminousFlux;
                case TypeParameterKind.Power: return SpecTypeId.Wattage;
                default: return SpecTypeId.String.Text;
            }
        }

        /// <summary>The categories a parameter is bound to; null when it is not a project parameter.</summary>
        private CategorySet Categories(Definition definition) => (_doc.ParameterBindings.get_Item(definition) as ElementBinding)?.Categories;

        private Category CategoryOf() => Category.GetCategory(_doc, _category);

        // ---- Types

        private List<FamilySymbol> TypesIn(Document doc)
        {
            using (var collector = new FilteredElementCollector(doc))
                return collector.OfClass(typeof(FamilySymbol)).OfCategory(_category).Cast<FamilySymbol>().ToList();
        }

        private static string KeyOf(FamilySymbol s) => $"{s.Family.Name} : {s.Name}";
    }
}
