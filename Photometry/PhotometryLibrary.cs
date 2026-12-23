using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;

namespace LightCalcs.Photometry
{
    /// <summary>A photometric file as read: the reader's result and, when it succeeded, the distribution. Shared between callers: do not change it.</summary>
    public sealed class LoadedPhotometry
    {
        public PhotometricReadResult Result { get; internal set; }

        /// <summary>The distribution; null when the file could not be used.</summary>
        public LightDistribution Distribution { get; internal set; }

        /// <summary>Why the file cannot be used (one sentence), or null.</summary>
        public string Problem => Distribution != null ? null : Result.Message;
    }

    /// <summary>
    /// Loads photometric files by path for the engine, the Run checklist and the Luminaires page. A file is read again
    /// only when its content changes (<see cref="PhotometricFileStamp"/>). Never throws; thread-safe.
    /// </summary>
    public static class PhotometryLibrary
    {
        sealed class Entry { public string Stamp; public LoadedPhotometry Photometry; }

        static readonly ConcurrentDictionary<string, Entry> Cache = new ConcurrentDictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        static readonly PhotometricFileReaders Readers = PhotometricFileReaders.CreateDefault();

        public static LoadedPhotometry Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return Failed(PhotometricReadStatus.ReadFailed, "No photometric file is chosen.");
            string stamp = PhotometricFileStamp.Of(path);
            if (LightFileParts.IsSeveral(path)) return LoadParts(path, stamp);
            if (stamp == PhotometricFileStamp.Missing)
                return Failed(PhotometricReadStatus.ReadFailed, $"'{path}' cannot be found or opened.");
            if (Cache.TryGetValue(path, out Entry e) && e.Stamp == stamp) return e.Photometry;

            LoadedPhotometry loaded = Read(path, out bool opened);
            if (opened) Cache[path] = new Entry { Stamp = stamp, Photometry = loaded };
            return loaded;
        }

        /// <summary>The light of a luminaire's parts together (<see cref="LightFileParts"/>).</summary>
        static LoadedPhotometry LoadParts(string path, string stamp)
        {
            if (Cache.TryGetValue(path, out Entry e) && e.Stamp == stamp) return e.Photometry;
            var parts = LightFileParts.Split(path).Select(Load).ToList();
            if (parts.Count == 0) return Load("");
            LoadedPhotometry unusable = parts.FirstOrDefault(p => p.Problem != null);
            if (unusable != null) return unusable;
            PhotometricData all = LightFileParts.Combine(parts.Select(p => p.Result.Data).ToList(), out string problem);
            if (all == null) return Failed(PhotometricReadStatus.ReadFailed, problem);
            var loaded = new LoadedPhotometry { Result = new PhotometricReadResult { Status = parts[0].Result.Status, Data = all }, Distribution = new LightDistribution(all) };
            Cache[path] = new Entry { Stamp = stamp, Photometry = loaded };
            return loaded;
        }

        /// <summary>Reads a file without keeping it, for going through many. Never throws.</summary>
        public static LoadedPhotometry Read(string path) => Read(path, out _);

        /// <summary>Reads a light file's content that is not on the disk; the extension of <paramref name="name"/> tells its format. Never throws.</summary>
        public static LoadedPhotometry Read(Stream content, string name) => Of(Readers.Read(content, name));

        static LoadedPhotometry Of(PhotometricReadResult r) => new LoadedPhotometry { Result = r, Distribution = r.Succeeded ? new LightDistribution(r.Data) : null };

        static LoadedPhotometry Read(string path, out bool opened)
        {
            opened = false;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    PhotometricReadResult r = Readers.Read(stream, path);
                    opened = true;
                    return Of(r);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                return Failed(PhotometricReadStatus.ReadFailed, $"'{path}' could not be read: {ex.Message}");
            }
        }

        static LoadedPhotometry Failed(PhotometricReadStatus status, string message) =>
            new LoadedPhotometry { Result = new PhotometricReadResult { Status = status, Message = message } };
    }
}
