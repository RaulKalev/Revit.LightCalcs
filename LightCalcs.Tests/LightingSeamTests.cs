using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Photometry;
using LightCalcs.Report;
using LightCalcs.Visualization;
using Newtonsoft.Json;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>
    /// The extension points for the lighting work: photometric data and readers, the luminaire type's photometric
    /// file, the sources an engine receives, calculation zones and mode, and an illuminance field flowing through the
    /// drawing, statistics and report code. Data and seams only: nothing here calculates light.
    /// </summary>
    public class LightingSeamTests
    {
        // ---------------------------------------------------------------------------
        // Photometric data
        // ---------------------------------------------------------------------------

        /// <summary>Two C-planes × three γ angles of made-up intensities (shape only).</summary>
        static PhotometricData TwoByThree() => new PhotometricData
        {
            CPlaneAnglesDeg = { 0, 90 },
            GammaAnglesDeg = { 0, 45, 90 },
            Intensities = { new List<double> { 100, 80, 10 }, new List<double> { 100, 70, 5 } },
            RatedLumensPerLamp = 1000,
            Symmetry = PhotometricSymmetry.AboutBothPlanes
        };

        [Fact]
        public void PhotometricData_Defaults_AndValidShape()
        {
            var d = new PhotometricData();
            Assert.Equal(PhotometricFormat.Unknown, d.SourceFormat);
            Assert.Equal(IntensityUnit.Candela, d.Unit);
            Assert.Equal(1, d.LampCount);
            Assert.Equal("", d.FileName);
            Assert.Empty(d.Metadata);
            Assert.NotEmpty(d.Validate());          // no angles, no intensities

            Assert.Empty(TwoByThree().Validate());
        }

        [Fact]
        public void PhotometricData_Validate_ReportsShapeProblems()
        {
            var rows = TwoByThree(); rows.Intensities.RemoveAt(1);
            Assert.Contains(rows.Validate(), p => p.Contains("1 intensity rows for 2 C-planes"));

            var cols = TwoByThree(); cols.Intensities[0].RemoveAt(2);
            Assert.Contains(cols.Validate(), p => p.Contains("row 0 has 2 values for 3 gamma angles"));

            var order = TwoByThree(); order.GammaAnglesDeg = new List<double> { 0, 90, 45 };
            Assert.Contains(order.Validate(), p => p.Contains("Gamma angles are not ascending"));

            var range = TwoByThree(); range.GammaAnglesDeg = new List<double> { 0, 45, 190 };
            Assert.Contains(range.Validate(), p => p.Contains("outside 0–180"));

            var negative = TwoByThree(); negative.Intensities[1][1] = -1;
            Assert.Contains(negative.Validate(), p => p.Contains("row 1 value 1"));

            var lamps = TwoByThree(); lamps.LampCount = 0;
            Assert.Contains(lamps.Validate(), p => p.Contains("Lamp count"));
        }

        [Fact]
        public void PhotometricData_JsonRoundTrip()
        {
            PhotometricData d = TwoByThree();
            d.SourceFormat = PhotometricFormat.Eulumdat;
            d.Unit = IntensityUnit.CandelaPerKilolumen;
            d.FileName = "exit.ldt";
            d.Metadata["MANUFAC"] = "Example";
            var back = JsonConvert.DeserializeObject<PhotometricData>(JsonConvert.SerializeObject(d),
                new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace });
            Assert.Equal(d.CPlaneAnglesDeg, back.CPlaneAnglesDeg);
            Assert.Equal(d.GammaAnglesDeg, back.GammaAnglesDeg);
            Assert.Equal(d.Intensities[1], back.Intensities[1]);
            Assert.Equal(PhotometricFormat.Eulumdat, back.SourceFormat);
            Assert.Equal(IntensityUnit.CandelaPerKilolumen, back.Unit);
            Assert.Equal(PhotometricSymmetry.AboutBothPlanes, back.Symmetry);
            Assert.Equal("Example", back.Metadata["MANUFAC"]);
            Assert.Empty(back.Validate());
        }

        // ---------------------------------------------------------------------------
        // Reader registry
        // ---------------------------------------------------------------------------

        [Fact]
        public void DefaultReaders_AreNone_AndEveryFileIsNotSupportedYet()
        {
            PhotometricFileReaders readers = PhotometricFileReaders.CreateDefault();
            Assert.Empty(readers.Readers);
            foreach (string name in new[] { "exit.ies", "EXIT.LDT", @"C:\lib\downlight.ies" })
            {
                PhotometricReadResult r = readers.Read(new MemoryStream(Encoding.ASCII.GetBytes("IESNA:LM-63-2002")), name);
                Assert.Equal(PhotometricReadStatus.UnsupportedFormat, r.Status);
                Assert.False(r.Succeeded);
                Assert.Null(r.Data);
                Assert.Contains("not supported yet", r.Message);
            }
            Assert.Contains("no file extension", readers.Read(Stream.Null, "README").Message);
            Assert.Equal(PhotometricReadStatus.UnsupportedFormat, readers.Read(Stream.Null, null).Status);
            Assert.Null(readers.FindFor("exit.ies"));
        }

        /// <summary>A test-only reader that returns fixed data or throws; it parses nothing.</summary>
        sealed class FixedReader : IPhotometricFileReader
        {
            readonly Func<PhotometricData> _make;
            public FixedReader(Func<PhotometricData> make) { _make = make; }
            public PhotometricFormat Format => PhotometricFormat.Ies;
            public IReadOnlyList<string> FileExtensions => new[] { ".ies" };
            public PhotometricData Read(Stream stream, string fileName) => _make();
        }

        [Fact]
        public void Registry_ChoosesByExtension_AndTurnsFailuresIntoResults()
        {
            var ok = new PhotometricFileReaders();
            ok.Register(new FixedReader(TwoByThree));
            Assert.NotNull(ok.FindFor(@"C:\lib\Exit.IES"));
            Assert.Null(ok.FindFor("exit.ldt"));
            PhotometricReadResult r = ok.Read(Stream.Null, @"C:\lib\exit.ies");
            Assert.True(r.Succeeded);
            Assert.Equal(PhotometricFormat.Ies, r.Data.SourceFormat);
            Assert.Equal("exit.ies", r.Data.FileName);
            Assert.Equal(PhotometricReadStatus.UnsupportedFormat, ok.Read(Stream.Null, "exit.ldt").Status);

            var throws = new PhotometricFileReaders();
            throws.Register(new FixedReader(() => throw new InvalidDataException("bad header")));
            PhotometricReadResult t = throws.Read(Stream.Null, "exit.ies");
            Assert.Equal(PhotometricReadStatus.ReadFailed, t.Status);
            Assert.Contains("bad header", t.Message);

            var invalid = new PhotometricFileReaders();
            invalid.Register(new FixedReader(() => new PhotometricData()));
            PhotometricReadResult i = invalid.Read(Stream.Null, "exit.ies");
            Assert.Equal(PhotometricReadStatus.Invalid, i.Status);
            Assert.Null(i.Data);
            Assert.NotEmpty(i.Problems);

            Assert.Throws<ArgumentNullException>(() => ok.Register(null));
        }

        // ---------------------------------------------------------------------------
        // Luminaire type: photometric file reference, sources
        // ---------------------------------------------------------------------------

        static AnalysisArea AreaWithOneLuminaire()
        {
            var area = new AnalysisArea { Name = "Corridor" };
            area.BoundaryRooms.Add(new RoomPolygon { Name = "B", Vertices = { new Vec2(0, 0), new Vec2(10, 0), new Vec2(10, 2), new Vec2(0, 2) } });
            area.LuminaireGroups.Add(new LuminaireTypeGroup
            {
                TypeKey = "Exit : 3W", FamilyName = "Exit", TypeName = "3W",
                Mapping = new LuminaireTypeMapping { TypeKey = "Exit : 3W", PhotometricFilePath = @"C:\lib\exit.ldt" },
                Instances = { new LuminaireInstance { ElementId = 5, TypeKey = "Exit : 3W", Position = new Vec3(5, 1, 2.6) } }
            });
            return area;
        }

        [Fact]
        public void TypeMapping_PhotometricFile_DefaultsEmpty_RoundTrips_AndIsFingerprinted()
        {
            Assert.Equal("", new LuminaireTypeMapping().PhotometricFilePath);

            var p = new LightCalcsProject { ProjectKey = "K" };
            p.Areas.Add(AreaWithOneLuminaire());
            LightCalcsProject q = ProjectStore.Deserialize(ProjectStore.Serialize(p));
            q.Normalise();
            Assert.Equal(@"C:\lib\exit.ldt", q.Areas[0].LuminaireGroups[0].Mapping.PhotometricFilePath);

            // The user's type library (settings.json) keeps it too
            var settings = new PluginSettings { LuminaireMappings = { new LuminaireTypeMapping { TypeKey = "T", PhotometricFilePath = "a.ies" } } };
            var s = JsonConvert.DeserializeObject<PluginSettings>(JsonConvert.SerializeObject(settings, SettingsStore.JsonSettings), SettingsStore.JsonSettings);
            Assert.Equal("a.ies", s.LuminaireMappings.Single().PhotometricFilePath);

            // A mapping written without the field (or with null) reads as empty
            var old = JsonConvert.DeserializeObject<LuminaireTypeMapping>("{\"TypeKey\":\"T\",\"Mounting\":1,\"PhotometricFilePath\":null}", SettingsStore.JsonSettings);
            Assert.Equal("", old.PhotometricFilePath);
            Assert.Equal(MountingType.WallMounted, old.Mounting);

            AnalysisArea a = AreaWithOneLuminaire();
            string f = AreaFingerprint.Compute(a);
            AnalysisArea other = a.DeepCopy();
            other.LuminaireGroups[0].Mapping.PhotometricFilePath = @"C:\lib\exit2.ldt";
            Assert.NotEqual(f, AreaFingerprint.Compute(other));
            Assert.Equal(f, AreaFingerprint.Compute(a));      // the copy shares nothing
        }

        [Fact]
        public void BuildSource_CarriesWhatAnEngineNeeds()
        {
            var mapping = new LuminaireTypeMapping { TypeKey = "Exit : 3W", Mounting = MountingType.WallMounted, PhotometricFilePath = "exit.ldt" };
            var inst = new LuminaireInstance
            {
                ElementId = 9, Position = new Vec3(1, 2, 3.4), FacingDirection = new Vec3(0, 1, 0),
                LevelName = "Level 2", LevelElevationM = 3.5, Group = "B"
            };
            ComputeSource s = JobInputBuilder.BuildSource(inst, mapping, "Exit : 3W");
            Assert.Equal(inst.Position, s.Position);
            Assert.Equal(new Vec3(0, 1, 0), s.FacingDirection);
            Assert.Equal(90.0, s.RotationDeg.Value, 9);
            Assert.Same(mapping, s.Mapping);
            Assert.Equal("exit.ldt", s.Mapping.PhotometricFilePath);
            Assert.Equal(9, s.ElementId);
            Assert.Equal("Exit : 3W", s.TypeName);
            Assert.Equal("Level 2", s.LevelName);
            Assert.Equal(3.5, s.LevelElevationM);
            Assert.Equal("B", s.Group);

            // Ceiling: faces down; the rotation of the family in plan is still passed on, or null when it has none
            mapping.Mounting = MountingType.Ceiling;
            ComputeSource down = JobInputBuilder.BuildSource(inst, mapping, "");
            Assert.Equal(new Vec3(0, 0, -1), down.FacingDirection);
            Assert.Equal(90.0, down.RotationDeg.Value, 9);
            inst.FacingDirection = new Vec3(0, 0, -1);
            Assert.Null(JobInputBuilder.BuildSource(inst, mapping, "").RotationDeg);
            Assert.NotNull(JobInputBuilder.BuildSource(inst, null, null).Mapping);
        }

        // ---------------------------------------------------------------------------
        // Calculation zones and mode
        // ---------------------------------------------------------------------------

        static CalculationZone Route() => new CalculationZone
        {
            Name = "Route 1", Kind = ZoneKind.EscapeRoute, WidthM = 1.2, Source = "Traced",
            CentreLine = { new Vec2(0.5, 1), new Vec2(9.5, 1) }
        };

        static CalculationZone OpenArea() => new CalculationZone
        {
            Name = "Lobby", Kind = ZoneKind.OpenArea,
            Outline = { new Vec2(0, 0), new Vec2(4, 0), new Vec2(4, 2), new Vec2(0, 2) }
        };

        [Fact]
        public void Zones_AndMode_Defaults_AreAppendOnlyIntegers()
        {
            var a = new AnalysisArea();
            Assert.Empty(a.Zones);
            Assert.Equal(CalculationMode.Emergency, a.Mode);
            Assert.Equal(0, (int)CalculationMode.Emergency);
            Assert.Equal(1, (int)CalculationMode.Normal);
            Assert.Equal(new[] { 0, 1, 2, 3 }, new[] { ZoneKind.General, ZoneKind.EscapeRoute, ZoneKind.OpenArea, ZoneKind.HighRiskTaskArea }.Select(k => (int)k));

            var z = new CalculationZone();
            Assert.Equal(ZoneKind.General, z.Kind);
            Assert.False(string.IsNullOrEmpty(z.Id));
            Assert.Empty(z.Outline);
            Assert.Empty(z.CentreLine);
            Assert.Equal(0, z.WidthM);
        }

        [Fact]
        public void Zones_AndMode_RoundTrip_AndAreCopied()
        {
            AnalysisArea a = AreaWithOneLuminaire();
            a.Mode = CalculationMode.Normal;
            a.Zones.Add(Route());
            a.Zones.Add(OpenArea());
            var p = new LightCalcsProject { ProjectKey = "K" };
            p.Areas.Add(a);

            LightCalcsProject q = ProjectStore.Deserialize(ProjectStore.Serialize(p));
            q.Normalise();
            AnalysisArea b = q.Areas[0];
            Assert.Equal(CalculationMode.Normal, b.Mode);
            Assert.Equal(2, b.Zones.Count);
            Assert.Equal(ZoneKind.EscapeRoute, b.Zones[0].Kind);
            Assert.Equal(a.Zones[0].Id, b.Zones[0].Id);
            Assert.Equal(new Vec2(9.5, 1), b.Zones[0].CentreLine[1]);
            Assert.Equal(1.2, b.Zones[0].WidthM);
            Assert.Equal("Traced", b.Zones[0].Source);
            Assert.Equal(new Vec2(4, 2), b.Zones[1].Outline[2]);
            Assert.Equal(AreaFingerprint.Compute(a), AreaFingerprint.Compute(b));

            // Copies share no zone or point list with the original
            AnalysisArea copy = a.CloneAsNew("Copy");
            Assert.Equal(CalculationMode.Normal, copy.Mode);
            Assert.NotSame(a.Zones, copy.Zones);
            Assert.NotSame(a.Zones[0], copy.Zones[0]);
            copy.Zones[0].CentreLine.Add(new Vec2(9.5, 5));
            copy.Zones[1].Outline[0] = new Vec2(-1, -1);
            Assert.Equal(2, a.Zones[0].CentreLine.Count);
            Assert.Equal(new Vec2(0, 0), a.Zones[1].Outline[0]);
            Assert.Equal(2, a.DeepCopy().Zones.Count);
        }

        [Fact]
        public void Zones_LoadTolerantly_FromOldOrPartialFiles()
        {
            // An area written before zones existed, a zone with nulls and missing fields, and a null entry
            string json = "{\"Areas\":[{\"Id\":\"a1\",\"Name\":\"Old\"}," +
                          "{\"Id\":\"a2\",\"Name\":\"Partial\",\"Mode\":1,\"Zones\":[{\"Kind\":1,\"CentreLine\":null,\"Name\":null,\"WidthM\":-3},null]}]," +
                          "\"SomethingUnknown\":42}";
            LightCalcsProject p = ProjectStore.Deserialize(json);
            p.Normalise();
            Assert.Empty(p.Areas[0].Zones);
            Assert.Equal(CalculationMode.Emergency, p.Areas[0].Mode);
            CalculationZone z = p.Areas[1].Zones.Single();
            Assert.Equal(ZoneKind.EscapeRoute, z.Kind);
            Assert.Empty(z.CentreLine);
            Assert.Empty(z.Outline);
            Assert.Equal("", z.Name);
            Assert.Equal(0, z.WidthM);
            Assert.False(string.IsNullOrEmpty(z.Id));
            Assert.Equal(CalculationMode.Normal, p.Areas[1].Mode);
            AreaFingerprint.Compute(p.Areas[1]);   // does not throw
        }

        [Fact]
        public void Fingerprint_FollowsZoneGeometryAndMode_NotZoneNames()
        {
            AnalysisArea a = AreaWithOneLuminaire();
            string none = AreaFingerprint.Compute(a);
            a.Zones.Add(Route());
            string withRoute = AreaFingerprint.Compute(a);
            Assert.NotEqual(none, withRoute);

            AnalysisArea renamed = a.DeepCopy();
            renamed.Zones[0].Name = "Main route"; renamed.Zones[0].Source = "DWG link";
            Assert.Equal(withRoute, AreaFingerprint.Compute(renamed));

            AnalysisArea wider = a.DeepCopy(); wider.Zones[0].WidthM = 2.0;
            Assert.NotEqual(withRoute, AreaFingerprint.Compute(wider));

            AnalysisArea moved = a.DeepCopy(); moved.Zones[0].CentreLine[1] = new Vec2(9.5, 1.5);
            Assert.NotEqual(withRoute, AreaFingerprint.Compute(moved));

            AnalysisArea kind = a.DeepCopy(); kind.Zones[0].Kind = ZoneKind.General;
            Assert.NotEqual(withRoute, AreaFingerprint.Compute(kind));

            AnalysisArea normal = a.DeepCopy(); normal.Mode = CalculationMode.Normal;
            Assert.NotEqual(withRoute, AreaFingerprint.Compute(normal));
        }

        // ---------------------------------------------------------------------------
        // An illuminance field through the drawing, statistics and report code
        // ---------------------------------------------------------------------------

        /// <summary>
        /// A hand-written TEST FIXTURE in the shape a future lighting engine would return: one 6 × 2 m room on a 1 m
        /// grid with only <see cref="ResultQuantity.Illuminance"/>, values 0.5 … 3.0 lx made up for the test. It is
        /// not a calculation and lives only in the test project.
        /// </summary>
        static ReportAreaData HandWrittenIlluminanceArea()
        {
            var room = new RoomPolygon { Name = "Corridor", Vertices = { new Vec2(0, 0), new Vec2(6, 0), new Vec2(6, 2), new Vec2(0, 2) } };
            var results = new List<ReceiverResult>();
            var receivers = new List<ReceiverPoint>();
            int n = 0;
            for (int x = 0; x < 6; x++)
                for (int y = 0; y < 2; y++)
                {
                    var pos = new Vec3(x + 0.5, y + 0.5, 0);
                    results.Add(new ReceiverResult { ReceiverIndex = n, Position = pos, RoomIndex = 0, Values = new[] { 0.5 + x * 0.5 } });
                    receivers.Add(new ReceiverPoint(pos, n) { RoomIndex = 0 });
                    n++;
                }
            var output = new CalculationJobOutput
            {
                Engine = "hand-written-test-fixture",
                Quantities = new List<ResultQuantity> { ResultQuantity.Illuminance },
                Results = results, ReceiverCount = results.Count,
                Rooms = new List<RoomPolygon> { room }
            };
            output.ComputeSummaries();
            var input = new CalculationJobInput
            {
                AreaId = "e", Rooms = new List<RoomPolygon> { room }, Receivers = receivers,
                Sources = { JobInputBuilder.BuildSource(new LuminaireInstance { ElementId = 1, Position = new Vec3(3, 1, 2.6) }, new LuminaireTypeMapping(), "Exit : 3W") }
            };
            return new ReportAreaData { AreaId = "e", AreaName = "Escape", Input = input, Output = output };
        }

        [Fact]
        public void IlluminanceOnlyOutput_FlowsThroughViewerRevitStatisticsCriteriaAndReport_InLux()
        {
            ReportAreaData area = HandWrittenIlluminanceArea();
            CalculationJobOutput o = area.Output;
            const ResultQuantity E = ResultQuantity.Illuminance;

            // Viewer: range, grid and legend in lx
            double[] vals = o.ValuesOf(E);
            var range = HeatmapMath.ComputeViewerRange(vals, E);
            Assert.True(range.Min >= 0.5 && range.Max <= 3.0);
            HeatmapGrid grid = HeatmapMath.BuildViewerGrid(o.Results, vals, range.Min, range.Max - range.Min, HeatmapMath.ViewerGridSpacing(o.Results));
            Assert.Equal(12, grid.Filled.Count(f => f));
            Assert.Equal(0, grid.Collisions);
            Assert.EndsWith(" lx", HeatmapMath.ViewerLegendLabel(range.Min, range.Max, E));

            // Revit strips: every point drawn once, legend bands and region type names in lx
            FilledRegionPlan plan = HeatmapMath.PlanFilledRegions(o, E, null);
            Assert.Equal(12, plan.Results.Count);
            Assert.All(HeatmapMath.GetLegendBands(plan.MinVal, plan.MaxVal, QuantityRegistry.Get(E)), b => Assert.EndsWith(" lx", b.Label));
            Assert.StartsWith("LightCalcs_E_", HeatmapMath.RegionTypeName(QuantityRegistry.Get(E), plan.MinVal, plan.MaxVal, 0));
            // The display threshold hides points below it (here 1 lx)
            Assert.Equal(10, HeatmapMath.PlanFilledRegions(o, E, 1.0).Results.Count);

            // Statistics
            var stats = RoomStatisticsCalculator.Compute(area.Input, o);
            Assert.Single(stats);
            Assert.Equal(12, stats[0].ReceiverCount);
            Assert.Equal(1, stats[0].LuminaireCount);
            Assert.Equal("Illuminance", ResultSummaryRow.For(o)[0].Label);
            Assert.Equal("0.5 – 3.0 lx", ResultSummaryRow.For(o)[0].Value);

            // Criteria on illuminance (targets made up for the test, not a standard's)
            var req = new ReportRequest
            {
                Areas = { area },
                Criteria = new ReportCriteria { Quantity = E, CheckMinimum = true, MinimumValue = 1.0, CheckMaxToMin = true, MaxToMinLimit = 40 }
            };
            ReportBuildResult built = ReportBuilder.Build(req);
            RoomAssessment assessment = built.Areas.Single().Assessments.Single();
            Assert.Equal(RoomOutcome.Fail, assessment.Outcome);                       // 0.5 lx < 1 lx
            Assert.Equal("≥ 1.0 lx", assessment.Results[0].Target);
            Assert.Equal("0.5 lx", assessment.Results[0].Value);
            Assert.Equal("6 : 1", assessment.Results[1].Value);

            // Report: lux in the summary and statistics, the plan legend, no synthetic notice
            ReportDocument doc = built.Document;
            Assert.DoesNotContain(QuantityRegistry.SyntheticTestLabel, doc.Title);
            TableBlock summary = doc.Blocks.OfType<TableBlock>().First();
            Assert.Contains(summary.Columns, c => c.Header.StartsWith("E lx"));
            Assert.All(doc.Blocks.OfType<FigureBlock>(), f => Assert.Equal("E lx", f.Figure.LegendTitle));
            Assert.NotEmpty(doc.Blocks.OfType<FigureBlock>());
            Assert.Contains(doc.Blocks.OfType<FigureBlock>().First().Figure.Legend, l => l.Label.EndsWith(" lx"));
            Assert.Equal("L1", doc.Blocks.OfType<FigureBlock>().First().Figure.Luminaires.Single().Label);
        }
    }
}
