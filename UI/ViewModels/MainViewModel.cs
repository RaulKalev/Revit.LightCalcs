using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Revit;
using LightCalcs.Visualization;

namespace LightCalcs.UI.ViewModels
{
    public partial class MainViewModel : INotifyPropertyChanged, INotifyDataErrorInfo
    {
        private readonly UIApplication _uiApp;

        // The window's thread. Revit hosts WPF without a WPF Application, so Application.Current is usually null.
        private readonly System.Windows.Threading.Dispatcher _uiDispatcher;
        private readonly RevitApiDispatcher _dispatcher;
        private readonly JobRunner _jobRunner;
        private readonly FilledRegionRenderer _renderer;

        // True while the constructor applies stored settings (no autosave, no validation noise).
        private bool _loading = true;

        public MainViewModel(UIApplication uiApp)
        {
            _uiApp = uiApp;
            _uiDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            _dispatcher = new RevitApiDispatcher();
            _jobRunner = new JobRunner();
            _renderer = new FilledRegionRenderer();

            _jobRunner.JobCompleted += OnJobCompleted;

            _saveTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _saveTimer.Tick += (s, e) => { _saveTimer.Stop(); SaveSettingsCore(); };
            _undoTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _undoTimer.Tick += (s, e) => ClearUndo();

            // User-wide settings (luminaire category, group parameter, the luminaire type library); the layout and Room
            // page values live in the project's areas.
            _userSettings = SettingsStore.Load();
            _luminaireCategoryName = _userSettings.AnalysisSettings.LuminaireCategoryName;
            GroupParameterName = _userSettings.AnalysisSettings.GroupParameterName ?? "";
            _savedMappings = _userSettings.LuminaireMappings ?? new List<LuminaireTypeMapping>();

            // Every change is saved shortly after it is made; the checklist follows the inputs.
            _luminaireGroups.CollectionChanged += OnInputCollectionChanged;
            _wallLineGroups.CollectionChanged += OnInputCollectionChanged;
            _detectedRooms.CollectionChanged += OnInputCollectionChanged;
            _detectedRooms.CollectionChanged += OnRoomsChanged;
            Zones.CollectionChanged += OnZonesChanged;

            LoadProjectForCurrentDocument();

            _loading = false;
            PreloadIfcFile();
            ValidateStoredValues();
            RefreshPreflight();
        }

        // Settings saved while a field was out of range come back flagged, so Run stays blocked until fixed.
        private void ValidateStoredValues()
        {
            InRange(nameof(GridSpacing), GridSpacing, 0.1, 10, "m");
            InRange(nameof(ReceiverHeight), ReceiverHeight, 0, 10, "m");
            InRange(nameof(BoundaryOffset), BoundaryOffset, 0, 10, "m");
            InRange(nameof(MinValueThreshold), MinValueThreshold, 0, 100000, "lx");
            InRange(nameof(MaintenanceFactorText), _maintenanceFactor ?? 1, 0.01, 1, "");
            ValidateNormal();
        }

        // ========================= AUTOSAVE =========================

        private readonly System.Windows.Threading.DispatcherTimer _saveTimer;

        // Properties stored in settings.json: changing one schedules a save.
        private static readonly HashSet<string> PersistedProperties = new HashSet<string>
        {
            nameof(SelectedLink), nameof(IfcFileOverride), nameof(GridSpacing), nameof(ReceiverHeight), nameof(BoundaryOffset),
            nameof(LuminaireCategoryName), nameof(UseMinValueThreshold), nameof(MinValueThreshold), nameof(GroupParameterName),
            nameof(MaintenanceFactorText), nameof(IsNormalLighting), nameof(CeilingReflectanceText), nameof(WallReflectanceText), nameof(FloorReflectanceText),
            nameof(CeilingHeightText), nameof(EyeHeightText), nameof(RequiredAverageText), nameof(RequiredUniformityText), nameof(HighestUgrText),
            nameof(UtilisationProfileText)
        };

        private void ScheduleSave()
        {
            if (_loading || _closed) return;
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        private bool _closed;

        /// <summary>The window has closed: from now on nothing is saved, so this copy cannot overwrite what a newer window saved.</summary>
        public void StopSaving()
        {
            _closed = true;
            _saveTimer.Stop();
        }

        /// <summary>Writes a pending change now (the window is closing).</summary>
        public void FlushPendingSave()
        {
            if (!_saveTimer.IsEnabled) return;
            _saveTimer.Stop();
            SaveSettingsCore();
        }

        private void OnInputCollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null)
                foreach (INotifyPropertyChanged item in e.OldItems.OfType<INotifyPropertyChanged>())
                    item.PropertyChanged -= OnRowChanged;
            if (e.NewItems != null)
                foreach (INotifyPropertyChanged item in e.NewItems.OfType<INotifyPropertyChanged>())
                    item.PropertyChanged += OnRowChanged;
            if (sender == _luminaireGroups && (SelectedLuminaireGroup == null || !_luminaireGroups.Contains(SelectedLuminaireGroup)))
                SelectedLuminaireGroup = _luminaireGroups.FirstOrDefault();
            RefreshPreflight();
        }

        // A luminaire, wall or zone row was edited in a table.
        private void OnRowChanged(object sender, PropertyChangedEventArgs e)
        {
            if (sender is ZoneViewModel && !ZoneViewModel.IsEdit(e.PropertyName)) return;
            ScheduleSave();
            if (sender is LuminaireGroupViewModel type && (e.PropertyName == nameof(LuminaireGroupViewModel.PhotometricFilePath) || e.PropertyName == nameof(LuminaireGroupViewModel.PhotometryTurnDeg)))
                ShareLightFile(type);
            if (e.PropertyName == nameof(LuminaireGroupViewModel.PhotometricFilePath) || e.PropertyName == nameof(LuminaireGroupViewModel.IsUsed)) RefreshPreflight();
            if (sender is ZoneViewModel)
            {
                RefreshZones();
                RefreshPreflight();
            }
        }

        /// <summary>A light file (or its turn) chosen for a type holds in every area of the project.</summary>
        private void ShareLightFile(LuminaireGroupViewModel type)
        {
            if (_loading || _project == null || type.PhotometricFilePath.Length == 0) return;
            int others = _project.ShareLightFile(type.GetMapping(), _project.ActiveArea).Count;
            if (others > 0) StatusMessage = $"{type.DisplayName}: the light file and its turn now apply in {others} other area(s) too. Run them again to update their results.";
        }

        // ========================= PROJECT AND AREAS =========================

        private PluginSettings _userSettings;
        private LightCalcsProject _project;

        /// <summary>The open project (the active Revit document's LightCalcs data).</summary>
        public LightCalcsProject Project => _project;

        /// <summary>Name of the project's document, shown in the title area.</summary>
        public string ProjectName => _project?.ProjectName ?? "";

        public ObservableCollection<AreaItem> Areas { get; } = new ObservableCollection<AreaItem>();

        private AreaItem _selectedAreaItem;
        /// <summary>The area the pages edit; choosing another one saves this one and loads that one.</summary>
        public AreaItem SelectedAreaItem
        {
            get => _selectedAreaItem;
            set
            {
                if (value == null || ReferenceEquals(value, _selectedAreaItem)) return;
                if (!SwitchArea(value.Id))
                {
                    // Refused (a run is going): keep showing the active area
                    OnPropertyChanged(nameof(SelectedAreaItem));
                    return;
                }
            }
        }

        /// <summary>Areas can be switched, added and deleted while nothing is being calculated.</summary>
        public bool CanEditAreas => !_isRunning && _runQueue == null;

        public bool CanDeleteArea => CanEditAreas && Areas.Count > 1;

        /// <summary>
        /// Whether the calculation engine can run (the same engine the Run checklist asks). While it cannot, Run all
        /// areas and the report's Calculate are disabled and the empty states do not ask for a run.
        /// </summary>
        public bool IsEngineAvailable => _jobRunner.Engine.IsAvailable;

        /// <summary>Run all areas: nothing running, an engine that can run and no wrong entry.</summary>
        public bool CanRunAll => CanEditAreas && IsEngineAvailable && !HasErrors;

        private const string InvalidEntryReason = "Some values are not valid. Correct the marked fields on the Grid or Zones page first.";

        /// <summary>Tooltip of Run all areas: what it does, or why it is disabled (a wrong entry, or the engine's reason).</summary>
        public string RunAllToolTip => HasErrors ? InvalidEntryReason : IsEngineAvailable
            ? "Run every area of the project in turn, emergency and normal lighting where an area has both; those that cannot run are skipped"
            : _jobRunner.Engine.UnavailableReason;

        /// <summary>The Results page's empty state: what to do, or (without an engine) why there is nothing.</summary>
        public string ResultsEmptyHint => IsEngineAvailable
            ? "Run a calculation, or import the latest saved results."
            : _jobRunner.Engine.UnavailableReason + " There are no results to show.";

        /// <summary>More than one area, or one with both lightings (Run all areas is offered).</summary>
        public bool HasSeveralRuns => _project != null && _project.Areas.Sum(a => a.Lightings.Count) > 1;

        /// <summary>The active area's name (renaming it from the Areas bar).</summary>
        public string ActiveAreaName
        {
            get => _project?.ActiveArea?.Name ?? "";
            set
            {
                AnalysisArea a = _project?.ActiveArea;
                string name = (value ?? "").Trim();
                if (a == null || name.Length == 0 || name == a.Name) return;
                a.Name = name;
                OnPropertyChanged(nameof(ActiveAreaName));
                SaveSettingsCore();
            }
        }

        public string ActiveAreaNotes
        {
            get => _project?.ActiveArea?.Notes ?? "";
            set
            {
                AnalysisArea a = _project?.ActiveArea;
                if (a == null || (value ?? "") == a.Notes) return;
                a.Notes = value ?? "";
                OnPropertyChanged(nameof(ActiveAreaNotes));
                ScheduleSave();
            }
        }

        /// <summary>Loads (or creates) the project of the active document and shows its active area.</summary>
        // The Revit document the open project belongs to (to recognise it after Save As)
        private Document _projectDocument;

        private void LoadProjectForCurrentDocument()
        {
            _projectDocument = _uiApp?.ActiveUIDocument?.Document;
            CurrentProject(out string key, out string name);
            // A new project's first area starts from the user's last Grid page values
            _project = ProjectStore.LoadOrCreate(key, name, _userSettings.AnalysisSettings);
            if (string.IsNullOrEmpty(_project.ProjectName)) _project.ProjectName = name;
            ApplyArea(_project.ActiveArea);
            RefreshAreaItems();
            OnPropertyChanged(nameof(ProjectName));
        }

        /// <summary>
        /// When Revit's active document is another project, saves this one and opens that one. A document saved for the
        /// first time (its key changes from its title to its path) keeps its project.
        /// </summary>
        public void CheckActiveDocument()
        {
            if (_project == null || _isRunning || _runQueue != null) return;
            CurrentProject(out string key, out string name);
            if (string.IsNullOrEmpty(key) || string.Equals(key, _project.ProjectKey, StringComparison.OrdinalIgnoreCase)) return;

            FlushPendingSave();
            SaveSettingsCore();
            string oldKey = _project.ProjectKey;

            // The same document under a new path (first save, or Save As): the areas go with it. The file it was
            // before keeps its own copy, except an unsaved document's (its key was only a title).
            Document doc = _uiApp?.ActiveUIDocument?.Document;
            bool sameDocument = doc != null && _projectDocument != null && doc.Equals(_projectDocument);
            if (sameDocument && ProjectStore.Load(key) == null)
            {
                _project.ProjectKey = key;
                _project.ProjectName = name;
                ProjectStore.Save(_project);
                if (!string.IsNullOrEmpty(oldKey) && oldKey.IndexOfAny(new[] { '\\', '/' }) < 0)
                    try { System.IO.File.Delete(ProjectStore.PathFor(oldKey)); } catch { }
                OnPropertyChanged(nameof(ProjectName));
                return;
            }
            ClearUndo();
            LoadProjectForCurrentDocument();
            StatusMessage = $"Project '{name}': area '{_project.ActiveArea.Name}'.";
        }

        /// <summary>Keeps the Areas list in step with the project (names and result status), selecting the active area.</summary>
        private void RefreshAreaItems()
        {
            if (_project == null) return;
            var byId = Areas.ToDictionary(a => a.Id);
            var wanted = _project.Areas.Select(a => byId.TryGetValue(a.Id, out AreaItem item) ? item : new AreaItem(a.Id)).ToList();
            for (int i = 0; i < wanted.Count; i++)
            {
                if (i < Areas.Count && ReferenceEquals(Areas[i], wanted[i])) continue;
                if (Areas.Contains(wanted[i])) Areas.Remove(wanted[i]);
                Areas.Insert(i, wanted[i]);
            }
            while (Areas.Count > wanted.Count) Areas.RemoveAt(Areas.Count - 1);
            foreach (AreaItem item in Areas)
            {
                AnalysisArea a = _project.Find(item.Id);
                item.Update(a, a != null && JobSerializer.Exists(a.LastJobId), a?.Other != null && JobSerializer.Exists(a.Other.LastJobId));
            }
            _selectedAreaItem = Areas.FirstOrDefault(a => a.Id == _project.ActiveArea.Id);
            OnPropertyChanged(nameof(SelectedAreaItem));
            OnPropertyChanged(nameof(CanDeleteArea));
            OnPropertyChanged(nameof(HasSeveralRuns));
            OnPropertyChanged(nameof(ActiveAreaName));
            OnPropertyChanged(nameof(ActiveAreaNotes));
            OnPropertyChanged(nameof(ActiveAreaStatus));
            RefreshZones();
        }

        /// <summary>One line about the active area's results, for the Run and Results pages.</summary>
        public string ActiveAreaStatus => Areas.FirstOrDefault(a => a.Id == _project?.ActiveArea?.Id)?.StatusText ?? "";

