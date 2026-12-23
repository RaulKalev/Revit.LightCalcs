using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LightCalcs.Photometry;
using LightCalcs.Report;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>Reading the folder of light files and what is shown of each.</summary>
    public sealed class LuminaireLibraryTests : IDisposable
    {
        static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "Data", name);
        readonly string _root = Path.Combine(Path.GetTempPath(), "LightCalcsLibrary_" + Guid.NewGuid().ToString("N"));

        public LuminaireLibraryTests()
        {
            Directory.CreateDirectory(Path.Combine(_root, "Maker", "Deep"));
            File.Copy(Data("LC-TEST-A.ldt"), Path.Combine(_root, "a.ldt"));
            File.Copy(Data("LC-TEST-B.ldt"), Path.Combine(_root, "Maker", "Deep", "B.LDT"));
            File.Copy(Data("LC-TEST-C.ies"), Path.Combine(_root, "Maker", "c.ies"));
            File.WriteAllText(Path.Combine(_root, "broken.ldt"), "not a light file");
            File.WriteAllText(Path.Combine(_root, "notes.txt"), "x");
        }

        public void Dispose() => Directory.Delete(_root, true);

        List<LibraryLuminaire> Read(Action<int, int>? progress = null) => LuminaireLibrary.Read(_root + Path.DirectorySeparatorChar, CancellationToken.None, progress);

        [Fact]
        public void ReadsEveryLightFile_AlsoInSubfolders_AndShowsTheOnesItCannotUse()
        {
            int most = 0, total = 0;
            List<LibraryLuminaire> all = Read((n, of) => { lock (this) { most = Math.Max(most, n); total = of; } });
            Assert.Equal((4, 4, 4), (all.Count, most, total));
            LibraryLuminaire b = all.Single(l => l.FileName == "B.LDT");
            Assert.Equal(Path.Combine("Maker", "Deep"), b.Subfolder);
            Assert.Null(b.Problem);
            Assert.True(b.FluxLm > 0 && b.PowerW > 0 && Math.Abs(b.Efficacy!.Value - b.FluxLm.Value / b.PowerW.Value) < 1e-9);
            LibraryLuminaire broken = all.Single(l => l.FileName == "broken.ldt");
            Assert.Equal("broken", broken.Name);
            Assert.Null(broken.FluxLm);
            Assert.NotEmpty(broken.Problem!);
        }

        [Fact]
        public void FilesWithTheSameContent_AreListedOnce_AndFoundByEitherFolder()
        {
            string copy = Path.Combine(_root, "Maker", "same.ldt");
            File.Copy(Path.Combine(_root, "a.ldt"), copy);
            LibraryLuminaire a = Read().Single(l => l.IsFile(copy));
            Assert.Equal(Path.Combine(_root, "a.ldt"), a.FilePath);
            Assert.Equal(new[] { copy }, a.Copies);
            Assert.True(a.Matches("same.ldt", ""));
            Assert.False(a.Matches("LightCalcsLibrary_", ""));      // the library's own folder is not searched
            File.Delete(copy);
            Assert.Empty(Read().Single(l => l.FileName == "a.ldt").Copies);
        }

        [Fact]
        public void AChangedFileIsReadAgain()
        {
            Assert.NotNull(Read().Single(l => l.FileName == "broken.ldt").Problem);
            string a = Path.Combine(_root, "a.ldt");
            string before = Read().Single(l => l.FilePath == a).Name;
            string[] lines = File.ReadAllLines(a);
            lines[8] = "Another name";
            File.WriteAllLines(a, lines);
            File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddMinutes(1));
            Assert.NotEqual("Another name", before);
            Assert.Equal("Another name", Read().Single(l => l.FilePath == a).Name);
        }

        [Fact]
        public void SearchLooksForEveryWord_InAnyField()
        {
            LibraryLuminaire b = Read().Single(l => l.FileName == "B.LDT");
            Assert.True(b.Matches("", ""));
            Assert.True(b.Matches("deep b.ldt", b.Manufacturer.ToLowerInvariant()));
            Assert.False(b.Matches("deep nothing", ""));
            Assert.False(b.Matches("", "Somebody else"));
        }

        [Fact]
        public void AMissingFolderAndStopping_AreTold()
        {
            Assert.ThrowsAny<IOException>(() => LuminaireLibrary.Read(Path.Combine(_root, "none"), CancellationToken.None));
            Assert.ThrowsAny<OperationCanceledException>(() => LuminaireLibrary.Read(_root, new CancellationToken(true)));
        }

        [Fact]
        public void Sheet_HasWhatTheFileSays_AndTheSizes()
        {
            string a = Path.Combine(_root, "a.ldt");
            string[] lines = File.ReadAllLines(a);
            (lines[12], lines[13], lines[14]) = ("170", "0", "65");
            File.WriteAllLines(a, lines);
            LoadedPhotometry p = PhotometryLibrary.Read(a);
            Dictionary<string, string> sheet = LuminaireLibrary.Sheet(LuminaireArticle.OfFile(a, p, true)).ToDictionary(x => x.Key, x => x.Value);
            Assert.Equal("Ø 170 × 65 mm", sheet["Size"]);
            Assert.Equal("a.ldt", sheet["Photometric file"]);
            Assert.EndsWith(" lm", sheet["Luminous flux Φ"]);
            Assert.Contains(sheet.Keys, k => k.StartsWith("UGR"));

            // The name of the field is no article number
            string[] unnumbered = File.ReadAllLines(a);
            unnumbered[9] = "luminaire number";
            string u = Path.Combine(_root, "u.ldt");
            File.WriteAllLines(u, unnumbered);
            Assert.Equal("", LuminaireArticle.OfFile(u, PhotometryLibrary.Read(u), false).ArticleNumber);

            // A size that is no number is left out; the file stays usable
            lines[12] = "about 170";
            File.WriteAllLines(a, lines);
            Assert.Null(PhotometryLibrary.Read(a).Problem);
            Assert.Equal(0, PhotometryLibrary.Read(a).Result.Data.HousingLengthM);
        }
    }
}
