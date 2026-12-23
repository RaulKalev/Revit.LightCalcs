using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using LightCalcs.Photometry;

namespace LightCalcs.Report
{
    /// <summary>One light file of the luminaire library: what the file says about the product. Values it does not give stay empty.</summary>
    public sealed class LibraryLuminaire
    {
        public string FilePath { get; private set; } = "";
        public string FileName { get; private set; } = "";

        /// <summary>The file's folder inside the library; empty for the library's own folder.</summary>
        public string Subfolder { get; private set; } = "";
        public string Name { get; private set; } = "";
        public string Manufacturer { get; private set; } = "";
        public string ArticleNumber { get; private set; } = "";
        public string ColorTemperature { get; private set; } = "";
        public double? FluxLm { get; private set; }
        public double? PowerW { get; private set; }
        public double? Efficacy { get; private set; }

        /// <summary>Why the file cannot be used, or null.</summary>
        public string Problem { get; private set; }

        /// <summary>Other files of the folder with the very same content; the list shows them as this one.</summary>
        public IReadOnlyList<string> Copies { get; internal set; } = new string[0];

        /// <summary>Whether <paramref name="path"/> is this file or one of its copies.</summary>
        public bool IsFile(string path) => string.Equals(FilePath, path, StringComparison.OrdinalIgnoreCase) || Copies.Contains(path, StringComparer.OrdinalIgnoreCase);

        internal string ContentHash { get; private set; } = "";
        string _search = "";
        int _rootLength;

        internal static LibraryLuminaire Of(string root, string path)
        {
            LuminaireArticle a = LuminaireArticle.OfFile(path, PhotometryLibrary.Read(path), false);
            string folder = Path.GetDirectoryName(path) ?? "";
            root = root.TrimEnd('\\', '/');
            var l = new LibraryLuminaire
            {
                FilePath = path,
                FileName = Path.GetFileName(path),
                Subfolder = folder.Length > root.Length ? folder.Substring(root.Length).Trim('\\', '/') : "",
                Name = a.Name, Manufacturer = a.Manufacturer, ArticleNumber = a.ArticleNumber, ColorTemperature = a.ColorTemperature,
                FluxLm = a.FluxLm, PowerW = a.PowerW, Efficacy = a.Efficacy,
                Problem = a.Photometry.Problem,
                ContentHash = a.Photometry.Problem == null ? Hash(path) : ""
            };
            l._rootLength = root.Length;
            l._search = string.Join("\n", l.Name, l.Manufacturer, l.ArticleNumber, l.Subfolder, l.FileName);
            return l;
        }

        static string Hash(string path)
        {
            try
            {
                using (SHA256 sha = SHA256.Create())
                using (FileStream s = File.OpenRead(path)) return Convert.ToBase64String(sha.ComputeHash(s));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return ""; }       // then it is a file of its own
        }

        /// <summary>Whether every word of <paramref name="search"/> is in the name, manufacturer, article number, folder or file name (also of a copy).</summary>
        public bool Matches(string search, string manufacturer) =>
            (string.IsNullOrEmpty(manufacturer) || string.Equals(Manufacturer, manufacturer, StringComparison.OrdinalIgnoreCase)) &&
            (search ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .All(w => _search.IndexOf(w, StringComparison.CurrentCultureIgnoreCase) >= 0 || Copies.Any(c => c.IndexOf(w, Math.Min(_rootLength, c.Length), StringComparison.CurrentCultureIgnoreCase) >= 0));
    }

    /// <summary>
    /// The luminaire library: the light files (IES, LDT) in a folder the user chose, with its subfolders. The files are only read.
    /// Revit-free.
    /// </summary>
    public static class LuminaireLibrary
    {
        /// <summary>Folders deeper than this are not looked into (links in a folder can lead back to it).</summary>
        const int MaxDepth = 12;

        sealed class Entry { public long Length; public DateTime WrittenUtc; public string Root; public LibraryLuminaire Luminaire; }

