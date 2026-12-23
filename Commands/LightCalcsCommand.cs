using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Runtime.InteropServices;

namespace LightCalcs.Commands
{
    [Transaction(TransactionMode.Manual)]
    public class LightCalcsCommand : IExternalCommand
    {
        private static UI.MainWindow _window;

        // Shared by every build of the plugin loaded in this Revit: AppLoader keeps the old one, whose window may be the open one
        private const string OpenWindowKey = "LightCalcs.WindowOpen";

        /// <summary>Whether a LightCalcs window is open in this Revit, also one of another loaded build that sets the mark.</summary>
        public static bool IsWindowOpen => AppDomain.CurrentDomain.GetData(OpenWindowKey) is true;

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        private const int SW_RESTORE = 9;

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                if (_window != null && _window.IsLoaded)
                {
                    IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(_window).Handle;
                    if (_window.WindowState == System.Windows.WindowState.Minimized)
                        ShowWindow(hwnd, SW_RESTORE);

                    _window.Activate();
                    _window.Focus();
                    SetForegroundWindow(hwnd);
                    return Result.Succeeded;
                }

                Open(commandData.Application);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
        }

        /// <summary>Opens the window. Runs in Revit's API context, which the window's external event needs.</summary>
        private static void Open(UIApplication uiApp)
        {
            UI.MainWindow window = _window = new UI.MainWindow(uiApp);
            IntPtr owner = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
            new System.Windows.Interop.WindowInteropHelper(window) { Owner = owner };

            window.Closed += (s, e) => { _window = null; AppDomain.CurrentDomain.SetData(OpenWindowKey, false); };
            window.Reopen = () =>
            {
                window.Close();
                Open(uiApp);
                // Not from here: the settings are a dialog, which would keep Revit in this event until it closes
                UI.MainWindow made = _window;
                made.Dispatcher.BeginInvoke(new Action(made.ShowSettings), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            };
            window.Show();
            AppDomain.CurrentDomain.SetData(OpenWindowKey, true);
        }
    }
}