        /// <summary>Saves the active area and shows another one. False when a calculation is running.</summary>
        public bool SwitchArea(string id)
        {
            if (_project == null) return false;
            AnalysisArea target = _project.Find(id);
            if (target == null) return false;
            if (target.Id == _project.ActiveArea.Id) return true;
            if (!CanEditAreas)
            {
                StatusMessage = "Areas can be switched when the calculation has finished.";
                return false;
            }
            _saveTimer.Stop();
            SaveSettingsCore();
            ClearUndo();
            _project.ActiveAreaId = target.Id;
            ApplyArea(target);
            ProjectStore.Save(_project);
            RefreshAreaItems();
            StatusMessage = $"Area '{target.Name}'.";
            return true;
        }

        /// <summary>A new empty area with the active area's link and Grid page values, made active.</summary>
        public void AddArea()
        {
            if (_project == null || !CanEditAreas) return;
            SaveSettingsCore();
            var area = new AnalysisArea
            {
                Name = _project.NextAreaName(),
                LinkSelection = SelectedLink != null ? (LinkSelection)SelectedLink.Clone() : new LinkSelection(),
                Settings = BuildAreaSettings(),
                Mode = _mode,
                Normal = _normal.Clone(),
                MaintenanceFactor = IsNormalLighting ? _maintenanceFactor : null     // on the Grid page only then
            };
            _project.Areas.Add(area);
            SwitchArea(area.Id);
            StatusMessage = $"Area '{area.Name}' added. Tick its rooms on the Model page, or select its boundary and luminaires.";
        }

        /// <summary>A copy of the active area (layout, luminaires and settings; not its results), made active.</summary>
        public void DuplicateArea()
        {
            if (_project == null || !CanEditAreas) return;
            SaveSettingsCore();
            AnalysisArea source = _project.ActiveArea;
            AnalysisArea copy = source.CloneAsNew(source.Name + " (copy)");
            _project.Areas.Insert(_project.Areas.IndexOf(source) + 1, copy);
            SwitchArea(copy.Id);
            StatusMessage = $"Area '{source.Name}' duplicated.";
        }

        /// <summary>Deletes the active area (never the last one); Undo brings it back.</summary>
        public void DeleteArea()
        {
            if (_project == null || !CanDeleteArea) return;
            SaveSettingsCore();
            AnalysisArea area = _project.ActiveArea;
            int index = _project.Areas.IndexOf(area);
            AnalysisArea next = _project.Areas[index + 1 < _project.Areas.Count ? index + 1 : index - 1];
            _project.Areas.Remove(area);
            _project.ActiveAreaId = next.Id;
            ApplyArea(next);
            ProjectStore.Save(_project);
            RefreshAreaItems();
            OfferUndo($"Area '{area.Name}' deleted.", "Undo", () =>
            {
                SaveSettingsCore();
                _project.Areas.Insert(Math.Min(index, _project.Areas.Count), area);
                _project.ActiveAreaId = area.Id;
                ApplyArea(area);
                ProjectStore.Save(_project);
                RefreshAreaItems();
                StatusMessage = $"Area '{area.Name}' restored.";
            });
        }

        /// <summary>The Grid page values as stored with an area.</summary>
        private AnalysisSettings BuildAreaSettings() => new AnalysisSettings
        {
            GridSpacingM = GridSpacing,
            ReceiverHeightM = ReceiverHeight,
            BoundaryOffsetM = BoundaryOffset,
            LuminaireCategoryName = LuminaireCategoryName,
            UseMinValueThreshold = UseMinValueThreshold,
            MinValueThreshold = MinValueThreshold,
            GroupParameterName = GroupParameterName
        };

        /// <summary>Writes what the pages show into <paramref name="area"/> (its name, notes and results stay).</summary>
        private void CaptureArea(AnalysisArea area)
        {
            if (area == null) return;
            area.LinkSelection = SelectedLink ?? new LinkSelection();
            area.Settings = BuildAreaSettings();
            area.WallGroups = WallLineGroups.Select(vm => vm.GetGroup()).ToList();
            area.BoundaryRooms = DetectedRooms.ToList();
            area.BoundaryLineIds = _boundaryLineIds.ToList();
            area.WallsDetected = _wallsDetected;
            foreach (LuminaireGroupViewModel g in LuminaireGroups) g.GetMapping();   // stamps the type key on the mapping
            area.LuminaireGroups = LuminaireGroups.Select(vm => vm.GetGroup()).ToList();
            area.GroupFilter = _groupFilter;
            area.LayoutProjectKey = _layoutProjectKey;
            area.LayoutProjectName = _layoutProjectName;
            area.LuminairesProjectKey = _luminairesProjectKey;
            area.LuminairesProjectName = _luminairesProjectName;
            area.Zones = Zones.Select(z => z.GetZone().Clone()).ToList();
            area.MaintenanceFactor = _maintenanceFactor;
            area.Mode = _mode;
            area.Normal = _normal.Clone();
        }

        /// <summary>Shows <paramref name="area"/> on the pages (a copy: editing never touches the stored area directly).</summary>
        private void ApplyArea(AnalysisArea area)
        {
            AnalysisArea a = area.DeepCopy();
            bool wasLoading = _loading;
            _loading = true;
            try
            {
                _layoutProjectKey = a.LayoutProjectKey;
                _layoutProjectName = a.LayoutProjectName;
                _luminairesProjectKey = a.LuminairesProjectKey;
                _luminairesProjectName = a.LuminairesProjectName;
                SelectedLink = a.LinkSelection ?? new LinkSelection();

                AnalysisSettings st = a.Settings ?? new AnalysisSettings();
                GridSpacing = st.GridSpacingM;
                ReceiverHeight = st.ReceiverHeightM;
                BoundaryOffset = st.BoundaryOffsetM;
                UseMinValueThreshold = st.UseMinValueThreshold;
                MinValueThreshold = st.MinValueThreshold;
                GroupFilter = a.GroupFilter;

                _unsavedAims.Clear();
                LuminaireGroups.Clear();
                _pickedLuminaireIds.Clear();
                List<LuminaireTypeMapping> known = KnownMappings();
                foreach (LuminaireTypeGroup grp in a.LuminaireGroups)
                {
                    // Settings written before groups carried their mapping take the type's known one, and so does a type
                    // whose light file was only chosen in another area
                    LuminaireTypeMapping type = known.FirstOrDefault(m => m.TypeKey == grp.TypeKey);
                    grp.Mapping = grp.Mapping?.WithFileOf(type) ?? type?.Clone() ?? new LuminaireTypeMapping { TypeKey = grp.TypeKey };
                    LuminaireGroups.Add(new LuminaireGroupViewModel(grp));
                    foreach (LuminaireInstance inst in grp.Instances)
                        if (!_pickedLuminaireIds.Contains(inst.ElementId)) _pickedLuminaireIds.Add(inst.ElementId);
                }
                SelectedLuminaireGroup = LuminaireGroups.FirstOrDefault();
                OnPropertyChanged(nameof(PickedLuminaireSummary));

                WallLineGroups.Clear();
                foreach (WallLineGroup grp in a.WallGroups)
                {
                    grp.WallType = WallTypeCatalog.FindByKey(grp.WallType?.Key ?? "");
                    WallLineGroups.Add(new WallLineGroupViewModel(grp));
                }
                DetectedRooms.Clear();
                foreach (RoomPolygon room in a.BoundaryRooms) DetectedRooms.Add(room);
                _boundaryLineIds = a.BoundaryLineIds ?? new List<int>();
                _wallsDetected = a.WallsDetected;
                ApplyNormal(a);
                ApplyZones(a);

                // The area's last results, if their files are still there
                var (_, output) = JobSerializer.TryLoad(area.LastJobId);
                LastOutput = output;
                LastRunSummary = output == null ? "" : RunSummary(output);
            }
            finally
            {
                _loading = wasLoading;
            }
            if (!_loading)
            {
                ValidateStoredValues();
                PreloadIfcFile();
                RefreshPreflight();
            }
            OnPropertyChanged(nameof(ActiveAreaName));
            OnPropertyChanged(nameof(ActiveAreaNotes));
        }

        private static string RunSummary(CalculationJobOutput output) =>
            $"{output.ReceiverCount} points | " + QuantitySummaryText(output) +
            "Time: " + RunTime(output);

        private static string RunTime(CalculationJobOutput output) =>
            output == null ? "" : output.ComputeTimeSeconds < 0.01 ? "under 0.01 s" : $"{output.ComputeTimeSeconds:F2} s";

        /// <summary>How long the shown results took.</summary>
        public string LastRunTime => RunTime(_lastOutput);

        /// <summary>
        /// "E lx: 0.5–12.0 lx | " — one part per quantity the registry summarises,
        /// in the job's order.
        /// </summary>
        private static string QuantitySummaryText(CalculationJobOutput output)
        {
            var sb = new System.Text.StringBuilder();
            foreach (ResultSummaryRow row in ResultSummaryRow.For(output))
                sb.Append(row.ShortLabel).Append(": ").Append(row.ShortValue).Append(" | ");
            return sb.ToString();
        }

        // ---- Run all areas ----

        private Queue<AreaRun> _runQueue;
        private string _runAllReturnId;
        private Dictionary<string, CalculationMode> _runAllShown;       // the lighting each area shows, to come back to
        private CalculationQuality _runAllQuality;
        private int _runAllTotal, _runAllDone;
        private readonly List<string> _runAllSkipped = new List<string>();
        private string _runningAreaId, _runningFingerprint;

        /// <summary>"Calculation 2 of 5" while every area is being calculated; empty otherwise.</summary>
        public string RunAllProgress => _runQueue == null ? "" : $"Calculation {_runAllDone + 1} of {_runAllTotal}";

        public bool IsRunningAll => _runQueue != null;

        /// <summary>Calculates every area in turn (areas that cannot run are skipped), then returns to the active one.</summary>
        public void RunAllAreas(CalculationQuality quality) =>
            RunAreas(_project?.Areas.SelectMany(a => a.Lightings.Select(m => new AreaRun(a.Id, m))) ?? Enumerable.Empty<AreaRun>(), quality);

        /// <summary>Makes the given calculations in project order (the report dialog's "Calculate").</summary>
        public void RunAreas(IEnumerable<AreaRun> runs, CalculationQuality quality)
        {
            if (_project == null || _isRunning || _runQueue != null) return;
            if (!IsEngineAvailable) { StatusMessage = _jobRunner.Engine.UnavailableReason; return; }
            // Going through the areas reloads the shown one, which would replace the wrong entry by the stored value
            if (HasErrors) { StatusMessage = InvalidEntryReason; return; }
            var wanted = new HashSet<AreaRun>(runs);
            if (wanted.Count == 0) return;
            SaveSettingsCore();
            _runQueue = new Queue<AreaRun>(_project.Areas.SelectMany(a => a.Lightings.Select(m => new AreaRun(a.Id, m))).Where(wanted.Contains));
            _runAllShown = _project.Areas.ToDictionary(a => a.Id, a => a.Mode);
            _runAllReturnId = _project.ActiveArea.Id;
            _runAllQuality = quality;
            _runAllTotal = _runQueue.Count;
            _runAllDone = 0;
            _runAllSkipped.Clear();
            OnPropertyChanged(nameof(IsRunningAll));
            OnPropertyChanged(nameof(CanEditAreas));
            OnPropertyChanged(nameof(CanRunAll));
            OnPropertyChanged(nameof(CanDeleteArea));
            RunNextQueuedArea();
        }

        private void RunNextQueuedArea()
        {
            while (_runQueue != null && _runQueue.Count > 0)
            {
                AreaRun run = _runQueue.Dequeue();
                AnalysisArea area = _project.Find(run.AreaId);
                if (area == null) { _runAllDone++; continue; }
                ShowArea(area, run.Mode);
                OnPropertyChanged(nameof(RunAllProgress));
                RefreshPreflight();
                if (_runBlockedReason == null) StartJob(_runAllQuality);
                if (_isRunning) return;
                _runAllSkipped.Add($"{RunName(area)} ({_runBlockedReason ?? "could not start"})");
                _runAllDone++;
            }
            FinishRunAll(false);
        }

        private void FinishRunAll(bool canceled)
        {
            if (_runQueue == null) return;
            int done = _runAllDone - _runAllSkipped.Count;
            _runQueue = null;
            OnPropertyChanged(nameof(IsRunningAll));
            OnPropertyChanged(nameof(RunAllProgress));
            OnPropertyChanged(nameof(CanEditAreas));
            OnPropertyChanged(nameof(CanRunAll));
            OnPropertyChanged(nameof(CanDeleteArea));
            // Every area shows the lighting it showed before
            AnalysisArea back = _project.Find(_runAllReturnId) ?? _project.ActiveArea;
            foreach (AnalysisArea a in _project.Areas.Where(a => a != back && a != _project.ActiveArea))
                if (_runAllShown.TryGetValue(a.Id, out CalculationMode shown)) a.SwitchTo(shown);
            AnalysisArea last = _project.ActiveArea;
            ShowArea(back, _runAllShown.TryGetValue(back.Id, out CalculationMode mode) ? mode : back.Mode);
            if (last != back && _runAllShown.TryGetValue(last.Id, out CalculationMode lastMode)) last.SwitchTo(lastMode);
            ProjectStore.Save(_project);
            RefreshAreaItems();
            string msg = canceled ? $"Stopped after {done} of {_runAllTotal} calculations." : $"Calculations done: {done} of {_runAllTotal}.";
            if (_runAllSkipped.Count > 0) msg += " Skipped: " + string.Join("; ", _runAllSkipped) + ".";
            StatusMessage = msg;
        }

        /// <summary>Shows an area with one of its lightings while every area is being calculated.</summary>
        private void ShowArea(AnalysisArea area, CalculationMode mode)
        {
            if (area == _project.ActiveArea && area.Mode == mode) return;
            _saveTimer.Stop();
            SaveSettingsCore();
            ClearUndo();
            _project.ActiveAreaId = area.Id;
            area.SwitchTo(mode);
            ApplyArea(area);
            ProjectStore.Save(_project);
            RefreshAreaItems();
        }

        /// <summary>The area's name, with the shown lighting when it has both.</summary>
        private static string RunName(AnalysisArea a) =>
            a.Other == null ? a.Name : a.Name + (a.Mode == CalculationMode.Normal ? ", normal lighting" : ", emergency lighting");

