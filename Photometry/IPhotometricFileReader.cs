using System.Collections.Generic;
using System.IO;

namespace LightCalcs.Photometry
{
    /// <summary>
    /// Reads one photometric file format into <see cref="PhotometricData"/>. Implementations (IES LM-63, EULUMDAT)
    /// must be Revit- and UI-free, keep no state between calls, and throw (any exception) when the file cannot be
    /// read; <see cref="PhotometricFileReaders.Read"/> turns that into a result. None exist yet.
    /// </summary>
    public interface IPhotometricFileReader
    {
        /// <summary>The format this reader reads; written to <see cref="PhotometricData.SourceFormat"/>.</summary>
        PhotometricFormat Format { get; }

        /// <summary>File extensions it reads, with the dot, lower case (".ies").</summary>
        IReadOnlyList<string> FileExtensions { get; }

        /// <summary>Reads the whole file from <paramref name="stream"/>; <paramref name="fileName"/> is for messages and <see cref="PhotometricData.FileName"/>.</summary>
        PhotometricData Read(Stream stream, string fileName);
    }
}
