using System;
using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.Domain
{
    /// <summary>
    /// Luminaires that are switched and dimmed together (normal lighting, <see cref="NormalLighting.LightGroups"/>). A luminaire
    /// belongs to one group at most; those in none are dimmed together as the rest (<see cref="LightScenes.RestId"/>).
    /// </summary>
    public class LightGroup
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";

        /// <summary><see cref="LuminaireInstance.Key"/> of each luminaire; one that is gone from the model does no harm.</summary>
        public List<string> Luminaires { get; set; } = new List<string>();

        public LightGroup Clone()
        {
            var c = (LightGroup)MemberwiseClone();
            c.Luminaires = new List<string>(Luminaires ?? new List<string>());
            return c;
        }
    }

    /// <summary>A light scene: how much of its light every group gives.</summary>
    public class LightScene
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";

        /// <summary>
        /// Share of the full light (0..1) by group id. A group without an entry gives all of it. It is the light, not the
        /// dimmer's signal and not the power.
        /// </summary>
        public Dictionary<string, double> Levels { get; set; } = new Dictionary<string, double>();

        /// <summary>The average illuminance the scene has to reach, typed by the user; null = not checked.</summary>
        public double? RequiredAverageLx { get; set; }

        /// <summary>Share of the lit hours the scene is on (0..1), for the energy; null = not given. The rest of the time is full light.</summary>
        public double? TimeShare { get; set; }

        public double LevelOf(string groupId) => Levels != null && Levels.TryGetValue(groupId ?? "", out double v) ? v : 1;

        public LightScene Clone()
        {
            var c = (LightScene)MemberwiseClone();
            c.Levels = new Dictionary<string, double>(Levels ?? new Dictionary<string, double>());
            return c;
        }
    }

    /// <summary>Which luminaire is in which group, and groups made from what the model says.</summary>
    public static class LightScenes
    {
        /// <summary>Stands for the group id of the luminaires that are in no group.</summary>
        public const string RestId = "";

        /// <summary>Group id by luminaire key. A luminaire listed twice belongs to the first group.</summary>
        public static Dictionary<string, string> GroupOf(NormalLighting normal)
        {
            var map = new Dictionary<string, string>();
            foreach (LightGroup g in normal?.LightGroups ?? new List<LightGroup>())
                foreach (string key in g.Luminaires)
                    if (!map.ContainsKey(key)) map[key] = g.Id;
            return map;
        }

        /// <summary>The luminaires that take part in the area's calculation.</summary>
        public static List<LuminaireInstance> Used(AnalysisArea area) => area.LuminaireGroups.Where(JobInputBuilder.IsUsed)
            .SelectMany(g => g.Instances).Where(i => JobInputBuilder.IsIncluded(i, area.GroupFilter)).ToList();

        /// <summary>One group for each luminaire type.</summary>
        public static List<LightGroup> ByType(AnalysisArea area)
        {
            var used = new HashSet<string>(Used(area).Select(i => i.Key));
            return area.LuminaireGroups.Where(JobInputBuilder.IsUsed)
                .Select(g => new LightGroup { Name = g.TypeName ?? g.TypeKey ?? "", Luminaires = g.Instances.Select(i => i.Key).Where(used.Contains).ToList() })
                .Where(g => g.Luminaires.Count > 0).ToList();
        }

        /// <summary>One group for each value of the group parameter; luminaires without a value stay in the rest.</summary>
        public static List<LightGroup> ByParameter(AnalysisArea area) => Used(area).Where(i => !string.IsNullOrWhiteSpace(i.Group))
            .GroupBy(i => i.Group.Trim(), StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new LightGroup { Name = g.Key, Luminaires = g.Select(i => i.Key).ToList() }).ToList();

        /// <summary>
        /// Puts <paramref name="fresh"/> groups in place of the area's. One with the name of an old group keeps its id, so the scenes keep
        /// its level.
        /// </summary>
        public static void Replace(NormalLighting normal, List<LightGroup> fresh)
        {
            var old = normal.LightGroups.ToList();
            foreach (LightGroup g in fresh)
            {
                LightGroup same = old.FirstOrDefault(o => string.Equals(o.Name, g.Name, StringComparison.OrdinalIgnoreCase));
                if (same == null) continue;
                g.Id = same.Id;
                old.Remove(same);
            }
            normal.LightGroups = fresh;
        }

        /// <summary>Moves luminaires to one group, out of the others; a group left without any goes.</summary>
        public static void Move(NormalLighting normal, IEnumerable<string> luminaires, LightGroup target)
        {
            var keys = new HashSet<string>(luminaires);
            foreach (LightGroup g in normal.LightGroups.Where(g => g != target)) g.Luminaires.RemoveAll(keys.Contains);
            if (!normal.LightGroups.Contains(target)) normal.LightGroups.Add(target);
            target.Luminaires.AddRange(keys.Except(target.Luminaires).ToList());
            normal.LightGroups.RemoveAll(g => g != target && g.Luminaires.Count == 0);
        }

        /// <summary>
        /// The job as the scene lights it: a copy with dimmed luminaires that shares the rest with <paramref name="input"/>.
        /// </summary>
        public static CalculationJobInput Dimmed(CalculationJobInput input, IDictionary<string, double> levels)
        {
            CalculationJobInput c = input.Copy();
            c.Sources = input.Sources.Select(s =>
            {
                ComputeSource d = s.Copy();
                if (levels != null && levels.TryGetValue(s.LuminaireKey, out double level)) d.Level = level;
                return d;
            }).ToList();
            // Not the job's own 3D view: Compute.SurfaceSceneBuilder keeps the views by this id
            if (!string.IsNullOrEmpty(c.JobId))
                c.JobId += "/" + string.Join(",", c.Sources.Select(s => s.Level.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));
            return c;
        }

        internal static void Normalise(NormalLighting n)
        {
            n.LightGroups = (n.LightGroups ?? new List<LightGroup>()).Where(g => g != null).ToList();
            foreach (LightGroup g in n.LightGroups)
            {
                if (string.IsNullOrEmpty(g.Id)) g.Id = Guid.NewGuid().ToString("N");
                g.Name = g.Name ?? "";
                g.Luminaires = (g.Luminaires ?? new List<string>()).Where(k => !string.IsNullOrEmpty(k)).Distinct().ToList();
            }
            n.LightScenes = (n.LightScenes ?? new List<LightScene>()).Where(s => s != null).ToList();
            foreach (LightScene s in n.LightScenes)
            {
                if (string.IsNullOrEmpty(s.Id)) s.Id = Guid.NewGuid().ToString("N");
                s.Name = s.Name ?? "";
                s.Levels = (s.Levels ?? new Dictionary<string, double>()).Where(l => l.Value >= 0 && l.Value <= 1).ToDictionary(l => l.Key, l => l.Value);
                if (!(s.RequiredAverageLx > 0)) s.RequiredAverageLx = null;
                if (!(s.TimeShare >= 0 && s.TimeShare <= 1)) s.TimeShare = null;
            }
        }
    }
}