        /// <summary>
        /// The project's areas as the report sees them, one entry per lighting: each one's last job (input and output read from the job files),
        /// its walls and luminaires and whether its results are current.
        /// </summary>
        public List<Report.ReportAreaData> BuildReportAreas()
        {
            var list = new List<Report.ReportAreaData>();
            if (_project == null) return list;
            SaveSettingsCore();
            foreach (AnalysisArea a in _project.Areas.SelectMany(x => x.Lightings.Select(m => x.In(m))))
            {
                var (input, output) = JobSerializer.TryLoad(a.LastJobId);
                // A zone renamed after the run keeps its results: the report names it as it is called now
                foreach (CalculationZone z in a.Zones)
                {
                    foreach (CalculationZone old in input?.Zones?.Where(x => x.Id == z.Id) ?? new CalculationZone[0]) old.Name = z.Name;
                    foreach (ZoneResult r in output?.ZoneResults?.Where(x => x.ZoneId == z.Id) ?? new ZoneResult[0]) r.Name = z.Name;
                }
                list.Add(new Report.ReportAreaData
                {
                    AreaId = a.KeyOf(a.Mode),
                    AreaName = a.Name,
                    Lighting = a.Other == null ? (CalculationMode?)null : a.Mode,
                    Mode = a.Mode,
                    Notes = a.Notes,
                    LevelName = a.LuminaireGroups.SelectMany(g => g.Instances).Select(i => i.LevelName).FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? "",
                    Input = input,
                    Output = output,
                    WallGroups = a.WallGroups,
                    LuminaireGroups = a.LuminaireGroups,
                    Required = a.Normal,
                    Status = input == null || output == null ? AreaResultStatus.NotCalculated : a.ResultStatus
                });
            }
            return list;
        }

        // ---- Areas in the Revit model ----

        /// <summary>Stores a copy of the project's areas and report settings in the model (Revit transaction).</summary>
        public void StoreAreasInModel()
        {
            if (_project == null) return;
            SaveSettingsCore();
            string json = ProjectStore.Serialize(_project);
            int count = _project.Areas.Count;
            StatusMessage = "Storing the areas in the model...";
            _dispatcher.Enqueue(uiApp =>
            {
                Document doc = uiApp.ActiveUIDocument?.Document;
                if (doc == null) { SetStatusFromRevitThread("No active document."); return; }
                try
                {
                    bool ok = ProjectModelStorage.Write(doc, json, out string error);
                    SetStatusFromRevitThread(ok
                        ? $"{count} area(s) stored in '{doc.Title}'. Save the model (and synchronise) so others get them; results stay on this computer."
                        : $"The areas could not be stored: {error}.");
                }
                catch (Exception ex)
                {
                    FileLogger.Log($"Storing areas in the model failed: {ex}");
                    SetStatusFromRevitThread($"The areas could not be stored: {ex.Message}");
                }
            });
        }

        /// <summary>Replaces the project's areas with the copy stored in the model (Undo brings the current ones back).</summary>
        public void LoadAreasFromModel()
        {
            if (_project == null || !CanEditAreas) return;
            StatusMessage = "Reading the areas stored in the model...";
            _dispatcher.Enqueue(uiApp =>
            {
                Document doc = uiApp.ActiveUIDocument?.Document;
                if (doc == null) { SetStatusFromRevitThread("No active document."); return; }
                try
                {
                    var stored = ProjectModelStorage.Read(doc);
                    _uiDispatcher?.Invoke(() => ApplyStoredProject(stored?.Json, stored?.SavedUtc, stored?.SavedBy));
                }
                catch (Exception ex)
                {
                    FileLogger.Log($"Reading areas from the model failed: {ex}");
                    SetStatusFromRevitThread($"The areas could not be read: {ex.Message}");
                }
            });
        }

        private void ApplyStoredProject(string json, string savedUtc, string savedBy)
        {
            if (string.IsNullOrWhiteSpace(json)) { StatusMessage = "This model has no stored areas. Use Store in model first."; return; }
            if (!CanEditAreas) { StatusMessage = "Areas can be loaded when the calculation has finished."; return; }
            LightCalcsProject stored;
            try { stored = ProjectStore.Deserialize(json); }
            catch (Exception ex) { StatusMessage = $"The stored areas could not be read: {ex.Message}"; return; }
            if (stored == null) { StatusMessage = "The stored areas could not be read."; return; }
            stored.Normalise();

            SaveSettingsCore();
            string before = ProjectStore.Serialize(_project);
            // The copy belongs to this document now (whatever path it was stored from)
            stored.ProjectKey = _project.ProjectKey;
            stored.ProjectName = _project.ProjectName;
            ReplaceProject(stored);
            string when = DateTime.TryParse(savedUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTime t)
                ? t.ToLocalTime().ToString("d MMM yyyy HH:mm") : "";
            OfferUndo($"{stored.Areas.Count} area(s) loaded from the model" +
                (when.Length > 0 ? $" (stored {when}{(string.IsNullOrEmpty(savedBy) ? "" : " by " + savedBy)})" : "") + ".", "Undo", () =>
            {
                LightCalcsProject previous = ProjectStore.Deserialize(before);
                previous.Normalise();
                ReplaceProject(previous);
                StatusMessage = "The previous areas are back.";
            });
        }

        private void ReplaceProject(LightCalcsProject project)
        {
            _project = project;
            ApplyArea(_project.ActiveArea);
            ProjectStore.Save(_project);
            RefreshAreaItems();
            OnPropertyChanged(nameof(Project));
        }

        /// <summary>Saves the project after the report dialog changed its report settings.</summary>
        public void SaveProject()
        {
            if (_project != null) ProjectStore.Save(_project);
        }

        /// <summary>
        /// Keeps a picture of the 3D view beside the project files and adds it to the report's picture pages. It stays as it is when
        /// the area is calculated again, so the caption tells the time of the calculation. Returns what to tell the user.
        /// </summary>
        public string AddReportPicture(byte[] png, string caption)
        {
            if (_project == null) return "There is no project to add the picture to.";
            string dir = System.IO.Path.Combine(ProjectStore.Folder, "pictures");
            System.IO.Directory.CreateDirectory(dir);
            string path = System.IO.Path.Combine(dir, $"view_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
            System.IO.File.WriteAllBytes(path, png);
            string when = _lastOutput == null ? "" : ", " + _lastOutput.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            _project.ProjectInfo.Images.Add(new Report.ReportImage { Path = path, Caption = caption + when });
            _project.ReportOptions.IncludeImages = true;
            SaveProject();
            return "Added to the report's pictures" + (_project.ReportOptions.Layout == Report.ReportLayout.RoomByRoom ? "." : " (shown in the room-by-room report).");
        }

        /// <summary>
        /// Reads the building between two corners (metres) from the open model for a photorealistic picture, when Revit gets to it.
        /// The task fails with a sentence for the user when the calculation's project is not the open one.
        /// </summary>
        public System.Threading.Tasks.Task<Rendering.PhotoModel> ReadModelForPicture(CalculationJobInput input, Vec3 min, Vec3 max)
        {
            var done = new System.Threading.Tasks.TaskCompletionSource<Rendering.PhotoModel>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
            _dispatcher.Enqueue(app =>
            {
                try
                {
                    CurrentProject(out string key, out _);
                    if (key.Length == 0) throw new InvalidOperationException("No model is open in Revit.");
                    if (!string.IsNullOrEmpty(input.ProjectKey) && !string.Equals(input.ProjectKey, key, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Open the calculation's project in Revit first.");
                    UIDocument ui = app.ActiveUIDocument;
                    done.SetResult(new ModelGeometryReader(ui.Document).Read(min, max, input.Sources.Select(s => s.ElementId).Where(i => i != 0).ToList(), ui.ActiveView));
                }
                catch (Exception e)
                {
                    FileLogger.Log($"Reading the model for a picture failed: {e}");
                    done.SetException(e is InvalidOperationException ? e : new InvalidOperationException("The model could not be read: " + e.Message, e));
                }
            });
            return done.Task;
        }

        // ========================= PROJECT ORIGIN =========================

        private string _layoutProjectKey, _layoutProjectName, _luminairesProjectKey, _luminairesProjectName;

        /// <summary>The active document's identity: its path (title while unsaved) and its title.</summary>
        private void CurrentProject(out string key, out string name)
        {
            Document doc = _uiApp?.ActiveUIDocument?.Document;
            name = doc?.Title ?? "";
            key = doc == null ? "" : (string.IsNullOrEmpty(doc.PathName) ? doc.Title : doc.PathName);
        }

        private void MarkLayoutFromCurrentProject()
        {
            CurrentProject(out _layoutProjectKey, out _layoutProjectName);
        }

        private void MarkLuminairesFromCurrentProject()
        {
            CurrentProject(out _luminairesProjectKey, out _luminairesProjectName);
        }

        // ========================= RUN CHECKLIST =========================

        private List<PreflightItem> _preflightItems = new List<PreflightItem>();

        /// <summary>The Run page checklist: what the run will use and anything that looks wrong.</summary>
        public List<PreflightItem> PreflightItems
        {
            get => _preflightItems;
            private set { _preflightItems = value; OnPropertyChanged(nameof(PreflightItems)); }
        }

        private string _runBlockedReason;
        /// <summary>Why Run is disabled, or null.</summary>
        public string RunBlockedReason
        {
            get => _runBlockedReason;
            private set { _runBlockedReason = value; OnPropertyChanged(nameof(RunBlockedReason)); }
        }

        /// <summary>Heading of the Run page notice shown while the calculation engine cannot run.</summary>
        public string EngineUnavailableTitle => RunPreflight.EngineUnavailableTitle;

        /// <summary>Why the calculation engine cannot run (the Run page notice); null when it can.</summary>
        public string EngineUnavailableNotice =>
            _jobRunner.Engine.IsAvailable ? null : _jobRunner.Engine.UnavailableReason;

        /// <summary>Warnings and blockers, for the sidebar badge.</summary>
        public int PreflightIssueCount => _preflightItems.Count(i => !i.IsOk);

        /// <summary>Recomputes the checklist from the current inputs.</summary>
        public void RefreshPreflight()
        {
            if (_loading) return;
            var all = LuminaireGroups.SelectMany(g => g.GetGroup().Instances).ToList();
            string groupLetter = _groupFilter == GroupFilterType.GroupA ? "A"
                : _groupFilter == GroupFilterType.GroupB ? "B" : null;
            var used = LuminaireGroups.Where(g => g.IsUsed).SelectMany(g => g.GetGroup().Instances).ToList();
            var included = groupLetter == null ? used
                : used.Where(s => JobInputBuilder.IsInGroup(s.Group, groupLetter)).ToList();

            CurrentProject(out string key, out _);
            var items = RunPreflight.Check(new PreflightInput
            {
                Boundary = DetectedRooms.ToList(),
                WallLineStyleCount = WallLineGroups.Count,
                Luminaires = all,
                LeftOutCount = all.Count - used.Count,
                IncludedLuminaires = included,
                GroupFilterName = groupLetter == null ? null : "group " + groupLetter,
                ProjectKey = key,
                LayoutProjectKey = _layoutProjectKey,
                LayoutProjectName = _layoutProjectName,
                LuminairesProjectKey = _luminairesProjectKey,
                LuminairesProjectName = _luminairesProjectName,
                PhotometryProblems = LuminaireGroups
                    .Where(g => g.PhotometryProblem != null && g.GetGroup().Instances.Any(included.Contains))
                    .Select(g => $"{g.DisplayName}: {g.PhotometryProblem}").ToList(),
                Zones = Zones.Select(z => z.GetZone()).ToList(),
                MaintenanceFactor = _maintenanceFactor,
                Mode = _mode,
                HasOtherLighting = _project?.ActiveArea?.Other != null,
                Normal = _normal,
                GridSpacingM = GridSpacing,
                ReceiverHeightM = ReceiverHeight,
                InvalidFieldCount = _errors.Keys.Count(k => k != nameof(MaintenanceFactorText)),
                InvalidMaintenanceFactor = _errors.ContainsKey(nameof(MaintenanceFactorText)),
                EngineAvailable = _jobRunner.Engine.IsAvailable,
                EngineUnavailableReason = _jobRunner.Engine.UnavailableReason
            });

            PreflightItems = items;
            RunBlockedReason = RunPreflight.BlockReason(items);
            OnPropertyChanged(nameof(CanRun));
            OnPropertyChanged(nameof(PreflightIssueCount));
            OnPropertyChanged(nameof(CanRefreshLuminaires));
            OnPropertyChanged(nameof(CanRefreshLayout));
        }

        // ========================= UNDO =========================

        private Action _undoAction;
        private string _undoLabel = "Undo";
        private bool _offeringUndo;
        private readonly System.Windows.Threading.DispatcherTimer _undoTimer;

        /// <summary>True while the status line offers to undo the last destructive action.</summary>
        public bool CanUndo => _undoAction != null;

        /// <summary>Label of the status line's undo button ("Undo", "Draw again").</summary>
        public string UndoLabel => _undoLabel;

        /// <summary>Shows <paramref name="message"/> with an undo button for a while, instead of asking first.</summary>
        private void OfferUndo(string message, string label, Action undo)
        {
            _offeringUndo = true;
            StatusMessage = message;
            _offeringUndo = false;
            _undoAction = undo;
            _undoLabel = label;
            _undoTimer.Stop();
            _undoTimer.Start();
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(UndoLabel));
        }

        private void ClearUndo()
        {
            _undoTimer.Stop();
            if (_undoAction == null) return;
            _undoAction = null;
            OnPropertyChanged(nameof(CanUndo));
        }

        public void Undo()
        {
            Action undo = _undoAction;
            ClearUndo();
            undo?.Invoke();
        }

        // ========================= VALIDATION =========================

        // Fields whose last entry was out of range, with the message shown under the field.
        private readonly Dictionary<string, string> _errors = new Dictionary<string, string>();

        public bool HasErrors => _errors.Count > 0;

        public event EventHandler<DataErrorsChangedEventArgs> ErrorsChanged;

        public System.Collections.IEnumerable GetErrors(string propertyName)
        {
            if (propertyName != null && _errors.TryGetValue(propertyName, out string message))
                return new[] { message };
            return Enumerable.Empty<string>();
        }

        /// <summary>
        /// True when <paramref name="value"/> is within range. Otherwise the field shows why under its label.
        /// The value is kept as typed (reverting it would fight the user mid-typing: "0" on the way to "0.3"),
        /// and the Run checklist blocks until every field is back in range.
        /// </summary>
        private bool InRange(string property, double value, double min, double max, string unit)
        {
            bool ok = !double.IsNaN(value) && value >= min && value <= max;
            if (_loading) return ok;
            bool changed;
            if (ok) changed = _errors.Remove(property);
            else
            {
                // Numbers as the field reads them (WPF bindings parse with a '.' decimal point)
                string message = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "Enter a value from {0:0.##} to {1:0.##}{2}.", min, max, unit.Length > 0 ? " " + unit : "");
                changed = !_errors.TryGetValue(property, out string old) || old != message;
                _errors[property] = message;
            }
            if (changed)
            {
                ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(property));
                OnPropertyChanged(nameof(HasErrors));
                OnPropertyChanged(nameof(CanRunAll));
                OnPropertyChanged(nameof(RunAllToolTip));
                RefreshPreflight();
            }
            return ok;
        }

