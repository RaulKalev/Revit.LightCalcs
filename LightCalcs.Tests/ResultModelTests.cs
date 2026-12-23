using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json;
using Xunit;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Report;
using LightCalcs.Visualization;

namespace LightCalcs.Tests
{
    /// <summary>
    /// The domain-neutral result model: the quantity registry, <see cref="CalculationJobOutput"/>'s values and
    /// summaries, the engine seam in <see cref="JobRunner"/> with the plugin's (unavailable) default engine, and the
    /// JSON layout the job files rely on.
    /// </summary>
    public class ResultModelTests
    {
        // ---------------------------------------------------------------------------
        // Registry
        // ---------------------------------------------------------------------------

        [Fact]
        public void Registry_HasEveryEnumValue_WithUniqueSafeKeys()
        {
            foreach (ResultQuantity q in Enum.GetValues(typeof(ResultQuantity)))
            {
                Assert.True(QuantityRegistry.IsRegistered(q), q.ToString());
                QuantityInfo info = QuantityRegistry.Get(q);
                Assert.Equal(q, info.Quantity);
                Assert.Matches("^[A-Za-z0-9_]+$", info.Key);
                Assert.False(string.IsNullOrWhiteSpace(info.Name));
                Assert.False(string.IsNullOrWhiteSpace(info.NameEt));
                Assert.False(string.IsNullOrWhiteSpace(info.ShortName));
                Assert.False(string.IsNullOrWhiteSpace(info.LegendTitle));
                Assert.True(info.MinSpan > 0 && info.HalfSpanWhenFlat > 0, q.ToString());
                Assert.True(QuantityRegistry.TryGetByKey(info.Key.ToLowerInvariant(), out ResultQuantity back));
                Assert.Equal(q, back);
                if (info.HasCategories)
                {
                    Assert.Equal(info.CategoryLimits.Length + 1, info.CategoryNames.Length);
                    Assert.Equal(info.CategoryNames.Length, info.CategoryNamesEt.Length);
                }
            }
            Assert.Equal(QuantityRegistry.All.Count, QuantityRegistry.All.Select(i => i.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal(Enum.GetValues(typeof(ResultQuantity)).Length, QuantityRegistry.All.Count);
            Assert.False(QuantityRegistry.TryGetByKey("nope", out _));
            Assert.Throws<ArgumentOutOfRangeException>(() => QuantityRegistry.Get((ResultQuantity)424242));
        }

        [Fact]
        public void Registry_EnumValuesArePinned_AndTheAcousticOnesAreGone()
        {
            // Persisted as integers (report options, job files): renumbering silently changes stored meaning
            Assert.Equal(0, (int)ResultQuantity.Illuminance);
            Assert.Equal(900, (int)ResultQuantity.SyntheticTest);
            Assert.Equal(1, (int)ResultQuantity.Ugr);
            Assert.Equal(2, (int)ResultQuantity.OutdoorGlare);
            Assert.Equal(new[] { ResultQuantity.Illuminance, ResultQuantity.Ugr, ResultQuantity.OutdoorGlare, ResultQuantity.SyntheticTest },
                Enum.GetValues(typeof(ResultQuantity)).Cast<ResultQuantity>().ToArray());
            // The migration's temporary acoustic numbers (1000+) are not reused and no longer known
            Assert.False(QuantityRegistry.IsRegistered((ResultQuantity)1000));
            Assert.False(QuantityRegistry.TryGetByKey("SPL", out _));
            Assert.False(QuantityRegistry.TryGetByKey("STI", out _));
        }

        [Fact]
        public void Registry_OnlySyntheticTestIsSyntheticData_AndSaysSoEverywhere()
        {
            foreach (QuantityInfo info in QuantityRegistry.All)
                Assert.Equal(info.Quantity == ResultQuantity.SyntheticTest, info.IsSyntheticTestData);
            QuantityInfo t = QuantityRegistry.Get(ResultQuantity.SyntheticTest);
            Assert.Equal("test units", t.Unit);
            Assert.Equal("SYNTHETIC TEST DATA – NOT A LIGHTING RESULT", QuantityRegistry.SyntheticTestLabel);
            Assert.Contains(QuantityRegistry.SyntheticTestLabel, t.Name);
            Assert.Equal(QuantityRegistry.SyntheticTestLabel, t.Title);
            Assert.Equal(QuantityRegistry.SyntheticTestLabel, t.LegendTitle);
            Assert.Contains("test", t.DisplayName, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("test", t.SummaryLabel, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(QuantityRegistry.SyntheticTestLabel, new ReportText(ReportLanguage.English).SyntheticNotice);
            Assert.Equal(QuantityRegistry.SyntheticTestLabelEt, new ReportText(ReportLanguage.Estonian).SyntheticNotice);
            Assert.True(QuantityRegistry.AnySynthetic(new[] { ResultQuantity.Illuminance, ResultQuantity.SyntheticTest }));
            Assert.False(QuantityRegistry.AnySynthetic(new[] { ResultQuantity.Illuminance }));
            Assert.False(QuantityRegistry.AnySynthetic(null));
        }

        [Fact]
        public void Registry_Illuminance_IsLuxWithStandardIsolinesAndNoCategories()
        {
            QuantityInfo e = QuantityRegistry.Get(ResultQuantity.Illuminance);
            Assert.Equal("E", e.Key);
            Assert.Equal("lx", e.Unit);
            Assert.True(e.HasStandardIsolines);
            Assert.Null(e.FixedContourLevels);
            Assert.False(e.HasCategories);
            Assert.Equal(-1, e.CategoryOf(3));
            Assert.Equal("", e.CategoryNameOf(3));
            Assert.True(e.HigherIsBetter);
            Assert.Equal(ResultQuantity.Illuminance, e.ThresholdQuantity);
            Assert.Equal("12.3", e.Format(12.34));
            Assert.Equal("12.3 lx", e.FormatWithUnit(12.34));
            Assert.Equal("–", e.Format(double.NaN));
            Assert.Equal("12,3", e.Format(12.34, new CultureInfo("et-EE")));
            Assert.Equal("Illuminance E (lx)", new ReportText(ReportLanguage.English).ModeName(ResultQuantity.Illuminance));
            Assert.Equal("Valgustustihedus E (lx)", new ReportText(ReportLanguage.Estonian).ModeName(ResultQuantity.Illuminance));
            Assert.Equal("E lx", ReportText.ModeShort(ResultQuantity.Illuminance));
        }

        [Fact]
        public void RegionTypeNames_CarryPrefixKeyAndUnit()
        {
            Assert.Equal("LightCalcs_E_0.5-1.0 lx #2", HeatmapMath.RegionTypeName(QuantityRegistry.Get(ResultQuantity.Illuminance), 0.5, 1.0, 1));
            Assert.Equal("LightCalcs_TEST_40.0-45.0 test units #8", HeatmapMath.RegionTypeName(QuantityRegistry.Get(ResultQuantity.SyntheticTest), 40, 45, 7));
            Assert.True(HeatmapMath.IsPluginRegionType("LightCalcs_E_0.5-1.0 lx #2"));
            Assert.False(HeatmapMath.IsPluginRegionType("SC_SPL_60.0-65.0 dB #1"));   // SoundCalcs' types are left alone
            Assert.False(HeatmapMath.IsPluginRegionType("Solid black"));
            // Only the exact, case-sensitive prefix: a user's or another tool's "LC_…" types are never ours
            Assert.False(HeatmapMath.IsPluginRegionType("LC_E_0.5-1.0 lx #2"));
            Assert.False(HeatmapMath.IsPluginRegionType("LC_Hatch"));
            Assert.False(HeatmapMath.IsPluginRegionType("lightcalcs_E_0.5-1.0 lx #2"));
            Assert.False(HeatmapMath.IsPluginRegionType("LIGHTCALCS_E_0.5-1.0 lx #2"));
            Assert.False(HeatmapMath.IsPluginRegionType("LightCalcs E 0.5-1.0"));
            Assert.False(HeatmapMath.IsPluginRegionType(null));
        }

        // ---------------------------------------------------------------------------
        // Values, summaries, uniformity
        // ---------------------------------------------------------------------------

        // Two quantities to check the indexing: lux values and a synthetic companion
        static CalculationJobOutput LuxOutput(params double[] lux)
        {
            var o = new CalculationJobOutput { Quantities = new List<ResultQuantity> { ResultQuantity.Illuminance, ResultQuantity.SyntheticTest } };
            for (int i = 0; i < lux.Length; i++)
                o.Results.Add(new ReceiverResult { ReceiverIndex = i, Position = new Vec3(i, 0, 0), Values = new[] { lux[i], 60.0 + i } });
            o.ComputeSummaries();
            return o;
        }

        [Fact]
        public void Output_AccessorsReadTheValuesByQuantity()
        {
            CalculationJobOutput o = LuxOutput(2, 4, 6);
            Assert.Equal(0, o.IndexOf(ResultQuantity.Illuminance));
            Assert.Equal(1, o.IndexOf(ResultQuantity.SyntheticTest));
            var other = new CalculationJobOutput { Quantities = new List<ResultQuantity> { ResultQuantity.SyntheticTest } };
            Assert.Equal(-1, other.IndexOf(ResultQuantity.Illuminance));
            Assert.False(other.Has(ResultQuantity.Illuminance));
            Assert.True(o.Has(ResultQuantity.SyntheticTest));
            Assert.Equal(new[] { 2.0, 4, 6 }, o.ValuesOf(ResultQuantity.Illuminance));
            Assert.Equal(61, o.Value(1, ResultQuantity.SyntheticTest));
            other.Results.Add(new ReceiverResult { Values = new[] { 1.0 } });
            Assert.All(other.ValuesOf(ResultQuantity.Illuminance), v => Assert.True(double.IsNaN(v)));
            Assert.True(double.IsNaN(new ReceiverResult().ValueAt(0)));
            Assert.True(double.IsNaN(o.Results[0].ValueAt(5)));
            Assert.Null(other.SummaryOf(ResultQuantity.Illuminance));
        }

        [Fact]
        public void Summaries_MinAvgMax_AndUniformityRatios()
        {
            CalculationJobOutput o = LuxOutput(2, 4, 6);
            FieldSummary e = o.SummaryOf(ResultQuantity.Illuminance);
            Assert.Equal(3, e.Count);
            Assert.Equal((2.0, 4.0, 6.0), (e.Min, e.Avg, e.Max));
            Assert.Equal(0.5, e.UniformityMinToAvg(), 12);
            Assert.Equal(3.0, e.MaxToMinRatio(), 12);
            Assert.Equal(2, o.Summaries.Count);

            // Zero minimum: max/min is infinite; NaN and infinities are skipped
            FieldSummary z = FieldSummary.Of(ResultQuantity.Illuminance, new[] { 0.0, 5, double.NaN, double.PositiveInfinity });
            Assert.Equal(2, z.Count);
            Assert.Equal(2.5, z.Avg, 12);
            Assert.Equal(0, z.UniformityMinToAvg(), 12);
            Assert.True(double.IsPositiveInfinity(z.MaxToMinRatio()));

            FieldSummary none = FieldSummary.Of(ResultQuantity.Illuminance, new double[0]);
            Assert.Equal(0, none.Count);
            Assert.True(double.IsNaN(none.Min) && double.IsNaN(none.Avg) && double.IsNaN(none.UniformityMinToAvg()) && double.IsNaN(none.MaxToMinRatio()));

            var stats = RoomStatisticsCalculator.ForValues(ResultQuantity.Illuminance, new[] { 2.0, 4, 6 });
            Assert.Equal(0.5, stats.UniformityMinToMean(), 12);
            Assert.Equal(3.0, stats.MaxToMinRatio(), 12);
        }

        [Fact]
        public void SummaryRows_FollowTheRegistry()
        {
            CalculationJobOutput o = LuxOutput(2, 4, 6);
            List<ResultSummaryRow> rows = ResultSummaryRow.For(o);
            Assert.Equal(2, rows.Count);
            Assert.Equal("Illuminance", rows[0].Label);
            Assert.Equal("2.0 – 6.0 lx", rows[0].Value);
            Assert.Equal("E lx", rows[0].ShortLabel);
            Assert.Equal("2.0–6.0 lx", rows[0].ShortValue);
            Assert.Equal("Synthetic test data", rows[1].Label);
            Assert.Equal("60.0 – 62.0 test units", rows[1].Value);
            Assert.Empty(ResultSummaryRow.For(null));
            Assert.Empty(ResultSummaryRow.For(new CalculationJobOutput()));
        }

        [Fact]
        public void ReportOptions_DefaultToIlluminance_AndDropUnknownQuantities()
        {
            var o = new ReportOptions();
            Assert.Equal(new[] { ResultQuantity.Illuminance }, o.TableModes);
            Assert.Equal(new[] { ResultQuantity.Illuminance }, o.PlanModes);
            Assert.Equal(new[] { ResultQuantity.Illuminance }, o.ValueChartModes);
            Assert.True(o.InTables(ResultQuantity.Illuminance));
            Assert.False(o.InTables(ResultQuantity.SyntheticTest));

            var p = new LightCalcsProject();
            p.ReportOptions.PlanModes = new List<ResultQuantity> { ResultQuantity.Illuminance, (ResultQuantity)1002, ResultQuantity.Illuminance };
            p.Normalise();
            Assert.Equal(new[] { ResultQuantity.Illuminance }, p.ReportOptions.PlanModes);
        }

        // ---------------------------------------------------------------------------
        // JSON layout
        // ---------------------------------------------------------------------------

        static readonly JsonSerializerSettings JobJson = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,   // as IO.JobSerializer writes job files
            NullValueHandling = NullValueHandling.Ignore
        };

        [Fact]
        public void Output_RoundTripsThroughJson_WithAreaIdNearTheStart()
        {
            CalculationJobOutput o = LuxOutput(2, 4, 6);
            o.JobId = "job_1";
            o.ProjectKey = "C:\\projects\\a.rvt";
            o.AreaId = "area-42";
            o.Engine = "test";
            o.Status = CalculationStatus.Completed;
            o.RenderedMode = "E";
            o.Warnings = new List<string> { "luminaire type X has no photometric data" };
            for (int i = 0; i < 500; i++)
                o.Results.Add(new ReceiverResult { ReceiverIndex = 3 + i, Position = new Vec3(i, 1, 0), Values = new[] { 1.0, double.NaN } });

            string json = JsonConvert.SerializeObject(o, JobJson);
            // IO.JobSerializer.LoadLatestOutputForArea looks for this in the first 4096 characters
            int at = json.IndexOf("\"AreaId\": \"area-42\"", StringComparison.Ordinal);
            Assert.InRange(at, 0, 4096 - 40);
            Assert.True(json.IndexOf("\"JobId\"", StringComparison.Ordinal) < at);

            var back = JsonConvert.DeserializeObject<CalculationJobOutput>(json, JobJson);
            Assert.Equal(CalculationJobOutput.CurrentSchemaVersion, back.SchemaVersion);
            Assert.Equal("test", back.Engine);
            Assert.Equal(CalculationStatus.Completed, back.Status);
            Assert.Equal(o.Quantities, back.Quantities);
            Assert.Equal(2, back.Summaries.Count);
            Assert.Equal(o.SummaryOf(ResultQuantity.Illuminance).Avg, back.SummaryOf(ResultQuantity.Illuminance).Avg);
            Assert.Equal(o.Results.Count, back.Results.Count);
            Assert.Equal(o.ValuesOf(ResultQuantity.Illuminance), back.ValuesOf(ResultQuantity.Illuminance));
            Assert.True(double.IsNaN(back.Value(10, ResultQuantity.SyntheticTest)));
            Assert.True(back.IsCompleted());   // warnings do not make a job incomplete
            Assert.Equal(new[] { "luminaire type X has no photometric data" }, back.Warnings);
            Assert.DoesNotContain("WasCanceled", json);
            // An older file without warnings loads with an empty list
            Assert.Empty(JsonConvert.DeserializeObject<CalculationJobOutput>(json.Replace("\"Warnings\"", "\"Unused\""), JobJson).Warnings);
        }

        // ---------------------------------------------------------------------------
        // Engine seam and the plugin's default engine
        // ---------------------------------------------------------------------------

        sealed class NeverCalled : ICalculationEngine
        {
            public string Id => "none";
            public bool IsAvailable => false;
            public string UnavailableReason => "not implemented";
            public CalculationJobOutput Compute(CalculationJobInput input, CancellationToken token, IProgress<double> progress) =>
                throw new InvalidOperationException("must not be called");
        }

        // An engine that says it ran but could not: whatever it filled in must not reach the output
        sealed class SaysUnavailable : ICalculationEngine
        {
            public string Id => "half";
            public bool IsAvailable => true;
            public string UnavailableReason => null;
            public CalculationJobOutput Compute(CalculationJobInput input, CancellationToken token, IProgress<double> progress)
            {
                var o = new CalculationJobOutput
                {
                    Status = CalculationStatus.EngineUnavailable, Error = "no data",
                    Quantities = new List<ResultQuantity> { ResultQuantity.Illuminance }, ReceiverCount = 1,
                    Results = new List<ReceiverResult> { new ReceiverResult { Values = new[] { 5.0 } } }
                };
                o.ComputeSummaries();
                return o;
            }
        }

        static CalculationJobInput SmallJob() => new CalculationJobInput
        {
            JobId = "job_x", AreaId = "a1", AreaName = "Area 1",
            Sources = new List<ComputeSource>
            {
                new ComputeSource
                {
                    Position = new Vec3(0, 0, 3), FacingDirection = new Vec3(0, 0, -1),
                    Mapping = new LuminaireTypeMapping { Mounting = MountingType.Ceiling }
                }
            },
            Receivers = new List<ReceiverPoint> { new ReceiverPoint(new Vec3(2, 0, 0), 0), new ReceiverPoint(new Vec3(4, 0, 0), 1) }
        };

        [Fact]
        public void JobRunner_UnavailableEngine_GivesNoNumbers_AndIsNotCalled()
        {
            CalculationJobOutput o = JobRunner.Compute(new NeverCalled(), SmallJob(), CancellationToken.None, null);
            Assert.Equal(CalculationStatus.EngineUnavailable, o.Status);
            Assert.Equal("none", o.Engine);
            Assert.Equal("not implemented", o.Error);
            Assert.Empty(o.Results);
            Assert.Empty(o.Quantities);
            Assert.Equal("a1", o.AreaId);
            Assert.False(o.IsCompleted());

            CalculationJobOutput h = JobRunner.Compute(new SaysUnavailable(), SmallJob(), CancellationToken.None, null);
            Assert.Equal(CalculationStatus.EngineUnavailable, h.Status);
            Assert.Empty(h.Results);
            Assert.Empty(h.Quantities);
            Assert.Empty(h.Summaries);
            Assert.Equal(0, h.ReceiverCount);
        }

        [Fact]
        public void UnavailableEngine_YieldsZeroResults_AndTheDefaultIsTheLightingEngine()
        {
            Assert.IsType<LightingEngine>(JobRunner.DefaultEngine());
            Assert.IsType<LightingEngine>(new JobRunner().Engine);
            ICalculationEngine engine = new UnavailableEngine();
            Assert.Equal("unavailable", engine.Id);
            Assert.False(engine.IsAvailable);
            Assert.Equal("The lighting calculation engine is not included in this version of LightCalcs.", engine.UnavailableReason);

            CalculationJobOutput o = JobRunner.Compute(engine, SmallJob(), CancellationToken.None, null);
            Assert.Equal(CalculationStatus.EngineUnavailable, o.Status);
            Assert.Equal("unavailable", o.Engine);
            Assert.Equal(engine.UnavailableReason, o.Error);
            Assert.Empty(o.Results);
            Assert.Empty(o.Quantities);
            Assert.Empty(o.Summaries);
            Assert.Empty(ResultSummaryRow.For(o));

            // Called directly (skipping the runner), it still produces no values
            CalculationJobOutput d = engine.Compute(SmallJob(), CancellationToken.None, null);
            Assert.Equal(CalculationStatus.EngineUnavailable, d.Status);
            Assert.Empty(d.Results);
            Assert.Empty(d.Quantities);
            Assert.False(d.IsCompleted());

            // A report over such a job reports the area as not calculated (no results)
            var area = new ReportAreaData { Input = SmallJob(), Output = o };
            Assert.False(area.HasResults);
            Assert.Empty(ReportBuilder.IncludedAreas(new ReportRequest { Areas = { area } }));
        }

        // ---------------------------------------------------------------------------
        // JobRunner checks and normalises what an engine returns
        // ---------------------------------------------------------------------------

        /// <summary>A test engine that returns whatever <see cref="Make"/> builds (null allowed).</summary>
        sealed class FakeEngine : ICalculationEngine
        {
            readonly Func<CalculationJobInput, CalculationJobOutput> _make;
            public FakeEngine(Func<CalculationJobInput, CalculationJobOutput> make) { _make = make; }
            public string Id => "fake";
            public bool IsAvailable => true;
            public string UnavailableReason => null;
            public CalculationJobOutput Compute(CalculationJobInput input, CancellationToken token, IProgress<double> progress) => _make(input);
        }

        /// <summary>A well-formed synthetic output for <paramref name="input"/>: one value per receiver, in order.</summary>
        static CalculationJobOutput GoodOutput(CalculationJobInput input, params double[] values)
        {
            var o = new CalculationJobOutput { Quantities = { ResultQuantity.SyntheticTest } };
            for (int i = 0; i < input.Receivers.Count; i++)
                o.Results.Add(new ReceiverResult
                {
                    ReceiverIndex = input.Receivers[i].Index, Position = input.Receivers[i].Position,
                    Values = new[] { values.Length > i ? values[i] : 10.0 + i }
                });
            return o;
        }

        static CalculationJobOutput Run(Func<CalculationJobInput, CalculationJobOutput> make) =>
            JobRunner.Compute(new FakeEngine(make), SmallJob(), CancellationToken.None, null);

        static void AssertFailedWithoutValues(CalculationJobOutput o, string messagePart)
        {
            Assert.Equal(CalculationStatus.Failed, o.Status);
            Assert.False(o.IsCompleted());
            Assert.Contains(messagePart, o.Error);
            Assert.Empty(o.Results);
            Assert.Empty(o.Quantities);
            Assert.Equal("fake", o.Engine);
            Assert.Equal("a1", o.AreaId);
        }

        [Fact]
        public void JobRunner_NullOutput_IsFailed()
        {
            AssertFailedWithoutValues(Run(i => null), "returned no output");
        }

        [Fact]
        public void JobRunner_ResultCountOrOrderNotMatchingTheReceivers_IsFailed()
        {
            AssertFailedWithoutValues(Run(i => { var o = GoodOutput(i); o.Results.RemoveAt(1); return o; }), "1 results for 2 calculation points");
            AssertFailedWithoutValues(Run(i => { var o = GoodOutput(i); o.Results.Reverse(); return o; }), "order");
            AssertFailedWithoutValues(Run(i => { var o = GoodOutput(i); o.Results = null; return o; }), "calculation points");
        }

        [Fact]
        public void JobRunner_ValuesNotOnePerQuantity_IsFailed()
        {
            AssertFailedWithoutValues(Run(i => { var o = GoodOutput(i); o.Results[0].Values = new[] { 1.0, 2.0 }; return o; }), "2 values for 1 quantities");
            AssertFailedWithoutValues(Run(i => { var o = GoodOutput(i); o.Results[1].Values = null; return o; }), "0 values");
        }

        [Fact]
        public void JobRunner_UnregisteredOrRepeatedQuantity_IsFailed()
        {
            AssertFailedWithoutValues(Run(i => { var o = GoodOutput(i); o.Quantities[0] = (ResultQuantity)1003; return o; }), "1003 is not a known result quantity");
            AssertFailedWithoutValues(Run(i =>
            {
                var o = GoodOutput(i);
                o.Quantities.Add(ResultQuantity.SyntheticTest);
                foreach (var r in o.Results) r.Values = new[] { 1.0, 1.0 };
                return o;
            }), "listed twice");
        }

        [Fact]
        public void JobRunner_InfinitiesBecomeNaN_AndSummariesAreRecomputed_WarningsKept()
        {
            CalculationJobOutput o = Run(i =>
            {
                var g = GoodOutput(i, double.PositiveInfinity, 7.0);
                // A wrong summary and receiver count from the engine are replaced
                g.Summaries = new List<FieldSummary> { new FieldSummary { Quantity = ResultQuantity.SyntheticTest, Count = 99, Min = -1 } };
                g.ReceiverCount = 42;
                g.Warnings = new List<string> { "luminaire type X has no photometric data" };
                return g;
            });
            Assert.Equal(CalculationStatus.Completed, o.Status);
            Assert.True(o.IsCompleted());
            Assert.True(double.IsNaN(o.Results[0].Values[0]));
            Assert.Equal(7.0, o.Results[1].Values[0]);
            Assert.Equal(2, o.ReceiverCount);
            FieldSummary s = o.SummaryOf(ResultQuantity.SyntheticTest);
            Assert.Equal(1, s.Count);
            Assert.Equal(7.0, s.Min);
            Assert.Equal(7.0, s.Max);
            Assert.Equal(new[] { "luminaire type X has no photometric data" }, o.Warnings);
            Assert.Equal("fake", o.Engine);
        }

        [Fact]
        public void JobRunner_FailedEngineOutput_KeepsNoValues()
        {
            CalculationJobOutput o = Run(i => { var g = GoodOutput(i); g.Status = CalculationStatus.Failed; g.Error = "bad input"; return g; });
            Assert.Equal(CalculationStatus.Failed, o.Status);
            Assert.Equal("bad input", o.Error);
            Assert.Empty(o.Results);
            Assert.Empty(o.Quantities);
        }

        [Fact]
        public void JobInput_CarriesTheAreasModeAndZoneCopies()
        {
            var area = new AnalysisArea { Mode = CalculationMode.Normal };
            area.Zones.Add(new CalculationZone { Name = "Route 1", Kind = ZoneKind.EscapeRoute, WidthM = 2, CentreLine = { new Vec2(0, 0), new Vec2(5, 0) } });
            var input = SmallJob();
            JobInputBuilder.ApplyAreaState(input, area);
            Assert.Equal(CalculationMode.Normal, input.Mode);
            Assert.Single(input.Zones);
            Assert.NotSame(area.Zones[0], input.Zones[0]);
            Assert.NotSame(area.Zones[0].CentreLine, input.Zones[0].CentreLine);
            Assert.Equal("Route 1", input.Zones[0].Name);

            var back = JsonConvert.DeserializeObject<CalculationJobInput>(JsonConvert.SerializeObject(input, JobJson), JobJson);
            Assert.Equal(CalculationMode.Normal, back.Mode);
            Assert.Equal(ZoneKind.EscapeRoute, back.Zones.Single().Kind);
            Assert.Equal(2, back.Zones.Single().CentreLine.Count);

            var plain = SmallJob();
            JobInputBuilder.ApplyAreaState(plain, null);
            Assert.Equal(CalculationMode.Emergency, plain.Mode);
            Assert.Empty(plain.Zones);
        }

        // ---------------------------------------------------------------------------
        // The plugin's load paths refuse synthetic and foreign outputs
        // ---------------------------------------------------------------------------

        [Fact]
        public void PluginLoad_RefusesSyntheticUnknownAndIncompleteOutputs()
        {
            CalculationJobOutput lux = LuxOutput(2, 4, 6);
            lux.Quantities = new List<ResultQuantity> { ResultQuantity.Illuminance };
            foreach (var r in lux.Results) r.Values = new[] { r.Values[0] };
            lux.ComputeSummaries();
            Assert.Null(LightCalcs.IO.JobSerializer.RejectReason(lux));

            // Synthetic test data (as the harness writes it), through a JSON round trip like a file on disk
            var synthetic = JobRunner.Compute(new FakeEngine(i => GoodOutput(i)), SmallJob(), CancellationToken.None, null);
            Assert.True(synthetic.IsCompleted());
            var fromFile = JsonConvert.DeserializeObject<CalculationJobOutput>(JsonConvert.SerializeObject(synthetic, JobJson), JobJson);
            Assert.Contains("synthetic", LightCalcs.IO.JobSerializer.RejectReason(fromFile));

            // A quantity this version does not know (a newer or foreign file)
            var foreign = JsonConvert.DeserializeObject<CalculationJobOutput>(JsonConvert.SerializeObject(lux, JobJson), JobJson);
            foreign.Quantities[0] = (ResultQuantity)1007;
            Assert.Contains("unknown result quantity 1007", LightCalcs.IO.JobSerializer.RejectReason(foreign));

            Assert.NotNull(LightCalcs.IO.JobSerializer.RejectReason(null));
            Assert.NotNull(LightCalcs.IO.JobSerializer.RejectReason(JobRunner.Compute(new UnavailableEngine(), SmallJob(), CancellationToken.None, null)));
            Assert.NotNull(LightCalcs.IO.JobSerializer.RejectReason(new CalculationJobOutput { Quantities = { ResultQuantity.Illuminance } }));
        }

        /// <summary>
        /// Real quantities come only from the lighting engines: no other plugin source writes a registered
        /// quantity into a job, and nothing in the plugin writes the synthetic one.
        /// </summary>
        [Fact]
        public void OnlyTheLightingEngines_ProduceARealQuantity()
        {
            // 1. The engines the plugin ships
            Type[] engines = typeof(JobRunner).Assembly.GetTypes()
                .Where(t => typeof(ICalculationEngine).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract &&
                            t.Namespace != null && t.Namespace.StartsWith("LightCalcs.Compute", StringComparison.Ordinal))
                .ToArray();
            Assert.Equal(new[] { typeof(DirectIlluminanceEngine), typeof(ExteriorLightingEngine), typeof(LightingEngine), typeof(RoomLightingEngine), typeof(UnavailableEngine) }, engines.OrderBy(t => t.Name));
            Assert.Empty(new UnavailableEngine().Compute(SmallJob(), CancellationToken.None, null).Quantities);

            // 2. No plugin source writes a real quantity into a job's Quantities (only the registry and the enum
            //    name them; the UI, report options and criteria may select them)
            string root = RepoRoot();
            var writers = new List<string>();
            foreach (string dir in new[] { "Compute", "Domain", "IO", "Revit", "Report", "UI", "Visualization", "Commands" })
            {
                string path = Path.Combine(root, dir);
                if (!Directory.Exists(path)) continue;
                foreach (string file in Directory.GetFiles(path, "*.cs", SearchOption.AllDirectories))
                {
                    string text = File.ReadAllText(file);
                    foreach (QuantityInfo q in QuantityRegistry.All.Where(i => !i.IsSyntheticTestData))
                    {
                        string name = "ResultQuantity." + q.Quantity;
                        if (Regex.IsMatch(text, @"Quantities\s*(=|\.Add\(|\.Insert\()[^;]*" + Regex.Escape(name)))
                            writers.Add(Path.GetFileName(file) + ": " + name);
                    }
                    // Nothing in the plugin may produce the synthetic quantity either
                    if (Regex.IsMatch(text, @"Quantities\s*(=|\.Add\(|\.Insert\()[^;]*ResultQuantity\.SyntheticTest"))
                        writers.Add(Path.GetFileName(file) + ": SyntheticTest");
                }
            }
            Assert.Equal(new[]
            {
                "DirectIlluminanceEngine.cs: ResultQuantity.Illuminance", "ExteriorLightingEngine.cs: ResultQuantity.Illuminance", "ExteriorLightingEngine.cs: ResultQuantity.OutdoorGlare",
                "RoomLightingEngine.cs: ResultQuantity.Illuminance", "RoomLightingEngine.cs: ResultQuantity.Ugr",
                // Adds up what the engine calculated for each luminaire group, and nothing without it (LightSceneTests compares it with a calculation)
                "SceneMixer.cs: ResultQuantity.Illuminance", "SceneMixer.cs: ResultQuantity.Ugr"
            }, writers.OrderBy(w => w, StringComparer.Ordinal));
        }

        static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LightCalcs.csproj"))) dir = dir.Parent;
            Assert.NotNull(dir);
            return dir.FullName;
        }
    }
}
