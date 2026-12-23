using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using LightCalcs.Dialux;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Photometry;
using LightCalcs.Revit;
using LightCalcs.UI.Language;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>A luminaire type as DIALux shows it after the import, and the file that replaces the stand-in.</summary>
    public class DialuxTypeItem
    {
        public string Placeholder { get; set; }
        public string TypeName { get; set; }
        public int Count { get; set; }
        public string LightFile { get; set; }
    }

    /// <summary>A luminaire of the DIALux project that no type of the model stands for yet.</summary>
    public class DialuxProductItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        public DialuxProduct Product { get; set; }
        public string Title { get; set; }
        public string CountText { get; set; }
        public List<string> Types { get; set; }

        private string _type;
        public string Type
        {
            get => _type;
            set { _type = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Type))); }
        }
    }

    /// <summary>One change, with a tick for whether it is made.</summary>
    public class DialuxChangeItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        public DialuxChange Change { get; set; }
        public string Room { get; set; }
        public string Text { get; set; }

        private bool _isTicked;
        public bool IsTicked
        {
            get => _isTicked && CanTick;
            set { _isTicked = value; Changed(nameof(IsTicked)); }
        }

        private bool _canTick = true;
        public bool CanTick
        {
            get => _canTick;
            set { _canTick = value; Changed(nameof(CanTick)); Changed(nameof(IsTicked)); }
        }

        private string _type = "", _note = "";
        public string Type { get => _type; set { _type = value ?? ""; Changed(nameof(Type)); } }
        /// <summary>Why it cannot be made, or what to think of before.</summary>
        public string Note { get => _note; set { _note = value ?? ""; Changed(nameof(Note)); } }

        private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// The DIALux window: the shown area goes to DIALux as an STF file, and what was changed there comes back as a list the user confirms. Texts are
    /// English and the window translates them, but for what is said of a change, which is put together here.
    /// </summary>
    public class DialuxViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        private readonly MainViewModel _main;
        private MainViewModel.DialuxReading _reading;

        public DialuxViewModel(MainViewModel main) { _main = main; }

        public string AreaName => _main.AreaNameForDialux;
        public string SuggestedName => _main.SuggestedDialuxName;

        public void ShowArea() => Changed(nameof(AreaName));

        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            private set { _isBusy = value; Changed(); Changed(nameof(IsIdle)); Changed(nameof(CanApply)); }
        }
        public bool IsIdle => !_isBusy;

        private string _problem = "";
        /// <summary>Why the last step did not work; empty when it did.</summary>
        public string Problem { get => _problem; private set { _problem = value ?? ""; Changed(); } }

        // ---- To DIALux

        private bool _columns = true, _furniture;
        public bool Columns { get => _columns; set { _columns = value; Changed(); } }
        public bool Furniture { get => _furniture; set { _furniture = value; Changed(); } }

        public string SentFile { get; private set; } = "";
        public string SentText { get; private set; } = "";
        public bool IsSent => SentFile.Length > 0;
        public List<DialuxTypeItem> SentTypes { get; private set; } = new List<DialuxTypeItem>();
        public List<string> SentNotes { get; private set; } = new List<string>();

        public Task Send(string path) => Work(async () =>
        {
            DialuxExport e = await _main.SendToDialux(path, Columns, Furniture);
            SentFile = path;
            SentText = $"Saved: {e.Rooms.Count} room(s), {e.Luminaires.Count} luminaire(s), {e.Boxes.Count} box(es).";
            SentTypes = e.Types.Select(t => new DialuxTypeItem
            {
                Placeholder = "STF placeholder " + t.Number, TypeName = t.TypeKey, Count = e.Luminaires.Count(l => l.TypeKey == t.TypeKey), LightFile = LightFileParts.Names(t.LightFile)
            }).ToList();
            SentNotes = e.Notes;
            foreach (string p in new[] { nameof(SentFile), nameof(SentText), nameof(IsSent), nameof(SentTypes), nameof(SentNotes) }) Changed(p);
        });

        // ---- From DIALux

        public string ReadText { get; private set; } = "";
        public bool IsRead => _reading != null;
        public string VersionNote { get; private set; } = "";
        public List<string> RoomNotes { get; private set; } = new List<string>();
        public List<DialuxProductItem> NewProducts { get; private set; } = new List<DialuxProductItem>();
        public List<DialuxChangeItem> Changes { get; private set; } = new List<DialuxChangeItem>();
        public string ResultText { get; private set; } = "";

        public string ApplyText => $"Make {Changes.Count(c => c.IsTicked)} change(s) in Revit";
        public bool CanApply => IsIdle && Changes.Any(c => c.IsTicked);

        /// <summary>The tick over the list: null when only some are ticked.</summary>
        public bool? AllTicked
        {
            get
            {
                List<DialuxChangeItem> can = Changes.Where(c => c.CanTick).ToList();
                return can.Count > 0 && can.All(c => c.IsTicked) ? true : can.Any(c => c.IsTicked) ? (bool?)null : false;
            }
            set { foreach (DialuxChangeItem c in Changes.Where(c => c.CanTick)) c.IsTicked = value == true; }
        }

        public Task Read(string path) => Work(async () =>
        {
            Clear();
            Show(await _main.ReadDialux(path), "");
        });

        private void Clear()
        {
            _reading = null;
            ReadText = ResultText = VersionNote = "";
            RoomNotes = new List<string>();
            NewProducts = new List<DialuxProductItem>();
            Changes = new List<DialuxChangeItem>();
            ChangedAll();
        }

        private void Show(MainViewModel.DialuxReading reading, string result)
        {
            _reading = reading;
            DialuxComparison c = reading.Comparison;
            ResultText = result;
            ReadText = c.Changes.Count == 0
                ? $"The luminaires are as they were sent from the area {c.Sent.AreaName}: {c.Unchanged}."
                : $"Compared with the area {c.Sent.AreaName}, sent {c.Sent.SentUtc.ToLocalTime():yyyy-MM-dd HH:mm}. {c.Changes.Count} change(s), {c.Unchanged} luminaire(s) as they were.";
            VersionNote = c.Project.Version == EvoProject.CheckedVersion ? "" : $"This project is from DIALux evo {c.Project.Version}. LightCalcs has been checked with {EvoProject.CheckedVersion}, so look the changes over before you make them.";
            RoomNotes = c.RoomNotes;

            List<string> types = reading.Types.Select(t => t.TypeKey).ToList();
            NewProducts = c.Changes.Where(x => x.Now != null && (x.Kind == DialuxChangeKind.Added || x.IsOtherProduct)).Select(x => c.ProductOf(x.Now)).Distinct()
                .Where(p => !p.TypeKeys.Any(types.Contains)).Select(p => new DialuxProductItem { Product = p, Title = p.Product.Title, CountText = $"{p.Count} in DIALux", Types = types }).ToList();
            foreach (DialuxProductItem p in NewProducts) p.PropertyChanged += (s, e) => Judge();

            // So many gone at once is hardly meant: another project, or a storey deleted
            int removed = c.Changes.Count(x => x.Kind == DialuxChangeKind.Removed);
            bool many = removed > 3 && removed > c.Sent.Luminaires.Count / 2;
            Changes = c.Changes.Select(x => new DialuxChangeItem
            {
                Change = x, Room = x.Room, Text = string.Join(", ", x.Texts.Select(UiText.T)), IsTicked = !(x.Kind == DialuxChangeKind.Removed && many) && !(x.Sent != null && reading.MovedInRevit.Contains(x.Sent.Key))
            }).ToList();
            foreach (DialuxChangeItem i in Changes) i.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(DialuxChangeItem.IsTicked)) RefreshCount(); };
            Judge();
            ChangedAll();
        }

        /// <summary>The model's type an added luminaire or one with another product gets; empty when the user has not said.</summary>
        private string TypeOf(DialuxChange c)
        {
            if (c.Kind == DialuxChangeKind.Removed || (c.Kind == DialuxChangeKind.Moved && !c.IsOtherProduct)) return c.Sent.TypeKey;
            DialuxProduct product = _reading.Comparison.ProductOf(c.Now);
            return product.TypeKeys.FirstOrDefault(t => _reading.Types.Any(l => l.TypeKey == t)) ?? NewProducts.FirstOrDefault(p => p.Product == product)?.Type ?? "";
        }

        /// <summary>Which changes can be made, and what is said beside them.</summary>
        private void Judge()
        {
            foreach (DialuxChangeItem i in Changes)
            {
                DialuxChange c = i.Change;
                string type = TypeOf(c);
                i.Type = type.Length > 0 ? type : _reading.Comparison.ProductOf(c.Now).Product.Title;
                string stop = c.IsLinked ? "In a linked model: change it there" : c.Sent != null && _reading.GoneInRevit.Contains(c.Sent.Key) ? "Not in the Revit model any more" : type.Length == 0 ? "Choose its type above" : "";
                i.CanTick = stop.Length == 0;
                i.Note = stop.Length > 0 ? stop : c.Sent != null && _reading.MovedInRevit.Contains(c.Sent.Key) ? "Also moved in Revit since it was sent" : "";
            }
            RefreshCount();
        }

        private void RefreshCount()
        {
            foreach (string p in new[] { nameof(ApplyText), nameof(CanApply), nameof(AllTicked) }) Changed(p);
        }

        public Task Apply() => Work(async () =>
        {
            MainViewModel.DialuxReading reading = _reading;
            DialuxApplied done = await _main.ApplyDialux(reading, Changes.Where(c => c.IsTicked).Select(c => c.Change).ToList(), TypeOf);
            string text = $"{done.Made.Count} change(s) made in Revit.";
            if (done.Made.Count > 0) text += " Undo in Revit takes them back.";
            if (done.Refused.Count > 0) text += $" Not made: {done.Refused.Count}, see the notes in the list.";
            // What is left, compared with the model as it is now
            Show(await _main.CompareAgain(reading), text);
            foreach (DialuxChangeItem i in Changes)
                if (done.Refused.Where(r => (r.Key.Sent ?? (object)r.Key.Now) == (i.Change.Sent ?? (object)i.Change.Now)).Select(r => r.Value).FirstOrDefault() is string why) { i.IsTicked = false; i.Note = why; }
        });

        private async Task Work(Func<Task> work)
        {
            if (_isBusy) return;
            Problem = "";
            IsBusy = true;
            try { await work(); }
            catch (Exception e)
            {
                FileLogger.Log($"DIALux window: {e}");
                Problem = e.Message;
            }
            IsBusy = false;
        }

        private void ChangedAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        private void Changed([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
