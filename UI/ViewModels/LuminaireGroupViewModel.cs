using System.Collections.Generic;
using System.ComponentModel;
using LightCalcs.Domain;
using LightCalcs.Photometry;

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
        public string DisplayName => _group.DisplayName;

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

        /// <summary>Whether luminaires of this type take part in the calculation.</summary>
        public bool IsUsed
        {
            get => !_group.Mapping.IsLeftOut;
            set
            {
                if (IsUsed == value) return;
                _group.Mapping.IsLeftOut = !value;
                OnPropertyChanged(nameof(IsUsed));
            }
        }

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

        // --- Light distribution ---

        /// <summary>The type's IES or LDT file (full path); empty = none.</summary>
        public string PhotometricFilePath
        {
            get => _group.Mapping.PhotometricFilePath ?? "";
            set
            {
                if (_group.Mapping.PhotometricFilePath == value) return;
                _group.Mapping.PhotometricFilePath = value ?? "";
                OnPhotometryChanged();
            }
        }

        /// <summary>Why the file cannot be used, or null.</summary>
        public string PhotometryProblem => PhotometryLibrary.Load(PhotometricFilePath).Problem;

        /// <summary>Text of the file button: the file's name.</summary>
        public string PhotometryLabel =>
            PhotometricFilePath.Length == 0 ? "Choose file…" : System.IO.Path.GetFileName(PhotometricFilePath);

        /// <summary>What the reader found in the file, or what is wrong with it.</summary>
        public string PhotometryToolTip
        {
            get
            {
                if (PhotometricFilePath.Length == 0) return "Choose the IES or LDT file with this type's light distribution";
                LoadedPhotometry p = PhotometryLibrary.Load(PhotometricFilePath);
                if (p.Problem != null) return p.Problem;
                PhotometricData d = p.Result.Data;
                string symmetry = d.Symmetry == PhotometricSymmetry.Rotational ? "the same in all directions"
                    : d.Symmetry == PhotometricSymmetry.AboutBothPlanes ? "symmetric lengthwise and crosswise"
                    : "asymmetric: check its direction";
                string text = $"{PhotometricFilePath}\n{p.Distribution.FluxLm():0} lm from the luminaire, {symmetry}";
                foreach (string w in d.Warnings) text += "\n" + w;
                return text;
            }
        }

        /// <summary>The turns offered in the table, degrees.</summary>
        public static IEnumerable<int> AvailableTurns { get; } = new[] { 0, 90, 180, 270 };

        /// <summary>Turn of the light distribution about the luminaire's axis (<see cref="LuminaireTypeMapping.PhotometryTurnDeg"/>).</summary>
        public int PhotometryTurnDeg
        {
            get => _group.Mapping.PhotometryTurnDeg;
            set
            {
                if (_group.Mapping.PhotometryTurnDeg == value) return;
                _group.Mapping.PhotometryTurnDeg = value;
                OnPropertyChanged(nameof(PhotometryTurnDeg));
            }
        }

        /// <summary>Sets the file and its turn together, so that no listener sees the new file with the old turn.</summary>
        public void SetLightFile(string path, int turnDeg)
        {
            bool file = PhotometricFilePath != path, turn = PhotometryTurnDeg != turnDeg;
            _group.Mapping.PhotometricFilePath = path ?? "";
            _group.Mapping.PhotometryTurnDeg = turnDeg;
            if (file) OnPhotometryChanged();
            if (turn) OnPropertyChanged(nameof(PhotometryTurnDeg));
        }

        private void OnPhotometryChanged()
        {
            OnPropertyChanged(nameof(PhotometryProblem));
            OnPropertyChanged(nameof(PhotometryLabel));
            OnPropertyChanged(nameof(PhotometryToolTip));
            OnPropertyChanged(nameof(PhotometricFilePath));
        }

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
            OnPropertyChanged(nameof(IsUsed));
            OnPropertyChanged(nameof(Mounting));
            OnPropertyChanged(nameof(IsWallMounted));
            OnPropertyChanged(nameof(PhotometryTurnDeg));
            OnPhotometryChanged();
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
