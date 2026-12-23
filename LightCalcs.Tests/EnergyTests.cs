using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Report;
using Newtonsoft.Json;
using Xunit;

namespace LightCalcs.Tests
{
    /// <summary>The yearly lighting energy after EN 15193-1, against values worked out by hand.</summary>
    public class EnergyTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "lightcalcs-" + Guid.NewGuid().ToString("N"));
        public EnergyTests() { Directory.CreateDirectory(_dir); }
        public void Dispose() { Directory.Delete(_dir, true); }

        string File_(string name, double watts)
        {
            string path = Path.Combine(_dir, name);
            File.WriteAllText(path, string.Format(CultureInfo.InvariantCulture, "IESNA:LM-63-2002\nTILT=NONE\n1 -1 1 3 1 1 2 0.6 0.6 0\n1 1 {0}\n0 45 90\n0\n1000 700 0\n", watts));
            return path;
        }

        static RoomPolygon Room(string name, double x, double w) => new RoomPolygon
        {
            Name = name, CeilingHeightM = 3, Vertices = { new Vec2(x, 0), new Vec2(x + w, 0), new Vec2(x + w, 5), new Vec2(x, 5) }
        };

        /// <summary>Rooms of 20 m² (two luminaires of 30 W), 30 m² (one of 40 W) and 10 m² without any.</summary>
        (CalculationJobInput Input, CalculationJobOutput Output) Job(double second = 40)
        {
            ComputeSource S(int id, double x, string type, string file) => new ComputeSource { ElementId = id, Position = new Vec3(x, 2, 3), TypeName = type, Mapping = new LuminaireTypeMapping { PhotometricFilePath = file } };
            var input = new CalculationJobInput
            {
                Mode = CalculationMode.Normal, Rooms = { Room("A", 0, 4), Room("B", 4, 6), Room("C", 10, 2) },
                Sources = { S(1, 1, "T1", File_("a.ies", 30)), S(2, 3, "T1", File_("a.ies", 30)), S(3, 7, "T2", File_("b.ies", second)) }
            };
            return (input, new CalculationJobOutput { Rooms = input.Rooms, MaintenanceFactor = 0.8 });
        }

        static NormalLighting Office(Action<EnergyUse> with = null)
        {
            var n = new NormalLighting { Energy = new EnergyUse { DaylightHours = 2250, NightHours = 250 } };
            with?.Invoke(n.Energy);
            return n;
        }

        [Fact]
        public void WithoutControls_ItIsPowerTimesHours()
        {
            var (i, o) = Job();
            EnergyAssessment a = EnergyAssessment.Of(i, o, Office());
            Assert.Equal(EnergyProblem.None, a.Problem);
            Assert.Equal(new[] { 60 * 2.5, 40 * 2.5 }, a.Rooms.Select(r => r.TotalKWh));
            Assert.Equal(7.5, a.Of(0).Leni, 9);
            Assert.Equal(new[] { "C" }, a.DarkRooms);
            RoomEnergy all = EnergyAssessment.Sum(a.Rooms);
            Assert.Equal(250.0 / 50, all.Leni, 9);
            Assert.Null(all.SceneLeni);
        }

        [Fact]
        public void Factors_AreAppliedAsInFormulas9To11()
        {
            var (i, o) = Job();
            EnergyAssessment a = EnergyAssessment.Of(i, o, Office(e =>
            {
                e.Presence = PresenceControl.ManualOnAutoOff; e.Absence = 0.4; e.HasConstantLight = true; e.DaylightFactor = 0.6; e.ControlStandbyW = 0.5; e.BatteryChargingW = 10;
            }));
            // FO = 0.8 + 0.2 - 0.4, FC = (1 + 0.8) / 2; 2250 x 0.6 + 250 = 1600 h
            Assert.Equal(0.6, a.OccupancyFactor, 9);
            Assert.Equal(0.9, a.ConstantLightFactor, 9);
            Assert.Equal(60 * 0.9 * 0.6 * 1.6, a.Of(0).LightingKWh, 9);
            Assert.Equal((0.5 * 2 + 10 * 20 / 50.0) * 8.76, a.Of(0).StandbyKWh, 9);
            Assert.Equal((0.5 * 3 + 10) * 8.76, a.Rooms.Sum(r => r.StandbyKWh), 9);
        }

        [Fact]
        public void DefaultStandby_IsPerSquareMetre()
        {
            var (i, o) = Job();
            EnergyAssessment a = EnergyAssessment.Of(i, o, Office(e => { e.UsesDefaultBatteryCharging = e.UsesDefaultControlStandby = true; e.ControlStandbyW = 99; }));
            Assert.Equal(7.5 + 2.5, a.Of(0).Leni, 9);
        }

        /// <summary>The factors printed in the standard's own table for its steps of absence, a column of each control system.</summary>
        [Theory]
        [InlineData(PresenceControl.ManualOnOff, 0.1, 1.0)]
        [InlineData(PresenceControl.ManualOnOff, 0.9, 0.3)]
        [InlineData(PresenceControl.ManualWithSweep, 0.1, 0.975)]
        [InlineData(PresenceControl.AutoOnDimmed, 0.5, 0.65)]
        [InlineData(PresenceControl.AutoOnAutoOff, 0.2, 0.9)]
        [InlineData(PresenceControl.ManualOnDimmed, 0.8, 0.3)]
        [InlineData(PresenceControl.ManualOnAutoOff, 0.1, 0.9)]
        [InlineData(PresenceControl.ManualOnAutoOff, 0.9, 0.1)]
        [InlineData(PresenceControl.ManualOnAutoOff, 1.0, 0.0)]
        public void OccupancyFactor_IsTheStandardsTable(PresenceControl c, double absence, double factor) =>
            Assert.Equal(factor, new EnergyUse { Presence = c, Absence = absence }.OccupancyFactor, 9);

        [Fact]
        public void OccupancyFactor_IsAlsoTheLowestOfTheThreeFormulas()
        {
            foreach (PresenceControl c in Enum.GetValues(typeof(PresenceControl)).Cast<PresenceControl>().Where(c => c != PresenceControl.NotChosen))
                for (double f = 0; f <= 1.0001; f += 0.05)
                {
                    double k = EnergyDefaults.ControlFactor(c), x = Math.Min(f, 1);
                    Assert.Equal(Math.Min(Math.Min(1 - (1 - k) * x / 0.2, k + 0.2 - x), (7 - 10 * k) * (x - 1)), EnergyDefaults.OccupancyFactor(k, x), 9);
                }
        }

        [Fact]
        public void NothingIsSavedByWhatIsNotGiven()
        {
            Assert.Equal(1, new EnergyUse { Absence = 0.5 }.OccupancyFactor);
            Assert.Equal(1, new EnergyUse { Presence = PresenceControl.AutoOnAutoOff }.OccupancyFactor);
            Assert.Equal(1, new EnergyUse { Presence = PresenceControl.AutoOnAutoOff, Absence = 0.5, IsSwitchedTogether = true }.OccupancyFactor);
        }

        [Fact]
        public void MissingInputs_GiveNoResult()
        {
            var (i, o) = Job(0);
            Assert.Equal(EnergyProblem.NoHours, EnergyAssessment.Of(i, o, new NormalLighting()).Problem);
            EnergyAssessment a = EnergyAssessment.Of(i, o, Office());
            Assert.Equal(EnergyProblem.NoPower, a.Problem);
            Assert.Equal("T2", a.WithoutPower.Single().TypeName);
            Assert.Empty(a.Rooms);
            Assert.Equal(25 * 2.5, EnergyAssessment.Of(i, o, Office(e => e.TypePowers["T2"] = 25)).Of(1).TotalKWh, 9);
            (i, o) = Job();
            o.MaintenanceFactor = null;
            Assert.Equal(EnergyProblem.NoFactor, EnergyAssessment.Of(i, o, Office(e => e.HasConstantLight = true)).Problem);
            i.Sources.Clear();
            Assert.Equal(EnergyProblem.NoLuminaires, EnergyAssessment.Of(i, o, Office()).Problem);
        }

        [Fact]
        public void Scenes_StandBesideTheStandardsResult()
        {
            var (i, o) = Job();
            NormalLighting n = Office(e => e.ControlStandbyW = 1);
            n.LightGroups.Add(new LightGroup { Id = "g", Luminaires = { i.Sources[0].LuminaireKey } });
            n.LightScenes.Add(new LightScene { TimeShare = 0.5, Levels = { ["g"] = 0.2, [LightScenes.RestId] = 0 } });
            n.LightScenes.Add(new LightScene { TimeShare = 0.1, Levels = { ["g"] = 0, [LightScenes.RestId] = 0.5 } });
            n.LightScenes.Add(new LightScene { Levels = { ["g"] = 0 } });         // without a time it does not count
            EnergyAssessment a = EnergyAssessment.Of(i, o, n);
            Assert.Equal(150, a.Of(0).LightingKWh, 9);
            // Half the time 6 W, a tenth 15 W, the rest 60 W
            Assert.Equal((0.5 * 6 + 0.1 * 15 + 0.4 * 60) * 2.5, a.Of(0).SceneLightingKWh.Value, 9);
            Assert.Equal(a.Of(0).SceneLightingKWh + 2 * 8.76, a.Of(0).SceneTotalKWh);
            n.LightScenes[2].TimeShare = 0.5;
            Assert.Equal(EnergyProblem.SceneTimes, EnergyAssessment.Of(i, o, n).Problem);
        }

        [Fact]
        public void ItIsStoredWithTheArea_AndCleanedWhenRead()
        {
            NormalLighting n = Office(e => { e.Presence = PresenceControl.AutoOnDimmed; e.TypePowers["T"] = 12; });
            NormalLighting back = JsonConvert.DeserializeObject<NormalLighting>(JsonConvert.SerializeObject(n));
            back.Normalise();
            Assert.Equal(PresenceControl.AutoOnDimmed, back.Energy.Presence);
            Assert.Equal(12, back.Energy.TypePowers["T"]);
            NormalLighting copy = back.Clone();
            copy.Energy.TypePowers.Clear();
            copy.Energy.NightHours = 1;
            Assert.Equal((1, 250.0), (back.Energy.TypePowers.Count, back.Energy.NightHours));
            Assert.True(back.IsChanged);

            NormalLighting old = JsonConvert.DeserializeObject<NormalLighting>("{\"Energy\":null}");
            old.Normalise();
            Assert.False(old.IsChanged);
            old.Energy = new EnergyUse { DaylightHours = 8000, NightHours = 1000, Absence = 2, DaylightFactor = -1, Presence = (PresenceControl)77 };
            old.Normalise();
            Assert.False(old.IsChanged);
        }

        [Fact]
        public void PresenceControl_KeepsItsNumbers() =>
            Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6 }, new[] { PresenceControl.NotChosen, PresenceControl.ManualOnOff, PresenceControl.ManualWithSweep, PresenceControl.AutoOnDimmed,
                PresenceControl.AutoOnAutoOff, PresenceControl.ManualOnDimmed, PresenceControl.ManualOnAutoOff }.Select(c => (int)c));

        [Fact]
        public void Defaults_HaveTheirOwnKeysAndNames()
        {
            Assert.Equal(EnergyDefaults.Absences.Count, EnergyDefaults.Absences.Select(d => d.Key).Distinct().Count());
            Assert.Equal(EnergyDefaults.Absences.Count, EnergyDefaults.Absences.Select(d => d.NameEt).Distinct().Count());
            Assert.All(EnergyDefaults.Absences, d => Assert.InRange(d.Absence, 0, 1));
            Assert.Equal(2500, EnergyDefaults.Building("office").DaylightHours + EnergyDefaults.Building("office").NightHours);
        }
    }
}
