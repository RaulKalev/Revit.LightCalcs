using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Report;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>The project's photorealistic pictures: their folder, the list of them and their place in the report.</summary>
    public partial class MainViewModel
    {
        /// <summary>A picture was added, the folder changed, or a picture was put into the report or taken out.</summary>
        public event Action PhotosChanged;

        public string PhotoFolder => _project?.PhotoFolder ?? "";
        public bool HasPhotoFolder => PhotoStore.HasFolder(_project);

        /// <summary>Where the question for the folder starts: the old folder, else where the report goes, else the model's folder.</summary>
        public string SuggestedPhotoFolder => _project == null ? "" : HasPhotoFolder ? _project.PhotoFolder : ProjectReport.Folder(_project);

        public List<PhotoRecord> Photos => _project?.Photos.ToList() ?? new List<PhotoRecord>();

        public void SetPhotoFolder(string folder)
        {
            if (_project == null || string.IsNullOrWhiteSpace(folder)) return;
            _project.PhotoFolder = folder;
            PhotosSaved();
        }

        /// <summary>
        /// Saves a finished picture to <paramref name="folder"/> and lists it in the calculation's project, also when another one was
        /// opened while the picture was made. Fails with what the disk said.
        /// </summary>
        public async Task KeepPhoto(string projectKey, string folder, byte[] file, string extension, PhotoRecord record)
        {
            string lighting = Language.UiText.T(LightingName(record.Mode));
            await Task.Run(() => PhotoStore.Write(folder, file, extension, record, lighting));
            if (_project != null && (string.IsNullOrEmpty(projectKey) || string.Equals(projectKey, _project.ProjectKey, StringComparison.OrdinalIgnoreCase)))
            {
                _project.Photos.Add(record);
                PhotosSaved();
                return;
            }
            LightCalcsProject other = ProjectStore.Load(projectKey);
            if (other == null) return;
            other.Photos.Add(record);
            ProjectStore.Save(other);
        }

        public bool IsPhotoInReport(PhotoRecord photo) => _project != null && PhotoStore.IsInReport(_project, photo);

        public bool IsPhotoOnCover(PhotoRecord photo) => _project != null && PhotoStore.IsCover(_project, photo);

        public void SetPhotoInReport(PhotoRecord photo, bool isIn)
        {
            if (_project == null) return;
            PhotoStore.SetInReport(_project, photo, isIn);
            PhotosSaved();
        }

        public void SetPhotoOnCover(PhotoRecord photo, bool isCover)
        {
            if (_project == null) return;
            PhotoStore.SetCover(_project, photo, isCover);
            PhotosSaved();
        }

        /// <summary>Adds a saved picture to the report; returns what to tell the user.</summary>
        public string AddPhotoToReport(PhotoRecord photo)
        {
            if (_project == null) return "There is no project to add the picture to.";
            SetPhotoInReport(photo, true);
            return AddedToReport;
        }

        private void PhotosSaved()
        {
            SaveProject();
            PhotosChanged?.Invoke();
        }
    }
}
