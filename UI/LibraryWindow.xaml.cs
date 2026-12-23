using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LightCalcs.Photometry;
using LightCalcs.Report.Pdf;
using LightCalcs.UI.Language;
using LightCalcs.UI.ViewModels;
using SkiaSharp;
using SkiaSharp.Views.Desktop;

namespace LightCalcs.UI
{
    /// <summary>
    /// The luminaire library: a linked folder of light files, a list to search and the data sheet of the chosen luminaire. The
    /// content is in <see cref="LibraryViewModel"/>; here are the dialogs and the drawing of the polar curve.
    /// </summary>
    public partial class LibraryWindow : Window
    {
        /// <summary>Report units (points) to window units, so that the curve's labels are readable on screen.</summary>
        const float PolarScale = 1.55f;

        static readonly SKTypeface Font = SkiaReportPainter.ResolveTypeface(SKFontStyle.Normal);

        readonly LibraryViewModel _vm;
        readonly LuminaireGroupViewModel _target;

        /// <summary>Looks for downloads while the user is on the web.</summary>
        readonly DispatcherTimer _downloads = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        /// <summary>The light file the user chose; null when none.</summary>
        public string ChosenFile { get; private set; }

        public LibraryWindow(MainViewModel main, LuminaireGroupViewModel target)
        {
            InitializeComponent();
            DialogFrame.Apply(this);
            new ThemeManager(this).ApplyTheme();
            _target = target;
            DataContext = _vm = new LibraryViewModel(main, target);
            _vm.PropertyChanged += OnChanged;
            Loaded += (s, e) => { _vm.Read(); SearchBox.Focus(); };
            _downloads.Tick += (s, e) => _vm.LookForDownloads(DownloadsFolder());
            Closed += (s, e) => { _downloads.Stop(); _vm.Stop(); };
        }

