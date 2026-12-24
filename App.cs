using Autodesk.Revit.UI;
using ricaun.Revit.UI;
using System;
using System.IO;
using System.Runtime.InteropServices;
using LightCalcs.Commands;

namespace LightCalcs
{
    [AppLoader]
    public class App : IExternalApplication
    {
        private RibbonPanel ribbonPanel;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LoadLibrary(string dllToLoad);

        public Result OnStartup(UIControlledApplication application)
        {
            // Pre-load the native SkiaSharp library (embedded, or next to this DLL).
            // Required because Revit's working directory isn't the plugin folder.
            PreloadNativeSkia();

            string tabName = "RK Tools";

            try
            {
                application.CreateRibbonTab(tabName);
            }
            catch
            {
                // Tab already exists
            }

            ribbonPanel = application.CreateOrSelectPanel(tabName, "Tools");

            // The white icon on Revit's dark ribbon, the black one on the light ribbon. When the user changes the theme while
            // Revit runs, ricaun swaps "Light" and "Dark" everywhere in the file name, so the name must not hold "LightCalcs".
            string icon = UIThemeManager.CurrentTheme == UITheme.Dark ? "Icon-Dark.tiff" : "Icon-Light.tiff";
            var button = ribbonPanel.CreatePushButton<LightCalcsCommand>()
                .SetLargeImage("pack://application:,,,/LightCalcs;component/Assets/" + icon)
                .SetText("Light\r\nCalcs")
                .SetToolTip("Lighting calculations for Revit models.")
                .SetLongDescription("LightCalcs runs calculations on rooms using the placed devices and linked architectural geometry.");

            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            // The "RK Tools" / "Tools" panel is shared with other RK Tools plugins, so it is deliberately not removed here
            // (Remove() would delete their buttons too). Revit tears the ribbon down itself when it closes.
            return Result.Succeeded;
        }

        private const string EmbeddedSkiaResource = "LightCalcs.Native.libSkiaSharp.dll";

        private static void PreloadNativeSkia()
        {
            try
            {
                // 1. Embedded in this DLL (net8.0-windows). Loading it once by full path makes
                //    SkiaSharp's P/Invokes to "libSkiaSharp" bind to the already-loaded module.
                string extracted = ExtractEmbeddedSkia();
                if (extracted != null) { LoadLibrary(extracted); return; }

                // Location is empty when a loader (e.g. ricaun AppLoader) loads the DLL from bytes.
                string location = typeof(App).Assembly.Location;
                if (string.IsNullOrEmpty(location)) return;
                string assemblyDir = Path.GetDirectoryName(location);

                // 2. Flat next to the DLL
                string nativePath = Path.Combine(assemblyDir, "libSkiaSharp.dll");
                if (File.Exists(nativePath)) { LoadLibrary(nativePath); return; }

                // 3. x64 subfolder
                nativePath = Path.Combine(assemblyDir, "x64", "libSkiaSharp.dll");
                if (File.Exists(nativePath)) { LoadLibrary(nativePath); return; }

                // 4. runtimes folder structure (NuGet layout)
                nativePath = Path.Combine(assemblyDir, "runtimes", "win-x64", "native", "libSkiaSharp.dll");
                if (File.Exists(nativePath))
                    LoadLibrary(nativePath);
            }
            catch
            {
                // Non-fatal — SkiaSharp will try its own resolution
            }
        }

        /// <summary>
        /// Writes the embedded libSkiaSharp.dll to %LocalAppData%\RK Tools\LightCalcs\native\&lt;size&gt;\
        /// (reused while it matches) and returns its path, or null when this build has none embedded
        /// (net48, where Costura handles it). The file keeps its name so P/Invoke resolves it.
        /// </summary>
        private static string ExtractEmbeddedSkia()
        {
            using (Stream resource = typeof(App).Assembly.GetManifestResourceStream(EmbeddedSkiaResource))
            {
                if (resource == null) return null;

                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "RK Tools", "LightCalcs", "native", resource.Length.ToString());
                string path = Path.Combine(dir, "libSkiaSharp.dll");
                if (File.Exists(path) && new FileInfo(path).Length == resource.Length)
                    return path;

                // Write to a temp file and move into place, so a concurrent Revit never sees a partial DLL.
                Directory.CreateDirectory(dir);
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                using (FileStream file = File.Create(temp))
                    resource.CopyTo(file);
                try
                {
                    File.Move(temp, path);
                }
                catch (IOException)
                {
                    // Another Revit instance placed it first; use theirs.
                    File.Delete(temp);
                }
                return path;
            }
        }
    }
}