        // ========================= LUMINAIRE CATEGORY =========================

        public class CategoryOption
        {
            public string Key { get; set; }
            public string Label { get; set; }
        }

        /// <summary>Revit categories a luminaire family may use, with the names Revit shows.</summary>
        public List<CategoryOption> LuminaireCategoryOptions { get; } = new List<CategoryOption>
        {
            new CategoryOption { Key = "OST_LightingFixtures", Label = "Lighting Fixtures" },
            new CategoryOption { Key = "OST_LightingDevices", Label = "Lighting Devices" },
            new CategoryOption { Key = "OST_DataDevices", Label = "Data Devices" },
            new CategoryOption { Key = "OST_CommunicationDevices", Label = "Communication Devices" },
            new CategoryOption { Key = "OST_ElectricalFixtures", Label = "Electrical Fixtures" },
            new CategoryOption { Key = "OST_ElectricalEquipment", Label = "Electrical Equipment" },
            new CategoryOption { Key = "OST_MechanicalEquipment", Label = "Mechanical Equipment" },
            new CategoryOption { Key = "OST_GenericModel", Label = "Generic Models" }
        };

        private LuminaireGroupViewModel _selectedLuminaireGroup;
        /// <summary>The luminaire type whose settings the detail card edits.</summary>
        public LuminaireGroupViewModel SelectedLuminaireGroup
        {
            get => _selectedLuminaireGroup;
            set { _selectedLuminaireGroup = value; OnPropertyChanged(nameof(SelectedLuminaireGroup)); }
        }

        // ========================= MODEL TAB =========================

        private ObservableCollection<LinkSelection> _availableLinks = new ObservableCollection<LinkSelection>();
        public ObservableCollection<LinkSelection> AvailableLinks
        {
            get => _availableLinks;
            set { _availableLinks = value; OnPropertyChanged(nameof(AvailableLinks)); }
        }

        private LinkSelection _selectedLink = new LinkSelection();
        public LinkSelection SelectedLink
        {
            get => _selectedLink;
            set
            {
                _selectedLink = value ?? new LinkSelection();
                OnPropertyChanged(nameof(SelectedLink));
                OnPropertyChanged(nameof(SelectedLinkIsIfc));
                OnPropertyChanged(nameof(IfcFileOverride));
                OnPropertyChanged(nameof(IfcFileStatus));
                PreloadIfcFile();
            }
        }

        // ========================= IFC LINK (experimental) =========================

        /// <summary>True when the selected link is an IFC: Detect walls rebuilds its walls from their shapes.</summary>
        public bool SelectedLinkIsIfc => _selectedLink != null && _selectedLink.IsValid && _selectedLink.IsIfc;

        /// <summary>
        /// The original .ifc chosen by the user for the selected link; empty = the one next to the link's converted
        /// copy. Stored with the link, so another link (or project) doesn't inherit it.
        /// </summary>
        public string IfcFileOverride
        {
            get => _selectedLink?.IfcFileOverride ?? "";
            set
            {
                if (_selectedLink == null) return;
                _selectedLink.IfcFileOverride = value?.Trim().Trim('"') ?? "";
                OnPropertyChanged(nameof(IfcFileOverride));
                OnPropertyChanged(nameof(IfcFileStatus));
                PreloadIfcFile();
            }
        }


        /// <summary>The original IFC file Detect walls reads axes and layers from, or null when there is none.</summary>
        private string IfcFilePath()
        {
            string path = IfcFileOverride.Length > 0 ? IfcFileOverride : _selectedLink?.IfcFilePath ?? "";
            return path.Length > 0 && System.IO.File.Exists(path) ? path : null;
        }

        /// <summary>One line under the link list about the original IFC file.</summary>
        public string IfcFileStatus
        {
            get
            {
                if (!SelectedLinkIsIfc) return "";
                string path = IfcFilePath();
                if (path != null)
                    return $"Wall axes and layers from {System.IO.Path.GetFileName(path)}" +
                        (IfcFileOverride.Length > 0 ? " (chosen)" : "") + ".";
                return IfcFileOverride.Length > 0
                    ? $"{System.IO.Path.GetFileName(IfcFileOverride)} was not found. Walls come from the link's shapes only."
                    : "Original .ifc not found next to the link. Walls come from the link's shapes only; choose the file for exact wall lines.";
            }
        }

        // Parsed IFC files, kept while unchanged on disk (reading a large model takes a moment)
        private static readonly Dictionary<string, (DateTime Written, Domain.Ifc.IfcFileData Data)> IfcFileCache =
            new Dictionary<string, (DateTime, Domain.Ifc.IfcFileData)>(StringComparer.OrdinalIgnoreCase);

        private static Domain.Ifc.IfcFileData LoadIfcFile(string path, out string error)
        {
            error = null;
            try
            {
                DateTime written = System.IO.File.GetLastWriteTimeUtc(path);
                lock (IfcFileCache)
                    if (IfcFileCache.TryGetValue(path, out var cached) && cached.Written == written) return cached.Data;
                var data = Domain.Ifc.IfcWallReader.Read(path);
                lock (IfcFileCache) IfcFileCache[path] = (written, data);
                return data;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                FileLogger.Log($"IFC file '{path}' could not be read: {ex}");
                return null;
            }
        }

        // The IFC file being read in the background since the link (or file) was chosen
        private System.Threading.Tasks.Task<(Domain.Ifc.IfcFileData Data, string Error)> _ifcPreload;
        private string _ifcPreloadPath;

        /// <summary>Starts reading the selected IFC link's original file in the background, so Detect walls finds it ready.</summary>
        private void PreloadIfcFile()
        {
            if (_loading || !SelectedLinkIsIfc) return;
            string path = IfcFilePath();
            if (path == null || path == _ifcPreloadPath) return;
            _ifcPreloadPath = path;
            _ifcPreload = System.Threading.Tasks.Task.Run(() =>
            {
                var data = LoadIfcFile(path, out string error);
                return (data, error);
            });
        }

        // What the last wall detection did with the IFC link, for the status line
        private string _lastIfcReport;

        /// <summary>
        /// Walls of the selected IFC link, rebuilt from their shapes and, when the original file is available,
        /// placed from its axes and layer thicknesses.
        /// </summary>
        private List<WallLineGroup> DetectIfcWallGroups(RevitDataCollector collector)
        {
            List<IfcLinkWall> linkWalls = collector.ReadIfcLinkWalls(_selectedLink.LinkInstanceId);

            string fileError = null;
            string path = IfcFilePath();
            // Wait for the background read (usually finished long ago), then take it from the cache, which
            // reads the file again if it changed since
            if (path != null && _ifcPreload != null && _ifcPreloadPath == path) _ifcPreload.Wait();
            Domain.Ifc.IfcFileData file = path != null ? LoadIfcFile(path, out fileError) : null;

            var options = new IfcWallBuildOptions { File = file };
            if (_wallCutElevM is double cut)
            {
                // Keep the walls the floor's cut plane passes through
                double level = _wallLevelElevM ?? cut - options.ProbeHeightM;
                options.LevelElevationM = level;
                options.ProbeHeightM = cut - level;
            }
            IfcWallBuildResult built = IfcWallBuilder.Build(linkWalls, options);

            string fileNote = fileError != null ? $"IFC file unreadable ({fileError})"
                : path == null ? "no original IFC file"
                : built.FileStatus;
            _lastIfcReport = built.Summary() + (fileNote.Length > 0 ? "; " + fileNote : "");
            FileLogger.Log($"IFC walls from '{_selectedLink.LinkName}': {_lastIfcReport}" +
                (file != null ? $"; file {file.Schema}, {file.Walls.Count} walls, unit {file.LengthUnitM} m" +
                    (file.Warnings.Count > 0 ? ", " + string.Join("; ", file.Warnings) : "") : ""));
            return built.Groups;
        }

        // The floor walls are detected on: the cut plane elevation they must pass through, and the floor's level
        // (metres). Taken from the active plan view by Detect walls and kept for Refresh; null = every storey.
        private double? _wallCutElevM;
        private double? _wallLevelElevM;
        private string _wallLevelName;

        /// <summary>
        /// Sets the floor walls are detected on: the active plan view's level and view-range cut plane, else
        /// <see cref="AnalysisLevelElevation"/> cut 1.2 m above it, else every storey.
        /// </summary>
        private void ResolveWallFloor()
        {
            Autodesk.Revit.DB.View view = _uiApp.ActiveUIDocument?.ActiveView;
            if (RevitDataCollector.TryGetPlanCut(view, out string name, out double levelM, out double cutM))
            {
                _wallLevelName = name;
                _wallLevelElevM = levelM;
                _wallCutElevM = cutM;
                return;
            }
            _wallLevelName = null;
            _wallLevelElevM = AnalysisLevelElevation();
            _wallCutElevM = _wallLevelElevM + 1.2;
        }

        /// <summary>"on 10. korrus (cut at 31.20 m)" for the status line; empty when every storey is read.</summary>
        private string WallFloorNote() =>
            _wallCutElevM is double cut
                ? $" on {(_wallLevelName ?? $"the floor at {_wallLevelElevM:F2} m")} (cut at {cut:F2} m)"
                : "";

        /// <summary>
        /// Without picked boundary lines or Revit rooms, the boundary is the outline of the detected walls, on their floor.
        /// </summary>
        private bool ApplyWallBoundary(List<WallLineGroup> groups)
        {
            if (_boundaryLineIds.Count > 0 || BoundaryFromRooms) return false;
            double floor = _wallLevelElevM
                ?? groups.SelectMany(g => g.Segments).Select(s => s.BaseElevationM).DefaultIfEmpty(0).Min();
            RoomPolygon boundary = JobInputBuilder.BoundaryFromWallGroups(groups, floor);
            if (boundary == null) return false;
            DetectedRooms.Clear();
            DetectedRooms.Add(boundary);
            FileLogger.Log($"Boundary from walls: {boundary.Vertices.Count} pts, area={boundary.Area:F1}m², floorElev={floor:F3}m");
            return true;
        }

        /// <summary>
        /// Floor level the walls are taken at: the boundary's, else the luminaires' most common level, else none
        /// (every storey's walls).
        /// </summary>
        private double? AnalysisLevelElevation()
        {
            if (DetectedRooms.Count > 0) return DetectedRooms[0].FloorElevationM;
            var levels = LuminaireGroups.SelectMany(g => g.GetGroup().Instances)
                .Where(i => !string.IsNullOrEmpty(i.LevelName)).Select(i => i.LevelElevationM).ToList();
            if (levels.Count == 0) return null;
            return levels.GroupBy(e => e).OrderByDescending(g => g.Count()).First().Key;
        }

        private string _luminaireCategoryName = AnalysisSettings.DefaultCategoryName;
        public string LuminaireCategoryName
        {
            get => _luminaireCategoryName;
            set { _luminaireCategoryName = value; OnPropertyChanged(nameof(LuminaireCategoryName)); }
        }

        private ObservableCollection<RoomPolygon> _detectedRooms = new ObservableCollection<RoomPolygon>();
        public ObservableCollection<RoomPolygon> DetectedRooms
        {
            get => _detectedRooms;
            set { _detectedRooms = value; OnPropertyChanged(nameof(DetectedRooms)); }
        }

        private ObservableCollection<WallLineGroupViewModel> _wallLineGroups = new ObservableCollection<WallLineGroupViewModel>();
        public ObservableCollection<WallLineGroupViewModel> WallLineGroups
        {
            get => _wallLineGroups;
            set { _wallLineGroups = value; OnPropertyChanged(nameof(WallLineGroups)); }
        }

        /// <summary>
        /// Let the user pick detail lines in Revit that form a closed boundary.
        /// The lines are stitched into a polygon and used as the analysis area.
        /// </summary>
        public void SelectBoundary(Action hideWindow, Action showWindow)
        {
            Document doc = _uiApp.ActiveUIDocument?.Document;
            if (doc == null) { StatusMessage = "No active document."; return; }

            IList<Autodesk.Revit.DB.Reference> pickedRefs = null;
            try
            {
                hideWindow();
                pickedRefs = _uiApp.ActiveUIDocument.Selection.PickObjects(
                    Autodesk.Revit.UI.Selection.ObjectType.Element,
                    new DetailLineSelectionFilter(),
                    "Select detail lines representing walls. Press Finish when done.");
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                showWindow();
                StatusMessage = "Boundary selection cancelled.";
                return;
            }
            catch (Exception ex)
            {
                showWindow();
                StatusMessage = $"Pick failed: {ex.Message}";
                return;
            }

            showWindow();

            if (pickedRefs == null || pickedRefs.Count < 3)
            {
                StatusMessage = "Need at least 3 lines to form walls.";
                return;
            }

            var ids = pickedRefs.Select(r => RevitCompat.GetIdValue(r.ElementId)).ToList();
            List<WallLineGroup> groups = new RevitDataCollector(doc).ReadBoundaryLines(ids, out List<int> found, out double lineZ);
            if (groups.Count == 0)
            {
                StatusMessage = "No wall segments extracted.";
                return;
            }

            // Line styles traced before keep the wall type and height set for them
            ModelSync.KeepWallSettings(WallLineGroups.Select(w => w.GetGroup()), groups);
            _wallsDetected = false;
            ApplyBoundaryLines(groups, lineZ, found, replaceWalls: true);
            MarkLayoutFromCurrentProject();

            // Auto-persist so walls survive window close/reopen
            SaveSettingsCore();
            RefreshPreflight();
            RoomPolygon boundary = DetectedRooms[0];
            StatusMessage = $"Boundary selected: {boundary.Area:F0} m², {WallLineGroups.Count} line style(s), " +
                $"{groups.Sum(g => g.SegmentCount)} segments.";
        }

