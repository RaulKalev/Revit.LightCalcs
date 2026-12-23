using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Photometry;
using LightCalcs.Report;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>The light file kept on a luminaire family type in the model.</summary>
    public class TypeLightFileTests
    {
        const string Folder = @"D:\Dropbox\Valgustifailid";

        static LuminaireTypeMapping Chosen(string type, string path, int turn = 0) => new LuminaireTypeMapping { TypeKey = type, PhotometricFilePath = path, PhotometryTurnDeg = turn };

        [Theory]
        [InlineData(@"D:\Dropbox\Valgustifailid\TM\a.ldt", Folder, @"TM\a.ldt")]
        [InlineData(@"d:\dropbox\valgustifailid\TM\a.ldt", Folder + @"\", @"TM\a.ldt")]
        [InlineData(@"D:\Dropbox\Valgustifailid 2\a.ldt", Folder, @"D:\Dropbox\Valgustifailid 2\a.ldt")]
        [InlineData(@"C:\a.ldt", "", @"C:\a.ldt")]
        [InlineData(@"C:\a.ldt", null, @"C:\a.ldt")]
        public void AFileInTheLinkedFolderIsWrittenFromTheFolderOn(string path, string folder, string stored) =>
            Assert.Equal(stored, TypeLightFile.ToStored(path, folder));

        [Fact]
        public void TheFileIsFoundWhereTheFolderIsOnThisComputer()
        {
            string root = Path.Combine(Path.GetTempPath(), "lc_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "TM"));
            try
            {
                string file = Path.Combine(root, "TM", "a.ldt");
                File.WriteAllText(file, "x");
                Assert.Equal(file, TypeLightFile.Locate(@"TM\a.ldt", root));
                Assert.Equal("", TypeLightFile.Locate(@"TM\b.ldt", root));
                Assert.Equal("", TypeLightFile.Locate(@"TM\a.ldt", ""));      // no folder linked
                Assert.Equal("", TypeLightFile.Locate("", root));
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void TheTypesFileIsUsedOnlyWhereNothingWasChosen()
        {
            var onTypes = new[]
            {
                new TypeLightFile { TypeKey = "F : A", Stored = "a.ldt", FilePath = "/model/a.ldt", TurnDeg = 90 },
                new TypeLightFile { TypeKey = "F : B", Stored = "b.ldt", FilePath = "/model/b.ldt" },
                new TypeLightFile { TypeKey = "F : C", Stored = "c.ldt" }                               // not on this computer
            };
            var area = new AnalysisArea { LuminaireGroups = { new LuminaireTypeGroup { TypeKey = "F : B", Mapping = Chosen("F : B", "/own/b.ldt", 180) } } };
            var project = new LightCalcsProject { ProjectKey = "P", Areas = { area } };
            project.ActiveAreaId = area.Id;

            foreach (List<LuminaireTypeMapping> known in new[] { project.KnownMappings(null, onTypes), LightCalcsProject.Known(project, null, "P", onTypes) })
            {
                LuminaireTypeMapping Of(string key) => known.Single(m => m.TypeKey == key);
                Assert.Equal(("/model/a.ldt", 90), (Of("F : A").PhotometricFilePath, Of("F : A").PhotometryTurnDeg));
                Assert.Equal(("/own/b.ldt", 180), (Of("F : B").PhotometricFilePath, Of("F : B").PhotometryTurnDeg));
                Assert.Equal("", Of("F : C").PhotometricFilePath);
            }
            // A project without areas yet; the library's mounting stays
            var library = new List<LuminaireTypeMapping> { new LuminaireTypeMapping { TypeKey = "F : A", Mounting = MountingType.WallMounted } };
            LuminaireTypeMapping a = LightCalcsProject.Known(null, library, "P", onTypes).Single(m => m.TypeKey == "F : A");
            Assert.Equal(("/model/a.ldt", MountingType.WallMounted), (a.PhotometricFilePath, a.Mounting));
        }

        [Fact]
        public void TheCheckTellsWhatIsNotSavedDifferentOrMissing()
        {
            var onTypes = new[]
            {
                new TypeLightFile { TypeKey = "Same", Stored = @"TM\a.ldt", FilePath = Folder + @"\TM\a.ldt" },
                new TypeLightFile { TypeKey = "None" },
                new TypeLightFile { TypeKey = "Turned", Stored = @"TM\a.ldt", FilePath = Folder + @"\TM\a.ldt", TurnDeg = 90 },
                new TypeLightFile { TypeKey = "Gone", Stored = @"TM\z.ldt" },
                new TypeLightFile { TypeKey = "OldText", Stored = Folder + @"\TM\a.ldt", FilePath = Folder + @"\TM\a.ldt" },
                new TypeLightFile { TypeKey = "Missing", Stored = @"TM\z.ldt" },
                new TypeLightFile { TypeKey = "Linked", Stored = @"TM\z.ldt", IsInOpenModel = false }
            };
            string file = Folder + @"\TM\a.ldt";
            TypeLightFileCheck c = TypeLightFileCheck.Of(new[] { Chosen("Same", file), Chosen("None", file), Chosen("Turned", file), Chosen("Gone", file),
                Chosen("OldText", file), Chosen("Missing", ""), Chosen("Linked", file) }, onTypes, Folder);
            Assert.Equal(new[] { "None", "OldText" }, c.NotSaved);
            Assert.Equal(new[] { "Turned", "Gone" }, c.Different);
            Assert.Equal(new[] { "Turned" }, c.CanTake);
            Assert.Equal(new[] { "Missing" }, c.NotFound);
            Assert.True(c.CanSave);
            Assert.False(TypeLightFileCheck.Of(new[] { Chosen("Same", file) }, onTypes, Folder).CanSave);
        }

        [Fact]
        public void TheParametersNeverChange()
        {
            // Models in use hold these: Revit would take a new GUID, name or kind as another parameter
            Assert.Equal(new[]
            {
                "41e3151b-f19b-452b-9de8-b5fc8b14734c LightCalcs_Valgusfail Text",
                "cc48625e-c39a-4437-bae3-e60f1535988a LightCalcs_Valguse-pööre Integer",
                "a5a0640f-60d8-412f-956f-61c93588f7e9 LightCalcs_Tootja Text",
                "8e069eea-18ea-49ff-b750-0d8f251d583a LightCalcs_Toode Text",
                "d983b55a-fabb-4de2-8918-98ea56578022 LightCalcs_Tootekood Text",
                "017e4dfc-433f-4d94-9aa8-69b392baa01c LightCalcs_Valgusvoog LuminousFlux",
                "37c0cee0-03e9-440d-9b46-12059f10891e LightCalcs_Võimsus Power",
                "54da99bc-63fd-4e57-b704-6afa8332bd40 LightCalcs_Värvsustemperatuur Text"
            }, TypeParameter.All.Select(p => $"{p.Guid} {p.Name} {p.Kind}"));
        }

        [Fact]
        public void TheValuesAreTheFilesAndUnknownOnesAreEmptied()
        {
            string file = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Data"), "*.ldt", SearchOption.AllDirectories).OrderBy(f => f).First();
            LuminaireArticle product = LuminaireArticle.OfFile(file, PhotometryLibrary.Load(file), false);
            Dictionary<TypeParameter, object> v = TypeParameter.ValuesOf(Chosen("A", file, 90), product, "");
            Assert.Equal(TypeParameter.All.Count, v.Count);
            Assert.Equal(90.0, v[TypeParameter.Turn]);
            Assert.Equal(product.FluxLm.Value, v[TypeParameter.Flux]);
            Assert.Equal(product.Name, v[TypeParameter.Product]);

            v = TypeParameter.ValuesOf(Chosen("A", "x.ldt"), LuminaireArticle.OfFile("x.ldt", null, false), "");
            Assert.Equal(0.0, v[TypeParameter.Flux]);
            Assert.Equal(0.0, v[TypeParameter.Power]);
            Assert.Equal("", v[TypeParameter.Manufacturer]);
        }
    }
}
