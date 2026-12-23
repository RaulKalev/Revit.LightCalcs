using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using LightCalcs.Photometry;

namespace LightCalcs.Report
{
    /// <summary>A light file that can be added to the library: a file of its own, or one inside a ZIP package.</summary>
    public sealed class LightFileOffer
    {
        /// <summary>The file's name as it was downloaded, without folders.</summary>
        public string FileName { get; internal set; } = "";
        public string Name { get; internal set; } = "";
        public string Manufacturer { get; internal set; } = "";
        public string ArticleNumber { get; internal set; } = "";

        /// <summary>Why the file cannot be used, or null.</summary>
        public string Problem { get; internal set; }

        internal byte[] Content;
        internal string Hash;
    }

    /// <summary>What became of the offered files.</summary>
    public sealed class LightFileImportResult
    {
        /// <summary>The new files in the library.</summary>
        public List<string> Added { get; } = new List<string>();

        /// <summary>Files the library already had with the same content.</summary>
        public List<string> Present { get; } = new List<string>();

        /// <summary>One sentence for each file that could not be added.</summary>
        public List<string> Problems { get; } = new List<string>();
    }

    /// <summary>
    /// Brings light files from the web into the luminaire library: finds them among downloads (also inside ZIP packages) and copies
    /// them, unchanged, into the maker's subfolder. An existing file is never replaced. Revit- and UI-free.
    /// </summary>
    public static class LightFileImport
    {
        /// <summary>DIAL's public luminaire search, where makers' LDT files can be downloaded. The plugin only opens it in the user's browser.</summary>
        const string Finder = "https://luminaires.dialux.com/en";

        const long MaxFileBytes = 20L * 1024 * 1024, MaxPackageBytes = 500L * 1024 * 1024;
        const int MaxFilesInPackage = 5000, MaxNameLength = 120;

        // Windows' list, also where the tests run on Linux. '|' separates light parts (LightFileParts).
        const string NotInNames = "<>:\"/\\|?*";

        static readonly PhotometricFileReaders Readers = PhotometricFileReaders.CreateDefault();

        /// <summary>The web page that searches makers' luminaires for <paramref name="search"/>; its front page without one.</summary>
        public static string SearchPage(string search) =>
            string.IsNullOrWhiteSpace(search) ? Finder : Finder + "/0/50/search/query/a231?ft=" + Uri.EscapeDataString(search.Trim());

        static bool IsPackage(string path) => string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase);

        /// <summary>Light files and ZIP packages that came straight into <paramref name="folder"/> at or after <paramref name="sinceUtc"/>. Empty when the folder cannot be read.</summary>
        public static List<FileInfo> NewIn(string folder, DateTime sinceUtc)
        {
            try
            {
                // An empty file is one the browser has only begun
                return new DirectoryInfo(folder).GetFiles()
                    .Where(f => (IsPackage(f.Name) || Readers.FindFor(f.Name) != null) && f.Length > 0 && (f.CreationTimeUtc >= sinceUtc || f.LastWriteTimeUtc >= sinceUtc))
                    .OrderBy(f => f.LastWriteTimeUtc).ToList();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) { return new List<FileInfo>(); }
        }

        /// <summary>
        /// The light files among <paramref name="paths"/> and inside the ZIP packages there, each content once. A file or package that cannot be opened
        /// adds a sentence to <paramref name="problems"/>.
        /// </summary>
        public static List<LightFileOffer> Find(IEnumerable<string> paths, List<string> problems)
        {
            var found = new List<LightFileOffer>();
            foreach (string path in paths)
            {
                string name = Path.GetFileName(path);
                try
                {
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        if (IsPackage(path)) FromPackage(stream, name, found, problems);
                        else if (Readers.FindFor(name) == null) problems.Add($"'{name}' is not a light file (IES, LDT) or a ZIP package.");
                        else Take(stream, name, found, problems);
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException || ex is NotSupportedException)
                {
                    problems.Add($"'{name}' could not be read: {ex.Message}");
                }
            }
            return found.GroupBy(o => o.Hash).Select(g => g.First()).ToList();
        }