        /// <summary>
        /// Makes the boundary the convex hull of <paramref name="groups"/> and, with
        /// <paramref name="replaceWalls"/>, the walls the line groups. <paramref name="lineIds"/> are the
        /// lines they were read from, so Refresh can read them again.
        /// </summary>
        private void ApplyBoundaryLines(List<WallLineGroup> groups, double lineZ, List<int> lineIds, bool replaceWalls)
        {
            if (replaceWalls)
            {
                WallLineGroups.Clear();
                foreach (var grp in groups)
                    WallLineGroups.Add(new WallLineGroupViewModel(grp));
            }

            // Floor elevation: prefer luminaire level elevation if available
            double elevM = lineZ;
            var allLuminaires = LuminaireGroups.SelectMany(g => g.GetGroup().Instances).ToList();
            var luminairesWithLevel = allLuminaires.Where(s => !string.IsNullOrEmpty(s.LevelName)).ToList();
            if (luminairesWithLevel.Count > 0)
            {
                elevM = luminairesWithLevel
                    .Select(s => s.LevelElevationM)
                    .GroupBy(e => e)
                    .OrderByDescending(g => g.Count())
                    .First().Key;
            }

            // The boundary: the lines' own outline when they close (concave buildings stay concave), else their hull
            List<Vec2> hull = JobInputBuilder.BoundaryFromWalls(groups.SelectMany(g => g.Segments).ToList());
            var boundary = new RoomPolygon
            {
                Vertices = hull,
                FloorElevationM = elevM,
                Name = "Boundary"
            };

            FileLogger.Log($"Boundary: {groups.Sum(g => g.SegmentCount)} wall segments from {lineIds.Count} lines, " +
                $"hull={hull.Count} pts, area={boundary.Area:F1}m², floorElev={elevM:F3}m");

            DetectedRooms.Clear();
            DetectedRooms.Add(boundary);
            _boundaryLineIds = lineIds.ToList();
        }

        /// <summary>
        /// Auto-collect Wall elements from the host document and the selected linked model,
        /// group them by wall type, estimate the wall type from the type name, and populate
        /// WallLineGroups. The user can then review and override the wall types.
        /// </summary>
        public void AutoDetectWalls()
        {
            Document doc = _uiApp.ActiveUIDocument?.Document;
            if (doc == null) { StatusMessage = "No active document."; return; }

            ResolveWallFloor();
            List<WallLineGroup> allGroups = DetectWallGroups(doc);
            if (allGroups.Count == 0)
            {
                StatusMessage = $"No wall elements found{WallFloorNote()}." + (_lastIfcReport != null ? $" IFC link: {_lastIfcReport}." : "");
                return;
            }

            // Wall types detected before keep the type and height set for them
            ModelSync.KeepWallSettings(WallLineGroups.Select(w => w.GetGroup()), allGroups);
            WallLineGroups.Clear();
            foreach (var grp in allGroups)
                WallLineGroups.Add(new WallLineGroupViewModel(grp));
            _wallsDetected = true;
            bool boundaryFromWalls = ApplyWallBoundary(allGroups);
            MarkLayoutFromCurrentProject();

            int totalSegs = allGroups.Sum(g => g.SegmentCount);
            FileLogger.Log($"AutoDetectWalls: {WallLineGroups.Count} types, {totalSegs} segments{WallFloorNote()}");

            // Auto-persist so walls survive window close/reopen
            SaveSettingsCore();
            RefreshPreflight();
            StatusMessage = $"Detected {WallLineGroups.Count} wall type(s), {totalSegs} segment(s){WallFloorNote()}" +
                (_lastIfcReport != null ? $" ({_lastIfcReport})" : "") +
                (boundaryFromWalls ? $"; boundary {DetectedRooms[0].Area:F0} m² from the walls" : "") +
                ". Check the wall types in the table.";
        }

        /// <summary>The Wall elements of the host and the selected linked model, one group per wall type.</summary>
        private List<WallLineGroup> DetectWallGroups(Document doc)
        {
            var collector = new RevitDataCollector(doc);
            var allGroups = new List<WallLineGroup>();
            _lastIfcReport = null;
            allGroups.AddRange(collector.GetHostWallGroups(_wallCutElevM));
            if (SelectedLink != null && SelectedLink.IsValid)
            {
                // An IFC link's walls are shapes, read by the IFC path (with its doors, windows and columns)
                if (SelectedLink.IsIfc) allGroups.AddRange(DetectIfcWallGroups(collector));
                else allGroups.AddRange(collector.GetLinkWallGroups(SelectedLink.LinkInstanceId, _wallCutElevM));
            }
            return allGroups;
        }

        // Detail lines the boundary was traced from, and whether the walls came from "Detect walls"
        // instead of those lines: what Refresh reads again.
        private List<int> _boundaryLineIds = new List<int>();
        private bool _wallsDetected;

        /// <summary>True when the boundary or walls came from the model and can be read again.</summary>
        public bool CanRefreshLayout => _boundaryLineIds.Count > 0 || _wallsDetected || BoundaryFromRooms;

        /// <summary>
        /// Reads the boundary lines or Revit rooms (and detected walls) again so moved, extended or deleted lines show up,
        /// keeping the wall type and height set for each line style / wall type.
        /// </summary>
        public void RefreshLayoutFromModel()
        {
            // Room boundaries are computed by Revit: only in its API context
            if (BoundaryFromRooms) InRevit("Refresh", _ => RefreshLayoutCore());
            else RefreshLayoutCore();
        }

        private void RefreshLayoutCore()
        {
            Document doc = _uiApp.ActiveUIDocument?.Document;
            if (doc == null) { StatusMessage = "No active document."; return; }
            if (!CanRefreshLayout)
            {
                StatusMessage = "Nothing to refresh: select the boundary or detect the walls first.";
                return;
            }
            if (!FromCurrentProject(_layoutProjectKey, _layoutProjectName, "boundary", out string why))
            {
                StatusMessage = why;
                return;
            }

            Action undo = RestoreLayout(BoundaryFromRooms ? "Boundary, walls and luminaires restored." : "Boundary and walls restored.", withLuminaires: BoundaryFromRooms);
            var previous = WallLineGroups.Select(w => w.GetGroup()).ToList();
            var parts = new List<string>();

            if (BoundaryFromRooms)
            {
                var keys = DetectedRooms.Where(r => r.IsModelRoom).Select(r => r.ModelRoomKey).ToList();
                List<ModelRoom> read = new RevitRoomReader(doc).Read(keys).Where(r => r.ToPolygon() != null).ToList();
                if (read.Count == 0)
                {
                    StatusMessage = "None of the rooms are in the model any more. Read the rooms again.";
                    return;
                }
                var before = DetectedRooms.ToList();
                int areas = ShowModelRooms(read, replaceWalls: !_wallsDetected);
                FollowRoomLuminaires(doc, before);
                parts.Add($"{read.Count} room(s), {DetectedRooms.Sum(r => r.Area):F0} m²" +
                    (read.Count < keys.Count ? $", {keys.Count - read.Count} no longer in the model dropped" : ""));
                parts.Add(RoomLuminairesText());
                if (areas > 0) parts.Add($"{areas} open area(s) changed with their room");
            }
            else if (_boundaryLineIds.Count > 0)
            {
                List<WallLineGroup> groups = new RevitDataCollector(doc).ReadBoundaryLines(_boundaryLineIds, out List<int> found, out double lineZ);
                if (groups.Count == 0)
                {
                    // Keep the last boundary; the detected walls can still be refreshed
                    if (!_wallsDetected)
                    {
                        StatusMessage = "None of the boundary lines are in the model any more. Select the boundary again.";
                        return;
                    }
                    parts.Add("boundary lines deleted (boundary kept; select it again)");
                }
                else
                {
                    int lost = _boundaryLineIds.Count - found.Count;
                    if (!_wallsDetected) ModelSync.KeepWallSettings(previous, groups);
                    ApplyBoundaryLines(groups, lineZ, found, replaceWalls: !_wallsDetected);
                    parts.Add($"boundary {DetectedRooms[0].Area:F0} m² from {found.Count} line(s)" +
                        (lost > 0 ? $", {lost} deleted line(s) dropped" : ""));
                }
            }

            if (_wallsDetected)
            {
                // The floor the walls were detected on (after a window reopen: the active plan's)
                if (_wallCutElevM == null) ResolveWallFloor();
                List<WallLineGroup> groups = DetectWallGroups(doc);
                ModelSync.KeepWallSettings(previous, groups);
                WallLineGroups.Clear();
                foreach (var grp in groups)
                    WallLineGroups.Add(new WallLineGroupViewModel(grp));
                parts.Add($"{groups.Count} wall type(s), {groups.Sum(g => g.SegmentCount)} segment(s){WallFloorNote()}" +
                    (_lastIfcReport != null ? $" ({_lastIfcReport})" : ""));
                if (ApplyWallBoundary(groups)) parts.Add($"boundary {DetectedRooms[0].Area:F0} m² from the walls");
            }

            SaveSettingsCore();
            RefreshPreflight();
            OfferUndo("Refreshed from the model: " + string.Join("; ", parts) + ". Wall types kept.", "Undo", undo);
        }

        /// <summary>
        /// False (with the reason) when <paramref name="what"/> was taken from another project than the
        /// active one: its element ids mean nothing here.
        /// </summary>
        private bool FromCurrentProject(string key, string name, string what, out string why)
        {
            why = null;
            CurrentProject(out string currentKey, out _);
            if (string.IsNullOrEmpty(key) || string.Equals(key, currentKey, StringComparison.OrdinalIgnoreCase)) return true;
            why = $"The {what} comes from '{name}'. Open that project to refresh it, or pick again here.";
            return false;
        }

        /// <summary>
        /// Clear all selected walls and the boundary polygon so the user can pick fresh ones.
        /// The status line offers Undo for a while instead of asking first.
        /// </summary>
        public void ClearWalls()
        {
            if (WallLineGroups.Count == 0 && DetectedRooms.Count == 0) return;
            var walls = WallLineGroups.ToList();
            var rooms = DetectedRooms.ToList();
            var lineIds = _boundaryLineIds;
            bool detected = _wallsDetected;
            string key = _layoutProjectKey, name = _layoutProjectName;

            WallLineGroups.Clear();
            DetectedRooms.Clear();
            _boundaryLineIds = new List<int>();
            _wallsDetected = false;
            _layoutProjectKey = _layoutProjectName = null;
            SaveSettingsCore();
            RefreshPreflight();

            OfferUndo("Boundary and walls cleared.", "Undo", () =>
            {
                foreach (var w in walls) WallLineGroups.Add(w);
                foreach (var r in rooms) DetectedRooms.Add(r);
                _boundaryLineIds = lineIds;
                _wallsDetected = detected;
                _layoutProjectKey = key;
                _layoutProjectName = name;
                SaveSettingsCore();
                RefreshPreflight();
                StatusMessage = "Boundary and walls restored.";
            });
        }

        /// <summary>
        /// Computes the convex hull of a set of 2D points (Andrew's monotone chain).
        /// Returns vertices in CCW order.
        /// </summary>
        private static List<Vec2> ConvexHull(List<Vec2> points)
            => JobInputBuilder.ConvexHull(points);

        // ========================= LUMINAIRES TAB =========================

        private ObservableCollection<LuminaireGroupViewModel> _luminaireGroups = new ObservableCollection<LuminaireGroupViewModel>();
        public ObservableCollection<LuminaireGroupViewModel> LuminaireGroups
        {
            get => _luminaireGroups;
            set { _luminaireGroups = value; OnPropertyChanged(nameof(LuminaireGroups)); }
        }

        private List<LuminaireTypeMapping> _savedMappings = new List<LuminaireTypeMapping>();

        /// <summary>
        /// ElementIds of luminaires the user has picked in the Revit viewport.
        /// When non-empty, only these luminaires are used for the computation.
        /// </summary>
        private ObservableCollection<int> _pickedLuminaireIds = new ObservableCollection<int>();
        public ObservableCollection<int> PickedLuminaireIds
        {
            get => _pickedLuminaireIds;
            set { _pickedLuminaireIds = value; OnPropertyChanged(nameof(PickedLuminaireIds)); OnPropertyChanged(nameof(PickedLuminaireSummary)); }
        }

        public string PickedLuminaireSummary =>
            _pickedLuminaireIds.Count == 0
                ? "No luminaires selected"
                : $"{_pickedLuminaireIds.Count} luminaire(s) selected";

