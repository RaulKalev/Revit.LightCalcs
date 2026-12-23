using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Report;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>One area with an emergency and a normal calculation: what each keeps, and what they share.</summary>
    public class LightingSwitchTests
    {
        static LuminaireTypeGroup Type(string key, int id) => new LuminaireTypeGroup
        {
            TypeKey = key + " : T", FamilyName = key, TypeName = "T",
            Mapping = new LuminaireTypeMapping { TypeKey = key + " : T" },
            Instances = new List<LuminaireInstance> { new LuminaireInstance { ElementId = id, Position = new Vec3(id, 2, 2.8), FacingDirection = new Vec3(0, 0, -1) } }
        };

        static AnalysisArea Area()
        {
            var a = new AnalysisArea
            {
                Name = "Area 1",
                BoundaryRooms = { new RoomPolygon { Name = "Room 1", Vertices = new List<Vec2> { new Vec2(0, 0), new Vec2(6, 0), new Vec2(6, 4), new Vec2(0, 4) } } },
                LuminaireGroups = { Type("Exit", 1), Type("Panel", 3) }
            };
            a.LuminaireGroups[1].Mapping.IsLeftOut = true;
            a.MaintenanceFactor = 0.7;
            Calculate(a, "e1");
            return a;
        }

        static void Calculate(AnalysisArea a, string job)
        {
            a.LastJobId = job;
            a.LastRunUtc = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
            a.ResultFingerprint = AreaFingerprint.Compute(a);
        }

        static string Used(AnalysisArea a) => string.Join(",", a.LuminaireGroups.Where(g => g.Mapping?.IsLeftOut != true).Select(g => g.FamilyName));

        [Fact]
        public void EachLightingKeepsItsTypesGridFactorAndResults()
        {
            AnalysisArea a = Area();
            a.SwitchTo(CalculationMode.Normal);
            // Seen for the first time: the types emergency lighting leaves out, no factor (the emergency one includes the battery), no results
            Assert.Equal("Panel", Used(a));
            Assert.Null(a.MaintenanceFactor);
            Assert.Equal(AreaResultStatus.NotCalculated, a.ResultStatus);

            a.Settings.ReceiverHeightM = 0.8;
            a.MaintenanceFactor = 0.8;
            Calculate(a, "n1");

            a.SwitchTo(CalculationMode.Emergency);
            Assert.Equal("Exit", Used(a));
            Assert.Equal(0, a.Settings.ReceiverHeightM);
            Assert.Equal(0.7, a.MaintenanceFactor);
            Assert.Equal("e1", a.LastJobId);
            Assert.Equal(AreaResultStatus.Current, a.ResultStatus);

            a.SwitchTo(CalculationMode.Normal);
            Assert.Equal("Panel", Used(a));
            Assert.Equal(0.8, a.Settings.ReceiverHeightM);
            Assert.Equal(0.8, a.MaintenanceFactor);
            Assert.Equal("n1", a.LastJobId);
            Assert.Equal(AreaResultStatus.Current, a.ResultStatus);
        }

        [Fact]
        public void ASharedChangeOutdatesBoth_AnOwnOneOnlyItsLighting()
        {
            AnalysisArea a = Area();
            a.SwitchTo(CalculationMode.Normal);
            Calculate(a, "n1");

            a.Normal.WallReflectance = 0.3;
            Assert.Equal(AreaResultStatus.Outdated, a.ResultStatus);
            Assert.Equal(AreaResultStatus.Current, a.In(CalculationMode.Emergency).ResultStatus);

            a.LuminaireGroups[0].Instances[0].Position = new Vec3(2, 2, 2.8);
            Assert.Equal(AreaResultStatus.Outdated, a.In(CalculationMode.Emergency).ResultStatus);
        }

        [Fact]
        public void ALightingThatWasOnlyLookedAtIsNotKept()
        {
            AnalysisArea a = Area();
            Assert.Equal(new[] { CalculationMode.Emergency }, a.Lightings);
            a.SwitchTo(CalculationMode.Normal);
            Assert.Equal(new[] { CalculationMode.Emergency, CalculationMode.Normal }, a.Lightings);
            a.SwitchTo(CalculationMode.Emergency);
            Assert.Null(a.Other);

            // Entered values and zones count as set up
            a.SwitchTo(CalculationMode.Normal);
            a.Normal.RequiredAverageLx = 500;
            a.SwitchTo(CalculationMode.Emergency);
            Assert.Equal(CalculationMode.Normal, a.Other.Mode);

            var fresh = new AnalysisArea();
            fresh.SwitchTo(CalculationMode.Normal);
            Assert.Null(fresh.Other);
        }

        [Fact]
        public void TheOtherLightingStartsWithTheOtherTypes_AndKeepsTheUsersTicks()
        {
            // Nothing told apart: every type in both
            AnalysisArea a = Area();
            a.LuminaireGroups[1].Mapping.IsLeftOut = false;
            a.SwitchTo(CalculationMode.Normal);
            Assert.Equal("Exit,Panel", Used(a));

            // A luminaire that serves both, ticked by the user, stays ticked, and so do ticks without a calculation
            a = Area();
            a.LastJobId = "";
            a.MaintenanceFactor = null;
            a.SwitchTo(CalculationMode.Normal);
            Assert.Equal("Panel", Used(a));
            a.LuminaireGroups[0].Mapping.IsLeftOut = false;
            a.SwitchTo(CalculationMode.Emergency);
            Assert.Equal("Exit", Used(a));
            a.SwitchTo(CalculationMode.Normal);
            Assert.Equal("Exit,Panel", Used(a));
        }

        [Fact]
        public void EmergencyLightingStartsOnTheFloor_NotAtTheDeskHeight()
        {
            // An area set up for normal lighting before anything was done for the emergency one
            var a = new AnalysisArea();
            a.SwitchTo(CalculationMode.Normal);
            a.Settings.ReceiverHeightM = 0.75;
            a.SwitchTo(CalculationMode.Emergency);
            Assert.Equal(0, a.Settings.ReceiverHeightM);

            // Looking at it does not add a calculation, and the normal one has its height back
            a.SwitchTo(CalculationMode.Normal);
            Assert.Equal(0.75, a.Settings.ReceiverHeightM);
            Assert.Null(a.Other);

            // A height the user chose for it is kept
            a.SwitchTo(CalculationMode.Emergency);
            a.Settings.ReceiverHeightM = 0.02;
            a.SwitchTo(CalculationMode.Normal);
            a.SwitchTo(CalculationMode.Emergency);
            Assert.Equal(0.02, a.Settings.ReceiverHeightM);
        }

        [Fact]
        public void In_LeavesTheAreaAlone_AndKeepsBothLightings()
        {
            AnalysisArea a = Area();
            a.SwitchTo(CalculationMode.Normal);
            AnalysisArea e = a.In(CalculationMode.Emergency);
            Assert.Equal("Exit", Used(e));
            Assert.Equal("Panel", Used(a));
            Assert.Equal(CalculationMode.Normal, a.Mode);
            Assert.NotNull(e.Other);
            Assert.Equal(2, new HashSet<string> { e.KeyOf(e.Mode), a.KeyOf(a.Mode) }.Count);
            Assert.Same(a, a.In(CalculationMode.Normal));
        }

        [Fact]
        public void BothSurviveTheProjectFile_AndADuplicateHasNoResults()
        {
            AnalysisArea a = Area();
            a.SwitchTo(CalculationMode.Normal);
            a.MaintenanceFactor = 0.8;
            Calculate(a, "n1");
            var p = new LightCalcsProject();
            p.Areas.Add(a);
            p = ProjectStore.Deserialize(ProjectStore.Serialize(p));
            p.Normalise();
            AnalysisArea b = p.Areas[0].In(CalculationMode.Emergency);
            Assert.Equal("Exit", Used(b));
            Assert.Equal(0.7, b.MaintenanceFactor);
            Assert.Equal(AreaResultStatus.Current, b.ResultStatus);
            Assert.Equal(AreaResultStatus.Current, p.Areas[0].ResultStatus);

            AnalysisArea copy = a.CloneAsNew("Copy");
            Assert.Equal("Exit", Used(copy.In(CalculationMode.Emergency)));
            Assert.False(copy.HasResults || copy.In(CalculationMode.Emergency).HasResults);
            Assert.Equal("e1", a.Other.LastJobId);
        }

        [Fact]
        public void ANewTypeTakesItsTickFromAreasWithTheSameLighting()
        {
            var p = new LightCalcsProject();
            AnalysisArea a = Area();
            p.Areas.Add(new AnalysisArea { Name = "Area 2" });
            p.Areas.Add(a);
            p.ActiveAreaId = p.Areas[0].Id;
            var library = new List<LuminaireTypeMapping> { new LuminaireTypeMapping { TypeKey = "Old : T", IsLeftOut = true } };
            bool LeftOut(string key) => p.KnownMappings(library).Single(m => m.TypeKey == key).IsLeftOut;
            Assert.True(LeftOut("Panel : T"));
            Assert.False(LeftOut("Old : T"));

            p.Areas[0].SwitchTo(CalculationMode.Normal);
            Assert.False(LeftOut("Panel : T"));
            Assert.True(LeftOut("Exit : T"));       // told apart in the emergency area
            a.SwitchTo(CalculationMode.Normal);
            a.LuminaireGroups[0].Mapping.IsLeftOut = true;
            a.SwitchTo(CalculationMode.Emergency);
            Assert.True(LeftOut("Exit : T"));
        }

        [Fact]
        public void FilesFromBefore_KeepTheirLightingAndResults()
        {
            LightCalcsProject p = ProjectStore.Deserialize("{\"Areas\":[{\"Id\":\"a\",\"Mode\":1,\"MaintenanceFactor\":0.8,\"LastJobId\":\"j\"}," +
                "{\"Id\":\"b\",\"Mode\":1,\"Other\":{\"Mode\":1}},{\"Id\":\"c\",\"Other\":{\"Mode\":1,\"Settings\":null,\"LeftOutTypes\":null,\"MaintenanceFactor\":7}}]}");
            p.Normalise();
            Assert.Null(p.Areas[0].Other);
            Assert.Equal("a", p.Areas[0].KeyOf(CalculationMode.Normal));
            Assert.Null(p.Areas[1].Other);
            p.Areas[2].SwitchTo(CalculationMode.Normal);
            Assert.Null(p.Areas[2].MaintenanceFactor);
        }

        [Theory]
        [InlineData(ReportLanguage.English, "Area 1 – emergency lighting", "Area 1 – normal lighting")]
        [InlineData(ReportLanguage.Estonian, "Area 1 – avariivalgustus", "Area 1 – tavavalgustus")]
        public void TheReportNamesTheLighting_AndListsALuminaireOnce(ReportLanguage language, string emergency, string normal)
        {
            ReportAreaData Data(CalculationMode mode)
            {
                RoomPolygon room = Area().BoundaryRooms[0];
                bool n = mode == CalculationMode.Normal;
                return new ReportAreaData
                {
                    AreaId = "a" + (n ? AnalysisArea.NormalKeySuffix : ""), AreaName = "Area 1", Lighting = mode, Mode = mode, LevelName = "L1",
                    Input = new CalculationJobInput
                    {
                        Mode = mode, Normal = n ? new NormalLighting() : null, Rooms = { room },
                        Sources = { new ComputeSource { ElementId = 1, Position = new Vec3(1, 2, 2.8), TypeName = "Both", Mapping = new LuminaireTypeMapping() } }
                    },
                    Output = new CalculationJobOutput
                    {
                        Engine = n ? RoomLightingEngine.EngineId : "direct", Rooms = { room }, Quantities = new List<ResultQuantity> { ResultQuantity.Illuminance },
                        Results = { new ReceiverResult { RoomIndex = 0, Position = new Vec3(1, 1, 0), Values = new[] { 5.0 } }, new ReceiverResult { ReceiverIndex = 1, RoomIndex = 0, Position = new Vec3(2, 1, 0), Values = new[] { 4.0 } } }
                    }
                };
            }
            foreach (ReportLayout layout in new[] { ReportLayout.RoomByRoom, ReportLayout.ByArea })
            {
                ReportDocument d = ReportBuilder.Build(new ReportRequest
                {
                    Options = new ReportOptions { Language = language, Layout = layout },
                    Areas = { Data(CalculationMode.Emergency), Data(CalculationMode.Normal) }
                }).Document;
                List<string> headings = d.Blocks.OfType<HeadingBlock>().Select(h => h.Text).ToList();
                Assert.Contains(headings, h => h.Contains(emergency));
                Assert.Contains(headings, h => h.Contains(normal));
                if (layout == ReportLayout.ByArea) continue;
                KeyValueBlock totals = d.Blocks.OfType<KeyValueBlock>().First(k => k.Items.Any(i => i.Key == new ReportText(language).TotalPower));
                Assert.Equal("1", totals.Items.First(i => i.Key == new ReportText(language).Luminaires).Value);
            }
        }
    }
}