        static void FromPackage(Stream stream, string package, List<LightFileOffer> found, List<string> problems)
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                List<ZipArchiveEntry> light = zip.Entries.Where(e => e.Name.Length > 0 && Readers.FindFor(e.Name) != null).ToList();
                if (light.Count == 0) problems.Add($"'{package}' has no light files (IES, LDT).");
                if (light.Count > MaxFilesInPackage || light.Sum(e => e.Length) > MaxPackageBytes)
                {
                    problems.Add($"'{package}' is too large. Unpack it and add the files you need.");
                    return;
                }
                foreach (ZipArchiveEntry e in light)
                    using (Stream s = e.Open()) Take(s, e.Name, found, problems);
            }
        }

        static void Take(Stream stream, string name, List<LightFileOffer> found, List<string> problems)
        {
            // Counted while reading: a package can say less than it holds
            var content = new MemoryStream();
            var buffer = new byte[81920];
            for (int n; (n = stream.Read(buffer, 0, buffer.Length)) > 0;)
            {
                content.Write(buffer, 0, n);
                if (content.Length > MaxFileBytes) { problems.Add($"'{name}' is too large for a light file."); return; }
            }
            byte[] bytes = content.ToArray();
            LuminaireArticle a = LuminaireArticle.OfFile(name, PhotometryLibrary.Read(new MemoryStream(bytes), name), false);
            found.Add(new LightFileOffer
            {
                FileName = name, Name = a.Name, Manufacturer = a.Manufacturer, ArticleNumber = a.ArticleNumber, Problem = a.Photometry.Problem,
                Content = bytes, Hash = HashOf(new MemoryStream(bytes))
            });
        }

        internal static string HashOf(Stream s)
        {
            using (SHA256 sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(s));
        }

        /// <summary>Copies the offered files into <paramref name="library"/>, except those that cannot be used or that <paramref name="present"/> (the library as read) already has.</summary>
        public static LightFileImportResult Add(IEnumerable<LightFileOffer> offers, string library, IEnumerable<LibraryLuminaire> present)
        {
            var result = new LightFileImportResult();
            var known = new Dictionary<string, string>();
            foreach (LibraryLuminaire l in present) if (l.ContentHash.Length > 0) known[l.ContentHash] = l.FilePath;
            foreach (LightFileOffer o in offers)
            {
                if (o.Problem != null) { result.Problems.Add(o.Problem); continue; }
                if (known.TryGetValue(o.Hash, out string there) && File.Exists(there)) { result.Present.Add(there); continue; }
                try
                {
                    string folder = Path.Combine(library, Clean(MakerOf(o)));
                    Directory.CreateDirectory(folder);
                    known[o.Hash] = Write(o, folder, result);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                {
                    result.Problems.Add($"'{o.FileName}' could not be added: {ex.Message}");
                }
            }
            return result;
        }

        static string Write(LightFileOffer o, string folder, LightFileImportResult result)
        {
            foreach (string name in Names(o))
            {
                string path = Path.Combine(folder, name);
                if (File.Exists(path))
                {
                    using (FileStream old = File.OpenRead(path)) if (HashOf(old) != o.Hash) continue;
                    result.Present.Add(path);
                    return path;
                }
                using (var s = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) s.Write(o.Content, 0, o.Content.Length);
                result.Added.Add(path);
                return path;
            }
            throw new IOException("The name is taken.");     // not reached: the names go on
        }

        /// <summary>
        /// File names to try in turn: maker and product, as downloads are often only a number; then with the article number; then numbered.
        /// Not "Name (2)", which stands for a second light part.
        /// </summary>
        static IEnumerable<string> Names(LightFileOffer o)
        {
            string extension = Path.GetExtension(o.FileName).ToLowerInvariant();
            string maker = MakerOf(o), product = Clean(o.Name.StartsWith(maker, StringComparison.OrdinalIgnoreCase) ? o.Name : maker + " " + o.Name);
            if (product.Length == 0) product = "Luminaire";
            yield return product + extension;
            string article = Clean(o.ArticleNumber);
            if (article.Length > 0 && product.IndexOf(article, StringComparison.OrdinalIgnoreCase) < 0)
            {
                product += " " + article;
                yield return product + extension;
            }
            for (int n = 2; n < int.MaxValue; n++) yield return product + " - " + n + extension;
        }

        /// <summary>The maker for a folder's name. Glamox' files, for one, say "Export from Glamox AS".</summary>
        static string MakerOf(LightFileOffer o)
        {
            const string export = "Export from ";
            return o.Manufacturer.StartsWith(export, StringComparison.OrdinalIgnoreCase) ? o.Manufacturer.Substring(export.Length) : o.Manufacturer;
        }

        /// <summary>A text as a file or folder name.</summary>
        static string Clean(string text)
        {
            string s = new string((text ?? "").Select(c => c < ' ' || NotInNames.IndexOf(c) >= 0 ? ' ' : c).ToArray());
            s = string.Join(" ", s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
            return (s.Length > MaxNameLength ? s.Substring(0, MaxNameLength) : s).Trim(' ', '.');
        }
    }
}
