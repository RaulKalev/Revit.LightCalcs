using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;

namespace LightCalcs.Report
{
    /// <summary>One room in one light scene.</summary>
    public class SceneRoom
    {
        public int RoomIndex { get; set; }
        public string Name { get; set; } = "";

        /// <summary>Over the room's grid points.</summary>
        public LightLevel Room { get; set; }

        /// <summary>
        /// Highest UGR at the points, for information (<see cref="ResultQuantity.Ugr"/>); null when it has no value. The tabular UGR
        /// that EN 12464-1's limits are for belongs to a luminaire type at full light, so a scene has no verdict on glare.
        /// </summary>
        public double? HighestUgr { get; set; }

        public List<(TaskArea Area, TaskAreaResult Result)> TaskAreas { get; } = new List<(TaskArea, TaskAreaResult)>();

        /// <summary>The average that counts for the scene's required value: the lowest of the task areas, else the room's.</summary>
        public double JudgedLx => HasTask ? TaskAreas.Where(t => t.Area.IsTask).Min(t => t.Result.Task.AverageLx) : Room?.AverageLx ?? double.NaN;

        /// <summary>Whether the room is judged on task areas; a calculation surface or a stair does not change where.</summary>
        public bool HasTask => TaskAreas.Any(t => t.Area.IsTask);

        /// <summary>Whether <see cref="JudgedLx"/> reaches the scene's required value; null = not judged.</summary>
        public bool? Reached { get; set; }
    }

    /// <summary>The results of a light scene, room by room, for the window and the report.</summary>
    public class SceneAssessment
    {
        public LightScene Scene { get; set; }

        /// <summary>The scene's results (<see cref="SceneMixer.Mix"/>).</summary>
        public CalculationJobOutput Output { get; set; }
        public List<SceneRoom> Rooms { get; } = new List<SceneRoom>();

        /// <summary>Null when the results cannot show the scene and have to be calculated again.</summary>
        public static SceneAssessment Of(CalculationJobOutput full, NormalLighting normal, LightScene scene)
        {
            CalculationJobOutput mixed = SceneMixer.Mix(full, normal, scene);
            if (mixed == null) return null;
            var a = new SceneAssessment { Scene = scene, Output = mixed };
            int lux = mixed.IndexOf(ResultQuantity.Illuminance), ugr = mixed.IndexOf(ResultQuantity.Ugr);
            foreach (IGrouping<int, ReceiverResult> g in mixed.Results.Where(r => r.RoomIndex >= 0 && r.RoomIndex < (mixed.Rooms?.Count ?? 0)).GroupBy(r => r.RoomIndex).OrderBy(g => g.Key))
            {
                var room = new SceneRoom { RoomIndex = g.Key, Name = mixed.Rooms[g.Key].Name ?? "", Room = LightLevel.Of(g.Select(r => r.ValueAt(lux)).ToList()) };
                List<double> glare = g.Select(r => r.ValueAt(ugr)).Where(v => !double.IsNaN(v)).ToList();
                if (glare.Count > 0) room.HighestUgr = glare.Max();
                foreach (TaskAreaResult t in mixed.TaskAreas.Where(t => t.RoomIndex == g.Key && t.Task != null))
                    if (normal.TaskAreas.FirstOrDefault(x => x.Id == t.TaskAreaId) is TaskArea area) room.TaskAreas.Add((area, t));
                // Em is a maintained value: without a maintenance factor it cannot be compared
                room.Reached = a.Reaches(room.JudgedLx);
                a.Rooms.Add(room);
            }
            return a;
        }

        /// <summary>Whether an average reaches the scene's required value; null = not judged.</summary>
        public bool? Reaches(double averageLx) => Scene.RequiredAverageLx is double need && Output.MaintenanceFactor != null ? averageLx >= need - 1e-9 : (bool?)null;

        /// <summary>A room or a task area in one line for the window.</summary>
        public string Line(LightLevel level, double? highestUgr = null) => level == null ? "" :
            $"Average {En12464.Lux(level.AverageLx, Scene.RequiredAverageLx)} lx" + (Scene.RequiredAverageLx is double need ? $" (≥ {En12464.Number(need)})" : "") +
            $", uniformity {En12464.Uniformity(level.Uniformity)}" + (highestUgr is double u ? $", UGR at the points up to {En12464.Glare(u)}" : "");

        /// <summary>
        /// Levels that keep the groups' proportions and give every room at least the scene's required value: whole per cents,
        /// rounded up, at most 100 %. Null without a required value or a maintenance factor, or when nothing gives light.
        /// </summary>
        /// <param name="groupIds">Every group of the area, with <see cref="LightScenes.RestId"/> when there are luminaires in none.</param>
        public Dictionary<string, double> LevelsToRequired(IEnumerable<string> groupIds)
        {
            if (!(Scene.RequiredAverageLx is double need) || Output.MaintenanceFactor == null || Rooms.Count == 0) return null;
            double lowest = Rooms.Min(r => r.JudgedLx);
            Dictionary<string, double> now = groupIds.Distinct().ToDictionary(id => id, id => Scene.LevelOf(id));
            if (!(lowest > 0) || now.Count == 0 || !(now.Values.Max() > 0)) return null;
            double by = Math.Min(need / lowest, 1 / now.Values.Max());
            return now.ToDictionary(l => l.Key, l => l.Value <= 0 ? 0 : Math.Min(1, Math.Ceiling(l.Value * by * 100 - 1e-6) / 100));
        }

        /// <summary>A level as shown: "45 %".</summary>
        public static string Percent(double level) => En12464.Number(Math.Round(level * 100, 1)) + " %";
    }
}
