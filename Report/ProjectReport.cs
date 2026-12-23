using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.IO;

namespace LightCalcs.Report
{
    /// <summary>
    /// A stored project as a report request, with the file name and folder offered for it: the same for the report dialog and the
    /// automation API, so both write the same report.
    /// </summary>
    public static class ProjectReport
    {
        /// <summary>
        /// The project's areas as the report sees them, one entry per lighting: each one's last job (input and output read from
        /// the job files), its walls and luminaires and whether its results are current.
        /// </summary>
        public static List<ReportAreaData> AreasOf(LightCalcsProject project)
        {
            var list = new List<ReportAreaData>();
            foreach (AnalysisArea a in project.Areas.SelectMany(x => x.Lightings.Select(m => x.In(m))))
            {
                var (input, output) = JobSerializer.TryLoad(a.LastJobId);
                // A zone renamed after the run keeps its results: the report names it as it is called now
                foreach (CalculationZone z in a.Zones)
                {
                    foreach (CalculationZone old in input?.Zones?.Where(x => x.Id == z.Id) ?? new CalculationZone[0]) old.Name = z.Name;
                    foreach (ZoneResult r in output?.ZoneResults?.Where(x => x.ZoneId == z.Id) ?? new ZoneResult[0]) r.Name = z.Name;
                }
                if (a.Mode == CalculationMode.Exterior)
                {
                    JobInputBuilder.NameOutdoorArea(input?.Rooms, a.Name);
                    JobInputBuilder.NameOutdoorArea(output?.Rooms, a.Name);
                }
                list.Add(new ReportAreaData
                {
                    AreaId = a.KeyOf(a.Mode),
                    AreaName = a.Name,
                    Lighting = a.Other == null ? (CalculationMode?)null : a.Mode,
                    Mode = a.Mode,
                    Notes = a.Notes,
                    LevelName = a.LuminaireGroups.SelectMany(g => g.Instances).Select(i => i.LevelName).FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? "",
                    Input = input,
                    Output = output,
                    WallGroups = a.WallGroups,
                    LuminaireGroups = a.LuminaireGroups,
                    Required = a.Normal,
                    RequiredOutdoors = a.Exterior,
                    Status = input == null || output == null ? AreaResultStatus.NotCalculated : a.ResultStatus
                });
            }
            return list;
        }

        /// <summary>The project's report of these areas, with copies of its report settings, so it can be built in the background.</summary>
        public static ReportRequest Request(LightCalcsProject project, List<ReportAreaData> areas) => new ReportRequest
        {
            Project = project.ProjectInfo.Clone(),
            Criteria = project.Criteria.Clone(),
            Options = project.ReportOptions.Clone(),
            Areas = areas,
            ModelName = project.ProjectName,
            PluginVersion = typeof(ProjectReport).Assembly.GetName().Version?.ToString(3) ?? "",
            Date = DateTime.Now
        };

        /// <summary>Default file name: "Model – Lighting calculation report – 2026-11-03.pdf".</summary>
        public static string FileName(LightCalcsProject project, ReportLanguage language)
        {
            string stem = string.IsNullOrWhiteSpace(project.ProjectInfo.ProjectName) ? project.ProjectName : project.ProjectInfo.ProjectName;
            string name = $"{stem} – {new ReportText(language).ReportTitle} – {DateTime.Now:yyyy-MM-dd}.pdf";
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name;
        }

        /// <summary>The folder offered for saving: the last one used, else the model's folder.</summary>
        public static string Folder(LightCalcsProject project)
        {
            if (!string.IsNullOrEmpty(project.LastReportFolder) && Directory.Exists(project.LastReportFolder)) return project.LastReportFolder;
            try
            {
                string dir = Path.GetDirectoryName(project.ProjectKey ?? "");
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) return dir;
            }
            catch (ArgumentException) { }
            return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        /// <summary>The CSV files written beside a report: the room summary and the grid values.</summary>
        public static (string Rooms, string Values) CsvFiles(string pdfPath)
        {
            string stem = Path.Combine(Path.GetDirectoryName(pdfPath) ?? "", Path.GetFileNameWithoutExtension(pdfPath));
            return (stem + " – rooms.csv", stem + " – grid values.csv");
        }
    }
}
