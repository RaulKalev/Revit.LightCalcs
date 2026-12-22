using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LightCalcs.Photometry
{
    /// <summary>How reading a photometric file ended. Append-only.</summary>
    public enum PhotometricReadStatus
    {
        /// <summary>Read, and <see cref="PhotometricData.Validate"/> found no problems.</summary>
        Ok = 0,
        /// <summary>No reader for the file's extension.</summary>
        UnsupportedFormat = 1,
        /// <summary>The reader threw: the file could not be read.</summary>
        ReadFailed = 2,
        /// <summary>The reader returned data whose shape is inconsistent (see <see cref="PhotometricReadResult.Problems"/>).</summary>
        Invalid = 3
    }

    /// <summary>The outcome of <see cref="PhotometricFileReaders.Read"/>: data only when <see cref="Status"/> is Ok.</summary>
    public class PhotometricReadResult
    {
        public PhotometricReadStatus Status { get; set; }

        /// <summary>The data; null unless <see cref="Status"/> is <see cref="PhotometricReadStatus.Ok"/>.</summary>
        public PhotometricData Data { get; set; }

        /// <summary>One sentence for the user; empty when Ok.</summary>
        public string Message { get; set; } = "";

        /// <summary>What <see cref="PhotometricData.Validate"/> reported, for <see cref="PhotometricReadStatus.Invalid"/>.</summary>
        public List<string> Problems { get; set; } = new List<string>();

        public bool Succeeded => Status == PhotometricReadStatus.Ok;
    }

    /// <summary>
    /// The photometric file readers the plugin knows, chosen by file extension. <see cref="CreateDefault"/> is the
    /// one place that lists them. Any other file type reads as <see cref="PhotometricReadStatus.UnsupportedFormat"/>
    /// with a clear message. Revit- and UI-free.
    /// </summary>
    public class PhotometricFileReaders
    {
        private readonly List<IPhotometricFileReader> _readers = new List<IPhotometricFileReader>();

        /// <summary>The plugin's readers: IES LM-63 (.ies) and EULUMDAT (.ldt).</summary>
        public static PhotometricFileReaders CreateDefault()
        {
            var readers = new PhotometricFileReaders();
            readers.Register(new IesReader());
            readers.Register(new EulumdatReader());
            return readers;
        }

        /// <summary>The registered readers, in registration order.</summary>
        public IReadOnlyList<IPhotometricFileReader> Readers => _readers;

        /// <summary>Adds a reader; a later reader for the same extension does not replace an earlier one.</summary>
        public void Register(IPhotometricFileReader reader)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));
            _readers.Add(reader);
        }

        /// <summary>The reader for <paramref name="fileName"/>'s extension (case-insensitive), or null.</summary>
        public IPhotometricFileReader FindFor(string fileName)
        {
            string ext = Extension(fileName);
            if (ext.Length == 0) return null;
            return _readers.FirstOrDefault(r => r.FileExtensions != null &&
                r.FileExtensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>
        /// Reads <paramref name="stream"/> with the reader for <paramref name="fileName"/>'s extension. Never throws for
        /// an unknown format or an unreadable file: the result says what happened.
        /// </summary>
        public PhotometricReadResult Read(Stream stream, string fileName)
        {
            string name = fileName ?? "";
            IPhotometricFileReader reader = FindFor(name);
            if (reader == null)
            {
                string ext = Extension(name);
                return new PhotometricReadResult
                {
                    Status = PhotometricReadStatus.UnsupportedFormat,
                    Message = ext.Length == 0
                        ? $"'{FileNameOnly(name)}' has no file extension, so its photometric format is not known."
                        : $"Photometric files of type '{ext}' are not supported."
                };
            }

            PhotometricData data;
            try
            {
                data = reader.Read(stream, name);
            }
            catch (Exception ex)
            {
                return new PhotometricReadResult
                {
                    Status = PhotometricReadStatus.ReadFailed,
                    Message = $"'{FileNameOnly(name)}' could not be read: {ex.Message}"
                };
            }

            List<string> problems = data == null ? new List<string> { "The reader returned no data." } : data.Validate();
            if (problems.Count > 0)
                return new PhotometricReadResult
                {
                    Status = PhotometricReadStatus.Invalid,
                    Message = $"'{FileNameOnly(name)}' does not hold a consistent light distribution: {problems[0]}",
                    Problems = problems
                };

            data.SourceFormat = reader.Format;
            if (string.IsNullOrEmpty(data.FileName)) data.FileName = FileNameOnly(name);
            return new PhotometricReadResult { Status = PhotometricReadStatus.Ok, Data = data };
        }

        static string FileNameOnly(string fileName)
        {
            // Split by hand: paths are Windows paths, also where the tests run on Linux
            string name = fileName ?? "";
            return name.Substring(name.LastIndexOfAny(new[] { '\\', '/' }) + 1);
        }

        static string Extension(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return "";
            try { return (Path.GetExtension(fileName) ?? "").ToLowerInvariant(); }
            catch (ArgumentException) { return ""; }
        }
    }
}
