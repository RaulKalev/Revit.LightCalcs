using System.Collections.Generic;
using System.ComponentModel;
using LightCalcs.Domain;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>
    /// ViewModel for a single picked type group row in the Luminaires tab.
    /// </summary>
    public class LuminaireGroupViewModel : INotifyPropertyChanged
    {
        private readonly LuminaireTypeGroup _group;

        public LuminaireGroupViewModel(LuminaireTypeGroup group)
        {
            _group = group;
        }

        /// <summary>Header of the detail card.</summary>
        public string DisplayName => $"{FamilyName} : {TypeName}";

        public string TypeKey => _group.TypeKey;
        public string FamilyName => _group.FamilyName;
        public string TypeName => _group.TypeName;
        public int Count => _group.Count;
        public int SampleElementId => _group.SampleElementId;

        public string LevelName
        {
            get
            {
                if (_group.Instances.Count == 0) return "";
                return _group.Instances[0].LevelName;
            }
        }

        // --- Type settings ---

        /// <summary>The mounting choices offered in the table.</summary>
        public static IEnumerable<MountingType> AvailableMountings { get; } =
            new[] { MountingType.Ceiling, MountingType.WallMounted };

        /// <summary>How elements of this type are mounted: wall-mounted ones aim horizontally (drag in the viewer).</summary>
        public MountingType Mounting
        {
            get => _group.Mapping.Mounting;
            set
            {
                if (_group.Mapping.Mounting != value)
                {
                    _group.Mapping.Mounting = value;
                    OnPropertyChanged(nameof(Mounting));
                    OnPropertyChanged(nameof(IsWallMounted));
                }
            }
        }

        public bool IsWallMounted => Mounting == MountingType.WallMounted;

        /// <summary>
        /// Export mapping for persistence.
        /// </summary>
        public LuminaireTypeMapping GetMapping()
        {
            _group.Mapping.TypeKey = _group.TypeKey;
            return _group.Mapping;
        }

        /// <summary>
        /// Apply a saved mapping.
        /// </summary>
        public void ApplyMapping(LuminaireTypeMapping mapping)
        {
            if (mapping == null) return;
            _group.Mapping = mapping;
            OnPropertyChanged(nameof(Mounting));
            OnPropertyChanged(nameof(IsWallMounted));
        }

        /// <summary>
        /// Get the underlying domain group.
        /// </summary>
        public LuminaireTypeGroup GetGroup() => _group;

        public event PropertyChangedEventHandler PropertyChanged;

        private void OnPropertyChanged(string name)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
