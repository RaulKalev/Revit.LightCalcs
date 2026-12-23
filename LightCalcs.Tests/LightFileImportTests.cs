using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using LightCalcs.Report;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>Bringing downloaded light files into the library.</summary>
    public sealed class LightFileImportTests : IDisposable
    {
        static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "Data", name);
        readonly string _root = Path.Combine(Path.GetTempPath(), "LightCalcsImport_" + Guid.NewGuid().ToString("N"));
        readonly List<string> _problems = new();
        string Library => Path.Combine(_root, "library");
        string Downloads => Path.Combine(_root, "downloads");

        public LightFileImportTests()
        {
            Directory.CreateDirectory(Library);
            Directory.CreateDirectory(Downloads);
        }

        public void Dispose() => Directory.Delete(_root, true);

        string Zip(string name, params (string Entry, string Text)[] entries)
        {
            string path = Path.Combine(Downloads, name);
            using ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach ((string entry, string text) in entries)
                using (var w = new StreamWriter(zip.CreateEntry(entry).Open())) w.Write(text);
            return path;
        }

        /// <summary>An LDT file of the given maker, product and article number.</summary>
        static string Ldt(string maker, string product, string article)
        {
            string[] lines = File.ReadAllText(Data("LC-TEST-A.ldt")).Replace("\r\n", "\n").Split('\n');
            (lines[0], lines[8], lines[9]) = (maker, product, article);
            return string.Join("\r\n", lines);
        }

        List<LibraryLuminaire> Read() => LuminaireLibrary.Read(Library, CancellationToken.None);
        LightFileImportResult Add(params string[] paths) => LightFileImport.Add(LightFileImport.Find(paths, _problems), Library, Read());
        string[] Files() => Directory.GetFiles(Library, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Library, f).Replace('\\', '/')).OrderBy(f => f, StringComparer.Ordinal).ToArray();

        [Fact]
        public void APackagesLightFile_GoesUnchangedToTheMakersFolder_NamedAfterTheProduct()
        {
            string text = Ldt("Glamox", "C21-S1500 LED 3100", "223572");
            LightFileImportResult r = Add(Zip("6qpb6.zip", ("data/223572.ldt", text), ("data/", ""), ("readme.txt", "x")));
            Assert.Equal(new[] { "Glamox/Glamox C21-S1500 LED 3100.ldt" }, Files());
            Assert.Equal(text, File.ReadAllText(Assert.Single(r.Added)));
            Assert.Empty(_problems.Concat(r.Problems));
            Assert.Equal("Glamox", Read().Single().Manufacturer);
        }

        [Fact]
        public void AMakerThatSaysExportFrom_GetsAFolderWithoutIt()
        {
            Add(Zip("a.zip", ("1.ldt", Ldt("Export from Glamox AS", "C21", "1"))));
            Assert.Equal(new[] { "Glamox AS/Glamox AS C21.ldt" }, Files());
        }

        [Fact]
        public void TheSameContent_IsAddedOnce_WhereverItIsInTheLibrary()
        {
            string mine = Path.Combine(Library, "mine.ldt");
            File.WriteAllText(mine, Ldt("Glamox", "C21", "1"));
            LightFileImportResult r = Add(Zip("a.zip", ("1.ldt", Ldt("Glamox", "C21", "1")), ("copy/1.ldt", Ldt("Glamox", "C21", "1"))));
            Assert.Empty(r.Added);
            Assert.Equal(new[] { mine }, r.Present);
            Assert.Equal(new[] { "mine.ldt" }, Files());
        }

        [Fact]
        public void AnotherProductOfTheSameName_GetsItsArticleNumber_AndNothingIsReplaced()
        {
            string[] texts = { Ldt("Maker", "Lamp", "100"), Ldt("Maker", "Lamp", "200"), Ldt("Maker", "Lamp", "200") + "\r\n" };
            foreach (string t in texts) Add(Zip(Guid.NewGuid() + ".zip", ("x.LDT", t)));
            Assert.Equal(new[] { "Maker/Maker Lamp 200 - 2.ldt", "Maker/Maker Lamp 200.ldt", "Maker/Maker Lamp.ldt" }, Files());
            Assert.Equal(texts.OrderBy(t => t), Files().Select(f => File.ReadAllText(Path.Combine(Library, f))).OrderBy(t => t));
        }

        [Fact]
        public void NamesInAFile_CannotLeadOutOfTheLibrary()
        {
            Add(Zip("evil.zip", ("../../out.ldt", Ldt("..", "../../a|b:c", ""))));
            Assert.Equal(new[] { "a b c.ldt" }, Files().Select(f => f.Split("/").Last().TrimStart('.', ' ')));
            Assert.Empty(Directory.GetFiles(_root));
        }

        [Fact]
        public void WhatCannotBeUsed_IsSaid_AndNotAdded()
        {
            string bad = Path.Combine(Downloads, "bad.ldt"), text = Path.Combine(Downloads, "a.txt"), broken = Path.Combine(Downloads, "broken.zip");
            foreach (string p in new[] { bad, text, broken }) File.WriteAllText(p, "not a light file");
            LightFileImportResult r = Add(bad, text, broken, Zip("empty.zip", ("a.pdf", "x")));
            Assert.Empty(Files());
            Assert.Single(r.Problems);
            Assert.Equal(3, _problems.Count);
        }

        [Fact]
        public void OnlyDownloadsSinceTheUserWentToTheWeb_AreOffered()
        {
            DateTime since = DateTime.UtcNow.AddMinutes(-1);
            string old = Path.Combine(Downloads, "old.ldt"), fresh = Path.Combine(Downloads, "new.ldt");
            foreach (string p in new[] { old, fresh, Path.Combine(Downloads, "new.ldt.crdownload"), Path.Combine(Downloads, "a.pdf") }) File.WriteAllText(p, "x");
            File.WriteAllText(Path.Combine(Downloads, "begun.zip"), "");
            File.SetCreationTimeUtc(old, since.AddDays(-1));
            File.SetLastWriteTimeUtc(old, since.AddDays(-1));
            string[] found = LightFileImport.NewIn(Downloads, since).Select(f => f.Name).ToArray();
            Assert.Contains("new.ldt", found);
            Assert.DoesNotContain(found, f => f != "new.ldt" && f != "old.ldt");      // Linux keeps no settable creation time
            Assert.Empty(LightFileImport.NewIn(Path.Combine(_root, "none"), since));
        }

        [Fact]
        public void TheWebSearch_TakesWhatIsTyped()
        {
            Assert.EndsWith("?ft=C21%20%26%20LED", LightFileImport.SearchPage(" C21 & LED "));
            Assert.Equal("https://luminaires.dialux.com/en", LightFileImport.SearchPage(""));
        }
    }
}
