using System;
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

        // --- Outdoors ---

        /// <summary>How far up from straight down the light is aimed towards the luminaire's front, degrees; empty = as mounted.</summary>
        public string TiltText
        {
            get => _group.Mapping.TiltDeg is double v ? NumberInput.Format(v) : "";
            set => SetOptional(value, 0, LuminaireTypeMapping.MaxTiltDeg, _group.Mapping.TiltDeg, v => _group.Mapping.TiltDeg = v, nameof(TiltText));
        }

        /// <summary>Height of the light above the insertion point, for a lamp post inserted at its foot, metres; empty = at the insertion point.</summary>
        public string LightAboveText
        {
            get => _group.Mapping.LightAboveM is double v ? NumberInput.Format(v) : "";
            set => SetOptional(value, 0.01, LuminaireTypeMapping.MaxLightAboveM, _group.Mapping.LightAboveM, v => _group.Mapping.LightAboveM = v, nameof(LightAboveText));
        }

        /// <summary>Whether <paramref name="property"/> is one of these fields (they are written when they lose the focus).</summary>
        public static bool IsNumberField(string property) => property == nameof(TiltText) || property == nameof(LightAboveText);

        public bool HasTiltOrHeight => _group.Mapping.TiltDeg != null || _group.Mapping.LightAboveM != null;

        /// <summary>Stores a number or nothing; a wrong entry leaves the value as it was.</summary>
        private void SetOptional(string text, double min, double max, double? now, Action<double?> store, string name)
        {
            text = (text ?? "").Trim().TrimEnd('°').Trim();
            double? wanted = text.Length == 0 ? (double?)null : NumberInput.TryParse(text, out double v) && v >= min && v <= max ? v : now;
            if (wanted != now) store(wanted);
            OnPropertyChanged(name);
        }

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
            PhotometricFilePath.Length == 0 ? "Choose file…" : LightFileParts.Names(PhotometricFilePath);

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
                string text = $"{PhotometricFilePath.Replace(LightFileParts.Separator, '\n')}\n{p.Distribution.FluxLm():0} lm from the luminaire, {symmetry}";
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

        /// <summary>
        /// Takes a file the user chose, with the turn that lays its luminaire along the family's body when both are long. Returns
        /// what to tell the user about the turn, or "".
        /// </summary>
        public string ChooseLightFile(string path)
        {
            LuminaireTypeMapping wanted = _group.Mapping.Clone();
            wanted.PhotometricFilePath = path ?? "";
            int turn = LightDirection.Of(_group.Instances, wanted)?.Keep(PhotometryTurnDeg) ?? PhotometryTurnDeg;
            bool turned = turn != PhotometryTurnDeg;
            SetLightFile(path, turn);
            return turned ? $"{DisplayName}: light turn set to {turn}°, so that the light file's luminaire lies along the family." : "";
        }

        /// <summary>Whether another light part can be added to the chosen file.</summary>
        public bool CanAddLightPart => PhotometricFilePath.Length > 0;

        /// <summary>Adds the file of another light part of the same luminaire, such as the one that lights up. Returns what to tell the user.</summary>
        public string AddLightPart(string path)
        {
            if (!CanAddLightPart || string.IsNullOrEmpty(path)) return "";
            string turned = ChooseLightFile(LightFileParts.Join(new[] { PhotometricFilePath, path }));
            LightDistribution light = PhotometryLibrary.Load(PhotometricFilePath).Distribution;
            return turned.Length > 0 || light == null ? turned
                : $"{DisplayName}: {LightFileParts.Split(PhotometricFilePath).Count} light parts, {light.FluxLm():0} lm together.";
        }

        private void OnPhotometryChanged()
        {
            OnPropertyChanged(nameof(CanAddLightPart));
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
            OnPropertyChanged(nameof(TiltText));
            OnPropertyChanged(nameof(LightAboveText));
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
