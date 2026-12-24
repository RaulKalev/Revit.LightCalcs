using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using LightCalcs.Domain;

namespace LightCalcs.IO
{
    /// <summary>
    /// Serializes and deserializes calculation job inputs/outputs to JSON files.
    /// Files are stored under %AppData%\RK Tools\LightCalcs\jobs\
    /// </summary>
    public static class JobSerializer
    {
        private static readonly string JobsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "RK Tools", "LightCalcs", "jobs");

        private static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,
            NullValueHandling = NullValueHandling.Ignore
        };

        private static void EnsureDirectory()
        {
            if (!Directory.Exists(JobsDir))
                Directory.CreateDirectory(JobsDir);
        }

        public static string GetInputPath(string jobId) =>
            Path.Combine(JobsDir, $"{jobId}_input.json");

        public static string GetOutputPath(string jobId) =>
            Path.Combine(JobsDir, $"{jobId}_output.json");

        public static void SaveInput(CalculationJobInput input)
        {
            EnsureDirectory();
            string path = GetInputPath(input.JobId);
            string json = JsonConvert.SerializeObject(input, JsonSettings);
            File.WriteAllText(path, json);
            Debug.WriteLine($"[LightCalcs] Job input saved: {path}");
        }

        public static void SaveOutput(CalculationJobOutput output)
        {
            EnsureDirectory();
            string path = GetOutputPath(output.JobId);
            string json = JsonConvert.SerializeObject(output, JsonSettings);
            File.WriteAllText(path, json);
            Debug.WriteLine($"[LightCalcs] Job output saved: {path}");
        }

        public static CalculationJobInput LoadInput(string jobId)
        {
            string path = GetInputPath(jobId);
            if (!File.Exists(path))
                throw new FileNotFoundException($"Job input not found: {path}");

            string json = File.ReadAllText(path);
            return JsonConvert.DeserializeObject<CalculationJobInput>(json, JsonSettings);
        }

        public static CalculationJobOutput LoadOutput(string jobId)
        {
            string path = GetOutputPath(jobId);
            if (!File.Exists(path))
                throw new FileNotFoundException($"Job output not found: {path}");

            string json = File.ReadAllText(path);
            return JsonConvert.DeserializeObject<CalculationJobOutput>(json, JsonSettings);
        }

        /// <summary>
        /// Why the plugin must not load <paramref name="output"/> into the viewer, the report or the Revit model, or null
        /// when it may: it must have completed with results, and every quantity must be registered and real. Synthetic
        /// test data (the harness's) and files with unknown quantities are refused, so they can never be drawn as a
        /// lighting result. The harness never reads outputs through this class.
        /// </summary>
        public static string RejectReason(CalculationJobOutput output)
        {
            if (output == null) return "no output";
            if (!output.IsCompleted() || output.Results == null || output.Results.Count == 0) return "no completed results";
            foreach (ResultQuantity q in output.Quantities ?? new System.Collections.Generic.List<ResultQuantity>())
            {
                if (!QuantityRegistry.IsRegistered(q)) return $"unknown result quantity {(int)q}";
                if (QuantityRegistry.Get(q).IsSyntheticTestData) return "synthetic test data, not a lighting result";
            }
            return null;
        }

        /// <summary>The output when <see cref="RejectReason"/> accepts it, else null (the reason is logged).</summary>
        static CalculationJobOutput Accept(CalculationJobOutput output, string file)
        {
            string reason = RejectReason(output);
            if (reason == null) return output;
            if (output != null && output.IsCompleted()) FileLogger.Log($"Job output {file} not loaded: {reason}.");
            return null;
        }

        /// <summary>
        /// The most recent output in the jobs directory that completed with results the plugin accepts
        /// (<see cref="RejectReason"/>), or null. Outputs of jobs that failed, were canceled or had no engine carry no
        /// values and are skipped, as are synthetic or foreign files.
        /// </summary>
        public static CalculationJobOutput LoadLatestOutput()
        {
            EnsureDirectory();
            var files = new DirectoryInfo(JobsDir).GetFiles("*_output.json").OrderByDescending(f => f.LastWriteTimeUtc);
            foreach (FileInfo f in files)
            {
                try
                {
                    var output = JsonConvert.DeserializeObject<CalculationJobOutput>(File.ReadAllText(f.FullName), JsonSettings);
                    if (Accept(output, f.Name) != null) return output;
                }
                catch (Exception ex)
                {
                    FileLogger.Log($"Job output {f.Name} could not be read: {ex.Message}");
                }
            }
            return null;
        }

        /// <summary>Whether both files of the job are on disk.</summary>
        public static bool Exists(string jobId) =>
            !string.IsNullOrEmpty(jobId) && File.Exists(GetInputPath(jobId)) && File.Exists(GetOutputPath(jobId));

        /// <summary>Deletes the job's files. One that cannot be deleted (in use) stays.</summary>
        public static void Delete(string jobId)
        {
            if (string.IsNullOrEmpty(jobId)) return;
            foreach (string path in new[] { GetInputPath(jobId), GetOutputPath(jobId) })
                try { File.Delete(path); }
                catch (Exception ex) { FileLogger.Log($"Job file {path} not deleted: {ex.Message}"); }
        }

        /// <summary>
        /// The job's input and output (an area's <c>LastJobId</c>), or nulls when either file is missing or unreadable,
        /// or the output is one the plugin does not accept (<see cref="RejectReason"/>: no completed results, synthetic or
        /// foreign data).
        /// </summary>
        public static (CalculationJobInput Input, CalculationJobOutput Output) TryLoad(string jobId)
        {
            if (string.IsNullOrEmpty(jobId)) return (null, null);
            try
            {
                if (!File.Exists(GetInputPath(jobId)) || !File.Exists(GetOutputPath(jobId))) return (null, null);
                CalculationJobOutput output = Accept(LoadOutput(jobId), jobId);
                return output == null ? (null, null) : (LoadInput(jobId), output);
            }
            catch (Exception ex)
            {
                FileLogger.Log($"Job {jobId} could not be read: {ex.Message}");
                return (null, null);
            }
        }

        /// <summary>The job's input alone, or null when its file is missing or unreadable.</summary>
        public static CalculationJobInput TryLoadInput(string jobId)
        {
            if (string.IsNullOrEmpty(jobId)) return null;
            try
            {
                return File.Exists(GetInputPath(jobId)) ? LoadInput(jobId) : null;
            }
            catch (Exception ex)
            {
                FileLogger.Log($"Input of job {jobId} could not be read: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// The most recent output written for <paramref name="areaId"/> and this lighting, or null. Only the start of each file is read
        /// to find its area, newest first.
        /// </summary>
        public static CalculationJobOutput LoadLatestOutputForArea(string areaId, CalculationMode mode)
        {
            if (string.IsNullOrEmpty(areaId) || !Directory.Exists(JobsDir)) return null;
            var files = new DirectoryInfo(JobsDir).GetFiles("*_output.json").OrderByDescending(f => f.LastWriteTimeUtc);
            string needle = "\"AreaId\": \"" + areaId + "\"";
            foreach (FileInfo f in files)
            {
                try
                {
                    char[] head = new char[4096];
                    int n;
                    using (var r = new StreamReader(f.FullName)) n = r.ReadBlock(head, 0, head.Length);
                    if (new string(head, 0, n).IndexOf(needle, StringComparison.Ordinal) < 0) continue;
                    var output = JsonConvert.DeserializeObject<CalculationJobOutput>(File.ReadAllText(f.FullName), JsonSettings);
                    if (Accept(output, f.Name) != null && Compute.LightingEngine.ModeOf(output) == mode) return output;
                }
                catch (Exception ex)
                {
                    FileLogger.Log($"Job output {f.Name} could not be read: {ex.Message}");
                }
            }
            return null;
        }

        /// <summary>
        /// Generate a new unique job ID based on timestamp.
        /// </summary>
        public static string NewJobId() =>
            $"job_{DateTime.Now:yyyyMMdd_HHmmss_fff}";
    }
}
