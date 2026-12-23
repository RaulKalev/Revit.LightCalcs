using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LightCalcs.IO;
using LightCalcs.Photometry;
using LightCalcs.Report;
using LightCalcs.UI.Language;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>
    /// The luminaire library window: the light files of the linked folder, a search over them and the data sheet of the chosen
    /// one. The files are read in the background and never changed.
    /// </summary>
    public class LibraryViewModel : INotifyPropertyChanged
    {
        private readonly string AllMakers = UiText.T("All manufacturers");
        private readonly MainViewModel _main;
        private readonly LuminaireGroupViewModel _target;
        private CancellationTokenSource _reading;
        private List<LibraryLuminaire> _all = new List<LibraryLuminaire>();
        private string _search = "", _manufacturer, _status = "", _preferred, _shownFolder;
        private LibraryLuminaire _selected;
        private double _progress;

        /// <param name="target">The type of the model that gets the chosen file; null to only look.</param>
        public LibraryViewModel(MainViewModel main, LuminaireGroupViewModel target)
        {
            _main = main;
            _manufacturer = AllMakers;
            _target = target;
            _preferred = LightFileParts.First(target?.PhotometricFilePath);
            Show(_all);
        }

        // ---- Folder

        public string Folder => _main.LuminaireLibraryFolder;
        public bool HasFolder => Folder.Length > 0;
        public string FolderText => HasFolder ? Folder : "No folder linked yet";

        public void LinkFolder(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return;
            _main.LuminaireLibraryFolder = folder;
            OnPropertyChanged(nameof(HasFolder));
            OnPropertyChanged(nameof(FolderText));
            Read();
        }

        /// <summary>Reads the folder in the background; what was being read is dropped.</summary>
        public async void Read()
        {
            _reading?.Cancel();
            _reading = null;
            if (!HasFolder) { Tell(); return; }
            var cts = _reading = new CancellationTokenSource();
            string folder = Folder;
            _preferred = Selected?.FilePath ?? _preferred;
            if (folder != _shownFolder) Show(new List<LibraryLuminaire>());      // read again, the list stays until the new one is there
            _shownFolder = folder;
            Progress = 0;
            _status = "Looking for light files…";
            Tell();
            int shown = 0;
            var report = new Progress<(int Done, int Of)>(p =>
            {
                if (_reading != cts || p.Done <= shown) return;
                shown = p.Done;
                Progress = (double)p.Done / p.Of;
                _status = $"Reading {p.Done} of {p.Of} light files…";
                OnPropertyChanged(nameof(StatusText));
            });
            try
            {
                List<LibraryLuminaire> all = await Task.Run(() => LuminaireLibrary.Read(folder, cts.Token, (done, of) =>
                {
                    if (done % Math.Max(1, of / 100) == 0) ((IProgress<(int, int)>)report).Report((done, of));
                }), cts.Token);
                if (_reading != cts) return;
                _status = "";
                Show(all);
            }
            catch (OperationCanceledException) { if (_reading == cts) _status = "Stopped. Read the folder again to see its luminaires."; }
            catch (Exception ex)
            {
                FileLogger.Log($"Luminaire library: {ex}");
                if (_reading == cts) _status = "The folder could not be read: " + ex.Message;
            }
            finally
            {
                if (_reading == cts) { _reading = null; Tell(); }
                cts.Dispose();
            }
        }

        public void Stop() => _reading?.Cancel();

        public bool IsReading => _reading != null;
        public bool IsIdle => !IsReading;
        public double Progress { get => _progress; private set { _progress = value; OnPropertyChanged(nameof(Progress)); } }

        /// <summary>How the reading goes, else how many luminaires are shown.</summary>
        public string StatusText
        {
            get
            {
                if (_status.Length > 0 || !HasFolder) return _status;
                int shown = Luminaires.Count, bad = _all.Count(l => l.Problem != null), copies = _all.Sum(l => l.Copies.Count);
                return (shown == _all.Count ? $"{shown} light files" : $"{shown} of {_all.Count} light files") + (bad > 0 ? $", {bad} cannot be used" : "")
                    + (copies > 0 ? $"; {copies} identical copies not shown" : "");
            }
        }

        /// <summary>What to do when the list is empty.</summary>
        public string EmptyTitle => !HasFolder ? "Link your light file folder" : _all.Count == 0 ? "No light files" : "Nothing matches";
        public string EmptyText => !HasFolder ? "Choose the folder where you keep IES and LDT files. The plugin reads it with its subfolders and changes nothing in it."
            : _status.Length > 0 ? _status
            : _all.Count == 0 ? "The folder and its subfolders have no IES or LDT files."
            : "No luminaire has all these words. Try fewer words or another manufacturer.";
        public bool IsEmpty => IsIdle && Luminaires.Count == 0;

        // ---- List

        /// <summary>The luminaires the search leaves, in the order the user sorted them.</summary>
        public ListCollectionView Luminaires { get; private set; }
        public List<string> Manufacturers { get; private set; }

        public string Search
        {
            get => _search;
            set { _search = value ?? ""; Filter(); }
        }

        public string SelectedManufacturer
        {
            get => _manufacturer;
            set
            {
                _manufacturer = value ?? AllMakers;
                OnPropertyChanged(nameof(SelectedManufacturer));
                Filter();
            }
        }

        private bool IsShown(object o) => ((LibraryLuminaire)o).Matches(_search, _manufacturer == AllMakers ? "" : _manufacturer);

        private void Filter()
        {
            Luminaires.Refresh();
            Tell();
        }

        private void Show(List<LibraryLuminaire> all)
        {
            _all = all;
            Manufacturers = new[] { AllMakers }.Concat(all.Select(l => l.Manufacturer).Where(m => m.Length > 0)
                .GroupBy(m => m, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).OrderBy(m => m, StringComparer.CurrentCultureIgnoreCase)).ToList();
            // The manufacturer stays chosen when the folder is read again and still has it
            string maker = Manufacturers.FirstOrDefault(m => string.Equals(m, _manufacturer, StringComparison.OrdinalIgnoreCase)) ?? AllMakers;
            Luminaires = new ListCollectionView(all) { Filter = IsShown };
            OnPropertyChanged(nameof(Manufacturers));
            SelectedManufacturer = maker;
            OnPropertyChanged(nameof(Luminaires));
            Selected = all.FirstOrDefault(l => l.IsFile(_preferred) && IsShown(l));
        }

        // ---- The chosen luminaire

        public LibraryLuminaire Selected
        {
            get => _selected;
            set
            {
                if (_selected == value) return;
                _selected = value;
                OnPropertyChanged(nameof(Selected));
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(CanUse));
                ShowSheet(value);
            }
        }

        public bool HasSelection => Selected != null;

        /// <summary>Everything the file says about the luminaire, and what follows from its light.</summary>
        public List<KeyValuePair<string, string>> Sheet { get; private set; } = new List<KeyValuePair<string, string>>();
        public PolarFigure Polar { get; private set; }
        public bool HasPolar => Polar != null;
        public ImageSource Picture { get; private set; }

        /// <summary>What the reader noticed in the file, or why it cannot be used.</summary>
        public string Remarks { get; private set; } = "";

        private async void ShowSheet(LibraryLuminaire l)
        {
            Fill(new List<KeyValuePair<string, string>>(), null, null, l?.Problem ?? "");
            if (l == null) return;
            try
            {
                // UGR takes a moment, so the rest is shown first
                foreach (bool glare in new[] { false, true })
                {
                    LuminaireArticle a = null;
                    List<KeyValuePair<string, string>> sheet = null;
                    PolarFigure polar = null;
                    await Task.Run(() =>
                    {
                        a = LuminaireArticle.OfFile(l.FilePath, PhotometryLibrary.Load(l.FilePath), glare);
                        sheet = LuminaireLibrary.Sheet(a, UiText.ReportWords);
                        polar = a.Polar();
                    });
                    if (Selected != l) return;
                    Fill(sheet, polar, glare ? Picture : Load(a.ImagePath), a.Photometry.Problem ?? string.Join("\n", a.Photometry.Result.Data.Warnings));
                    if (a.Photometry.Problem != null) return;
                }
            }
            catch (Exception ex)
            {
                FileLogger.Log($"Luminaire library, {l.FilePath}: {ex}");
                if (Selected == l) Fill(Sheet, Polar, Picture, "The luminaire's data could not be worked out: " + ex.Message);
            }
        }

        private void Fill(List<KeyValuePair<string, string>> sheet, PolarFigure polar, ImageSource picture, string remarks)
        {
            Sheet = sheet;
            Polar = polar;
            Picture = picture;
            Remarks = remarks;
            foreach (string p in new[] { nameof(Sheet), nameof(Polar), nameof(HasPolar), nameof(Picture), nameof(HasPicture), nameof(Remarks) }) OnPropertyChanged(p);
        }

        public bool HasPicture => Picture != null;

        private static ImageSource Load(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;            // the file is not held open
                image.DecodePixelWidth = 600;
                image.UriSource = new Uri(path);
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception ex) when (ex is IOException || ex is NotSupportedException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is FormatException)
            {
                return null;                                             // a picture that cannot be shown is no loss
            }
        }

        // ---- Using it

        public bool HasTarget => _target != null;
        public string Subtitle => HasTarget ? "For the type " + _target.DisplayName : "The light files of your folder and what they say about each luminaire";
        public bool CanUse => HasTarget && Selected != null && Selected.Problem == null;

        private void Tell()
        {
            foreach (string p in new[] { nameof(IsReading), nameof(IsIdle), nameof(StatusText), nameof(EmptyTitle), nameof(EmptyText), nameof(IsEmpty) }) OnPropertyChanged(p);
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