        // Read files, so that opening the library again takes no time
        static readonly ConcurrentDictionary<string, Entry> Known = new ConcurrentDictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Reads every light file under <paramref name="folder"/>, in name order. Files with the same content are listed once (makers'
        /// packages hold the same file in several folders). Files that cannot be used are in the list with their problem. Reports how many of how many files are read.
        /// </summary>
        public static List<LibraryLuminaire> Read(string folder, CancellationToken cancel, Action<int, int> progress = null)
        {
            var extensions = new HashSet<string>(PhotometricFileReaders.CreateDefault().Readers.SelectMany(r => r.FileExtensions), StringComparer.OrdinalIgnoreCase);
            List<string> files = Files(folder, extensions, cancel);
            var read = new LibraryLuminaire[files.Count];
            int done = 0;
            Parallel.For(0, files.Count, new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount - 1)) }, i =>
            {
                read[i] = One(folder, files[i]);
                progress?.Invoke(Interlocked.Increment(ref done), files.Count);
            });
            var once = new List<LibraryLuminaire>();
            foreach (IGrouping<string, LibraryLuminaire> same in read.GroupBy(l => l.ContentHash.Length > 0 ? l.ContentHash : l.FilePath))
            {
                List<LibraryLuminaire> copies = same.OrderBy(l => l.FilePath, StringComparer.OrdinalIgnoreCase).ToList();
                copies[0].Copies = copies.Skip(1).Select(l => l.FilePath).ToArray();
                once.Add(copies[0]);
            }
            return once.OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(l => l.FilePath, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static LibraryLuminaire One(string root, string path)
        {
            long length = -1;
            DateTime written = default;
            try { var info = new FileInfo(path); length = info.Length; written = info.LastWriteTimeUtc; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }        // reading it gives the reason
            if (length >= 0 && Known.TryGetValue(path, out Entry e) && e.Length == length && e.WrittenUtc == written && e.Root == root) return e.Luminaire;
            LibraryLuminaire l = LibraryLuminaire.Of(root, path);
            // A file that another program holds may open the next time
            if (length >= 0 && l.Problem == null) Known[path] = new Entry { Length = length, WrittenUtc = written, Root = root, Luminaire = l };
            return l;
        }

        static List<string> Files(string folder, HashSet<string> extensions, CancellationToken cancel)
        {
            var files = new List<string>();
            void Look(string dir, int depth)
            {
                cancel.ThrowIfCancellationRequested();
                string[] here, below;
                try { here = Directory.GetFiles(dir); below = Directory.GetDirectories(dir); }
                catch (Exception ex) when (depth > 0 && (ex is IOException || ex is UnauthorizedAccessException)) { return; }   // a folder the user may not open
                files.AddRange(here.Where(f => extensions.Contains(Path.GetExtension(f))));
                if (depth < MaxDepth) foreach (string d in below) Look(d, depth + 1);
            }
            Look(folder, 0);
            return files;
        }

        /// <summary>The data sheet of one light file: what the report's luminaire page has, with the lamp flux, sizes and UGR, in the words of <paramref name="words"/> (null = English).</summary>
        public static List<KeyValuePair<string, string>> Sheet(LuminaireArticle a, ReportText words = null)
        {
            ReportText t = words ?? new ReportText(ReportLanguage.English);
            bool et = t.Language == ReportLanguage.Estonian;
            List<KeyValuePair<string, string>> items = ReportBuilder.ArticleItems(a, t, true);
            PhotometricData d = a.Photometry?.Result?.Data;
            if (d == null) return items;
            CultureInfo inv = CultureInfo.InvariantCulture;
            void Put(string before, string key, string value)
            {
                int i = before == null ? -1 : items.FindIndex(x => x.Key == before);
                items.Insert(i < 0 ? items.Count : i, new KeyValuePair<string, string>(key, value));
            }
            double lamps = d.RatedLumensPerLamp * d.LampCount;
            if (!d.IsAbsolute && lamps > 0) Put(t.LuminaireFlux, et ? "Lampide valgusvoog Φ" : "Lamp flux Φ", lamps.ToString("0", inv) + " lm");
            string Mm(double m) => (m * 1000).ToString("0", inv);
            if (d.HousingLengthM > 0)
                Put(t.LuminousOpening, et ? "Mõõdud" : "Size", (d.HousingWidthM > 0 ? Mm(d.HousingLengthM) + " × " + Mm(d.HousingWidthM) : "Ø " + Mm(d.HousingLengthM))
                    + (d.HousingHeightM > 0 ? " × " + Mm(d.HousingHeightM) : "") + " mm");
            if (a.StandardGlare() is double ugr) Put(t.LightFile, "UGR (4H × 8H, 70/50/20 %)", ugr <= Compute.GlareRating.Lowest ? "≤ 10" : ugr.ToString("0.0", inv));
            return items;
        }
    }
}
