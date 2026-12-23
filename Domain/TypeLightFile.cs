using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LightCalcs.Photometry;

namespace LightCalcs.Domain
{
    /// <summary>
    /// The light file a luminaire family type names in its own parameters in the Revit model, so that whoever opens the project
    /// gets it with the model. Revit-free; read and written by <c>Revit/TypeParameterStorage</c>.
    /// </summary>
    public class TypeLightFile
    {
        /// <summary>"Family : Type".</summary>
        public string TypeKey { get; set; } = "";

        /// <summary>The parameter's text: a path inside the linked folder of light files, else a full path; empty = none.</summary>
        public string Stored { get; set; } = "";
        public int TurnDeg { get; set; }

        /// <summary>The file on this computer; empty when the type names none or it is not found.</summary>
        public string FilePath { get; set; } = "";

        /// <summary>False for a type of a linked model, which can only be read.</summary>
        public bool IsInOpenModel { get; set; } = true;

        public LuminaireTypeMapping ToMapping() => new LuminaireTypeMapping { TypeKey = TypeKey, PhotometricFilePath = FilePath, PhotometryTurnDeg = TurnDeg };

        /// <summary>
        /// How a file is written on the type: from the linked <paramref name="folder"/> on when it is in it, because the folder can be
        /// somewhere else on another computer; else its full path.
        /// </summary>
        public static string ToStored(string path, string folder)
        {
            if (LightFileParts.IsSeveral(path)) return string.Join(PartsSeparator, LightFileParts.Split(path).Select(p => ToStored(p, folder)));
            path = Slashes(path);
            string root = Slashes(folder).TrimEnd('\\') + "\\";
            return root.Length > 1 && path.Length > root.Length && path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? path.Substring(root.Length) : path;
        }

        /// <summary>The file a type names, on this computer; empty when it is not there.</summary>
        public static string Locate(string stored, string folder)
        {
            if (LightFileParts.IsSeveral(stored))
            {
                var parts = LightFileParts.Split(stored).Select(p => Locate(p, folder)).ToList();
                return parts.Contains("") ? "" : LightFileParts.Join(parts);   // a part of the light would be too little
            }
            stored = Slashes(stored);
            if (stored.Length == 0) return "";
            bool full = stored[0] == '\\' || (stored.Length > 1 && stored[1] == ':');
            if (!full && string.IsNullOrWhiteSpace(folder)) return "";
            try
            {
                string path = stored.Replace('\\', Path.DirectorySeparatorChar);
                if (!full) path = Path.Combine(folder.Trim(), path);
                return File.Exists(path) ? path : "";
            }
            catch (ArgumentException) { return ""; }                      // typed by hand, no path at all
        }

        /// <summary>A turn as the plugin knows it: a value typed by hand that is none of them counts as 0.</summary>
        public static int ToTurn(int deg) => deg == 90 || deg == 180 || deg == 270 ? deg : 0;

        static readonly string PartsSeparator = " " + LightFileParts.Separator + " ";

        static string Slashes(string path) => (path ?? "").Trim().Replace('/', '\\');

        /// <summary>Whether the type already says what <paramref name="chosen"/> does.</summary>
        public bool Says(LuminaireTypeMapping chosen, string folder) =>
            string.Equals(Slashes(Stored), ToStored(chosen.PhotometricFilePath, folder), StringComparison.OrdinalIgnoreCase) && TurnDeg == chosen.PhotometryTurnDeg;
    }

    /// <summary>How the light files chosen in LightCalcs and those on the types in the model compare.</summary>
    public class TypeLightFileCheck
    {
        /// <summary>Types with a chosen file and none in the model.</summary>
        public List<string> NotSaved { get; } = new List<string>();

        /// <summary>Types whose file or turn in the model is another one.</summary>
        public List<string> Different { get; } = new List<string>();

        /// <summary>Of <see cref="Different"/>, those whose file in the model is on this computer.</summary>
        public List<string> CanTake { get; } = new List<string>();

        /// <summary>Types without a chosen file that name one in the model which is not on this computer.</summary>
        public List<string> NotFound { get; } = new List<string>();
        int _same;

        /// <param name="listed">The types in the list, with what is chosen for them.</param>
        /// <param name="onTypes">What the model says. Types of links only are left out: they cannot be written.</param>
        public static TypeLightFileCheck Of(IEnumerable<LuminaireTypeMapping> listed, IEnumerable<TypeLightFile> onTypes, string folder)
        {
            var check = new TypeLightFileCheck();
            Dictionary<string, TypeLightFile> model = onTypes.Where(t => t.IsInOpenModel).GroupBy(t => t.TypeKey).ToDictionary(g => g.Key, g => g.First());
            foreach (LuminaireTypeMapping m in listed)
            {
                if (!model.TryGetValue(m.TypeKey, out TypeLightFile t)) continue;
                bool chosen = !string.IsNullOrWhiteSpace(m.PhotometricFilePath);
                if (!chosen) { if (t.Stored.Length > 0 && t.FilePath.Length == 0) check.NotFound.Add(m.TypeKey); }
                else if (t.Stored.Length == 0) check.NotSaved.Add(m.TypeKey);
                else if (t.Says(m, folder)) check._same++;
                // The same file under another name, as when the folder was linked later: only the text is old
                else if (t.TurnDeg == m.PhotometryTurnDeg && string.Equals(t.FilePath, m.PhotometricFilePath, StringComparison.OrdinalIgnoreCase)) check.NotSaved.Add(m.TypeKey);
                else
                {
                    check.Different.Add(m.TypeKey);
                    if (t.FilePath.Length > 0) check.CanTake.Add(m.TypeKey);
                }
            }
            return check;
        }

        public bool CanSave => NotSaved.Count + Different.Count > 0;

        /// <summary>One line for the Luminaires page.</summary>
        public string Text
        {
            get
            {
                var parts = new List<string>();
                if (NotSaved.Count > 0) parts.Add($"Not saved in Revit yet: {NotSaved.Count} type(s)");
                if (Different.Count > 0) parts.Add($"Another light file or turn in Revit: '{string.Join("; ", Different)}'");
                if (NotFound.Count > 0) parts.Add($"The light file in Revit is not on this computer, link the folder it is in: '{string.Join("; ", NotFound)}'");
                if (parts.Count > 0) return string.Join(". ", parts);
                return _same > 0 ? "Saved in Revit. New choices are saved by themselves"
                    : "Saves the file and its data as parameters of the type, for schedules and for others who open this project";
            }
        }
    }
}
