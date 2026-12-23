using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.UI.Language;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>One saved picture in the list.</summary>
    public class PhotoRow : INotifyPropertyChanged
    {
        private readonly MainViewModel _main;
        private ImageSource _thumbnail;

        public PhotoRow(MainViewModel main, PhotoRecord photo) { _main = main; Photo = photo; }

        public PhotoRecord Photo { get; }
        public string Title => Photo.Subject.Length > 0 ? Photo.Subject : Path.GetFileNameWithoutExtension(Photo.Path);

        /// <summary>"Normal lighting · 23 Dec 14:42 · 1920 × 1080 · 21 s"</summary>
        public string Info => string.Join(" · ", UiText.T(MainViewModel.LightingName(Photo.Mode)), Photo.MadeUtc.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.CurrentCulture),
            $"{Photo.Width}\u00A0×\u00A0{Photo.Height}", $"{Photo.Seconds:0}\u00A0s");

        public ImageSource Thumbnail
        {
            get => _thumbnail;
            internal set { _thumbnail = value; OnPropertyChanged(nameof(Thumbnail)); }
        }

        public bool IsInReport
        {
            get => _main.IsPhotoInReport(Photo);
            set => _main.SetPhotoInReport(Photo, value);
        }

        public bool IsOnCover
        {
            get => _main.IsPhotoOnCover(Photo);
            set => _main.SetPhotoOnCover(Photo, value);
        }

        internal void Refresh()
        {
            OnPropertyChanged(nameof(IsInReport));
            OnPropertyChanged(nameof(IsOnCover));
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// The project's latest photorealistic pictures, newest first, each with what it shows and whether it is in the report. Beside
    /// the 3D view and in the report window; both follow <see cref="MainViewModel.PhotosChanged"/>.
    /// </summary>
    public class PhotoGalleryViewModel : INotifyPropertyChanged, IDisposable
    {
        /// <summary>More are only in the folder.</summary>
        private const int Most = 40;

        private readonly MainViewModel _main;
        private int _reading, _older;

        public PhotoGalleryViewModel(MainViewModel main)
        {
            _main = main;
            _main.PhotosChanged += Read;
            Read();
        }

        public ObservableCollection<PhotoRow> Rows { get; } = new ObservableCollection<PhotoRow>();
        public MainViewModel Main => _main;

        public bool HasFolder => _main.PhotoFolder.Length > 0;
        public string FolderText => HasFolder ? _main.PhotoFolder : UiText.T("The folder is asked before the first picture");
        public bool IsEmpty => Rows.Count == 0;
        public string OlderText => _older > 0 ? UiText.T("{0} older pictures are in the folder", _older) : "";

        /// <summary>Reads the list again. The files are looked at in the background: the folder may be on a slow drive.</summary>
        public async void Read()
        {
            int reading = ++_reading;
            List<PhotoRecord> photos = _main.Photos;
            try
            {
                List<PhotoRecord> there = await Task.Run(() => PhotoStore.Latest(photos));
                if (reading != _reading) return;
                List<PhotoRecord> shown = there.Take(Most).ToList();
                _older = there.Count - shown.Count;
                if (shown.SequenceEqual(Rows.Select(r => r.Photo))) foreach (PhotoRow r in Rows) r.Refresh();
                else
                {
                    Dictionary<PhotoRecord, PhotoRow> known = Rows.ToDictionary(r => r.Photo);
                    Rows.Clear();
                    foreach (PhotoRecord p in shown)
                    {
                        PhotoRow row = known.TryGetValue(p, out PhotoRow old) ? old : new PhotoRow(_main, p);
                        row.Refresh();
                        Rows.Add(row);
                    }
                }
                foreach (string p in new[] { nameof(HasFolder), nameof(FolderText), nameof(IsEmpty), nameof(OlderText) }) OnPropertyChanged(p);
                foreach (PhotoRow row in Rows.Where(r => r.Thumbnail == null).ToList())
                {
                    ImageSource small = await Task.Run(() => Small(row.Photo.Path));
                    if (reading != _reading) return;
                    row.Thumbnail = small;
                }
            }
            catch (Exception e) { FileLogger.Log($"The list of pictures could not be read: {e}"); }
        }

        private static ImageSource Small(string path)
        {
            try
            {
                // From memory: given the file itself, WPF holds it open and the user could not delete or move it
                using (var file = new MemoryStream(File.ReadAllBytes(path)))
                {
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.DecodePixelWidth = 240;
                    image.StreamSource = file;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
            }
            catch (Exception e)
            {
                FileLogger.Log($"Picture {path} could not be shown: {e.Message}");
                return null;
            }
        }

        public void Dispose()
        {
            _reading++;
            _main.PhotosChanged -= Read;
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