        void OnChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(LibraryViewModel.Polar)) { SizePolar(); PolarCanvas.InvalidateVisual(); }
            else if (e.PropertyName == nameof(LibraryViewModel.IsIdle) && _vm.IsIdle && _vm.Selected != null) LuminaireList.ScrollIntoView(_vm.Selected);
        }

        // ------------------------------------------------------------------ folder and files

        void LinkFolder_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = UiText.T("Folder of your light files (IES, LDT)"), ShowNewFolderButton = false })
            {
                if (_vm.HasFolder && Directory.Exists(_vm.Folder)) dialog.SelectedPath = _vm.Folder;
                if (dialog.ShowDialog(new DialogOwner(this)) == System.Windows.Forms.DialogResult.OK) _vm.LinkFolder(dialog.SelectedPath);
            }
        }

        sealed class DialogOwner : System.Windows.Forms.IWin32Window
        {
            public DialogOwner(Window window) { Handle = new WindowInteropHelper(window).Handle; }
            public IntPtr Handle { get; }
        }

        void ReadAgain_Click(object sender, RoutedEventArgs e) => _vm.Read();

        void StopReading_Click(object sender, RoutedEventArgs e) => _vm.Stop();

        void ShowFile_Click(object sender, RoutedEventArgs e)
        {
            string file = _vm.Selected?.FilePath;
            if (file == null) return;
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true }); }
            catch (Win32Exception ex) { IO.FileLogger.Log("Luminaire library: the folder could not be opened: " + ex.Message); }
        }

        // ------------------------------------------------------------------ light files from the web

        void FindOnWeb_Click(object sender, RoutedEventArgs e)
        {
            string page = _vm.GoToWeb();
            try { Process.Start(new ProcessStartInfo(page) { UseShellExecute = true }); }
            catch (Win32Exception ex) { IO.FileLogger.Log("Luminaire library: the browser could not be opened: " + ex.Message); }
            _downloads.Start();
        }

        void AddFiles_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = UiText.T("Add light files to the library"),
                Filter = UiText.T("Light files and ZIP packages") + "|*.ies;*.ldt;*.zip",
                CheckFileExists = true, Multiselect = true
            };
            string downloads = DownloadsFolder();
            if (Directory.Exists(downloads)) dialog.InitialDirectory = downloads;
            if (dialog.ShowDialog(this) == true) _vm.AddFiles(dialog.FileNames);
        }

        void AddOffers_Click(object sender, RoutedEventArgs e) => _vm.AddOffers();

        void CloseNews_Click(object sender, RoutedEventArgs e) => _vm.CloseNews();

        void Window_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = _vm.HasFolder && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) _vm.AddFiles(files);
            e.Handled = true;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

        /// <summary>The user's downloads folder, also when it was moved; empty when Windows does not say.</summary>
        static string DownloadsFolder()
        {
            IntPtr path = IntPtr.Zero;
            try { return SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out path) == 0 ? Marshal.PtrToStringUni(path) : ""; }
            finally { Marshal.FreeCoTaskMem(path); }
        }

        // ------------------------------------------------------------------ choosing

        void Use_Click(object sender, RoutedEventArgs e)
        {
            if (_vm.CanUse) Choose(_vm.Selected.FilePath);
        }

        void LuminaireList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // Only on a row: a double click on a column header or the scroll bar chooses nothing
            for (var d = e.OriginalSource as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is System.Windows.Controls.DataGridRow) { Use_Click(sender, e); return; }
        }

        void OtherFile_Click(object sender, RoutedEventArgs e)
        {
            string file = AskFile(this, _target);
            if (file != null) Choose(file);
        }

        void Choose(string file)
        {
            ChosenFile = file;
            DialogResult = true;
        }

        /// <summary>Asks for one light file of the disk, starting where the type's file is; null when cancelled.</summary>
        internal static string AskFile(Window owner, LuminaireGroupViewModel type)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = UiText.T("Light distribution of {0}", type.DisplayName),
                Filter = UiText.T("Photometric files (*.ies;*.ldt)") + "|*.ies;*.ldt",
                CheckFileExists = true
            };
            if (type.PhotometricFilePath.Length > 0)
            {
                string dir = Path.GetDirectoryName(LightFileParts.First(type.PhotometricFilePath));
                if (Directory.Exists(dir)) dialog.InitialDirectory = dir;
            }
            return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
        }

        // ------------------------------------------------------------------ polar curve

        void PolarCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => SizePolar();

        /// <summary>A whole circle needs twice the height of the half one.</summary>
        void SizePolar()
        {
            if (_vm?.Polar == null || !(PolarCanvas.ActualWidth > 0)) return;
            PolarCanvas.Height = (PolarPainter.BoxHeight(_vm.Polar, BoxWidth) + PolarPainter.LegendHeight + 4) * PolarScale;
        }

        float BoxWidth => (float)PolarCanvas.ActualWidth / PolarScale - 8;

        void PolarCanvas_PaintSurface(object sender, SKPaintSurfaceEventArgs e)
        {
            SKCanvas canvas = e.Surface.Canvas;
            canvas.Clear(SKColors.Transparent);
            if (_vm?.Polar == null || !(PolarCanvas.ActualWidth > 0)) return;
            canvas.Scale((float)(e.Info.Width / PolarCanvas.ActualWidth) * PolarScale);
            PolarPainter.Paint(canvas, _vm.Polar, SKRect.Create(4, 4, BoxWidth, PolarPainter.BoxHeight(_vm.Polar, BoxWidth)), new PolarColours
            {
                Grid = Palette("Text.Disabled"), Text = Palette("Text.Secondary"), Behind = Palette("Surface.Raised"), Legend = Palette("Text.Primary"),
                C0 = Palette("Accent.Text"), C90 = Palette("Status.Error")
            }, Font);
        }

        SKColor Palette(string key) =>
            TryFindResource(key) is SolidColorBrush b ? new SKColor(b.Color.R, b.Color.G, b.Color.B, b.Color.A) : SKColors.Gray;
    }
}
