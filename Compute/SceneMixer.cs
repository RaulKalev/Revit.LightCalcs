using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;

namespace LightCalcs.Compute
{
    /// <summary>
    /// The results of a light scene, added up from what each luminaire group gives (<see cref="GroupLight"/>). Illuminance and
    /// the reflected light grow with a group's level, its part of the UGR sum with the square of it, so this is what a calculation
    /// with dimmed luminaires gives, at once.
    /// </summary>
    public static class SceneMixer
    {
        /// <summary>
        /// The level of each stored group, or null when these results cannot show the scene: they have no groups, or the groups were
        /// changed after the calculation so that luminaires stored together now have different levels.
        /// </summary>
        public static double[] LevelsFor(CalculationJobOutput output, NormalLighting normal, LightScene scene)
        {
            if (output?.GroupLights == null || output.GroupLights.Count == 0 || normal == null || scene == null) return null;
            Dictionary<string, string> groupOf = LightScenes.GroupOf(normal);
            var levels = new double[output.GroupLights.Count];
            for (int i = 0; i < levels.Length; i++)
            {
                List<double> own = output.GroupLights[i].Luminaires
                    .Select(k => scene.LevelOf(groupOf.TryGetValue(k, out string id) ? id : LightScenes.RestId)).Distinct().ToList();
                if (own.Count != 1) return null;
                levels[i] = own[0];
            }
            return levels;
        }

        /// <summary>
        /// Results as after a calculation of the scene, but without the values of the rooms' surfaces (<see cref="CalculationJobOutput.RoomLights"/>).
        /// Null when <see cref="LevelsFor"/> is. The tabular UGR of a type is for its full light and does not follow from this.
        /// </summary>
        public static CalculationJobOutput Mix(CalculationJobOutput full, NormalLighting normal, LightScene scene)
        {
            double[] levels = LevelsFor(full, normal, scene);
            if (levels == null || !full.IsCompleted()) return null;
            List<GroupLight> groups = full.GroupLights;
            int count = full.Results.Count, lux = full.IndexOf(ResultQuantity.Illuminance), ugr = full.IndexOf(ResultQuantity.Ugr);
            if (lux < 0 || groups.Any(g => g.Lux?.Length != count)) return null;
            bool glare = ugr >= 0 && groups.All(g => g.Glare?.Length == count * GroupLight.Views && g.Veil?.Length == count * GroupLight.Views);
            var mixed = new CalculationJobOutput
            {
                JobId = full.JobId, ProjectKey = full.ProjectKey, AreaId = full.AreaId, AreaName = full.AreaName, Engine = full.Engine, Timestamp = full.Timestamp,
                SourceCount = full.SourceCount, ReceiverCount = full.ReceiverCount, Rooms = full.Rooms, MaintenanceFactor = full.MaintenanceFactor,
                BoundaryOffsetM = full.BoundaryOffsetM, Quality = full.Quality, ComputeTimeSeconds = full.ComputeTimeSeconds,
                Quantities = glare ? new List<ResultQuantity> { ResultQuantity.Illuminance, ResultQuantity.Ugr } : new List<ResultQuantity> { ResultQuantity.Illuminance },
                SceneLevels = new Dictionary<string, double>(), SceneName = scene.Name
            };
            for (int g = 0; g < groups.Count; g++)
                foreach (string key in groups[g].Luminaires) mixed.SceneLevels[key] = levels[g];

            double[] sum = new double[GroupLight.Views], veil = new double[GroupLight.Views];
            for (int i = 0; i < count; i++)
            {
                ReceiverResult r = full.Results[i];
                double e = 0;
                for (int g = 0; g < groups.Count; g++) e += levels[g] * groups[g].Lux[i];
                var values = new double[glare ? 2 : 1];
                values[0] = e;
                if (glare)
                {
                    for (int k = 0; k < GroupLight.Views; k++)
                    {
                        sum[k] = veil[k] = 0;
                        for (int g = 0; g < groups.Count; g++)
                        {
                            sum[k] += levels[g] * levels[g] * groups[g].Glare[i * GroupLight.Views + k];
                            veil[k] += levels[g] * groups[g].Veil[i * GroupLight.Views + k];
                        }
                    }
                    values[1] = double.IsNaN(r.ValueAt(ugr)) ? double.NaN : RoomLightingEngine.Highest(sum, veil);
                }
                mixed.Results.Add(new ReceiverResult { ReceiverIndex = r.ReceiverIndex, Position = r.Position, RoomIndex = r.RoomIndex, Values = values });
            }
            for (int a = 0; a < (full.TaskAreas?.Count ?? 0); a++)
            {
                TaskAreaResult t = full.TaskAreas[a];
                int points = t.PointCount + t.SurroundingPointCount + (t.BackgroundPointCount ?? 0);
                if (t.Points?.Count != points || groups.Any(g => g.TaskAreas == null || g.TaskAreas.Count <= a || g.TaskAreas[a].Lux?.Length != points)) continue;
                double[] v = Enumerable.Range(0, points).Select(i => groups.Select((g, k) => levels[k] * g.TaskAreas[a].Lux[i]).Sum()).ToArray();
                double[] task = v.Take(t.PointCount).ToArray();
                mixed.TaskAreas.Add(new TaskAreaResult
                {
                    TaskAreaId = t.TaskAreaId, RoomIndex = t.RoomIndex, HeightM = t.HeightM, PointCount = t.PointCount, SurroundingPointCount = t.SurroundingPointCount, LeftOutCount = t.LeftOutCount,
                    Task = LightLevel.Of(task), Surrounding = LightLevel.Of(v.Skip(t.PointCount).Take(t.SurroundingPointCount).ToArray()),
                    BackgroundPointCount = t.BackgroundPointCount, Background = LightLevel.Of(v.Skip(t.PointCount + t.SurroundingPointCount).ToArray()), LowestAt = t.Points[Array.IndexOf(task, task.Min())]
                });
            }
            mixed.ComputeSummaries();
            return mixed;
        }
    }
}