        /// <summary>
        /// Let the user pick a luminaire element in the Revit viewport.
        /// The window must be hidden during PickObject so the user can interact with Revit.
        /// </summary>
        public void PickLuminaire(Action hideWindow, Action showWindow)
        {
            Document doc = _uiApp.ActiveUIDocument?.Document;
            if (doc == null) { StatusMessage = "No active document."; return; }

            IList<Autodesk.Revit.DB.Reference> pickedRefs = null;
            try
            {
                hideWindow();
                BuiltInCategory pickCat = RevitDataCollector.ParseCategory(LuminaireCategoryName);
                pickedRefs = _uiApp.ActiveUIDocument.Selection.PickObjects(
                    Autodesk.Revit.UI.Selection.ObjectType.Element,
                    new CategorySelectionFilter(pickCat),
                    "Select luminaire elements in the model. Press Finish when done.");
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                showWindow();
                StatusMessage = "Luminaire pick cancelled.";
                return;
            }
            catch (Exception ex)
            {
                showWindow();
                StatusMessage = $"Pick failed: {ex.Message}";
                return;
            }

            showWindow();

            if (pickedRefs == null || pickedRefs.Count == 0)
            {
                StatusMessage = "No elements selected.";
                return;
            }

            var pickedIds = pickedRefs.Select(r => RevitCompat.GetIdValue(r.ElementId)).Distinct().ToList();

            // The luminaires already in the list are read again too. A list from another project is replaced (its element
            // ids mean other elements here).
            bool sameProject = FromCurrentProject(_luminairesProjectKey, _luminairesProjectName, "luminaire list", out _);
            var wanted = (sameProject ? _pickedLuminaireIds.Union(pickedIds) : pickedIds).ToList();
            LuminaireSyncResult result = ReadLuminaires(doc, wanted, sameProject);
            var freshIds = new HashSet<int>(_pickedLuminaireIds);

            int skipped = pickedIds.Count(id => !freshIds.Contains(id));
            int gone = result.MissingIds.Count - skipped;
            string msg = $"{result.Added} luminaire(s) added.";
            if (skipped > 0) msg += $" {skipped} non-luminaire element(s) ignored.";
            if (gone > 0) msg += $" {gone} deleted luminaire(s) removed.";
            msg += $" {PickedLuminaireSummary}";
            SaveSettingsCore();
            RefreshPreflight();
            StatusMessage = msg;
        }

        /// <summary>True when there are picked luminaires to read again.</summary>
        public bool CanRefreshLuminaires => _pickedLuminaireIds.Count > 0 || BoundaryFromRooms;

        /// <summary>
        /// Reads the luminaires <paramref name="wanted"/> from the model as they are now and makes them the list. Those in the
        /// list keep their settings and rotations; of a list from another project only the type settings carry over.
        /// </summary>
        private LuminaireSyncResult ReadLuminaires(Document doc, List<int> wanted, bool sameProject)
        {
            List<LuminaireTypeGroup> current = sameProject
                ? LuminaireGroups.Select(g => g.GetGroup()).ToList()
                : LuminaireGroups.Select(g => new LuminaireTypeGroup { TypeKey = g.TypeKey, Mapping = g.GetMapping() }).ToList();
            List<LuminaireInstance> fresh = new RevitDataCollector(doc).CollectLuminairesById(wanted, GroupParameterName);
            LuminaireSyncResult result = ModelSync.MergeLuminaires(current, fresh, wanted, KnownMappings(), sameProject ? _unsavedAims : null);
            if (!sameProject) _unsavedAims.Clear();
            ApplyLuminaireGroups(result.Groups);
            MarkLuminairesFromCurrentProject();
            return result;
        }

        /// <summary>
        /// Reads the luminaires in the list from the model again: new positions, levels, types and groups. When the area is made
        /// of Revit rooms, the ones placed in them since are added and the ones moved out of them go.
        /// Type settings and the rotations made in the viewer are kept; deleted luminaires are dropped.
        /// </summary>
        public void RefreshLuminairesFromModel()
        {
            // What is in a room is asked from Revit: only in its API context
            if (BoundaryFromRooms) InRevit("Refresh", _ => RefreshLuminairesCore());
            else RefreshLuminairesCore();
        }

        private void RefreshLuminairesCore()
        {
            Document doc = _uiApp.ActiveUIDocument?.Document;
            if (doc == null) { StatusMessage = "No active document."; return; }
            if (!CanRefreshLuminaires)
            {
                StatusMessage = "Nothing to refresh: tick the rooms or pick the luminaires first.";
                return;
            }
            if (!FromCurrentProject(_luminairesProjectKey, _luminairesProjectName, "luminaire list", out string why)
                || (BoundaryFromRooms && !FromCurrentProject(_layoutProjectKey, _layoutProjectName, "boundary", out why)))
            {
                StatusMessage = why;
                return;
            }

            Action restore = RestoreLuminaires();
            var ids = _pickedLuminaireIds.ToList();
            LuminaireSyncResult result = BoundaryFromRooms
                ? FollowRoomLuminaires(doc, DetectedRooms.ToList())
                : ReadLuminaires(doc, ids, sameProject: true);
            SaveSettingsCore();
            RefreshPreflight();

            var parts = new List<string> { $"{_pickedLuminaireIds.Count} luminaire(s) read", $"{result.Moved} moved" };
            int left = ids.Except(_pickedLuminaireIds).Except(result.MissingIds).Count();
            if (result.Added > 0) parts.Add($"{result.Added} new in the rooms");
            if (left > 0) parts.Add($"{left} no longer in the rooms (removed)");
            if (result.Retyped > 0) parts.Add($"{result.Retyped} changed type");
            if (result.MissingIds.Count > 0) parts.Add($"{result.MissingIds.Count} deleted (removed)");
            if (result.AimsKept > 0) parts.Add($"{result.AimsKept} rotation(s) kept");
            FileLogger.Log("RefreshLuminairesFromModel: " + string.Join(", ", parts) +
                (result.MissingIds.Count > 0 ? $"; missing ids {string.Join(",", result.MissingIds)}" : ""));

            OfferUndo("Refreshed from the model: " + string.Join(", ", parts) + ". Re-run to update the results.", "Undo", () =>
            {
                restore();
                SaveSettingsCore();
                RefreshPreflight();
                StatusMessage = "Luminaires restored.";
            });
        }

        /// <summary>An action that puts the current luminaire list back.</summary>
        private Action RestoreLuminaires()
        {
            var groups = LuminaireGroups.ToList();
            var ids = _pickedLuminaireIds.ToList();
            string key = _luminairesProjectKey, name = _luminairesProjectName;
            return () =>
            {
                LuminaireGroups.Clear();
                foreach (var g in groups) LuminaireGroups.Add(g);
                _pickedLuminaireIds.Clear();
                foreach (int id in ids) _pickedLuminaireIds.Add(id);
                _luminairesProjectKey = key;
                _luminairesProjectName = name;
                OnPropertyChanged(nameof(PickedLuminaireSummary));
            };
        }

        /// <summary>What new luminaires start from: the settings of their type in this project, else in the user's library.</summary>
        private List<LuminaireTypeMapping> KnownMappings() => _project?.KnownMappings(_savedMappings) ?? _savedMappings;

        /// <summary>
        /// Keeps the settings of every type in the list, so a type that leaves it (all its luminaires deleted,
        /// retyped or cleared) gets them back when it returns. A light file is never replaced by none.
        /// </summary>
        private void RememberMappings()
        {
            foreach (LuminaireGroupViewModel g in LuminaireGroups)
            {
                LuminaireTypeMapping m = g.GetMapping();
                LuminaireTypeMapping kept = m.WithFileOf(_savedMappings.FirstOrDefault(x => x.TypeKey == m.TypeKey)).Clone();
                _savedMappings.RemoveAll(x => x.TypeKey == m.TypeKey);
                _savedMappings.Add(kept);
            }
        }

        /// <summary>Shows <paramref name="groups"/> as the luminaire list; the selected type stays selected.</summary>
        private void ApplyLuminaireGroups(List<LuminaireTypeGroup> groups)
        {
            RememberMappings();
            string selectedType = SelectedLuminaireGroup?.TypeKey;
            LuminaireGroups.Clear();
            _pickedLuminaireIds.Clear();
            foreach (LuminaireTypeGroup group in groups)
            {
                LuminaireGroups.Add(new LuminaireGroupViewModel(group));
                foreach (LuminaireInstance inst in group.Instances)
                    _pickedLuminaireIds.Add(inst.ElementId);
            }
            SelectedLuminaireGroup = LuminaireGroups.FirstOrDefault(g => g.TypeKey == selectedType) ?? LuminaireGroups.FirstOrDefault();
            OnPropertyChanged(nameof(PickedLuminaireSummary));
        }

        /// <summary>
        /// Clear the picked luminaires. The status line offers Undo for a while instead of asking first.
        /// </summary>
        public void ClearPickedLuminaires()
        {
            if (LuminaireGroups.Count == 0 && _pickedLuminaireIds.Count == 0) return;
            Action restore = RestoreLuminaires();

            RememberMappings();
            _pickedLuminaireIds.Clear();
            LuminaireGroups.Clear();
            _luminairesProjectKey = _luminairesProjectName = null;
            OnPropertyChanged(nameof(PickedLuminaireSummary));
            SaveSettingsCore();
            RefreshPreflight();

            OfferUndo("Luminaires cleared.", "Undo", () =>
            {
                restore();
                SaveSettingsCore();
                RefreshPreflight();
                StatusMessage = "Luminaires restored.";
            });
        }

        // ========================= GRID TAB =========================

        private double _gridSpacing = 1.0;
        public double GridSpacing
        {
            get => _gridSpacing;
            set { InRange(nameof(GridSpacing), value, 0.1, 10, "m"); _gridSpacing = value; OnPropertyChanged(nameof(GridSpacing)); RefreshPreflight(); }
        }

        private double _receiverHeight = 0.0;
        public double ReceiverHeight
        {
            get => _receiverHeight;
            set { InRange(nameof(ReceiverHeight), value, 0, 10, "m"); _receiverHeight = value; OnPropertyChanged(nameof(ReceiverHeight)); RefreshPreflight(); }
        }

        private double _boundaryOffset = 0.5;
        public double BoundaryOffset
        {
            get => _boundaryOffset;
            set { InRange(nameof(BoundaryOffset), value, 0, 10, "m"); _boundaryOffset = value; OnPropertyChanged(nameof(BoundaryOffset)); }
        }

        private bool _useMinValueThreshold;
        /// <summary>Hide grid points below <see cref="MinValueThreshold"/> in the Revit heatmap.</summary>
        public bool UseMinValueThreshold
        {
            get => _useMinValueThreshold;
            set { _useMinValueThreshold = value; OnPropertyChanged(nameof(UseMinValueThreshold)); }
        }

        private double _minValueThreshold = new AnalysisSettings().MinValueThreshold;
        /// <summary>Smallest value drawn in the Revit heatmap (lx for illuminance).</summary>
        public double MinValueThreshold
        {
            get => _minValueThreshold;
            set { InRange(nameof(MinValueThreshold), value, 0, 100000, "lx"); _minValueThreshold = value; OnPropertyChanged(nameof(MinValueThreshold)); }
        }

        private string _groupParameterName = "";
        public string GroupParameterName
        {
            get => _groupParameterName;
            set { _groupParameterName = value; OnPropertyChanged(nameof(GroupParameterName)); }
        }

        // ========================= RUN TAB =========================

        private bool _isRunning;
        public bool IsRunning
        {
            get => _isRunning;
            set
            {
                _isRunning = value;
                OnPropertyChanged(nameof(IsRunning));
                OnPropertyChanged(nameof(CanRun));
                OnPropertyChanged(nameof(CanEditAreas));
                OnPropertyChanged(nameof(CanRunAll));
                OnPropertyChanged(nameof(CanDeleteArea));
            }
        }

        /// <summary>Run is possible when nothing is running and the checklist has no blocker (see <see cref="RunBlockedReason"/>).</summary>
        public bool CanRun => !_isRunning && _runBlockedReason == null;

        private GroupFilterType _groupFilter = GroupFilterType.All;
        public GroupFilterType GroupFilter
        {
            get => _groupFilter;
            set
            {
                _groupFilter = value;
                OnPropertyChanged(nameof(GroupFilter));
                OnPropertyChanged(nameof(FilterAllGroups));
                OnPropertyChanged(nameof(FilterGroupA));
                OnPropertyChanged(nameof(FilterGroupB));
                RefreshPreflight();
            }
        }

        public bool FilterAllGroups
        {
            get => _groupFilter == GroupFilterType.All;
            set { if (value) GroupFilter = GroupFilterType.All; }
        }

        public bool FilterGroupA
        {
            get => _groupFilter == GroupFilterType.GroupA;
            set { if (value) GroupFilter = GroupFilterType.GroupA; }
        }

        public bool FilterGroupB
        {
            get => _groupFilter == GroupFilterType.GroupB;
            set { if (value) GroupFilter = GroupFilterType.GroupB; }
        }

        private double _progress;
        public double Progress
        {
            get => _progress;
            set { _progress = value; OnPropertyChanged(nameof(Progress)); OnPropertyChanged(nameof(ProgressPercent)); }
        }

        public string ProgressPercent => $"{_progress * 100:F0}%";

        private string _statusMessage = "Ready";
        public string StatusMessage
        {
            get => _statusMessage;
            set
            {
                // A new message replaces an Undo offer (it no longer describes what the button would undo).
                if (!_offeringUndo) ClearUndo();
                _statusMessage = value;
                OnPropertyChanged(nameof(StatusMessage));
            }
        }

        private string _lastRunSummary = "";
        public string LastRunSummary
        {
            get => _lastRunSummary;
            set { _lastRunSummary = value; OnPropertyChanged(nameof(LastRunSummary)); }
        }

        // ========================= RESULTS TAB =========================

        private CalculationJobOutput _lastOutput;
        public CalculationJobOutput LastOutput
        {
            get => _lastOutput;
            set
            {
                _lastOutput = value;
                OnPropertyChanged(nameof(LastOutput));
                OnPropertyChanged(nameof(LastRunTime));
                OnPropertyChanged(nameof(HasResults));
                OnPropertyChanged(nameof(AvailableVisualizationModes));
                OnPropertyChanged(nameof(ResultSummaryRows));
                CoerceSelectedQuantity();
                OnPropertyChanged(nameof(LegendItems));
                RefreshZones();
            }
        }

        public bool HasResults => _lastOutput != null && _lastOutput.Results.Count > 0;

        private ResultQuantity _selectedVisualizationMode = ResultQuantity.Illuminance;
        public ResultQuantity SelectedVisualizationMode
        {
            get => _selectedVisualizationMode;
            set
            {
                _selectedVisualizationMode = value;
                OnPropertyChanged(nameof(SelectedVisualizationMode));
                OnPropertyChanged(nameof(LegendItems));
                OnPropertyChanged(nameof(VisualizationModeTitle));
                OnPropertyChanged(nameof(VisualizationModeDescription));
            }
        }

