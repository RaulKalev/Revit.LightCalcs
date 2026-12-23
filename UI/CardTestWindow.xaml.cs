using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using LightCalcs.IO;
using LightCalcs.Rendering;
using LightCalcs.UI.Language;

namespace LightCalcs.UI
{
    /// <summary>Runs <see cref="CardTest"/> as it opens, shows its log and keeps it in a file beside the plugin's own log.</summary>
    public partial class CardTestWindow : Window
    {
        CancellationTokenSource _work;
        string _file;

        public CardTestWindow()
        {
            InitializeComponent();
            DialogFrame.Apply(this);
            new ThemeManager(this).ApplyTheme();
            Loaded += (s, e) => Start();
            Closed += (s, e) => _work?.Cancel();
        }

        async void Start()
        {
            if (_work != null) return;
            var cts = _work = new CancellationTokenSource();
            _file = null;
            LogBox.Text = PlaceText.Text = "";
            AgainButton.IsEnabled = CopyButton.IsEnabled = FolderButton.IsEnabled = false;
            Progress.Visibility = Visibility.Visible;
            var test = new CardTest { Host = $"{Process.GetCurrentProcess().MainModule?.FileVersionInfo.ProductName} {Process.GetCurrentProcess().MainModule?.FileVersionInfo.ProductVersion}, LightCalcs build {typeof(CardTest).Module.ModuleVersionId.ToString("N").Substring(0, 8)}" };
            try
            {
                VerdictText.Text = UiText.T("Reading the graphics card…");
                await Task.Run(() =>
                {
                    try { test.WindowsCards.AddRange(Direct3DView.Cards()); }
                    catch (Exception e) { test.WindowsCards.Add("could not be read: " + e.Message.Trim()); }
                    test.View3D = Direct3DView.CardInUse() + Speeds();
                });
                await test.Run(CyclesRunner.Find(), cts.Token, s => Dispatcher.BeginInvoke(new Action(() => { if (_work == cts && !cts.IsCancellationRequested) VerdictText.Text = UiText.T(s); })));
                string text = test.Text(DateTime.Now);
                _work = null;                                    // no late progress over the result
                VerdictText.Text = UiText.T(test.Verdict());
                LogBox.Text = text;
                CopyButton.IsEnabled = true;
                FileLogger.Log("Graphics card test: " + test.Verdict());
                string file = Path.Combine(Path.GetDirectoryName(FileLogger.LogPath), $"LightCalcs_CardTest_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
                File.WriteAllText(file, text, new UTF8Encoding(true));
                _file = file;
                FolderButton.IsEnabled = true;
                PlaceText.Text = UiText.T("Saved in your Documents: " + Path.GetFileName(file) + ". The log does not name you or this computer.");
            }
            catch (OperationCanceledException) { }               // the window was closed
            catch (Exception e)
            {
                FileLogger.Log($"Graphics card test: {e}");
                if (LogBox.Text.Length == 0) VerdictText.Text = UiText.T("The test failed: " + e.Message);
                else PlaceText.Text = UiText.T("The log could not be saved (" + e.Message + "). Use Copy log.");
            }
            _work = null;
            cts.Dispose();
            AgainButton.IsEnabled = true;
            Progress.Visibility = Visibility.Collapsed;
        }

        /// <summary>The last speeds the 3D view had here, from the plugin's log.</summary>
        static string Speeds()
        {
            try
            {
                return string.Concat(File.ReadLines(FileLogger.LogPath).Where(l => l.Contains("3D view moved for") || l.Contains("3D view: no graphics card")).Reverse().Take(3).Reverse().Select(l => Environment.NewLine + l));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return ""; }      // no log yet
        }

        void Again_Click(object sender, RoutedEventArgs e) => Start();

        void Copy_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(LogBox.Text); PlaceText.Text = UiText.T("The log is on the clipboard."); }
            catch (System.Runtime.InteropServices.ExternalException) { PlaceText.Text = UiText.T("Another program holds the clipboard. Try again."); }
        }

        void Folder_Click(object sender, RoutedEventArgs e)
        {
            if (_file == null) return;
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_file}\"") { UseShellExecute = true }); }
            catch (Exception ex) { PlaceText.Text = UiText.T("The folder could not be opened: " + ex.Message); }
        }
    }
}
