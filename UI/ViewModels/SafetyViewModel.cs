using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.UI.Language;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>A family type of the model; ticked = its pieces are safety equipment.</summary>
    public class SafetyTypeItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        private readonly Action _ticked;
        private bool _isTicked;
        private string _name;

        public SafetyTypeItem(PlacedType type, SafetyFamily marked, Action ticked)
        {
            Type = type;
            _isTicked = marked != null;
            _name = marked?.Name ?? SafetyEquipment.NameFor(type.TypeKey);
            _ticked = ticked;
        }

        public PlacedType Type { get; }
        public string TypeName => Type.TypeKey;
        public string Category => Type.Category;
        public int Count => Type.Count;
        public string Models => Type.Count == 0 ? UiText.T("Not found now") : string.Join(", ", Type.Models.Select(m => m.Length == 0 ? UiText.T("This model") : m));

        public bool IsTicked
        {
            get => _isTicked;
            set { _isTicked = value; Changed(nameof(IsTicked)); _ticked(); }
        }

        /// <summary>What the pieces are called in the results; an empty entry gives the family's name back.</summary>
        public string Name
        {
            get => _name;
            set { _name = string.IsNullOrWhiteSpace(value) ? SafetyEquipment.NameFor(TypeName) : value.Trim(); Changed(nameof(Name)); }
        }

        private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>The window where the user marks which families of the model are safety equipment (EN 1838, 4.2).</summary>
    public class SafetyViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        private readonly MainViewModel _main;
        private MainViewModel.SafetyReading _reading;
        private List<SafetyTypeItem> _all = new List<SafetyTypeItem>();

        public SafetyViewModel(MainViewModel main) { _main = main; }

        /// <summary>The types that match <see cref="Search"/>: the marked first, then the ones whose name sounds like it.</summary>
        public List<SafetyTypeItem> Types { get; private set; } = new List<SafetyTypeItem>();

        private string _search = "";
        public string Search
        {
            get => _search;
            set { _search = value ?? ""; Changed(); Filter(); }
        }

        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            private set { _isBusy = value; Changed(); Changed(nameof(CanUse)); }
        }
        public bool CanUse => !_isBusy && _reading != null;

        private string _problem = "";
        public string Problem { get => _problem; private set { _problem = value ?? ""; Changed(); } }

        public string Summary => _reading == null ? "" : $"{_all.Count(t => t.IsTicked)} of {_all.Count} types marked";

        /// <summary>The linked models that could not be read; empty when all were.</summary>
        public string LinksNote => _reading == null || _reading.UnloadedLinks.Count == 0 ? "" : $"Not loaded, so not listed: {string.Join(", ", _reading.UnloadedLinks)}.";

        public Task Read() => Work(async () =>
        {
            Show(await _main.ReadSafetyTypes());
        });

        internal void Show(MainViewModel.SafetyReading reading)
        {
            _reading = reading;
            var marked = reading.Marked.ToDictionary(f => f.TypeKey);
            // A marked type stays listed when its link is not loaded or its pieces are gone
            var lost = marked.Keys.Except(reading.Types.Select(t => t.TypeKey)).Select(k => new PlacedType { TypeKey = k });
            _all = reading.Types.Concat(lost).Select(t => new SafetyTypeItem(t, marked.TryGetValue(t.TypeKey, out SafetyFamily f) ? f : null, () => Changed(nameof(Summary))))
                .OrderBy(t => t.IsTicked ? 0 : SafetyEquipment.LooksLikeIt(t.TypeName) ? 1 : 2).ThenBy(t => t.TypeName, StringComparer.CurrentCultureIgnoreCase).ToList();
            Filter();
            Changed(nameof(Summary));
            Changed(nameof(LinksNote));
            Changed(nameof(CanUse));
        }

        /// <summary>Uses the ticked types; true when it worked.</summary>
        public async Task<bool> Use()
        {
            bool done = false;
            await Work(async () => done = await _main.UseSafetyFamilies(_reading, _all.Where(t => t.IsTicked).Select(t => new SafetyFamily { TypeKey = t.TypeName, Name = t.Name }).ToList()));
            return done;
        }

        private void Filter()
        {
            string[] words = _search.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            Types = _all.Where(t => words.All(w => (t.TypeName + " " + t.Name + " " + t.Category).IndexOf(w, StringComparison.CurrentCultureIgnoreCase) >= 0)).ToList();
            Changed(nameof(Types));
        }

        private async Task Work(Func<Task> work)
        {
            if (_isBusy) return;
            Problem = "";
            IsBusy = true;
            try { await work(); }
            catch (Exception e)
            {
                FileLogger.Log($"Safety equipment window: {e}");
                Problem = e.Message;
            }
            IsBusy = false;
        }

        private void Changed([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
