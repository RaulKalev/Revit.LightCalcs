using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.Photometry;
using Newtonsoft.Json.Linq;
using static LightCalcs.Automation.AutomationProtocol;

namespace LightCalcs.Automation
{
    /// <summary>
    /// The "setLightFile" operation: gives a luminaire type the light file the user named, as choosing it on the Luminaires
    /// page does. It holds in every area of the project and in the user's type library. Revit-free.
    /// </summary>
    public class AutomationLightFile
    {
        private static readonly string[] Fields = { "operation", "type", "path", "turnDeg", "category" };

        /// <summary>The type as the caller wrote it ("Family : Type").</summary>
        public string Type { get; private set; }
        public string FilePath { get; private set; }

        /// <summary>Turn of the light distribution; null = not given.</summary>
        public int? TurnDeg { get; private set; }

        /// <summary>Reads the request and the file: a file that cannot be used is refused before anything changes.</summary>
        public static AutomationLightFile Parse(JObject json)
        {
            var unknown = json.Properties().Select(p => p.Name).Where(n => !Fields.Contains(n)).ToList();
            if (unknown.Count > 0)
                throw new AutomationRefusedException($"Unknown field(s): {string.Join(", ", unknown)}. Fields: {string.Join(", ", Fields.Skip(1))}.");
            // Explorer's "Copy as path" puts the path in quotes
            var r = new AutomationLightFile { Type = Text(json, "type"), FilePath = Text(json, "path").Trim('"').Trim() };
            if (r.Type.Length == 0) throw new AutomationRefusedException("Give 'type' as \"Family : Type\".");
            if (r.FilePath.Length == 0) throw new AutomationRefusedException("Give 'path': the user's IES or LDT file for this type. None is assumed.");
            if (r.FilePath.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathRooted(r.FilePath))
                throw new AutomationRefusedException($"'{r.FilePath}' is no full path. Give the whole path, with its folder.");

            JToken turn = json["turnDeg"];
            if (turn != null && turn.Type != JTokenType.Null)
            {
                double v = turn.Type == JTokenType.Integer || turn.Type == JTokenType.Float ? turn.Value<double>() : double.NaN;
                if (v != 0 && v != 90 && v != 180 && v != 270) throw new AutomationRefusedException("'turnDeg' must be 0, 90, 180 or 270.");
                r.TurnDeg = (int)v;
            }
            string problem = PhotometryLibrary.Load(r.FilePath).Problem;
            if (problem != null) throw new AutomationRefusedException("The light file cannot be used, so nothing changed. " + problem);
            return r;
        }

        /// <summary>
        /// Gives the type the file in <paramref name="project"/> (null when it has no areas yet) and in the user's
        /// <paramref name="library"/>, and returns the answer. <paramref name="inModel"/>: the luminaire types loaded in
        /// the model, placed or not, with the settings they have now.
        /// </summary>
        public JObject ApplyTo(LightCalcsProject project, List<LuminaireTypeMapping> library, IReadOnlyCollection<LuminaireTypeGroup> inModel)
        {
            LuminaireTypeGroup group = inModel.FirstOrDefault(g => g.TypeKey == Type)
                ?? inModel.FirstOrDefault(g => string.Equals(g.TypeKey, Type, StringComparison.OrdinalIgnoreCase))
                ?? throw new AutomationRefusedException($"The model has no luminaire type '{Type}'. See 'types'.",
                    new JObject { ["types"] = new JArray(inModel.Select(g => g.TypeKey).OrderBy(k => k)) });
            LuminaireTypeMapping mapping = group.Mapping.Clone();
            mapping.TypeKey = group.TypeKey;
            string before = mapping.PhotometricFilePath ?? "";
            int turnBefore = mapping.PhotometryTurnDeg;
            mapping.PhotometricFilePath = FilePath;
            mapping.PhotometryTurnDeg = TurnDeg ?? turnBefore;

            List<AnalysisArea> changed = project?.ShareLightFile(mapping, null) ?? new List<AnalysisArea>();
            LuminaireTypeMapping kept = library.FirstOrDefault(m => m.TypeKey == mapping.TypeKey);
            if (kept == null)
            {
                kept = mapping.Clone();
                kept.IsLeftOut = false;
                library.Add(kept);
            }
            kept.PhotometricFilePath = mapping.PhotometricFilePath;
            kept.PhotometryTurnDeg = mapping.PhotometryTurnDeg;

            JObject row = TypeRow(new LuminaireTypeGroup { TypeKey = group.TypeKey, Mapping = mapping, Instances = group.Instances }, false);
            PhotometricData data = PhotometryLibrary.Load(FilePath).Result.Data;
            var notes = new List<string>(data.Warnings);
            bool turns = data.Symmetry != PhotometricSymmetry.Rotational;
            if (turns && TurnDeg == null)
                notes.Add($"The light is not the same in all directions and 'turnDeg' was not given: {mapping.PhotometryTurnDeg} is used. Check the direction in the model.");
            if (mapping.Mounting == MountingType.Ceiling)
                notes.Add("The type is taken as ceiling-mounted, facing down. If it is on a wall, the user changes that on the Luminaires page.");
            return new JObject
            {
                ["type"] = row,
                ["fileSays"] = new JObject(data.Metadata.Where(m => m.Value.Length > 0).Select(m => new JProperty(m.Key, m.Value))),
                ["replacedPath"] = before.Length > 0 && !string.Equals(before, FilePath, StringComparison.OrdinalIgnoreCase) ? before : null,
                ["changedAreas"] = new JArray(changed.Select(a => a.Name)),
                ["areasToCalculateAgain"] = new JArray(changed.Where(a => a.Lightings.Any(m => a.In(m).ResultStatus == AreaResultStatus.Outdated)).Select(a => a.Name)),
                ["notes"] = new JArray(notes)
            };
        }
    }
}