        private QuantityInfo SelectedQuantityInfo =>
            QuantityRegistry.IsRegistered(_selectedVisualizationMode) ? QuantityRegistry.Get(_selectedVisualizationMode) : null;

        /// <summary>Short title for the currently selected quantity.</summary>
        public string VisualizationModeTitle => SelectedQuantityInfo?.Title ?? _selectedVisualizationMode.ToString();

        /// <summary>
        /// Plain-language description of what the current quantity means
        /// and how to interpret its values. Shown to the right of the legend.
        /// </summary>
        public string VisualizationModeDescription => SelectedQuantityInfo?.Description ?? "";

        private ResultQuantity[] _availableVisualizationModes = new ResultQuantity[0];
        /// <summary>
        /// The quantities of the shown results the heatmap can draw, in the job's order. Without results the last list
        /// stays: an empty one would make the combo box drop its selection, and it does not come back with the next results.
        /// </summary>
        public ResultQuantity[] AvailableVisualizationModes
        {
            get
            {
                ResultQuantity[] now = (_lastOutput?.Quantities ?? new List<ResultQuantity>())
                    .Where(q => QuantityRegistry.IsRegistered(q) && QuantityRegistry.Get(q).Selectable)
                    .ToArray();
                if (now.Length > 0 && !now.SequenceEqual(_availableVisualizationModes)) _availableVisualizationModes = now;
                return _availableVisualizationModes;
            }
        }

        /// <summary>The Results page summary rows (one per summarised quantity of the shown results).</summary>
        public List<ResultSummaryRow> ResultSummaryRows => ResultSummaryRow.For(_lastOutput);

        /// <summary>Keep the selected quantity one the shown results have (the first otherwise).</summary>
        private void CoerceSelectedQuantity()
        {
            ResultQuantity[] available = AvailableVisualizationModes;
            if (available.Length > 0 && Array.IndexOf(available, _selectedVisualizationMode) < 0)
                SelectedVisualizationMode = available[0];
            else
                OnPropertyChanged(nameof(SelectedVisualizationMode));   // a replaced list clears the combo box's selection
        }

        /// <summary>
        /// Legend items for the color band display in the Results tab.
        /// </summary>
        public ObservableCollection<LegendItem> LegendItems
        {
            get
            {
                var items = new ObservableCollection<LegendItem>();
                if (_lastOutput == null || _lastOutput.Results.Count == 0)
                    return items;

                QuantityInfo info = SelectedQuantityInfo;
                if (info == null) return items;

                // Use the exact range the renderer used (written back after render),
                // but only when the rendered quantity matches the current selection.
                // This prevents stale ranges of another quantity appearing in the legend.
                bool hasRenderedRange = _lastOutput.RenderedMaxVal > _lastOutput.RenderedMinVal
                    && string.Equals(_lastOutput.RenderedMode, info.Key, StringComparison.Ordinal);
                FieldSummary summary = _lastOutput.SummaryOf(info.Quantity);
                if (!hasRenderedRange && summary == null) return items;

                double lo = hasRenderedRange ? _lastOutput.RenderedMinVal : summary.Min;
                double hi = hasRenderedRange ? _lastOutput.RenderedMaxVal : summary.Max;
                List<(int Band, string ColorHex, string Label)> bands =
                    FilledRegionRenderer.GetLegendBands(lo, hi, info.Quantity);

                foreach (var (_, hex, label) in bands)
                    items.Add(new LegendItem { ColorHex = hex, Label = label });

                return items;
            }
        }

        // ========================= COMMANDS =========================

        /// <summary>
        /// Refresh linked models list. Must be called from Revit context.
        /// </summary>
        public void RefreshLinks()
        {
            StatusMessage = "Collecting linked models...";
            Document doc = _uiApp.ActiveUIDocument?.Document;
            if (doc == null) { StatusMessage = "No active document."; return; }

            var collector = new RevitDataCollector(doc);
            List<LinkSelection> links = collector.GetAvailableLinks();

            int selectedId = SelectedLink?.LinkInstanceId ?? -1;
            AvailableLinks.Clear();
            foreach (LinkSelection link in links)
                AvailableLinks.Add(link);
            LinkSelection same = links.FirstOrDefault(l => l.LinkInstanceId == selectedId);
            if (same != null)
            {
                same.IfcFileOverride = SelectedLink.IfcFileOverride;   // the file chosen for this link stays
                SelectedLink = same;
            }

            StatusMessage = $"Found {links.Count} linked model(s).";
        }

        /// <summary>Save settings to disk and update the status bar.</summary>
        public void SaveSettings() => SaveSettingsCore(updateStatus: true);

        void SaveSettingsCore(bool updateStatus = false)
        {
            if (_closed) return;
            // The active area (layout, luminaires, Grid page values) goes to the project file
            if (_project != null)
            {
                CaptureArea(_project.ActiveArea);
                ProjectStore.Save(_project);
            }

            // User-wide: the luminaire category, group parameter and every luminaire type's settings (also of types not in
            // the list now). The Grid page values are kept as the starting point of new projects.
            AnalysisSettings user = BuildAreaSettings();
            user.LuminaireCategoryName = LuminaireCategoryName;
            user.GroupParameterName = GroupParameterName;
            _userSettings.AnalysisSettings = user;
            RememberMappings();
            _userSettings.LuminaireMappings = _savedMappings.ToList();
            SettingsStore.Save(_userSettings);

            RefreshAreaItems();
            if (updateStatus) StatusMessage = "Settings saved.";
        }

        /// <summary>
        /// Store the user-adjusted aim angle for a luminaire in Revit ExtensibleStorage
        /// and persist the updated FacingDirection to the JSON settings.
        /// Must be called after the viewer has already updated FacingDirection in-memory.
        /// </summary>
        public void SetLuminaireAimAngle(int elementId, double angleDeg)
        {
            // Kept as a correction to the family's facing, so it survives a refresh after the luminaire moves.
            // Until the model has it, a refresh keeps this one instead of the model's older value.
            var aimed = LuminaireGroups.SelectMany(g => g.GetGroup().Instances).Where(i => i.ElementId == elementId).ToList();
            foreach (LuminaireInstance inst in aimed)
                inst.AimOffsetDeg = LuminaireAim.OffsetFor(angleDeg, inst.ModelAimDeg);
            _unsavedAims.Add(elementId);

            // Only into the project the luminaires come from (the same element id is another element elsewhere)
            if (!FromCurrentProject(_luminairesProjectKey, _luminairesProjectName, "luminaire list", out string why))
            {
                StatusMessage = why + " The rotation is kept in LightCalcs only.";
                SaveSettingsCore();
                return;
            }
            string typeKey = aimed.FirstOrDefault()?.TypeKey;

            _dispatcher.Enqueue(uiApp =>
            {
                Document doc = uiApp.ActiveUIDocument?.Document;
                if (doc == null) return;
                Element elem = doc.GetElement(RevitCompat.ToElementId(elementId));
                var fi = elem as FamilyInstance;
                if (fi == null || (typeKey != null && $"{fi.Symbol?.Family?.Name} : {fi.Symbol?.Name}" != typeKey))
                {
                    FileLogger.Log($"SetLuminaireAimAngle: id={elementId} is not the luminaire '{typeKey}' in this model; not stored");
                    SetStatusFromRevitThread("The rotation could not be stored: that luminaire is not in this model. LightCalcs keeps it.");
                    return;
                }
                if (LuminaireRotationStorage.Write(doc, elementId, angleDeg, out string error))
                {
                    _unsavedAims.Remove(elementId);
                    // The family's real facing (unknown for luminaires saved by older versions)
                    double? modelAim = elem != null ? LuminaireRotationStorage.ModelAimDeg(elem) : null;
                    foreach (LuminaireInstance inst in aimed)
                    {
                        inst.ModelAimDeg = modelAim;
                        inst.AimOffsetDeg = LuminaireAim.OffsetFor(angleDeg, modelAim);
                    }
                    ScheduleSave();
                    FileLogger.Log($"SetLuminaireAimAngle: id={elementId}, angle={angleDeg:F1}°");
                }
                else
                {
                    FileLogger.Log($"SetLuminaireAimAngle: id={elementId} not stored in the model: {error}");
                    SetStatusFromRevitThread($"The rotation could not be stored in the model ({error}). LightCalcs keeps it.");
                }
            });
            SaveSettingsCore();
            StatusMessage = $"Luminaire rotation set to {angleDeg:F0}°. Run the calculation again to update the results.";
        }

        // Luminaires aimed in the viewer whose aim is not (yet) stored in the model
        private readonly HashSet<int> _unsavedAims = new HashSet<int>();

