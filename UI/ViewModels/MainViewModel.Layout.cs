using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Report;
using LightCalcs.Revit;
using LightCalcs.UI.Language;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>A room of the area on the Layout page.</summary>
    public class LayoutRoomItem
    {
        public int Index { get; set; }
        public RoomPolygon Room { get; set; }
        public string Title => FormattableString.Invariant($"{Room.Name}, {Room.EffectiveAreaM2:0.0} m²");
        public override string ToString() => Title;
    }

    /// <summary>One calculated layout in the Layout page's list.</summary>
    public class LayoutItem
    {
        public LayoutItem(LayoutOption option)
        {
            Option = option;
            string M(double v) => Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture);
            LayoutPlaces p = option.Places;
            Title = $"{option.Columns} × {option.Rows}: {option.Count} luminaire{(option.Count == 1 ? "" : "s")}";
            string along = M(p.ColumnStepM), across = M(p.RowStepM);
            Spacing = p.LeftOut > 0
                ? $"{along} m apart along the longest wall, {across} m across; {p.LeftOut} place{(p.LeftOut == 1 ? "" : "s")} outside the room left out"
                : $"{along} m apart along the longest wall, {across} m across";
            Detail = En12464.Line(option.Room, option.Input.Normal, option.Input.Normal?.TaskAreas.Any(t => t.IsTask && option.Output.TaskAreas.Any(r => r.TaskAreaId == t.Id)) == true);
            List<string> missed = option.Assessment.Results.Where(r => !r.Passed).Select(r => $"{r.Name} {r.Value} ({r.Target})").ToList();
            if (missed.Count > 0) Detail += ". Not met: " + string.Join("; ", missed);
            RoomOutcome outcome = option.Assessment.Outcome;
            Verdict = CriteriaEvaluator.OutcomeText(outcome, UiText.ReportWords);
            IsPassed = outcome == RoomOutcome.Pass;
            IsFailed = outcome == RoomOutcome.Fail;
        }

        public LayoutOption Option { get; }
        public string Title { get; }
        public string Spacing { get; }
        public string Detail { get; }
        public string Verdict { get; }
        public bool IsPassed { get; }
        public bool IsFailed { get; }
        public override string ToString() => Title;
    }

    // The Layout page: finds a luminaire layout for a room, shows it on the plan and places the chosen one in Revit.
    public partial class MainViewModel
    {
        private bool _layoutPageShown, _showingLayoutLists;
        private List<LoadedLuminaireType> _loadedTypes = new List<LoadedLuminaireType>();
        private string _loadedTypesOf;
        private CancellationTokenSource _layoutCancel;
        private string _layoutKey;
        private LayoutContext _layoutContext;

        /// <summary>What the shown layouts were made for.</summary>
        private class LayoutContext
        {
            public LayoutSearch Search;
            public LuminairePlacement Placement;
            public string TypeKey, ProjectKey, AreaId, PlacingProblem, LightNote;
            public double? BodyBelowM;
        }

        // ---- What is looked for ----

        public List<LayoutRoomItem> LayoutRooms { get; private set; } = new List<LayoutRoomItem>();

        private LayoutRoomItem _selectedLayoutRoom;
        public LayoutRoomItem SelectedLayoutRoom
        {
            get => _selectedLayoutRoom;
            set { if (_showingLayoutLists || value == _selectedLayoutRoom) return; _selectedLayoutRoom = value; OnLayoutInput(nameof(SelectedLayoutRoom)); }
        }

        /// <summary>The luminaire types loaded in the model, placed or not.</summary>
        public List<LuminaireGroupViewModel> LayoutTypes { get; private set; } = new List<LuminaireGroupViewModel>();

        private LuminaireGroupViewModel _selectedLayoutType;
        public LuminaireGroupViewModel SelectedLayoutType
        {
            get => _selectedLayoutType;
            set { if (_showingLayoutLists || value == _selectedLayoutType) return; _selectedLayoutType = value; OnLayoutInput(nameof(SelectedLayoutType)); OnPropertyChanged(nameof(HasLayoutType)); }
        }

        public bool HasLayoutType => _selectedLayoutType != null;

        private string _layoutHeightText = "";
        /// <summary>Height of the insertion points above the floor; empty until the user enters it.</summary>
        public string LayoutHeightText
        {
            get => _layoutHeightText;
            set { _layoutHeightText = (value ?? "").Trim(); OnLayoutInput(nameof(LayoutHeightText)); }
        }

        private bool _layoutTurned;
        /// <summary>Whether the luminaires are turned a quarter from the way the family lies along the longest wall.</summary>
        public bool LayoutTurned
        {
            get => _layoutTurned;
            set { _layoutTurned = value; OnLayoutInput(nameof(LayoutTurned)); }
        }

        private bool _layoutReplaces;
        /// <summary>Whether the luminaires of the open model that are in the room now go when the new ones are placed.</summary>
        public bool LayoutReplaces
        {
            get => _layoutReplaces;
            set { _layoutReplaces = value; OnLayoutInput(nameof(LayoutReplaces)); }
        }

        private string _layoutColumnsText = "", _layoutRowsText = "";
        public string LayoutColumnsText
        {
            get => _layoutColumnsText;
            set { _layoutColumnsText = (value ?? "").Trim(); OnPropertyChanged(nameof(LayoutColumnsText)); }
        }
        public string LayoutRowsText
        {
            get => _layoutRowsText;
            set { _layoutRowsText = (value ?? "").Trim(); OnPropertyChanged(nameof(LayoutRowsText)); }
        }

        /// <summary>Whether <paramref name="property"/> is a field of the page that is written when it loses the focus.</summary>
        public static bool IsLayoutField(string property) =>
            property == nameof(LayoutHeightText) || property == nameof(LayoutColumnsText) || property == nameof(LayoutRowsText);

        /// <summary>The luminaires in the room now, by type; empty when there are none.</summary>
        public string LayoutInRoomText { get; private set; } = "";
        public bool CanReplaceInRoom { get; private set; }

        private double? LayoutHeight => NumberInput.TryParse(_layoutHeightText, out double h) && h >= 0.5 && h <= 50 ? h : (double?)null;

        /// <summary>What the search needs from the Grid page, as it is now.</summary>
        public string LayoutRequiredText { get; private set; } = "";

        /// <summary>Why no layout can be looked for yet, or null.</summary>
        public string LayoutBlockedReason { get; private set; }

        /// <summary>The page that fixes <see cref="LayoutBlockedReason"/>, or null when this one does.</summary>
        public string LayoutFixPage { get; private set; }

        public bool CanFindLayout => LayoutBlockedReason == null && !_isFindingLayout && !_isRunning && CanEditAreas;

        private bool _isFindingLayout;
        public bool IsFindingLayout
        {
            get => _isFindingLayout;
            private set
            {
                _isFindingLayout = value;
                foreach (string p in new[] { nameof(IsFindingLayout), nameof(CanFindLayout), nameof(CanPlaceLayout), nameof(CanEditAreas), nameof(CanRun), nameof(CanRunAll), nameof(CanDeleteArea) }) OnPropertyChanged(p);
                if (!value) RunAutomaticallySoon();      // what changed meanwhile
            }
        }

        private string _layoutProgressText = "";
        public string LayoutProgressText
        {
            get => _layoutProgressText;
            private set { _layoutProgressText = value; OnPropertyChanged(nameof(LayoutProgressText)); }
        }

        // ---- What was found ----

        public ObservableCollection<LayoutItem> Layouts { get; } = new ObservableCollection<LayoutItem>();

        private LayoutItem _selectedLayout;
        /// <summary>The layout shown on the plan; it is not in the model.</summary>
        public LayoutItem SelectedLayout
        {
            get => _selectedLayout;
            set
            {
                if (value == _selectedLayout) return;
                _selectedLayout = value;
                OnPropertyChanged(nameof(SelectedLayout));
                ShowLayoutOnPlan();
            }
        }

        private string _layoutNote = "";
        public string LayoutNote
        {
            get => _layoutNote;
            private set { _layoutNote = value ?? ""; OnPropertyChanged(nameof(LayoutNote)); }
        }

        public bool CanPlaceLayout => _selectedLayout != null && !_isFindingLayout && !_isRunning && CanEditAreas && _layoutContext != null && _layoutContext.PlacingProblem == null;

        private ObservableCollection<LuminaireGroupViewModel> _previewGroups;

        /// <summary>True while the plan shows a layout that is not placed.</summary>
        public bool IsLayoutPreview => _previewGroups != null;

        /// <summary>What the plan shows: the chosen layout on the Layout page, else the area's own luminaires and results.</summary>
        public IEnumerable<LuminaireGroupViewModel> PlanLuminaireGroups => _previewGroups ?? _luminaireGroups;
        public CalculationJobOutput PlanOutput => _previewGroups != null && _selectedLayout != null ? _selectedLayout.Option.Output : ShownScene?.Output ?? _lastOutput;

        private void ShowLayoutOnPlan()
        {
            _previewGroups = _layoutPageShown && _selectedLayout != null
                ? new ObservableCollection<LuminaireGroupViewModel>(_selectedLayout.Option.Area.LuminaireGroups.Select(g => new LuminaireGroupViewModel(g))) : null;
            foreach (string p in new[] { nameof(PlanLuminaireGroups), nameof(PlanOutput), nameof(IsLayoutPreview), nameof(CanPlaceLayout) }) OnPropertyChanged(p);
        }

        // ---- The page ----

        /// <summary>The Layout page is opened or left.</summary>
        public void ShowLayoutPage(bool shown)
        {
            if (_layoutPageShown == shown) return;
            _layoutPageShown = shown;
            if (shown)
            {
                RefreshLayoutPage();
                ReadLayoutTypes();
            }
            ShowLayoutOnPlan();
        }

        /// <summary>Reads the luminaire types of the open model for the list.</summary>
        public void ReadLayoutTypes() => InRevit("Reading the luminaire types", app =>
        {
            Document doc = app.ActiveUIDocument?.Document;
            if (doc == null) { StatusMessage = "No active document."; return; }
            CurrentProject(out _loadedTypesOf, out _);
            _loadedTypes = new RevitDataCollector(doc).LoadedTypes(LuminaireCategoryName);
            if (doc.Equals(_projectDocument)) ReadTypeFiles(doc);
            ShowLayoutTypes();
            RefreshLayoutPage();
        });

        private void ShowLayoutTypes()
        {
            string selected = _selectedLayoutType?.TypeKey;
            foreach (LuminaireGroupViewModel t in LayoutTypes) t.PropertyChanged -= OnLayoutTypeChanged;
            List<LuminaireTypeMapping> known = LuminaireGroups.Select(g => g.GetMapping()).Concat(KnownMappings()).ToList();
            LayoutTypes = _loadedTypes.Select(t => new LuminaireGroupViewModel(t.ToGroup(known))).ToList();
            foreach (LuminaireGroupViewModel t in LayoutTypes) t.PropertyChanged += OnLayoutTypeChanged;
            _showingLayoutLists = true;
            OnPropertyChanged(nameof(LayoutTypes));
            _showingLayoutLists = false;
            _selectedLayoutType = LayoutTypes.FirstOrDefault(t => t.TypeKey == selected);
            OnPropertyChanged(nameof(SelectedLayoutType));
            OnPropertyChanged(nameof(HasLayoutType));
        }

        // A light file chosen here is the type's everywhere, as one chosen on the Luminaires page
        private void OnLayoutTypeChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(LuminaireGroupViewModel.PhotometricFilePath) && e.PropertyName != nameof(LuminaireGroupViewModel.PhotometryTurnDeg)) return;
            var type = (LuminaireGroupViewModel)sender;
            LuminaireGroupViewModel listed = LuminaireGroups.FirstOrDefault(g => g.TypeKey == type.TypeKey);
            if (listed != null)
            {
                listed.SetLightFile(type.PhotometricFilePath, type.PhotometryTurnDeg);
            }
            else
            {
                type.GetMapping().KeepIn(_savedMappings, _project?.ProjectKey);
                ShareLightFile(type);
                ScheduleSave();
            }
            OnLayoutInput(null);
        }

        private void OnLayoutInput(string property)
        {
            if (property != null) OnPropertyChanged(property);
            RefreshLayoutPage();
        }

        /// <summary>What a layout depends on, to tell whether the shown ones still hold.</summary>
        private string LayoutKeyOf(AnalysisArea area) => string.Join("|", AreaFingerprint.Compute(area), Newtonsoft.Json.JsonConvert.SerializeObject(area.Normal),
            area.MaintenanceFactor, area.Mode, _project?.ActiveArea?.Id, _selectedLayoutRoom?.Index, _selectedLayoutType?.TypeKey, _selectedLayoutType?.PhotometricFilePath,
            _selectedLayoutType?.PhotometryTurnDeg, _layoutHeightText, _layoutTurned, _layoutReplaces);

        /// <summary>Follows the area: the rooms, what is in them, what is missing. Layouts made for other inputs go.</summary>
        private void RefreshLayoutPage()
        {
            if (_loading || (!_layoutPageShown && Layouts.Count == 0 && !_isFindingLayout)) return;
            AnalysisArea area = ShownArea();
            List<LayoutRoomItem> rooms = area.BoundaryRooms.Any(r => r.Vertices.Count >= 3) && !HasErrors
                ? LayoutSearch.RoomsOf(area).Select((r, i) => new LayoutRoomItem { Index = i, Room = r }).ToList() : new List<LayoutRoomItem>();
            if (rooms.Select(r => r.Title).SequenceEqual(LayoutRooms.Select(r => r.Title)))
                foreach (LayoutRoomItem r in LayoutRooms) r.Room = rooms[r.Index].Room;
            else
            {
                string selected = _selectedLayoutRoom?.Room.Name;
                LayoutRooms = rooms;
                _showingLayoutLists = true;             // the combo box drops its choice when its list changes
                OnPropertyChanged(nameof(LayoutRooms));
                _showingLayoutLists = false;
                _selectedLayoutRoom = rooms.FirstOrDefault(r => r.Room.Name == selected);
            }
            if (_selectedLayoutRoom == null && rooms.Count == 1) _selectedLayoutRoom = LayoutRooms[0];
            OnPropertyChanged(nameof(SelectedLayoutRoom));

            List<LuminaireInstance> inRoom = _selectedLayoutRoom == null ? new List<LuminaireInstance>() : RoomLayout.UsedIn(area, _selectedLayoutRoom.Room);
            int linked = inRoom.Count(l => !string.IsNullOrEmpty(l.LinkId));
            LayoutInRoomText = inRoom.Count == 0 ? "" : string.Join(", ", inRoom.GroupBy(l => l.TypeKey).Select(g => $"{g.Count()} × {g.Key}")) +
                (linked > 0 ? $". {linked} of them in linked models, which always stay" : "");
            CanReplaceInRoom = inRoom.Count > linked;
            LayoutRequiredText = RequiredText(area);
            (LayoutBlockedReason, LayoutFixPage) = LayoutProblem(area);
            foreach (string p in new[] { nameof(LayoutInRoomText), nameof(CanReplaceInRoom), nameof(LayoutRequiredText), nameof(LayoutBlockedReason), nameof(LayoutFixPage), nameof(CanFindLayout), nameof(CanPlaceLayout) })
                OnPropertyChanged(p);

            if (_layoutKey == null || _layoutKey == LayoutKeyOf(area)) return;
            bool had = Layouts.Count > 0 || _isFindingLayout;
            ClearLayouts();
            if (had) LayoutNote = StatusMessage = "Something changed since the layouts were calculated. Find the layout again.";
        }

        /// <summary>Drops the shown layouts and stops a search for them.</summary>
        private void ClearLayouts()
        {
            _layoutCancel?.Cancel();
            _layoutCancel = null;
            _layoutKey = null;
            _layoutContext = null;
            if (_isFindingLayout) IsFindingLayout = false;
            SelectedLayout = null;
            Layouts.Clear();
            LayoutNote = "";
        }

        private static string RequiredText(AnalysisArea area)
        {
            if (area.Mode != CalculationMode.Normal) return "";
            NormalLighting n = area.Normal;
            var parts = new List<string>();
            void Add(string name, string sign, double? v, string unit) { if (v is double x) parts.Add($"{name} {sign} {En12464.Number(x)}{unit}"); }
            Add("average", "≥", n.RequiredAverageLx, " lx");
            Add("uniformity", "≥", n.RequiredUniformity, "");
            Add("UGR", "≤", n.HighestUgr, "");
            Add("cylindrical", "≥", n.RequiredCylindricalLx, " lx");
            Add("walls", "≥", n.RequiredWallLx, " lx");
            Add("ceiling", "≥", n.RequiredCeilingLx, " lx");
            string text = parts.Count == 0 ? "No required values are entered" : string.Join(", ", parts);
            if (n.TaskAreas.Any(t => t.IsTask)) text += ", in the task areas where a room has them";
            if (area.MaintenanceFactor is double f) text += $". Maintenance factor {NumberInput.Format(f)}";
            return text;
        }

        /// <summary>What keeps a layout from being calculated, and the page to put it right on.</summary>
        private (string Why, string FixPage) LayoutProblem(AnalysisArea area)
        {
            if (IsExteriorLighting) return ("A layout is found for the rooms of normal lighting. Place outdoor luminaires in Revit.", null);
            if (!IsNormalLighting) return ("A layout is found for normal lighting. Emergency lighting is judged on escape routes and open areas, so choose Normal on the Grid page first.", nameof(LightCalcsPage.Grid));
            if (HasErrors) return ("Some values are not valid. Correct the marked fields first.", nameof(LightCalcsPage.Grid));
            if (LayoutRooms.Count == 0) return ("There is no room yet. Read the rooms and tick the ones to calculate.", nameof(LightCalcsPage.Model));
            if (_selectedLayoutRoom == null) return ("Choose the room.", null);
            if (_loadedTypes.Count == 0) return ("The model has no luminaire types of the category chosen on the Luminaires page. Load a luminaire family in Revit.", nameof(LightCalcsPage.Luminaires));
            if (_selectedLayoutType == null) return ("Choose the luminaire type.", null);
            if (_selectedLayoutType.IsWallMounted) return ("This type is set as wall-mounted. A layout is for luminaires that shine down.", null);
            if (_selectedLayoutType.PhotometricFilePath.Length == 0) return ("Choose the light file of the luminaire type.", null);
            if (_selectedLayoutType.PhotometryProblem is string problem) return (problem, null);
            if (LayoutHeight == null) return (_layoutHeightText.Length == 0 ? "Enter the mounting height." : "Enter a mounting height from 0.5 to 50 m.", null);
            var stay = LuminairesThatStay(area).LuminaireGroups.Where(g => JobInputBuilder.IsUsed(g) && g.Count > 0 && !(g.TypeKey == _selectedLayoutType.TypeKey)).ToList();
            if (stay.FirstOrDefault(g => Photometry.PhotometryLibrary.Load(g.Mapping?.PhotometricFilePath ?? "").Problem != null) is LuminaireTypeGroup dark)
                return ($"The luminaires {dark.DisplayName} stay but have no usable light file. Choose one or untick the type.", nameof(LightCalcsPage.Luminaires));
            if (!area.Normal.NeedsFactor) return ("No average illuminance is required, so there is nothing to look for. Choose what the room is used for, or enter the average.", nameof(LightCalcsPage.Grid));
            if (area.MaintenanceFactor == null) return ("Enter the maintenance factor: the required average is a maintained value.", nameof(LightCalcsPage.Grid));
            return (null, null);
        }

        private AnalysisArea LuminairesThatStay(AnalysisArea area) =>
            _layoutReplaces && _selectedLayoutRoom != null ? RoomLayout.Without(area, new HashSet<string>(ReplacedIn(area).Select(l => l.Key))) : area.DeepCopy();

        private List<LuminaireInstance> ReplacedIn(AnalysisArea area) =>
            _layoutReplaces ? RoomLayout.UsedIn(area, _selectedLayoutRoom.Room).Where(l => string.IsNullOrEmpty(l.LinkId)).ToList() : new List<LuminaireInstance>();

        // ---- Finding ----

        /// <summary>Looks for the fewest luminaires that meet the required values.</summary>
        public void FindLayout() => StartLayout(null);

        /// <summary>Calculates the layout entered by the user and adds it to the list.</summary>
        public void CalculateOwnLayout()
        {
            if (!int.TryParse(_layoutColumnsText, NumberStyles.None, CultureInfo.InvariantCulture, out int columns) || !int.TryParse(_layoutRowsText, NumberStyles.None, CultureInfo.InvariantCulture, out int rows)
                || columns < 1 || rows < 1 || columns > LayoutSearch.MaxLuminaires || rows > LayoutSearch.MaxLuminaires)
            {
                StatusMessage = "Enter the number of columns and rows, such as 3 and 2.";
                return;
            }
            LayoutItem known = Layouts.FirstOrDefault(l => l.Option.Columns == columns && l.Option.Rows == rows);
            if (known != null) { SelectedLayout = known; return; }
            StartLayout((columns, rows));
        }

        public void StopLayout()
        {
            _layoutCancel?.Cancel();
            LayoutProgressText = "Stopping…";
        }

        private void StartLayout((int Columns, int Rows)? own)
        {
            RefreshLayoutPage();
            if (!CanFindLayout) { StatusMessage = LayoutBlockedReason ?? "Wait for the calculation to finish."; return; }
            InRevit("Finding the layout", app =>
            {
                Document doc = app.ActiveUIDocument?.Document;
                if (doc == null) { StatusMessage = "No active document."; return; }
                RefreshLayoutPage();
                if (!CanFindLayout) return;
                if (!FromCurrentProject(_layoutProjectKey, _layoutProjectName, "boundary", out string why)) { StatusMessage = why; return; }

                AnalysisArea area = ShownArea();
                string key = LayoutKeyOf(area);
                if (_layoutKey != key || own == null)
                {
                    ClearLayouts();
                    _layoutKey = key;
                }
                if (_layoutContext == null)
                {
                    _layoutContext = PrepareLayout(doc, app.ActiveUIDocument.ActiveView, area);
                    _layoutKey = LayoutKeyOf(ShownArea());      // the light may have been turned
                }
                LayoutContext context = _layoutContext;

                var cancel = _layoutCancel = new CancellationTokenSource();
                LayoutProgressText = "Calculating…";
                IsFindingLayout = true;
                var progress = new LayoutProgress(n => _uiDispatcher.BeginInvoke(new Action(() =>
                {
                    if (_layoutCancel == cancel && !cancel.IsCancellationRequested) LayoutProgressText = $"{n} layout{(n == 1 ? "" : "s")} calculated…";
                })));
                Task.Run(() =>
                {
                    if (own == null) return context.Search.Find(cancel.Token, progress);
                    var result = new LayoutSearchResult();
                    string problem = context.Search.Problem(own.Value.Columns, own.Value.Rows);
                    if (problem != null) throw new InvalidOperationException(problem);
                    result.Options.Add(context.Search.Calculate(own.Value.Columns, own.Value.Rows, cancel.Token));
                    return result;
                }).ContinueWith(t => _uiDispatcher.BeginInvoke(new Action(() =>
                {
                    if (_layoutCancel != cancel) return;            // the inputs changed, or another search was started
                    _layoutCancel = null;
                    IsFindingLayout = false;
                    LayoutProgressText = "";
                    if (t.Exception?.GetBaseException() is Exception failed && !(failed is OperationCanceledException))
                    {
                        FileLogger.Log($"Layout failed: {failed}");
                        StatusMessage = failed.Message;
                        return;
                    }
                    if (t.IsFaulted || t.IsCanceled) { StatusMessage = "Stopped."; return; }
                    ShowFound(t.Result, own != null);
                })));
            });
        }

        /// <summary>The search and the placing for what the page shows. Tries one luminaire in the model and takes it back. Call in Revit's API context.</summary>
        private LayoutContext PrepareLayout(Document doc, View view, AnalysisArea area)
        {
            RoomPolygon room = _selectedLayoutRoom.Room;
            LoadedLuminaireType type = _loadedTypes.First(t => t.TypeKey == _selectedLayoutType.TypeKey);
            double height = LayoutHeight.Value, level = room.LevelElevationM ?? room.FloorElevationM;
            LuminaireTypeGroup group = _selectedLayoutType.GetGroup().Clone();
            group.Mapping = _selectedLayoutType.GetMapping().Clone();
            group.Mapping.IsLeftOut = false;

            var collector = new RevitDataCollector(doc);
            double turn = _layoutTurned ? 90 : 0;
            CurrentProject(out string projectKey, out _);
            var context = new LayoutContext
            {
                TypeKey = type.TypeKey, ProjectKey = projectKey, AreaId = _project?.ActiveArea?.Id,
                Placement = new LuminairePlacement
                {
                    TypeId = type.TypeId, ElevationM = room.FloorElevationM + height, FloorM = room.FloorElevationM, LevelM = level,
                    RotationDeg = LuminaireAim.Normalize(RoomLayout.DirectionDeg(room) + turn), Replaced = ReplacedIn(area).Select(l => l.ElementId).ToList()
                }
            };
            // The family itself tells how low its light hangs and whether it can be placed here
            try
            {
                LuminaireInstance tried = new LuminairePlacer(doc, view).Try(new LuminairePlacement
                {
                    TypeId = type.TypeId, At = { WorkingPlane.Middle(room, new List<Vec2>()) }, ElevationM = context.Placement.ElevationM, FloorM = room.FloorElevationM, LevelM = level,
                    RotationDeg = context.Placement.RotationDeg
                });
                context.BodyBelowM = tried.BodyBelowM;
                context.LightNote = FitLight(tried, group.Mapping);
            }
            catch (Exception ex)
            {
                FileLogger.Log($"Trying {type.TypeKey} in '{room.Name}': {ex}");
                context.PlacingProblem = ex.Message;
                List<double> below = collector.BodiesBelowM(type.TypeId);
                context.BodyBelowM = below.Count > 0 ? below[0] : (double?)null;
            }
            context.Search = new LayoutSearch(new LayoutRequest
            {
                Area = LuminairesThatStay(area), RoomIndex = _selectedLayoutRoom.Index, Type = group, MountingHeightM = height, TurnDeg = turn,
                BodyBelowM = context.BodyBelowM, LevelName = collector.PlacingOn(level).LevelName
            }, _jobRunner.Engine);
            return context;
        }

        /// <summary>
        /// Lays the light along the body of a type that is not in the project yet: its file was chosen before the family's shape was
        /// known. The turn of a type in use is the user's; it is only told when the two do not match. Returns the note, or null.
        /// </summary>
        private string FitLight(LuminaireInstance tried, LuminaireTypeMapping mapping)
        {
            LightDirection fit = LightDirection.Of(new[] { tried }, mapping);
            if (fit == null || fit.Fits(mapping.PhotometryTurnDeg)) return null;
            if (LuminaireGroups.Any(g => g.TypeKey == _selectedLayoutType.TypeKey && g.GetGroup().Count > 0) || _project?.HasLuminairesOf(_selectedLayoutType.TypeKey) == true)
                return $"The light lies across the luminaire: set the type's light turn to {fit.TurnDeg}° on the Luminaires page.";
            mapping.PhotometryTurnDeg = fit.TurnDeg;
            _selectedLayoutType.PhotometryTurnDeg = fit.TurnDeg;
            return $"The type's light turn was set to {fit.TurnDeg}°, so that the light file's luminaire lies along the family.";
        }

        private void ShowFound(LayoutSearchResult found, bool own)
        {
            foreach (LayoutOption o in found.Options) Layouts.Insert(own ? 0 : Layouts.Count, new LayoutItem(o));
            var notes = new List<string>();
            if (own) { }
            else if (found.Error != null) notes.Add(found.Error);
            else if (found.EnoughAlready) notes.Add("The luminaires that stay in the room meet the required values already, so no new ones are needed.");
            else if (found.Options.Count == 0) notes.Add("Stopped before a layout was calculated.");
            else notes.Add((found.Stopped ? "Stopped. " : "") + (found.Found
                ? $"The fewest luminaires come first. {found.Calculated} layouts were calculated."
                : $"No layout of the {found.Calculated} calculated meets the required values with this luminaire. These come closest."));
            if (found.GlareTooHigh || (own && found.Options.Any(o => o.GlareTooHigh)))
                notes.Add("UGR is over the limit whatever the layout: it depends on the luminaire, its height and the room. Try another luminaire.");
            if (_layoutContext.PlacingProblem != null) notes.Add("These cannot be placed yet. " + _layoutContext.PlacingProblem);
            else if (JobInputBuilder.PendantDropM(new LuminaireInstance { BodyBelowM = _layoutContext.BodyBelowM }, MountingType.Ceiling) is double drop && drop > 0)
                notes.Add($"The luminaire hangs {NumberInput.Format(Math.Round(drop, 2))} m below its insertion point; the light is calculated from there.");
            if (_layoutContext.LightNote != null) notes.Add(_layoutContext.LightNote);
            if (!own || LayoutNote.Length == 0) LayoutNote = string.Join(" ", notes);
            SelectedLayout = own ? Layouts[0] : Layouts.FirstOrDefault();
            StatusMessage = found.Error ?? (Layouts.Count == 0 ? "No layout to show." : "The plan shows the chosen layout. Nothing is placed in Revit yet.");
        }

        private class LayoutProgress : IProgress<int>
        {
            private readonly Action<int> _report;
            public LayoutProgress(Action<int> report) { _report = report; }
            void IProgress<int>.Report(int value) => _report(value);
        }

        // ---- Placing ----

        /// <summary>Places the chosen layout in the open model and takes the new luminaires into the area.</summary>
        public void PlaceLayout()
        {
            LayoutItem chosen = _selectedLayout;
            LayoutContext context = _layoutContext;
            if (!CanPlaceLayout) return;
            InRevit("Placing the luminaires", app =>
            {
                Document doc = app.ActiveUIDocument?.Document;
                // Something may have changed since the button was pressed
                RefreshLayoutPage();
                if (doc == null || _layoutContext != context || _selectedLayout != chosen || !CanPlaceLayout) return;
                CurrentProject(out string key, out _);
                if (key != context.ProjectKey) { StatusMessage = "Another project is active in Revit now. Go back to the one the layout was made for."; return; }
                if (!FromCurrentProject(_luminairesProjectKey, _luminairesProjectName, "luminaire list", out string why)) { StatusMessage = why; return; }

                context.Placement.At = chosen.Option.Places.At;
                List<int> placed = new LuminairePlacer(doc, app.ActiveUIDocument.ActiveView).Place(context.Placement);
                List<int> gone = context.Placement.Replaced;
                ClearLayouts();
                TakePlaced(doc, placed, gone, context.TypeKey);

                int listed = LuminaireGroups.SelectMany(g => g.GetGroup().Instances).Count(l => string.IsNullOrEmpty(l.LinkId) && placed.Contains(l.ElementId));
                string text = $"{placed.Count} luminaire{(placed.Count == 1 ? "" : "s")} placed" + (gone.Count > 0 ? $" and {gone.Count} removed" : "") + ".";
                if (listed < placed.Count) text += $" {placed.Count - listed} of them did not come into the area's list: check them in Revit.";
                LayoutNote = text + " Run the calculation to get the area's results." +
                    (gone.Count > 0 ? " To take it back, press Undo in Revit and then Refresh on the Luminaires page." : "");
                FileLogger.Log($"Layout {chosen.Title} of {context.TypeKey} placed: {string.Join(",", placed)}; removed {string.Join(",", gone)}");
                if (gone.Count > 0) { StatusMessage = text; return; }
                OfferUndo(text, "Remove them", () => InRevit("Removing the luminaires", again =>
                {
                    Document now = again.ActiveUIDocument?.Document;
                    CurrentProject(out string current, out _);
                    if (now == null || current != context.ProjectKey) { StatusMessage = "Go back to the project the luminaires were placed in, and undo it in Revit."; return; }
                    int removed = new LuminairePlacer(now, null).Remove(placed);
                    if (_project?.ActiveArea?.Id == context.AreaId) TakePlaced(now, new List<int>(), placed, null);
                    LayoutNote = "";
                    StatusMessage = $"{removed} placed luminaire{(removed == 1 ? "" : "s")} removed from the model.";
                }));
            });
        }

        /// <summary>Reads the area's luminaires again after some were placed or removed.</summary>
        private void TakePlaced(Document doc, List<int> placed, List<int> gone, string typeKey)
        {
            if (BoundaryFromRooms) FollowRoomLuminaires(doc, DetectedRooms.Where(r => r.IsModelRoom).ToList());
            else
            {
                string Key(int id) => LuminaireKeys.Of("", id);
                ReadLuminaires(doc, _pickedLuminaireIds.Except(gone.Select(Key)).Concat(placed.Select(Key)).Distinct().ToList(), true);
            }
            if (LuminaireGroups.FirstOrDefault(g => g.TypeKey == typeKey) is LuminaireGroupViewModel type) type.IsUsed = true;
            SaveSettingsCore();
            RefreshPreflight();
        }
    }
}
