using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using LightCalcs.Domain;
using LightCalcs.Revit;

namespace LightCalcs.UI.ViewModels
{
    // The light files kept on the luminaire family types in the Revit model.
    public partial class MainViewModel
    {
        private List<TypeLightFile> _typeFiles = new List<TypeLightFile>();
        private bool _projectKeepsTypeFiles;
        private TypeLightFileCheck _typeFileCheck = new TypeLightFileCheck();

        /// <summary>How the list and the types in the model compare, in one line.</summary>
        public string TypeFilesText => _typeFileCheck.Text;

        /// <summary>Whether a listed type lacks its light file in the model, or has another one there.</summary>
        public bool CanSaveTypeFiles => _typeFileCheck.CanSave;

        /// <summary>Whether a listed type has another light file in the model that can be used here.</summary>
        public bool CanTakeTypeFiles => _typeFileCheck.CanTake.Count > 0;

        private void RefreshTypeFiles()
        {
            _typeFileCheck = TypeLightFileCheck.Of(LuminaireGroups.Select(g => g.GetMapping()), _typeFiles, LuminaireLibraryFolder);
            OnPropertyChanged(nameof(TypeFilesText));
            OnPropertyChanged(nameof(CanSaveTypeFiles));
            OnPropertyChanged(nameof(CanTakeTypeFiles));
        }

        /// <summary>Reads what the types say. Needs the document the project belongs to.</summary>
        private void ReadTypeFiles(Document doc)
        {
            var storage = new TypeParameterStorage(doc, LuminaireCategoryName);
            _typeFiles = storage.Read(LuminaireLibraryFolder);
            _projectKeepsTypeFiles = storage.IsUsed();
        }

        /// <summary>Reads what the types say and gives it to listed types without a light file.</summary>
        private void FollowTypeFiles()
        {
            _typeFiles = new List<TypeLightFile>();
            _projectKeepsTypeFiles = false;
            RefreshTypeFiles();
            InRevit("Reading the light files of the types", app =>
            {
                Document doc = app.ActiveUIDocument?.Document;
                if (doc == null || !doc.Equals(_projectDocument)) return;
                ReadTypeFiles(doc);
                TakeTypeFiles(LuminaireGroups.Where(g => g.PhotometricFilePath.Length == 0));
                RefreshTypeFiles();
            });
        }

        /// <summary>Uses the files on the types for the listed types that have another one.</summary>
        public void TakeTypeFiles()
        {
            var types = LuminaireGroups.Where(g => _typeFileCheck.CanTake.Contains(g.TypeKey)).ToList();
            TakeTypeFiles(types);
            RefreshTypeFiles();
            StatusMessage = $"Light files taken from Revit: {string.Join(", ", types.Select(t => t.DisplayName))}. Run the calculation again to update the results.";
        }

        private void TakeTypeFiles(IEnumerable<LuminaireGroupViewModel> types)
        {
            foreach (LuminaireGroupViewModel type in types.ToList())
                if (_typeFiles.FirstOrDefault(t => t.TypeKey == type.TypeKey && t.FilePath.Length > 0) is TypeLightFile file)
                    type.SetLightFile(file.FilePath, file.TurnDeg);
        }

        /// <summary>Saves the light files of all listed types on the types in the model, adding the parameters it lacks.</summary>
        public void SaveTypeFiles() => SaveTypeFiles(LuminaireGroups.Select(g => g.GetMapping().Clone()).ToList(), "");

        /// <summary>A light file was chosen: on the type too, when the project keeps them there.</summary>
        /// <param name="said">What the status line says about the choice already.</param>
        private void SaveTypeFile(LuminaireGroupViewModel type, string said)
        {
            if (_projectKeepsTypeFiles) SaveTypeFiles(new List<LuminaireTypeMapping> { type.GetMapping().Clone() }, said);
        }

        private void SaveTypeFiles(List<LuminaireTypeMapping> chosen, string said) => InRevit("Saving the light files on the types", app =>
        {
            Document doc = app.ActiveUIDocument?.Document;
            if (doc == null || !doc.Equals(_projectDocument)) { StatusMessage = "The light files are not saved on the types: another model is active in Revit."; return; }
            // A type of a linked model, or one that says it already, needs nothing
            ReadTypeFiles(doc);
            chosen = chosen.Where(c => _typeFiles.Any(t => t.IsInOpenModel && t.TypeKey == c.TypeKey && !t.Says(c, LuminaireLibraryFolder))).ToList();
            if (chosen.Count == 0) { RefreshTypeFiles(); return; }

            TypeWriteResult done = new TypeParameterStorage(doc, LuminaireCategoryName).Write(chosen, LuminaireLibraryFolder);
            ReadTypeFiles(doc);
            RefreshTypeFiles();
            string text = done.Written.Count == 0 ? "No light file was saved on a type."
                : $"Light file saved on {(done.Written.Count == 1 ? done.Written[0] : done.Written.Count + " types")} in Revit" +
                  (done.Added > 0 ? $", with {done.Added} new shared parameters in the project." : ".");
            StatusMessage = string.Join(" ", new[] { said, text }.Concat(done.Problems).Where(t => t.Length > 0));
        });
    }
}
