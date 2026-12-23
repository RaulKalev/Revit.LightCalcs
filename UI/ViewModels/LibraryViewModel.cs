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
    /// one. The files are read in the background and never changed; new ones from the web are added when the user says so.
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
        /// <param name="choose">The file to choose when the folder is read; null keeps the one chosen now.</param>
        public async void Read(string choose = null)
        {
            _reading?.Cancel();
            _reading = null;
            if (!HasFolder) { Tell(); return; }
            var cts = _reading = new CancellationTokenSource();
            string folder = Folder;
            _preferred = choose ?? Selected?.FilePath ?? _preferred;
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
                // A file just added is seen, whatever was searched for
                if (choose != null && !all.Any(l => l.IsFile(choose) && IsShown(l)))
                {
                    _search = "";
                    _manufacturer = AllMakers;
                    OnPropertyChanged(nameof(Search));
                }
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

        // ---- Light files from the web

        private readonly Dictionary<string, (long, DateTime)> _lookedAt = new Dictionary<string, (long, DateTime)>(StringComparer.OrdinalIgnoreCase);
        private List<LightFileOffer> _offers = new List<LightFileOffer>();
        private DateTime? _webSinceUtc;
        private bool _looking, _adding;

        /// <summary>The web search for what is typed in the search field. From now on downloads are looked at.</summary>
        public string GoToWeb()
        {
            _webSinceUtc = _webSinceUtc ?? DateTime.UtcNow;
            return LightFileImport.SearchPage(Search);
        }

        /// <summary>Whether the user went to the web from this window, so that <see cref="LookForDownloads"/> has something to look for.</summary>
        public bool IsWaitingForDownloads => _webSinceUtc != null;

        /// <summary>Offers the light files that came into <paramref name="folder"/> since the user went to the web. Nothing is copied yet.</summary>
        public async void LookForDownloads(string folder)
        {
            if (!(_webSinceUtc is DateTime since) || _looking || _adding) return;
            _looking = true;
            try
            {
                List<FileInfo> changed = (await Task.Run(() => LightFileImport.NewIn(folder, since)))
                    .Where(f => !_lookedAt.TryGetValue(f.FullName, out (long, DateTime) seen) || seen != (f.Length, f.LastWriteTimeUtc)).ToList();
                if (changed.Count == 0) return;
                // Other downloads and files the browser still holds are passed over; a file is looked at again when it changes
                List<LightFileOffer> found = await Task.Run(() => LightFileImport.Find(changed.Select(f => f.FullName), new List<string>()));
                foreach (FileInfo f in changed) _lookedAt[f.FullName] = (f.Length, f.LastWriteTimeUtc);
                if (found.Count == 0 || _adding) return;
                _offers = _offers.Concat(found).ToList();
                Say(_offers.Count == 1 ? "New light file in your downloads" : $"{_offers.Count} new light files in your downloads", NamesOf(_offers.Select(o => o.Name)));
            }
            catch (Exception ex) { FileLogger.Log($"Luminaire library, downloads: {ex}"); }
            finally { _looking = false; }
        }

        /// <summary>Adds the offered downloads to the library.</summary>
        public void AddOffers() => Add(() => _offers, new List<string>());

        /// <summary>Adds files the user chose or dropped on the window: light files and ZIP packages.</summary>
        public void AddFiles(IEnumerable<string> paths)
        {
            var problems = new List<string>();
            List<string> files = paths.ToList();
            Add(() => LightFileImport.Find(files, problems), problems);
        }

        private async void Add(Func<List<LightFileOffer>> offers, List<string> problems)
        {
            if (!HasFolder || _adding) return;
            _adding = true;
            string folder = Folder;
            List<LibraryLuminaire> present = _all;
            try
            {
                LightFileImportResult r = await Task.Run(() => LightFileImport.Add(offers(), folder, present));
                problems.AddRange(r.Problems);
                foreach (string p in problems) FileLogger.Log("Luminaire library: " + p);
                List<string> files = r.Added.Count > 0 ? r.Added : r.Present;
                _offers = new List<LightFileOffer>();
                string names = NamesOf(files.Select(Path.GetFileNameWithoutExtension));
                Say(r.Added.Count > 1 ? $"{r.Added.Count} light files added to the library" : r.Added.Count == 1 ? "Light file added to the library"
                    : r.Present.Count > 0 ? "Already in the library" : "Nothing was added", problems.Count > 0 ? UiText.T(problems[0]) : names);
                if (files.Count > 0) Read(files[0]);
            }
            catch (Exception ex)
            {
                FileLogger.Log($"Luminaire library, adding: {ex}");
                Say("Nothing was added", ex.Message);
            }
            finally { _adding = false; }
        }

        private static string NamesOf(IEnumerable<string> names)
        {
            List<string> all = names.ToList();
            return string.Join(", ", all.Take(4)) + (all.Count > 4 ? " …" : "");
        }

        /// <summary>What came from the web, or what became of it; empty when there is nothing to say.</summary>
        public string NewsTitle { get; private set; } = "";
        /// <summary>As it is shown: names of files are never translated.</summary>
        public string NewsText { get; private set; } = "";
        public bool HasOffers => _offers.Count > 0;

        public void CloseNews()
        {
            _offers = new List<LightFileOffer>();
            Say("", "");
        }

        private void Say(string title, string text)
        {
            NewsTitle = title;
            NewsText = text;
            foreach (string p in new[] { nameof(NewsTitle), nameof(NewsText), nameof(HasOffers) }) OnPropertyChanged(p);
        }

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
        public string EmptyText => !HasFolder ? "Choose the folder where you keep IES and LDT files. The plugin reads it with its subfolders and changes none of your files."
            : _status.Length > 0 ? _status
            : _all.Count == 0 ? "The folder and its subfolders have no IES or LDT files. Find some on the web or add your own."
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
