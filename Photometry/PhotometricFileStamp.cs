using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace LightCalcs.Photometry
{
    /// <summary>
    /// A short hash of a photometric file's content, so an area's results become outdated when the file is edited but
    /// not when it is only copied or touched. The hash is kept until the file's size or write time changes, because the
    /// area status is asked for often.
    /// </summary>
    public static class PhotometricFileStamp
    {
        public const string Missing = "missing";

        sealed class Entry { public long Length; public DateTime WrittenUtc; public string Hash; }

        static readonly ConcurrentDictionary<string, Entry> Cache = new ConcurrentDictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The stamp of the file at <paramref name="path"/>; "" without a path, "missing" when it cannot be read. Never throws.</summary>
        public static string Of(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            if (LightFileParts.IsSeveral(path))
            {
                var stamps = LightFileParts.Split(path).Select(Of).ToList();
                return stamps.Contains(Missing) ? Missing : string.Join("+", stamps);
            }
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return Missing;
                if (Cache.TryGetValue(path, out Entry e) && e.Length == info.Length && e.WrittenUtc == info.LastWriteTimeUtc) return e.Hash;

                string hash;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (SHA256 sha = SHA256.Create())
                    hash = string.Concat(sha.ComputeHash(stream).Take(12).Select(b => b.ToString("x2")));
                Cache[path] = new Entry { Length = info.Length, WrittenUtc = info.LastWriteTimeUtc, Hash = hash };
                return hash;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException ||
                                       ex is NotSupportedException || ex is System.Security.SecurityException)
            {
                return Missing;
            }
        }
    }
}