        /// <summary>
        /// Start the calculation job of the active area with the runner's engine.
        /// </summary>
        public void StartJob(CalculationQuality quality = CalculationQuality.Full)
        {
            if (IsRunning) return;

            Document doc = _uiApp.ActiveUIDocument?.Document;
            if (doc == null) { StatusMessage = "No active document."; return; }

            RefreshPreflight();
            if (_runBlockedReason != null)
            {
                StatusMessage = _runBlockedReason;
                return;
            }

            StatusMessage = "Building compute input...";
            IsRunning = true;
            Progress = 0;

            try
            {
                // Build sources
                var sources = new List<ComputeSource>();

                foreach (LuminaireGroupViewModel gvm in LuminaireGroups.Where(g => g.IsUsed))
                {
                    LuminaireTypeMapping mapping = gvm.GetMapping();
                    foreach (LuminaireInstance inst in gvm.GetGroup().Instances)
                    {
                        // Filter by group when a filter other than All is active
                        if (_groupFilter != GroupFilterType.All)
                        {
                            string targetLine = _groupFilter == GroupFilterType.GroupA ? "A" : "B";
                            if (!JobInputBuilder.IsInGroup(inst.Group, targetLine))
                                continue;
                        }

                        // Wall-mounted: horizontal direction from per-instance drag line. Ceiling: straight down.
                        sources.Add(JobInputBuilder.BuildSource(inst, mapping, gvm.DisplayName));
                        FileLogger.Log($"Source: Id={inst.ElementId}, Pos={inst.Position}, " +
                            $"Level='{inst.LevelName}', LevelElev={inst.LevelElevationM:F3}m, " +
                            $"HeightAboveLevel={inst.ElevationFromLevelM:F3}m");
                    }
                }

                // Build receivers
                var collector = new RevitDataCollector(doc);
                var analysisSettings = new AnalysisSettings
                {
                    GridSpacingM = GridSpacing,
                    ReceiverHeightM = ReceiverHeight,
                    BoundaryOffsetM = BoundaryOffset
                };

                var receivers = new List<ReceiverPoint>();
                var surfaces = new List<Domain.Polygon>();
                var analysisRooms = new List<RoomPolygon>();
                int globalIndex = 0;

                // Use the boundary polygon from SelectBoundary
                if (DetectedRooms.Count == 0)
                {
                    StatusMessage = "No boundary defined. Read the rooms or select the boundary on the Model page first.";
                    IsRunning = false;
                    return;
                }

                // Openings ("Open (No Wall)") and low screens don't enclose a room.
                var allWallSegs = new List<WallSegment2D>();
                foreach (var wvm in WallLineGroups)
                    if (JobInputBuilder.IsEnclosing(wvm.GetGroup()))
                        allWallSegs.AddRange(wvm.GetGroup().Segments);

                // Split the boundary into the rooms its walls form (plus the open remainder);
                // the calculation points cover the boundary.
                StatusMessage = $"Generating the calculation grid ({sources.Count} luminaires)...";
                var built = JobInputBuilder.BuildRoomsAndReceivers(DetectedRooms.ToList(), allWallSegs, analysisSettings);
                analysisRooms = built.Rooms;
                receivers = built.Receivers;
                globalIndex = receivers.Count;

                // Enclosure ratio: how much of each room's perimeter is backed by walls.
                RoomDetector.ComputeEnclosureRatios(analysisRooms, allWallSegs);

                // Derive ceiling height per room from the tallest ceiling-mounted element in each room.
                JobInputBuilder.ApplyCeilingHeights(analysisRooms,
                    LuminaireGroups
                        .Where(g => g.IsUsed && g.GetMapping().Mounting != MountingType.WallMounted)
                        .SelectMany(g => g.GetGroup().Instances));

                foreach (RoomPolygon room in analysisRooms)
                    FileLogger.Log($"'{room.Name}': {receivers.Count(r => analysisRooms.IndexOf(room) == r.RoomIndex)} grid pts, " +
                        $"area={room.EffectiveAreaM2:F1}m², ceiling={room.CeilingHeightM:F2}m, enclosure={room.EnclosureRatio:F2}");
                FileLogger.Log($"Analysis: {analysisRooms.Count} room(s), " +
                    $"{sources.Count} luminaires, {receivers.Count} calculation points");

                if (receivers.Count == 0)
                {
                    StatusMessage = "No calculation points generated. Check the grid settings.";
                    IsRunning = false;
                    return;
                }

                // Build job input
                string jobId = JobSerializer.NewJobId();

                // Collect wall segments with the kind of their assigned wall types
                var computeWalls = new List<ComputeWall>();
                foreach (var wvm in WallLineGroups)
                {
                    WallLineGroup grp = wvm.GetGroup();
                    FileLogger.Log($"  WallGroup '{grp.LineStyleName}': {grp.SegmentCount} segs, " +
                        $"type='{grp.WallType?.DisplayName}', kind={grp.WallType?.Kind}");
                    // Each segment is extended 0.10 m at both ends to bridge
                    // small gaps at corners and T-junctions.
                    foreach (WallSegment2D seg in grp.Segments)
                    {
                        ComputeWall cw = JobInputBuilder.ToComputeWall(seg, grp.WallType, grp.HeightM);
                        cw.IsObstacle = grp.IsObstacle;
                        computeWalls.Add(cw);
                    }
                }
                FileLogger.Log($"Wall segments for calc: {computeWalls.Count} " +
                    $"(groups: {WallLineGroups.Count})");

                CurrentProject(out string projectKey, out string projectName);
                // Save settings before running (silently: the status line shows the run), so the job sees the latest edits
                _saveTimer.Stop();
                SaveSettingsCore();
                AnalysisArea runArea = _project?.ActiveArea;
                AnalysisSettings snapshot = BuildAreaSettings();
                var input = new CalculationJobInput
                {
                    JobId = jobId,
                    ProjectKey = projectKey,
                    ProjectName = projectName,
                    AreaId = runArea?.Id ?? "",
                    AreaName = runArea?.Name ?? "",
                    Settings = snapshot,
                    GroupFilter = _groupFilter,
                    Sources = sources,
                    Surfaces = surfaces,
                    Receivers = receivers,
                    Rooms = analysisRooms,
                    Walls = computeWalls,
                    Quality = quality
                };
                JobInputBuilder.ApplyAreaState(input, runArea);

                // Log elevation summary for debugging
                if (sources.Count > 0 && receivers.Count > 0)
                {
                    double srcMinZ = sources.Min(s => s.Position.Z);
                    double srcMaxZ = sources.Max(s => s.Position.Z);
                    double rcvMinZ = receivers.Min(r => r.Position.Z);
                    double rcvMaxZ = receivers.Max(r => r.Position.Z);
                    FileLogger.Log($"Elevation summary: " +
                        $"Source Z=[{srcMinZ:F3}..{srcMaxZ:F3}]m, " +
                        $"Grid point Z=[{rcvMinZ:F3}..{rcvMaxZ:F3}]m");
                }

                // The fingerprint of the area's inputs tells later whether these results still match them
                _runningAreaId = runArea?.Id;
                _runningFingerprint = runArea != null ? AreaFingerprint.Compute(runArea) : "";

                StatusMessage = $"Job started: {sources.Count} luminaires, {receivers.Count} calculation points...";

                // Run on background thread — capture dispatcher so progress
                // updates marshal correctly even when SynchronizationContext is
                // not the WPF DispatcherSynchronizationContext (Revit 2024 / net48).
                var dispatcher = _uiDispatcher
                    ?? System.Windows.Threading.Dispatcher.CurrentDispatcher;
                var progress = new Progress<double>(p =>
                {
                    if (dispatcher.CheckAccess())
                    {
                        if (!IsRunning) return;   // reported before the end, delivered after it
                        Progress = p;
                        StatusMessage = $"Computing... {p * 100:F0}%";
                    }
                    else
                    {
                        dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (!IsRunning) return;
                            Progress = p;
                            StatusMessage = $"Computing... {p * 100:F0}%";
                        }));
                    }
                });

                _jobRunner.Start(input, progress);
            }
            catch (Exception ex)
            {
                StatusMessage = $"Job start failed: {ex.Message}";
                IsRunning = false;
                FileLogger.Log($"StartJob error: {ex}");
            }
        }

        /// <summary>
        /// Cancel the running job.
        /// </summary>
        public void CancelJob()
        {
            if (_runQueue != null) _runQueue.Clear();
            _jobRunner.Cancel();
            StatusMessage = "Cancelling...";
        }

        private void OnJobCompleted(CalculationJobOutput output)
        {
            // JobCompleted fires on the thread-pool; marshal to the UI thread
            // so bound properties update reliably on both net48 and net8.
            var dispatcher = _uiDispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(new Action(() => OnJobCompleted(output)));
                return;
            }

            IsRunning = false;

            // A canceled or failed run (or one the engine could not do) keeps the results already shown
            if (output.Status == CalculationStatus.Canceled)
            {
                StatusMessage = LastOutput != null ? "Job canceled. The previous results are still shown." : "Job canceled.";
                LastRunSummary = $"Canceled after {output.ComputeTimeSeconds:F1}s";
                FinishRunAll(true);
                return;
            }
            if (output.Status != CalculationStatus.Completed || output.Error != null)
            {
                if (output.Error == null) output.Error = output.Status.ToString();
                StatusMessage = (output.Status == CalculationStatus.EngineUnavailable
                    ? $"The calculation could not run: {output.Error}"
                    : $"The calculation failed: {output.Error} (details in the log).") + WarningsText(output);
                LastRunSummary = $"Failed after {output.ComputeTimeSeconds:F1}s";
                if (_runQueue != null)
                {
                    _runAllSkipped.Add($"{(_project?.Find(_runningAreaId) is AnalysisArea failed ? RunName(failed) : output.AreaName)} (failed: {output.Error})");
                    _runAllDone++;
                    _uiDispatcher?.BeginInvoke(new Action(RunNextQueuedArea));
                }
                return;
            }

            // The results belong to the area the run was started for (it is recorded even if it is no longer shown)
            AnalysisArea area = _project?.Find(string.IsNullOrEmpty(output.AreaId) ? _runningAreaId : output.AreaId);
            if (area != null)
            {
                area.LastJobId = output.JobId;
                area.LastRunUtc = output.Timestamp;
                area.LastRunQuality = output.Quality;
                area.ResultFingerprint = _runningFingerprint ?? "";
                ProjectStore.Save(_project);
            }
            if (area == null || area.Id == _project.ActiveArea.Id)
            {
                LastOutput = output;
                LastRunSummary = RunSummary(output);
            }
            RefreshAreaItems();
            StatusMessage = $"Results ready{(area != null && _project.Areas.Count > 1 ? $" for '{RunName(area)}'" : "")}: {DateTime.Now:HH:mm:ss}" +
                            WarningsText(output);

            if (_runQueue != null)
            {
                _runAllDone++;
                _uiDispatcher?.BeginInvoke(new Action(RunNextQueuedArea));
            }
        }

        /// <summary>
        /// The engine's warnings for the status line (" — 2 warnings: …; …"), also written to the log; empty without.
        /// </summary>
        private static string WarningsText(CalculationJobOutput output)
        {
            var warnings = (output?.Warnings ?? new List<string>()).Where(w => !string.IsNullOrWhiteSpace(w)).ToList();
            if (warnings.Count == 0) return "";
            foreach (string w in warnings) FileLogger.Log($"Job {output.JobId} warning: {w}");
            return $" — {warnings.Count} warning{(warnings.Count == 1 ? "" : "s")}: " + string.Join("; ", warnings);
        }

        /// <summary>
        /// Visualize results on the active view. Uses ExternalEvent.
        /// Works in plan view, 3D view, or section view.
        /// </summary>
        public void VisualizeResults()
        {
            if (LastOutput == null || LastOutput.Results.Count == 0)
            {
                StatusMessage = "No results to visualize.";
                return;
            }

            if (!LastOutput.Has(_selectedVisualizationMode))
            {
                StatusMessage = "These results have no values for the chosen quantity.";
                return;
            }

            StatusMessage = "Rendering heatmap...";
            CalculationJobOutput output = LastOutput;
            ResultQuantity quantity = _selectedVisualizationMode;
            Func<View, ZoneDrawingPlan> planZones = ZonePlanner(true, out Func<string, string> zoneText);

            _dispatcher.Enqueue(uiApp =>
            {
                try
                {
                    Document doc = uiApp.ActiveUIDocument?.Document;
                    View view = doc?.ActiveView;
                    if (doc == null || view == null)
                    {
                        SetStatusFromRevitThread("No active view found.");
                        return;
                    }

                    _renderer.Render(doc, view, output,
                        quantity,
                        UseMinValueThreshold ? MinValueThreshold : (double?)null,
                        planZones?.Invoke(view));
                    string modeLabel = QuantityRegistry.Get(quantity).RenderLabel;
                    SetStatusFromRevitThread($"{modeLabel} heatmap rendered: {output.Results.Count} points on '{view.Name}'. {zoneText(view.Name)}".TrimEnd());
                    // Refresh legend so it shows the actual rendered min/max range
                    _uiDispatcher?.Invoke(
                        () => OnPropertyChanged(nameof(LegendItems)));
                }
                catch (Exception ex)
                {
                    // Build a detailed message including inner exceptions
                    string detail = ex.Message;
                    if (ex.InnerException != null)
                        detail += " → " + ex.InnerException.Message;

                    // Include the first line of stack trace to identify the failing method
                    string trace = ex.StackTrace;
                    if (!string.IsNullOrEmpty(trace))
                    {
                        string firstLine = trace.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                        if (firstLine != null)
                            detail += " | " + firstLine.Trim();
                    }

                    FileLogger.Log($"Visualize failed: {ex}");
                    SetStatusFromRevitThread($"Heatmap failed: {detail}");
                }
            });
        }

        /// <summary>
        /// Clear visualization from active view. Uses ExternalEvent.
        /// </summary>
        public void ClearVisualization()
        {
            _dispatcher.Enqueue(uiApp =>
            {
                try
                {
                    Document doc = uiApp.ActiveUIDocument?.Document;
                    View view = doc?.ActiveView;
                    if (doc == null || view == null)
                    {
                        SetStatusFromRevitThread("No active view found.");
                        return;
                    }

                    _renderer.Clear(doc, view);
                    string viewName = view.Name;
                    _uiDispatcher?.Invoke(() =>
                    {
                        if (HasResults)
                            OfferUndo($"Drawing removed from '{viewName}'.", "Draw again", _drewZonesOnly ? (Action)VisualizeZones : VisualizeResults);
                        else
                            StatusMessage = $"Drawing removed from '{viewName}'.";
                    });
                }
                catch (Exception ex)
                {
                    FileLogger.Log($"Clear failed: {ex}");
                    SetStatusFromRevitThread($"Clear failed: {ex.Message}");
                }
            });

            StatusMessage = "Clearing...";
        }

        /// <summary>
        /// Update StatusMessage from the Revit API thread by marshaling to the WPF dispatcher.
        /// </summary>
        private void SetStatusFromRevitThread(string message)
        {
            if (_uiDispatcher != null && !_uiDispatcher.CheckAccess())
                _uiDispatcher.Invoke(() => StatusMessage = message);
            else
                StatusMessage = message;
        }

        /// <summary>
        /// Load the latest result file from disk.
        /// </summary>
        public void ImportLatestResults()
        {
            try
            {
                // The active area's latest results; else (results saved before areas) the latest of any run, which
                // then becomes this area's results, marked as changed since calculated (its inputs are unknown)
                AnalysisArea area = _project?.ActiveArea;
                CalculationJobOutput output = area != null ? JobSerializer.LoadLatestOutputForArea(area.Id, _mode) : null;
                if (output == null)
                {
                    output = JobSerializer.LoadLatestOutput();
                    if (output != null && !string.IsNullOrEmpty(output.AreaId) && _project?.Find(output.AreaId) != null)
                        output = null;   // belongs to another area of this project
                }
                if (output == null)
                {
                    StatusMessage = "No result files found for this area.";
                    return;
                }
                if (area != null && area.LastJobId != output.JobId)
                {
                    area.LastJobId = output.JobId;
                    area.LastRunUtc = output.Timestamp;
                    area.LastRunQuality = output.Quality;
                    area.ResultFingerprint = output.AreaId == area.Id ? area.ResultFingerprint : "";
                    ProjectStore.Save(_project);
                    RefreshAreaItems();
                }

                LastOutput = output;
                LastRunSummary = $"{output.ReceiverCount} points | " + QuantitySummaryText(output) +
                    $"Imported from {output.JobId}";
                StatusMessage = "Results imported.";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Import failed: {ex.Message}";
            }
        }

        // ========================= INotifyPropertyChanged =========================

        public event PropertyChangedEventHandler PropertyChanged;

        private void OnPropertyChanged(string name)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            if (PersistedProperties.Contains(name)) ScheduleSave();
        }
    }

    public class DetailLineSelectionFilter : Autodesk.Revit.UI.Selection.ISelectionFilter
    {
        public bool AllowElement(Element elem)
        {
            // The zones the plugin drew are detail lines too: a window selection over a room must not take them for walls
            return elem is CurveElement ce && ce.CurveElementType == CurveElementType.DetailCurve && !ZoneRenderer.IsOwn(ce);
        }

        public bool AllowReference(Autodesk.Revit.DB.Reference reference, XYZ position)
        {
            return false;
        }
    }

    public class CategorySelectionFilter : Autodesk.Revit.UI.Selection.ISelectionFilter
    {
        private readonly BuiltInCategory _category;

        public CategorySelectionFilter(BuiltInCategory category)
        {
            _category = category;
        }

        public bool AllowElement(Element elem)
        {
            return elem?.Category != null
                && RevitCompat.GetIdValue(elem.Category.Id) == (int)_category;
        }

        public bool AllowReference(Autodesk.Revit.DB.Reference reference, XYZ position)
        {
            return false;
        }
    }

    public class WallLineGroupViewModel : INotifyPropertyChanged
    {
        private readonly WallLineGroup _group;

        public WallLineGroupViewModel(WallLineGroup group)
        {
            _group = group;
        }

        public string LineStyleName => _group.LineStyleName;
        public int SegmentCount => _group.SegmentCount;
        public string TotalLength => $"{_group.TotalLengthM:F1}m";

        /// <summary>Available wall types for the ComboBox.</summary>
        public List<WallTypeInfo> AvailableWallTypes => WallTypeCatalog.All;

        public WallTypeInfo WallType
        {
            get => _group.WallType;
            set
            {
                if (_group.WallType != value)
                {
                    _group.WallType = value;
                    _group.UserEdited = true;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(WallType)));
                }
            }
        }

        /// <summary>Wall height in metres, 0 = full height (floor to ceiling).</summary>
        public double HeightM
        {
            get => _group.HeightM;
            set
            {
                double v = Math.Max(0, value);
                if (Math.Abs(_group.HeightM - v) > 1e-9)
                {
                    _group.HeightM = v;
                    _group.UserEdited = true;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HeightM)));
                }
            }
        }

        public WallLineGroup GetGroup() => _group;

        public event PropertyChangedEventHandler PropertyChanged;
    }

    public class LegendItem
    {
        public string ColorHex { get; set; }
        public string Label { get; set; }

        public System.Windows.Media.Color ColorValue
        {
            get
            {
                try
                {
                    var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(ColorHex);
                    return c;
                }
                catch
                {
                    return System.Windows.Media.Colors.Gray;
                }
            }
        }
    }
}
