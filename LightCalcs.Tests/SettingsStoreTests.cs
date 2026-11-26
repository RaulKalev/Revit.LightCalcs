using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using LightCalcs.Domain;
using LightCalcs.IO;
using Xunit;

namespace LightCalcs.Tests
{
    public class SettingsStoreTests
    {
        static LightCalcsProject WithWallTypes(params WallTypeInfo[] types)
        {
            var p = new LightCalcsProject();
            p.Areas.Add(new AnalysisArea { Name = "A", WallGroups = types.Select(t => new WallLineGroup { WallType = t }).ToList() });
            return p;
        }

        [Fact]
        public void WallTypes_SurviveTheRoundTripAsCatalogEntries()
        {
            // Regression: the wall type came back as the default for every group
            LightCalcsProject p = WithWallTypes(WallTypeCatalog.All[2], WallTypeCatalog.All[WallTypeCatalog.All.Count - 1]);
            LightCalcsProject back = ProjectStore.Deserialize(ProjectStore.Serialize(p));
            Assert.Same(WallTypeCatalog.All[2], back.Areas[0].WallGroups[0].WallType);
            Assert.Same(WallTypeCatalog.All[WallTypeCatalog.All.Count - 1], back.Areas[0].WallGroups[1].WallType);
        }

        [Fact]
        public void UnknownWallTypeKey_TakesTheDefaultType()
        {
            // A key this version does not know (e.g. a removed catalog entry) reads as the default solid wall
            string json = "{\"Areas\":[{\"WallGroups\":[{\"WallType\":{\"Key\":\"concrete_200\",\"StcRating\":55}}]}]}";
            LightCalcsProject back = ProjectStore.Deserialize(json);
            Assert.Same(WallTypeCatalog.Default, back.Areas[0].WallGroups[0].WallType);
        }

        [Fact]
        public void UserSettings_RoundTripTheDefaultsAndTypeMappings()
        {
            var s = new PluginSettings
            {
                AnalysisSettings = new AnalysisSettings { LuminaireCategoryName = "OST_LightingDevices", GroupParameterName = "Circuit", GridSpacingM = 0.25 },
                LuminaireMappings = new List<LuminaireTypeMapping> { new LuminaireTypeMapping { TypeKey = "F : T", Mounting = MountingType.WallMounted } }
            };
            string json = JsonConvert.SerializeObject(s, SettingsStore.JsonSettings);
            var back = JsonConvert.DeserializeObject<PluginSettings>(json, SettingsStore.JsonSettings);
            Assert.Equal("OST_LightingDevices", back.AnalysisSettings.LuminaireCategoryName);
            Assert.Equal("Circuit", back.AnalysisSettings.GroupParameterName);
            Assert.Equal(0.25, back.AnalysisSettings.GridSpacingM);
            Assert.Equal(MountingType.WallMounted, back.LuminaireMappings.Single().Mounting);
            Assert.DoesNotContain("Rt60", json, System.StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Noise", json);

            // Settings written by older versions with fields that no longer exist still load
            var old = JsonConvert.DeserializeObject<PluginSettings>(
                "{\"AnalysisSettings\":{\"RT60ByBand\":[1,1,1,1,1,1,1],\"Occupants\":3,\"GridSpacingM\":2}}", SettingsStore.JsonSettings);
            Assert.Equal(2, old.AnalysisSettings.GridSpacingM);
        }
    }
}
