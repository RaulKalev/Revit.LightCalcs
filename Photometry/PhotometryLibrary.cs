using System;
using System.Collections.Concurrent;
using System.IO;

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
            if (stamp == PhotometricFileStamp.Missing)
                return Failed(PhotometricReadStatus.ReadFailed, $"'{path}' cannot be found or opened.");
            if (Cache.TryGetValue(path, out Entry e) && e.Stamp == stamp) return e.Photometry;

            LoadedPhotometry loaded = Read(path, out bool opened);
            if (opened) Cache[path] = new Entry { Stamp = stamp, Photometry = loaded };
            return loaded;
        }

        /// <summary>Reads a file without keeping it, for going through many. Never throws.</summary>
        public static LoadedPhotometry Read(string path) => Read(path, out _);

        static LoadedPhotometry Read(string path, out bool opened)
        {
            opened = false;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    PhotometricReadResult r = Readers.Read(stream, path);
                    opened = true;
                    return new LoadedPhotometry { Result = r, Distribution = r.Succeeded ? new LightDistribution(r.Data) : null };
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
