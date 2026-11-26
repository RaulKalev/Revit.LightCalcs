using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using LightCalcs.Domain;

namespace LightCalcs.IO
{
    /// <summary>
    /// Reads and writes one JSON file per Revit project under %AppData%\RK Tools\LightCalcs\projects\, named after the
    /// document with a hash of its path (two models with the same name in different folders get different files).
    /// </summary>
    public static class ProjectStore
    {
        /// <summary>Folder of the project files; tests point it elsewhere.</summary>
        public static string Folder { get; set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RK Tools", "LightCalcs", "projects");

        /// <summary>The file of the project with this key (document path, else title).</summary>
        public static string PathFor(string projectKey)
        {
            string key = (projectKey ?? "").Trim();
            // The document name without folder and extension (either separator: keys are Windows paths)
            string name = key.Substring(Math.Max(key.LastIndexOf('\\'), key.LastIndexOf('/')) + 1);
            int dot = name.LastIndexOf('.');
            string stem = name.Length == 0 ? "untitled" : dot > 0 ? name.Substring(0, dot) : name;
            var safe = new StringBuilder();
            foreach (char ch in stem)
                safe.Append(Path.GetInvalidFileNameChars().Contains(ch) || ch == ' ' ? '_' : ch);
            if (safe.Length > 60) safe.Length = 60;
            return Path.Combine(Folder, safe + "_" + Hash(key) + ".json");
        }

        /// <summary>Case-insensitive hash of a project key (Windows paths compare without case).</summary>
        static string Hash(string key)
        {
            using (SHA1 sha = SHA1.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes((key ?? "").Trim().ToLowerInvariant())).Take(5).Select(b => b.ToString("x2")));
        }

        /// <summary>The existing file of a project: its own name, else any file with its hash (renamed in case).</summary>
        static string ExistingPath(string projectKey)
        {
            string path = PathFor(projectKey);
            if (File.Exists(path) || !Directory.Exists(Folder)) return path;
            return Directory.GetFiles(Folder, "*_" + Hash(projectKey) + ".json").FirstOrDefault() ?? path;
        }

        /// <summary>The stored project, or null when there is none (or it cannot be read; it is then kept as .bad.json).</summary>
        public static LightCalcsProject Load(string projectKey)
        {
            string path = ExistingPath(projectKey);
            if (!File.Exists(path)) return null;
            try
            {
                LightCalcsProject p = Deserialize(File.ReadAllText(path));
                if (p == null) return null;
                p.Normalise();
                return p;
            }
            catch (Exception ex)
            {
                FileLogger.Log($"Project file could not be read ({ex.Message}); kept as {Path.GetFileName(path)}.bad.json");
                try { File.Copy(path, path + ".bad.json", true); } catch { }
                return null;
            }
        }

        public static void Save(LightCalcsProject project)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                string path = ExistingPath(project.ProjectKey);
                string temp = path + ".tmp";
                File.WriteAllText(temp, Serialize(project));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch (Exception ex)
            {
                FileLogger.Log($"Project could not be saved: {ex.Message}");
            }
        }

        public static string Serialize(LightCalcsProject project) => JsonConvert.SerializeObject(project, SettingsStore.JsonSettings);

        public static LightCalcsProject Deserialize(string json) => JsonConvert.DeserializeObject<LightCalcsProject>(json, SettingsStore.JsonSettings);

        /// <summary>
        /// The project of this document: the stored one, else a new one (not saved) whose first area starts from
        /// <paramref name="startSettings"/> (the user's last Room page values; null = defaults).
        /// </summary>
        public static LightCalcsProject LoadOrCreate(string projectKey, string projectName, AnalysisSettings startSettings = null) =>
            Load(projectKey) ?? Create(projectKey, projectName, startSettings);

        /// <summary>A new project (not saved) with one area that starts from <paramref name="startSettings"/>.</summary>
        public static LightCalcsProject Create(string projectKey, string projectName, AnalysisSettings startSettings = null)
        {
            var project = new LightCalcsProject { ProjectKey = projectKey ?? "", ProjectName = projectName ?? "" };
            project.ProjectInfo.ProjectName = projectName ?? "";
            var area = new AnalysisArea { Name = "Area 1", Settings = startSettings?.Clone() ?? new AnalysisSettings() };
            project.Areas.Add(area);
            project.ActiveAreaId = area.Id;
            project.Normalise();
            return project;
        }
    }
}
