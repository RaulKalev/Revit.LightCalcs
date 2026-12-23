using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;

namespace LightCalcs.Report
{
    /// <summary>The energy chapter: every room's yearly energy and LENI, and what they are calculated from.</summary>
    public static partial class ReportBuilder
    {
        static string KWh(double v) => v.ToString(v < 99.95 ? "0.0" : "0", Inv);
        static string Leni(double v) => v.ToString("0.0", Inv);

        static void AddEnergy(Blocks b, List<AreaAnalysis> all, ReportOptions o, ReportText t)
        {
            List<AreaAnalysis> areas = all.Where(a => a.Energy != null).ToList();
            if (!o.IncludeEnergy || areas.Count == 0) return;
            b.Heading(1, t.EnergyChapter, true, stays: true);
            b.Add(new ParagraphBlock { Text = t.EnergyIntro });

            // ---- Rooms; those left out of the report are left out of the sums too ----
            List<RoomEnergy> RoomsOf(AreaAnalysis a) => a.Rooms.Select(r => a.Energy.Of(r.RoomIndex)).Where(r => r != null).ToList();
            List<RoomEnergy> rooms = areas.SelectMany(RoomsOf).ToList();
            bool scenes = rooms.Any(r => r.SceneLeni != null);
            if (rooms.Count > 0)
            {
                var table = new TableBlock
                {
                    TextScale = 0.86f,
                    Columns =
                    {
                        new TableColumn(t.Room, 2.2f), new TableColumn(t.FloorArea, 0.9f, CellAlign.Right), new TableColumn(t.InstalledPower, 1f, CellAlign.Right), new TableColumn("W/m²", 0.8f, CellAlign.Right),
                        new TableColumn(t.EnergyLighting, 1.1f, CellAlign.Right), new TableColumn(t.EnergyStandby, 1.2f, CellAlign.Right), new TableColumn(t.EnergyTotal, 1f, CellAlign.Right), new TableColumn("LENI " + t.LeniUnit, 1.2f, CellAlign.Right)
                    }
                };
                if (scenes) table.Columns.Add(new TableColumn(t.LeniScenes, 1.1f, CellAlign.Right));
                TableRow Row(string name, RoomEnergy r)
                {
                    var cells = new List<string> { name, r.AreaM2.ToString("0.0", Inv), r.PowerW.ToString("0.0", Inv), (r.PowerW / r.AreaM2).ToString("0.00", Inv), KWh(r.LightingKWh), KWh(r.StandbyKWh), KWh(r.TotalKWh), Leni(r.Leni) };
                    if (scenes) cells.Add(r.SceneLeni is double s ? Leni(s) : "–");
                    return table.AddRow(cells.ToArray());
                }
                foreach (AreaAnalysis a in areas)
                {
                    List<RoomEnergy> own = RoomsOf(a);
                    if (own.Count == 0) continue;
                    if (areas.Count > 1) table.Rows.Add(new TableRow(new[] { a.Area.Label(t) }.Concat(Enumerable.Repeat("", table.Columns.Count - 1)).ToArray()) { IsGroup = true });
                    foreach (RoomEnergy r in own) Row(PlanFigureBuilder.RoomDisplayName(r.Name), r);
                }
                if (rooms.Count > 1) Row(t.AllRooms, EnergyAssessment.Sum(rooms)).Bold = true;
                b.Add(table);
                b.Add(new ParagraphBlock { Style = ParagraphStyle.Note, Text = t.EnergyMethodNote });
                if (scenes) b.Add(new ParagraphBlock { Style = ParagraphStyle.Note, Text = t.EnergyScenesNote });
            }

            foreach (AreaAnalysis a in areas)
            {
                string label = areas.Count > 1 ? a.Area.Label(t) + ": " : "";
                if (a.Energy.Problem != EnergyProblem.None) b.Add(new ParagraphBlock { Style = ParagraphStyle.Note, Text = label + t.EnergyProblemText(a.Energy) });
                List<string> dark = a.Energy.DarkRooms.Intersect(a.Rooms.Select(r => r.Name)).ToList();
                if (dark.Count > 0) b.Add(new ParagraphBlock { Style = ParagraphStyle.Note, Text = label + string.Format(Inv, t.EnergyDarkRooms, string.Join(", ", dark.Select(PlanFigureBuilder.RoomDisplayName))) });
            }

            // ---- Inputs ----
            List<AreaAnalysis> known = areas.Where(a => a.Energy.Problem == EnergyProblem.None).ToList();
            if (known.Count == 0) return;
            b.Heading(2, t.EnergyInputs, false);
            foreach (AreaAnalysis a in known)
            {
                if (areas.Count > 1) b.Heading(4, a.Area.Label(t), false);
                var kv = new KeyValueBlock { Columns = 1 };
                kv.Items.AddRange(EnergyInputs(a.Energy, a.Required, a.Area.Output.MaintenanceFactor, t));
                b.Add(kv);
            }
        }

