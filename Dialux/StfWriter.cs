using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using LightCalcs.Domain;
using LightCalcs.Photometry;

namespace LightCalcs.Dialux
{
    /// <summary>
    /// Writes an area as an STF file, which every DIALux evo imports, the free one too. What is known of the format comes from files
    /// imported into DIALux evo 13.2: rooms of any shape, their heights (a lower room gets a suspended ceiling), reflectances,
    /// luminaires and plain boxes come in; doors and windows did not in any form tried.
    /// </summary>
    public static class StfWriter
    {
        /// <summary>
        /// DIALux puts the top of its stand-in luminaire at the height the file gives, and the light this far below it, metres. When the
        /// stand-in is replaced, the light stays where it was: so the file gives the light's height plus this.
        /// </summary>
        public const double LightBelowTopM = 0.1;

        public static void Write(DialuxExport export, string path) => File.WriteAllBytes(path, Bytes(Text(export)));

        public static string Text(DialuxExport export)
        {
            var sb = new StringBuilder();
            void Line(string text) => sb.Append(text).Append("\r\n");
            string At(double x, double y) => N(x - export.Shift.X) + " " + N(y - export.Shift.Y);

            Line("[VERSION]"); Line("STFF=1.0.5"); Line("Progname=LightCalcs"); Line("Progvers=1");
            Line("[Project]");
            Line("Name=" + Clean(export.AreaName));
            Line("Date=" + export.SentUtc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Line("Operator=LightCalcs");
            Line("NrRooms=" + export.Rooms.Count);
            for (int i = 0; i < export.Rooms.Count; i++) Line($"Room{i + 1}={export.Rooms[i].Section}");

            for (int i = 0; i < export.Rooms.Count; i++)
            {
                SentRoom room = export.Rooms[i];
                Line($"[{room.Section}]");
                Line("Name=" + Clean(room.Name));
                Line("Height=" + N(room.HeightM));
                Line("WorkingPlane=" + N(export.WorkingPlaneM));
                Line("NrPoints=" + room.Outline.Count);
                for (int k = 0; k < room.Outline.Count; k++) Line($"Point{k + 1}={At(room.Outline[k].X, room.Outline[k].Y)}");
                Line("R_Ceiling=" + N(export.Surfaces.CeilingReflectance));
                Line("R_Floor=" + N(export.Surfaces.FloorReflectance));
                for (int k = 0; k < room.Outline.Count; k++) Line($"R_Wall{k + 1}={N(export.Surfaces.WallReflectance)}");

                List<SentLuminaire> here = export.Luminaires.Where(l => l.Room == i).ToList();
                for (int k = 0; k < here.Count; k++)
                {
                    Line($"Lum{k + 1}=Lum{export.Types.First(t => t.TypeKey == here[k].TypeKey).Number}");
                    Line($"Lum{k + 1}.Pos={At(here[k].Light.X, here[k].Light.Y)} {N(here[k].Light.Z + LightBelowTopM)}");
                    Line($"Lum{k + 1}.Rot=0 0 {N(here[k].TurnDeg)}");
                }
                Line("NrLums=" + here.Count);
                Line("NrStruct=0");
                List<SentBox> boxes = export.Boxes.Where(b => b.Room == i).ToList();
                for (int k = 0; k < boxes.Count; k++)
                {
                    SentBox b = boxes[k];
                    Line($"Furn{k + 1}={Clean(b.Name)}");
                    Line($"Furn{k + 1}.Ref={room.Section}.F{k + 1}");
                    Line($"Furn{k + 1}.Rot=0 0 {N(b.TurnDeg)}");
                    Line($"Furn{k + 1}.Pos={At(b.Middle.X, b.Middle.Y)} {N(b.Middle.Z)}");
                    Line($"Furn{k + 1}.Size={N(b.WidthM)} {N(b.DepthM)} {N(b.HeightM)}");
                }
                Line("NrFurns=" + boxes.Count);
            }

            foreach (SentType type in export.Types)
            {
                PhotometricData d = Data(type.LightFile);
                Line($"[Lum{type.Number}]");
                Line("Manufacturer=Revit");
                Line("Name=" + Clean(type.TypeKey));
                Line("OrderNr=" + Clean(type.TypeKey));
                Line($"Box={N(Size(d?.HousingLengthM))} {N(Size(d?.HousingWidthM))} {N(Size(d?.HousingHeightM))}");
                Line("Shape=0");
                // Only the stand-in's own light: the light file replaces it
                Line("Load=" + N(d?.InputPowerW ?? 0));
                Line("Flux=" + N(d?.LampSets.FirstOrDefault()?.TotalFluxLm ?? 0));
                Line("NrLamps=1");
                Line("MountingType=1");
            }
            return sb.ToString();
        }

        static double Size(double? m) => m > 0.01 ? m.Value : 0.1;

        static PhotometricData Data(string lightFile)
        {
            if (string.IsNullOrEmpty(lightFile)) return null;
            LoadedPhotometry p = PhotometryLibrary.Load(lightFile);
            return p.Distribution == null ? null : p.Result.Data;
        }

        static string N(double v) => (Math.Abs(v) < 5e-5 ? 0 : v).ToString("0.000#", CultureInfo.InvariantCulture);

        static string Clean(string text)
        {
            text = new string((text ?? "").Select(c => char.IsControl(c) ? ' ' : c == '[' ? '(' : c == ']' ? ')' : c).ToArray()).Trim();
            return text.Length == 0 ? "-" : text;
        }

        /// <summary>
        /// The text in Windows-1252, which DIALux reads whatever the computer's language is. Letters it does not have lose their
        /// accents.
        /// </summary>
        internal static byte[] Bytes(string text)
        {
            const string high = "€\u0081‚ƒ„…†‡ˆ‰Š‹Œ\u008dŽ\u008f\u0090‘’“”•–—˜™š›œ\u009džŸ";
            var bytes = new List<byte>(text.Length);
            foreach (char c in text)
            {
                int k = high.IndexOf(c);
                if (c < 0x80 || (c >= 0xA0 && c <= 0xFF)) bytes.Add((byte)c);
                else if (k >= 0) bytes.Add((byte)(0x80 + k));
                else
                {
                    char plain = c.ToString().Normalize(NormalizationForm.FormD)[0];
                    bytes.Add(plain < 0x80 ? (byte)plain : (byte)'?');
                }
            }
            return bytes.ToArray();
        }

        /// <summary>
        /// Copies the types' light files into a folder, named after the stand-ins DIALux shows, so that each is found at once. Returns
        /// what could not be copied, in words for the user.
        /// </summary>
        public static List<string> CopyLightFiles(DialuxExport export, string folder)
        {
            var problems = new List<string>();
            foreach (SentType type in export.Types)
                foreach (string file in LightFileParts.Split(type.LightFile).Distinct(StringComparer.OrdinalIgnoreCase))
                    try
                    {
                        Directory.CreateDirectory(folder);
                        string to = Path.Combine(folder, $"{type.Number} - {Path.GetFileName(file)}");
                        File.Copy(file, to, true);
                        File.SetAttributes(to, FileAttributes.Normal);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)
                    {
                        problems.Add($"The light file of {type.TypeKey} could not be copied: {e.Message}");
                    }
            return problems;
        }
    }
}
