using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Report;

namespace LightCalcs.IO
{
    /// <summary>
    /// The project's photorealistic pictures: the folder the user chose for them, the files in it and the list of them in the
    /// project. The files are the user's: LightCalcs only adds new ones and never overwrites or deletes any.
    /// </summary>
    public static class PhotoStore
    {
        /// <summary>The folder was chosen and is there (it may be on a drive that is not connected, or chosen on another computer).</summary>
        public static bool HasFolder(LightCalcsProject project) => !string.IsNullOrEmpty(project?.PhotoFolder) && Directory.Exists(project.PhotoFolder);

        /// <summary>Writes the picture under a new name and puts its path in the record.</summary>
        /// <param name="lighting">The lighting's name for the file name.</param>
        /// <param name="extension">".png" or ".jpg".</param>
        public static void Write(string folder, byte[] file, string extension, PhotoRecord record, string lighting)
        {
            string name = string.Join(" - ", new[] { record.AreaName, record.SceneName, record.RoomName, lighting }.Select(Clean).Where(s => s.Length > 0)
                .Concat(new[] { record.MadeUtc.ToLocalTime().ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture) }));
            for (int n = 1; ; n++)
            {
                string path = Path.Combine(folder, name + (n == 1 ? "" : " (" + n.ToString(CultureInfo.InvariantCulture) + ")") + extension);
                if (File.Exists(path)) continue;
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) stream.Write(file, 0, file.Length);
                record.Path = path;
                return;
            }
        }

        // The characters Windows refuses, whatever system this runs on
        static string Clean(string s)
        {
            s = new string((s ?? "").Select(c => c < ' ' || "<>:\"/\\|?*".IndexOf(c) >= 0 ? '_' : c).ToArray()).Trim(' ', '.');
            return s.Length > 50 ? s.Substring(0, 50).Trim() : s;
        }

        /// <summary>The pictures whose files are still there, the newest first.</summary>
        public static List<PhotoRecord> Latest(IEnumerable<PhotoRecord> photos) =>
            photos.Where(p => File.Exists(p.Path)).OrderByDescending(p => p.MadeUtc).ToList();

        // ------------------------------------------------------------------ the report

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        public static bool IsInReport(LightCalcsProject project, PhotoRecord photo) => project.ProjectInfo.Images.Any(i => Same(i.Path, photo.Path));

        /// <summary>Puts the picture on the report's picture pages with a caption, or takes it off them. The file stays.</summary>
        public static void SetInReport(LightCalcsProject project, PhotoRecord photo, bool isIn)
        {
            if (isIn == IsInReport(project, photo)) return;
            if (!isIn) { project.ProjectInfo.Images.RemoveAll(i => Same(i.Path, photo.Path)); return; }
            project.ProjectInfo.Images.Add(new ReportImage { Path = photo.Path, Caption = Caption(photo, project.ReportOptions.Language) });
            project.ReportOptions.IncludeImages = true;
        }

        /// <summary>Gives the captions the plugin wrote in the report's present language; one the user changed stays.</summary>
        public static void TranslateCaptions(LightCalcsProject project)
        {
            foreach (PhotoRecord photo in project.Photos)
                foreach (ReportImage image in project.ProjectInfo.Images.Where(i => Same(i.Path, photo.Path)))
                    if (Enum.GetValues(typeof(ReportLanguage)).Cast<ReportLanguage>().Any(l => Caption(photo, l) == image.Caption))
                        image.Caption = Caption(photo, project.ReportOptions.Language);
        }

        public static bool IsCover(LightCalcsProject project, PhotoRecord photo) => Same(project.ProjectInfo.CoverImagePath, photo.Path);

        public static void SetCover(LightCalcsProject project, PhotoRecord photo, bool isCover)
        {
            if (isCover) { project.ProjectInfo.CoverImagePath = photo.Path; project.ReportOptions.IncludeCover = true; }
            else if (IsCover(project, photo)) project.ProjectInfo.CoverImagePath = "";
        }

        /// <summary>What is in the picture, by which lighting, and the time of the calculation, in the report's language.</summary>
        public static string Caption(PhotoRecord photo, ReportLanguage language)
        {
            var t = new ReportText(language);
            string when = photo.CalculatedUtc is DateTime c ? ", " + c.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "";
            return (photo.Subject.Length > 0 ? photo.Subject + ", " : "") + t.PhotoCaption(photo.Mode) + when;
        }
    }
}
