using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace LightCalcs.Domain
{
    /// <summary>
    /// Horizontal aim of a luminaire: the family's facing in Revit plus the user's correction from the viewer.
    /// </summary>
    public static class LuminaireAim
    {
        /// <summary>Horizontal angle of <paramref name="direction"/> in degrees (0 = East, CCW), or null when it is vertical.</summary>
        public static double? HorizontalAngleDeg(Vec3 direction)
        {
            if (Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y) < 1e-6) return null;
            return Math.Atan2(direction.Y, direction.X) * 180.0 / Math.PI;
        }

        /// <summary>Angle in (−180, 180].</summary>
        public static double Normalize(double deg)
        {
            deg %= 360.0;
            if (deg <= -180.0) deg += 360.0;
            else if (deg > 180.0) deg -= 360.0;
            return deg;
        }

        /// <summary><paramref name="facing"/> turned to <paramref name="aimDeg"/> in plan, keeping its vertical component.</summary>
        public static Vec3 WithHorizontalAim(Vec3 facing, double aimDeg)
        {
            double rad = aimDeg * Math.PI / 180.0;
            Vec3 f = facing.Normalized();
            double fz = f.Z;
            double hLen = Math.Sqrt(Math.Max(0.0, 1.0 - fz * fz));
            // A family facing straight up or down: aiming it means pointing it horizontally
            if (hLen < 1e-6) return new Vec3(Math.Cos(rad), Math.Sin(rad), 0);
            return new Vec3(Math.Cos(rad) * hLen, Math.Sin(rad) * hLen, fz);
        }

        /// <summary>The correction that aims a luminaire whose family faces <paramref name="modelAimDeg"/> at <paramref name="aimDeg"/>.</summary>
        public static double OffsetFor(double aimDeg, double? modelAimDeg)
            => Normalize(aimDeg - (modelAimDeg ?? 0.0));

        /// <summary>Turns the luminaire by its stored correction, if it has one.</summary>
        public static void ApplyOffset(LuminaireInstance luminaire)
        {
            if (luminaire.AimOffsetDeg is double offset)
                luminaire.FacingDirection = WithHorizontalAim(luminaire.FacingDirection,
                    Normalize((luminaire.ModelAimDeg ?? 0.0) + offset));
        }
    }

    /// <summary>What a luminaire refresh changed.</summary>
    public class LuminaireSyncResult
    {
        /// <summary>The new groups, one per type, ordered by type.</summary>
        public List<LuminaireTypeGroup> Groups { get; set; } = new List<LuminaireTypeGroup>();

        /// <summary>Luminaires already in the list whose position, height or level changed.</summary>
        public int Moved { get; set; }

        /// <summary>Luminaires already in the list whose family or type changed.</summary>
        public int Retyped { get; set; }

        /// <summary>Luminaires added that were not in the list before.</summary>
        public int Added { get; set; }

        /// <summary>Luminaires in the list that are no longer in the model.</summary>
        public List<string> MissingIds { get; set; } = new List<string>();

        /// <summary>Luminaires kept as they were because their linked model is not loaded.</summary>
        public int NotLoaded { get; set; }

        /// <summary>Luminaires that keep an aim correction made in the viewer.</summary>
        public int AimsKept { get; set; }
    }

    /// <summary>
    /// Brings the picked luminaires and the traced walls up to date with the model without losing what the
    /// user set in LightCalcs: luminaire type settings, aim corrections, wall types and heights.
    /// </summary>
    public static class ModelSync
    {
        /// <summary>Distance below which a luminaire counts as not moved (metres).</summary>
        public const double MoveToleranceM = 0.001;

        /// <summary>
        /// Rebuilds the luminaire groups from <paramref name="fresh"/> (the luminaires as read from the model now).
        /// Each type keeps the settings of its current group, else of <paramref name="savedMappings"/> (which also give
        /// a group without a light file its file), else defaults. A luminaire the model has no aim correction for keeps the one it had in the list, and so do the
        /// luminaires in <paramref name="listAimWins"/> (aimed since the model was last written).
        /// <paramref name="wantedIds"/> are the luminaires that should be there; those not in
        /// <paramref name="fresh"/> are reported missing, but for those of <paramref name="notLoaded"/> (in a link that is not
        /// loaded), which stay as the list has them. All are <see cref="LuminaireInstance.Key"/>s.
        /// </summary>
        public static LuminaireSyncResult MergeLuminaires(IEnumerable<LuminaireTypeGroup> current, IEnumerable<LuminaireInstance> fresh,
            IEnumerable<string> wantedIds, IEnumerable<LuminaireTypeMapping> savedMappings, ICollection<string> listAimWins = null,
            ICollection<string> notLoaded = null)
        {
            var currentGroups = (current ?? Enumerable.Empty<LuminaireTypeGroup>()).ToList();
            var oldById = new Dictionary<string, LuminaireInstance>();
            foreach (var g in currentGroups)
                foreach (var inst in g.Instances)
                    oldById[inst.Key] = inst;

            var result = new LuminaireSyncResult();
            var seen = new HashSet<string>();
            var instances = new List<LuminaireInstance>();
            foreach (LuminaireInstance inst in fresh ?? Enumerable.Empty<LuminaireInstance>())
            {
                if (inst == null || !seen.Add(inst.Key)) continue;
                instances.Add(inst);

                if (!oldById.TryGetValue(inst.Key, out LuminaireInstance old))
                {
                    result.Added++;
                    if (inst.AimOffsetDeg != null) result.AimsKept++;
                    continue;
                }

                if (Vec3.Distance(inst.Position, old.Position) > MoveToleranceM || inst.LevelName != old.LevelName)
                    result.Moved++;
                if (inst.TypeKey != old.TypeKey)
                    result.Retyped++;

                // The model's stored correction wins, unless the list's is newer than the model's (an aim that
                // could not be stored yet: <paramref name="listAimWins"/>); a luminaire without one keeps the list's.
                bool listWins = old.AimKeptHere || listAimWins != null && listAimWins.Contains(inst.Key);
                if (old.AimOffsetDeg != null && (inst.AimOffsetDeg == null || listWins))
                {
                    inst.AimOffsetDeg = old.AimOffsetDeg;
                    inst.AimKeptHere = old.AimKeptHere;
                    LuminaireAim.ApplyOffset(inst);
                }
                if (inst.AimOffsetDeg != null) result.AimsKept++;
            }

            foreach (string id in wantedIds ?? Enumerable.Empty<string>())
            {
                if (seen.Contains(id) || result.MissingIds.Contains(id)) continue;
                if (notLoaded?.Contains(id) == true && oldById.TryGetValue(id, out LuminaireInstance kept))
                {
                    seen.Add(id);
                    instances.Add(kept);
                    result.NotLoaded++;
                    if (kept.AimOffsetDeg != null) result.AimsKept++;
                }
                else result.MissingIds.Add(id);
            }

            var mappings = (savedMappings ?? Enumerable.Empty<LuminaireTypeMapping>()).ToList();
            result.Groups = GroupByType(instances, typeKey =>
            {
                LuminaireTypeMapping own = currentGroups.FirstOrDefault(g => g.TypeKey == typeKey)?.Mapping;
                LuminaireTypeMapping saved = mappings.FirstOrDefault(m => m.TypeKey == typeKey);
                return own?.WithFileOf(saved) ?? saved?.Clone() ?? new LuminaireTypeMapping { TypeKey = typeKey };
            });
            return result;
        }

        /// <summary>Largest difference of two numbers that count as the same in <see cref="SameLuminaires"/>.</summary>
        private const double SameNumber = 1e-5;

        /// <summary>
        /// Whether two luminaire lists say the same: the same luminaires with the same places, directions, types and other data, and the
        /// same light file for each type. The order does not matter.
        /// </summary>
        public static bool SameLuminaires(IEnumerable<LuminaireTypeGroup> a, IEnumerable<LuminaireTypeGroup> b)
        {
            var one = a.ToList();
            var two = b.ToList();
            Dictionary<string, string> Files(List<LuminaireTypeGroup> groups) =>
                groups.GroupBy(g => g.TypeKey ?? "").ToDictionary(g => g.Key, g => g.First().Mapping?.PhotometricFilePath ?? "");
            Dictionary<string, string> files = Files(one), others = Files(two);
            if (files.Count != others.Count || files.Any(f => !others.TryGetValue(f.Key, out string file) || file != f.Value)) return false;

            var left = one.SelectMany(g => g.Instances).ToDictionary(l => l.Key);
            var right = two.SelectMany(g => g.Instances).ToList();
            return left.Count == right.Count && right.All(r => left.TryGetValue(r.Key, out LuminaireInstance l) && Same(JToken.FromObject(l), JToken.FromObject(r)));
        }

        private static bool Same(JToken a, JToken b)
        {
            bool IsNumber(JToken t) => t.Type == JTokenType.Float || t.Type == JTokenType.Integer;
            if (IsNumber(a) && IsNumber(b)) return a.Value<double>().Equals(b.Value<double>()) || Math.Abs(a.Value<double>() - b.Value<double>()) < SameNumber;
            if (a is JObject x && b is JObject y)
                return x.Properties().Select(p => p.Name).Union(y.Properties().Select(p => p.Name)).All(n => Same(x[n] ?? JValue.CreateNull(), y[n] ?? JValue.CreateNull()));
            if (a is JArray m && b is JArray n2) return m.Count == n2.Count && m.Zip(n2, Same).All(same => same);
            return JToken.DeepEquals(a, b);
        }

        /// <summary>Groups luminaires by "Family : Type", ordered by type key.</summary>
        public static List<LuminaireTypeGroup> GroupByType(IEnumerable<LuminaireInstance> luminaires,
            Func<string, LuminaireTypeMapping> mappingFor)
        {
            return luminaires
                .GroupBy(s => s.TypeKey ?? "")
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g =>
                {
                    string[] parts = g.Key.Split(new[] { " : " }, StringSplitOptions.None);
                    return new LuminaireTypeGroup
                    {
                        TypeKey = g.Key,
                        FamilyName = parts.Length > 0 ? parts[0] : g.Key,
                        TypeName = parts.Length > 1 ? parts[1] : "",
                        Instances = g.ToList(),
                        Mapping = mappingFor(g.Key) ?? new LuminaireTypeMapping { TypeKey = g.Key }
                    };
                })
                .ToList();
        }

        /// <summary>
        /// Gives each re-read wall group the wall type and height the user set for the group of the same
        /// line style (or wall type) name; guesses the user never changed are replaced by the new detection's.
        /// Returns how many groups kept their settings.
        /// </summary>
        public static int KeepWallSettings(IEnumerable<WallLineGroup> previous, IEnumerable<WallLineGroup> fresh)
        {
            var byName = new Dictionary<string, WallLineGroup>();
            foreach (var g in previous ?? Enumerable.Empty<WallLineGroup>())
                if (g?.LineStyleName != null && !byName.ContainsKey(g.LineStyleName))
                    byName[g.LineStyleName] = g;

            int kept = 0;
            foreach (var g in fresh ?? Enumerable.Empty<WallLineGroup>())
            {
                if (g?.LineStyleName == null || !byName.TryGetValue(g.LineStyleName, out WallLineGroup old)) continue;
                if (old.UserEdited == false) continue;   // the old values were only a guess: take the new one
                g.WallType = old.WallType ?? g.WallType;
                g.HeightM = old.HeightM;
                g.UserEdited = true;
                kept++;
            }
            return kept;
        }
    }
}