        static IEnumerable<KeyValuePair<string, string>> EnergyInputs(EnergyAssessment a, NormalLighting n, double? factor, ReportText t)
        {
            KeyValuePair<string, string> KV(string k, string v) => new KeyValuePair<string, string>(k, v);
            bool et = t.Language == ReportLanguage.Estonian;
            EnergyUse e = a.Use;
            string Default(EnergyDefault d) => d == null ? "" : " (" + string.Format(t.StandardDefault, d.Text(et)) + ")";

            yield return KV(t.OperatingTime, string.Format(Inv, t.OperatingTimeText, e.DaylightHours, e.NightHours) + Default(EnergyDefaults.Building(e.BuildingKey)));
            string presence = e.IsSwitchedTogether ? t.PresenceTogether : t.PresenceName(e.Presence);
            if (!e.IsSwitchedTogether && e.Presence != PresenceControl.NotChosen)
                presence += "; " + (e.Absence is double x ? string.Format(Inv, t.AbsenceText, x * 100) + Default(EnergyDefaults.Room(e.AbsenceKey)) : t.AbsenceMissing);
            yield return KV(t.Presence, presence + "; FO = " + a.OccupancyFactor.ToString("0.00", Inv));
            yield return KV(t.DaylightControl, e.DaylightFactor is double d ? string.Format(Inv, t.DaylightEntered, d) : t.DaylightNotCounted);
            yield return KV(t.ConstantLight, e.HasConstantLight ? string.Format(Inv, t.ConstantLightYes, a.ConstantLightFactor, factor) : t.ConstantLightNo);
            yield return KV(t.ControlStandby, e.UsesDefaultControlStandby ? string.Format(Inv, t.StandbyDefault, EnergyDefaults.ControlStandbyPerM2)
                : e.ControlStandbyW is double c ? string.Format(Inv, t.StandbyPerLuminaire, c) : t.NotCounted);
            yield return KV(t.BatteryCharging, e.UsesDefaultBatteryCharging ? string.Format(Inv, t.StandbyDefault, EnergyDefaults.BatteryChargingPerM2)
                : e.BatteryChargingW is double w ? string.Format(Inv, t.StandbyAll, w) : t.NotCounted);
            if (a.WithoutPower.Count > 0) yield return KV(t.TypedPower, string.Join("; ", a.WithoutPower.Select(p => p.TypeName + ": " + Watts(p.TypedW))));
            List<LightScene> scenes = n.LightScenes.Where(s => s.TimeShare > 0).ToList();
            if (scenes.Count == 0) yield break;
            double rest = 1 - scenes.Sum(s => s.TimeShare.Value);
            IEnumerable<string> parts = scenes.Select(s => s.Name + " " + SceneAssessment.Percent(s.TimeShare.Value));
            if (rest > 0.0005) parts = parts.Concat(new[] { t.FullLight + " " + SceneAssessment.Percent(rest) });
            yield return KV(t.SceneTimes, string.Join(", ", parts));
        }
    }
}
