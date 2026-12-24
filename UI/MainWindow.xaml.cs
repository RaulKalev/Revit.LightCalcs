using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using Autodesk.Revit.UI;
using LightCalcs.UI.Converters;
using LightCalcs.UI.Language;
using LightCalcs.UI.Shortcuts;
using LightCalcs.UI.ViewModels;

namespace LightCalcs.UI
{
    /// <summary>The window's pages, in sidebar order.</summary>
    public enum LightCalcsPage { Model, Luminaires, Zones, Grid, Layout, Run, Results, Scenes, Energy }

    /// <summary>
    /// Modeless LightCalcs window. Code-behind handles chrome only: theme, pages, compact sidebar, caption buttons
    /// and keyboard shortcuts. Behaviour lives in <see cref="MainViewModel"/>.
    /// </summary>
    public partial class MainWindow : Window
    {
        /// <summary>Below this width the sidebar shows icons only (labels stay available as tooltips / names).</summary>
        public const double CompactWidth = 1240;

        public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(
            nameof(IsCompact), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

        private readonly MainViewModel _vm;
        private readonly ThemeManager _theme;
        private readonly ShortcutMap _shortcuts;
        private LightCalcsPage _page = LightCalcsPage.Model;

        public MainWindow(UIApplication uiApp)
        {
            _theme = new ThemeManager(this);
            var prefs = _theme.Preferences;
            _shortcuts = new ShortcutMap(prefs.Shortcuts);
            SceneViewerControl.Shortcuts = _shortcuts;
            UiText.Language = UiText.FromCode(prefs.Language);   // the XAML reads its texts as it loads
            InitializeComponent();
            _theme.ApplyTheme();
            _theme.ThemeChanged += (s, e) => OnAppearanceChanged();
            ShowShortcuts();

            Width = Math.Max(MinWidth, prefs.WindowWidth);
            Height = Math.Max(MinHeight, prefs.WindowHeight);
            Left = Math.Max(SystemParameters.VirtualScreenLeft, Math.Min(SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - Width, prefs.WindowLeft));
            Top = Math.Max(SystemParameters.VirtualScreenTop, Math.Min(SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - Height, prefs.WindowTop));
            PageColumn.Width = new GridLength(Math.Max(PageColumn.MinWidth, prefs.PanelWidth));

            _vm = new MainViewModel(uiApp) { CommitEdits = CommitNumberField };
            DataContext = _vm;

            UpdateDocumentTitle();
            _vm.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.ProjectName)) UpdateDocumentTitle();
                if (e.PropertyName == nameof(MainViewModel.ShowTilt)) ShowTiltColumns();
            };
            ShowTiltColumns();
            // Revit may have another document active when the window comes back: open that project's areas
            Activated += (s, e) => _vm.CheckActiveDocument();

            // Wire luminaire rotation: viewer drag → ViewModel → Revit ExtensibleStorage
            PlanViewer.OnLuminaireRotated = (luminaireKey, angleDeg) =>
            {
                if (!_vm.IsLayoutPreview) _vm.SetLuminaireAimAngle(luminaireKey, angleDeg);     // a proposed layout has no elements
            };

            SceneViewer.OnPicture = _vm.AddReportPicture;
            SceneViewer.PhotoSettings = _theme.Preferences.Photo;
            SceneViewer.OnPhotoFolder = () => PhotoGallery.FolderFor(this, _vm);
            SceneViewer.OnKeepPhoto = _vm.KeepPhoto;
            SceneViewer.OnUsePhoto = _vm.AddPhotoToReport;
            SceneViewer.ShowGallery(new PhotoGalleryViewModel(_vm));
            SceneViewer.OnReadModel = _vm.ReadModelForPicture;
            SceneViewer.OnListLuminaires = _vm.AreaLuminaireKeys;

            // The plan and the 3D view show the same colour scale
            PlanViewer.OnScaleChanged = (scale, isFinal) => { if (isFinal) SceneViewer.ShowScale(scale); };
            SceneViewer.OnScaleChanged = (scale, isFinal) => { if (isFinal) PlanViewer.ShowScale(scale); };
            PlanViewer.Display = prefs.PlanDisplay;
            SceneViewer.IsSeamless = prefs.SeamlessColours;

            ApplyTextScale();

            LightCalcsPage page;
            // An unknown stored page (e.g. a renamed one, or a number) leaves the window on the Model page
            if (Enum.TryParse(prefs.LastPage, out page) && Enum.IsDefined(typeof(LightCalcsPage), page)) ShowPage(page);

            SizeChanged += (s, e) => UpdateLayoutMode();
            StateChanged += (s, e) => UpdateMaximizedState();
            PreviewKeyDown += OnPreviewKeyDown;
            Closing += OnClosing;
            // Also when Revit itself ends the window, without asking first
            Closed += (s, e) => { SceneViewer.Close(); _vm.StopSaving(); };
        }

        private void UpdateDocumentTitle()
        {
            string title = _vm.ProjectName;
            if (string.IsNullOrEmpty(title)) return;
            DocumentTitleText.Text = title;
            DocumentTitleText.ToolTip = title;
        }

        public bool IsCompact
        {
            get => (bool)GetValue(IsCompactProperty);
            private set => SetValue(IsCompactProperty, value);
        }

        // ------------------------------------------------------------------ pages

        private void ShowPage(LightCalcsPage page)
        {
            // The new page slides in from the direction of travel in the sidebar: moving down the list it rises
            // from below, moving up it comes down from above (Motion falls back to a fade with reduced motion).
            if (page != _page)
                Motion.SetFromY(PageElement(page), page > _page ? 8.0 : -8.0);
            CommitNumberField();
            if (page == LightCalcsPage.Run) _vm?.RefreshPreflight();

            _page = page;
            ModelPage.Visibility = page == LightCalcsPage.Model ? Visibility.Visible : Visibility.Collapsed;
            LuminairesPage.Visibility = page == LightCalcsPage.Luminaires ? Visibility.Visible : Visibility.Collapsed;
            ZonesPage.Visibility = page == LightCalcsPage.Zones ? Visibility.Visible : Visibility.Collapsed;
            GridPage.Visibility = page == LightCalcsPage.Grid ? Visibility.Visible : Visibility.Collapsed;
            LayoutPage.Visibility = page == LightCalcsPage.Layout ? Visibility.Visible : Visibility.Collapsed;
            RunPage.Visibility = page == LightCalcsPage.Run ? Visibility.Visible : Visibility.Collapsed;
            ResultsPage.Visibility = page == LightCalcsPage.Results ? Visibility.Visible : Visibility.Collapsed;
            ScenesPage.Visibility = page == LightCalcsPage.Scenes ? Visibility.Visible : Visibility.Collapsed;
            EnergyPage.Visibility = page == LightCalcsPage.Energy ? Visibility.Visible : Visibility.Collapsed;

            NavButton(page).IsChecked = true;
            PageTitleText.Text = UiText.T(page.ToString());
            PageSubtitleText.Text = UiText.T(PageSubtitle(page));
            _vm?.ShowLayoutPage(page == LightCalcsPage.Layout);
            _vm?.ShowScenesPage(page == LightCalcsPage.Scenes);
            _vm?.ShowEnergyPage(page == LightCalcsPage.Energy);
        }

        private static string PageSubtitle(LightCalcsPage page)
        {
            switch (page)
            {
                case LightCalcsPage.Model: return "Linked model, room boundary and walls";
                case LightCalcsPage.Luminaires: return "Picked luminaires and their type settings";
                case LightCalcsPage.Zones: return "Escape routes, open areas, high-risk areas and task areas";
                case LightCalcsPage.Grid: return "What is calculated, the grid and the display";
                case LightCalcsPage.Layout: return "Find and place the luminaires of a room";
                case LightCalcsPage.Run: return "Run the calculation";
                case LightCalcsPage.Scenes: return "Luminaire groups and how they are dimmed";
                case LightCalcsPage.Energy: return "Energy use in a year and LENI (EN 15193-1)";
                default: return "Heatmaps, figures and the Revit view";
            }
        }

        private FrameworkElement PageElement(LightCalcsPage page)
        {
            switch (page)
            {
                case LightCalcsPage.Model: return ModelPage;
                case LightCalcsPage.Luminaires: return LuminairesPage;
                case LightCalcsPage.Zones: return ZonesPage;
                case LightCalcsPage.Grid: return GridPage;
                case LightCalcsPage.Layout: return LayoutPage;
                case LightCalcsPage.Run: return RunPage;
                case LightCalcsPage.Scenes: return ScenesPage;
                case LightCalcsPage.Energy: return EnergyPage;
                default: return ResultsPage;
            }
        }

        private RadioButton NavButton(LightCalcsPage page)
        {
            switch (page)
            {
                case LightCalcsPage.Model: return NavModel;
                case LightCalcsPage.Luminaires: return NavLuminaires;
                case LightCalcsPage.Zones: return NavZones;
                case LightCalcsPage.Grid: return NavGrid;
                case LightCalcsPage.Layout: return NavLayout;
                case LightCalcsPage.Run: return NavRun;
                case LightCalcsPage.Scenes: return NavScenes;
                case LightCalcsPage.Energy: return NavEnergy;
                default: return NavResults;
            }
        }

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            // Checked fires while InitializeComponent is still creating the pages (NavModel starts checked).
            if (EnergyPage == null) return;
            if (sender == NavModel) ShowPage(LightCalcsPage.Model);
            else if (sender == NavLuminaires) ShowPage(LightCalcsPage.Luminaires);
            else if (sender == NavZones) ShowPage(LightCalcsPage.Zones);
            else if (sender == NavGrid) ShowPage(LightCalcsPage.Grid);
            else if (sender == NavLayout) ShowPage(LightCalcsPage.Layout);
            else if (sender == NavRun) ShowPage(LightCalcsPage.Run);
            else if (sender == NavResults) ShowPage(LightCalcsPage.Results);
            else if (sender == NavScenes) ShowPage(LightCalcsPage.Scenes);
            else if (sender == NavEnergy) ShowPage(LightCalcsPage.Energy);
        }

        private void GoToGrid_Click(object sender, RoutedEventArgs e) => ShowPage(LightCalcsPage.Grid);
        private void GoToRun_Click(object sender, RoutedEventArgs e) => ShowPage(LightCalcsPage.Run);

        // A checklist item's "Go to …" button: its Tag names the page that fixes it.
        private void PreflightFix_Click(object sender, RoutedEventArgs e)
        {
            LightCalcsPage page;
            if ((sender as FrameworkElement)?.Tag is string name && Enum.TryParse(name, out page) && Enum.IsDefined(typeof(LightCalcsPage), page))
                ShowPage(page);
        }

        // ------------------------------------------------------------------ layout

        private void UpdateLayoutMode()
        {
            IsCompact = ActualWidth < CompactWidth;
            SidebarColumn.Width = new GridLength((IsCompact ? 60 : 212) * _textScale);
            PageSubtitleText.Visibility = ActualWidth < 1100 ? Visibility.Collapsed : Visibility.Visible;
        }

        private double _textScale = 1.0;

        /// <summary>
        /// Follows Windows' "Text size" (Accessibility): the sidebar, title, pages and status line scale with it,
        /// layout included, so larger text never clips. The plan viewer keeps its own zoom.
        /// </summary>
        private void ApplyTextScale()
        {
            _textScale = ThemeManager.TextScaleFactor;
            if (_textScale <= 1.01) return;
            var scale = new System.Windows.Media.ScaleTransform(_textScale, _textScale);
            foreach (FrameworkElement el in new FrameworkElement[] { SidebarBorder, TitleArea, AreaBar, ModelPage, LuminairesPage, ZonesPage, GridPage, LayoutPage, RunPage, ResultsPage, ScenesPage, EnergyPage, StatusLine })
                el.LayoutTransform = scale;
            PageColumn.MinWidth *= _textScale;
            UpdateLayoutMode();
        }

        private void UpdateMaximizedState()
        {
            // A maximized WindowChrome window extends past the work area by the resize frame; pad the content back in.
            bool maximized = WindowState == WindowState.Maximized;
            Thickness frame = SystemParameters.WindowResizeBorderThickness;
            RootGrid.Margin = maximized ? new Thickness(frame.Left + 4, frame.Top + 4, frame.Right + 4, frame.Bottom + 4) : new Thickness(0);
            MaximizeIcon.Kind = maximized ? MaterialDesignThemes.Wpf.PackIconKind.WindowRestore : MaterialDesignThemes.Wpf.PackIconKind.WindowMaximize;
            string name = UiText.T(maximized ? "Restore down" : "Maximize");
            MaximizeButton.ToolTip = name;
            System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, name);
        }

        /// <summary>Shows the plan or the 3D view.</summary>
        private void ViewTab_Checked(object sender, RoutedEventArgs e)
        {
            // Checked fires while InitializeComponent is still creating the views
            if (SceneTab == null || SceneViewer == null) return;
            bool scene = SceneTab.IsChecked == true;
            PlanViewer.Visibility = scene ? Visibility.Collapsed : Visibility.Visible;
            SceneViewer.Visibility = scene ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Splitter_DragCompleted(object sender, DragCompletedEventArgs e)
            => _theme.Preferences.PanelWidth = PageColumn.ActualWidth;

        // ------------------------------------------------------------------ appearance

        private void OnAppearanceChanged()
        {
            PlanViewer.ApplyAppearance();
            SceneViewer.ApplyAppearance();
        }

        // ------------------------------------------------------------------ settings

        /// <summary>Set by the command that opened the window: closes this one and opens it again, in the language the preferences now have.</summary>
        internal Action Reopen { get; set; }

        private void Settings_Click(object sender, RoutedEventArgs e) => ShowSettings();

        internal void ShowSettings()
        {
            var settings = new SettingsWindow(_theme, _shortcuts, ChangeLanguage) { Owner = this };
            settings.ShortcutsChanged += ShowShortcuts;
            settings.ShowDialog();
        }

        private DialuxWindow _dialux;

        /// <summary>The DIALux window stays beside this one, because Revit works for it.</summary>
        private void Dialux_Click(object sender, RoutedEventArgs e)
        {
            CommitNumberField();
            if (_dialux == null)
            {
                _dialux = new DialuxWindow(_vm) { Owner = this };
                _dialux.Closed += (s, a) => _dialux = null;
                _dialux.Show();
            }
            _dialux.Activate();
        }

        /// <summary>The texts are read as the window is made, so another language needs a new window. Returns why not, or null.</summary>
        private string ChangeLanguage(UiLanguage language)
        {
            if (!_vm.CanEditAreas || _vm.IsRunning || Reopen == null) return "A calculation is running. Change the language when it has ended.";
            CommitNumberField();
            _theme.Preferences.Language = UiText.Code(language);
            _theme.Save();
            _vm.ReopenWindow(Reopen);
            return null;
        }

        // ------------------------------------------------------------------ keyboard

        /// <summary>The tooltips that name a key.</summary>
        private void ShowShortcuts()
        {
            string Tip(string text, string action)
            {
                string keys = ShortcutMap.Shown(_shortcuts.KeysOf(action), UiText.T);
                return UiText.T(text) + (keys.Length > 0 ? " (" + keys + ")" : "");
            }
            foreach (LightCalcsPage page in Enum.GetValues(typeof(LightCalcsPage))) NavButton(page).ToolTip = Tip(PageSubtitle(page), "Page" + page);
            ContinueToRunButton.ToolTip = Tip("Check the setup and calculate", "PageRun");
            UndoButton.ToolTip = Tip("Undo the last action", "Undo");
            DialuxButton.ToolTip = UiText.T("Take the rooms and luminaires to DIALux and bring changes back");
            SettingsButton.ToolTip = Tip("Language, appearance, keyboard shortcuts and the graphics card test", "Settings");
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) CommitNumberField();
            string action = _shortcuts.ActionOn(ShortcutKeys.Of(e), inScene: false);
            if (action == null) return;
            if (action.StartsWith("Page", StringComparison.Ordinal))
            {
                ShowPage((LightCalcsPage)Enum.Parse(typeof(LightCalcsPage), action.Substring("Page".Length)));
                e.Handled = true;
                return;
            }
            switch (action)
            {
                // Text fields keep their own Ctrl+Z (typing undo).
                case "Undo" when _vm.CanUndo && !(Keyboard.FocusedElement is TextBoxBase): _vm.Undo(); break;
                case "Save": CommitNumberField(); _vm.SaveSettings(); break;
                case "Calculate" when !e.IsRepeat: ShowPage(LightCalcsPage.Run); if (_vm.CanRun) _vm.StartJob(LightCalcs.Domain.CalculationQuality.Full); break;
                case "SwitchView": (SceneTab.IsChecked == true ? PlanTab : SceneTab).IsChecked = true; break;
                case "Settings": e.Handled = true; ShowSettings(); return;
                default: return;
            }
            e.Handled = true;
        }

        /// <summary>
        /// Writes the number field being edited to the view model. Number fields write when they lose the focus, which
        /// keyboard shortcuts and closing the window do not cause.
        /// </summary>
        private void CommitNumberField()
        {
            if (!(FocusManager.GetFocusedElement(this) is System.Windows.Controls.TextBox box)) return;
            BindingExpression binding = box.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty);
            string path = binding?.ParentBinding.Path?.Path;
            if (binding?.ParentBinding.Converter is NumberFieldConverter ||
                path == nameof(MainViewModel.MaintenanceFactorText) || path == nameof(MainViewModel.UtilisationProfileText) || path == nameof(MainViewModel.OutdoorProfileText) || LuminaireGroupViewModel.IsNumberField(path) || TaskAreaViewModel.IsEdit(path) || LightSceneViewModel.IsEdit(path?.Substring(path.LastIndexOf('.') + 1)) || EnergyViewModel.IsEdit(path?.Substring(path.LastIndexOf('.') + 1)) || MainViewModel.IsNormalField(path) || MainViewModel.IsLayoutField(path)) binding.UpdateSource();
        }

        /// <summary>Tilt and light height are for outdoor luminaires. A column is not part of the window's tree, so it cannot be bound.</summary>
        private void ShowTiltColumns() => TiltColumn.Visibility = LightAboveColumn.Visibility = _vm.ShowTilt ? Visibility.Visible : Visibility.Collapsed;

        // ------------------------------------------------------------------ chrome

        private void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

        private void Maximize_Click(object sender, RoutedEventArgs e)
        {
            if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
            else SystemCommands.MaximizeWindow(this);
        }

        private void Close_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

        private void OnClosing(object sender, CancelEventArgs e)
        {
            try
            {
                CommitNumberField();
                _vm.FlushPendingSave();
                _theme.CaptureWindowPlacement();
                _theme.Preferences.LastPage = _page.ToString();
                _theme.Preferences.PanelWidth = PageColumn.ActualWidth;
                _theme.Preferences.PlanDisplay = PlanViewer.Display;
                _theme.Preferences.SeamlessColours = SceneViewer.IsSeamless;
                _theme.Save();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("LightCalcs: saving window preferences failed: " + ex);
            }
            SceneViewer.Close();                                 // while its window is still there
        }

        // ============ Layout page ============

        private void FindLayout_Click(object sender, RoutedEventArgs e) => _vm.FindLayout();
        private void StopLayout_Click(object sender, RoutedEventArgs e) => _vm.StopLayout();
        private void CalculateOwnLayout_Click(object sender, RoutedEventArgs e) => _vm.CalculateOwnLayout();
        private void PlaceLayout_Click(object sender, RoutedEventArgs e) => _vm.PlaceLayout();

        // ============ Scenes page ============

        private void GroupByType_Click(object sender, RoutedEventArgs e) => _vm.GroupByType();
        private void GroupByParameter_Click(object sender, RoutedEventArgs e) => _vm.GroupByParameter();
        private void PickLightGroup_Click(object sender, RoutedEventArgs e) => _vm.PickLightGroup(null, false, () => Hide(), () => { Show(); Activate(); });
        private void PickLinkedLightGroup_Click(object sender, RoutedEventArgs e) => _vm.PickLightGroup(null, true, () => Hide(), () => { Show(); Activate(); });
        private void AddToLightGroup_Click(object sender, RoutedEventArgs e) =>
            _vm.PickLightGroup((sender as FrameworkElement)?.DataContext as LightGroupViewModel, false, () => Hide(), () => { Show(); Activate(); });
        private void DeleteLightGroup_Click(object sender, RoutedEventArgs e) => _vm.DeleteLightGroup((sender as FrameworkElement)?.DataContext as LightGroupViewModel);
        private void AddLightScene_Click(object sender, RoutedEventArgs e) => _vm.AddLightScene();
        private void CopyLightScene_Click(object sender, RoutedEventArgs e) => _vm.CopyLightScene();
        private void DeleteLightScene_Click(object sender, RoutedEventArgs e) => _vm.DeleteLightScene();
        private void DimToRequired_Click(object sender, RoutedEventArgs e) => _vm.DimToRequired();

        // What stops a run is explained on the Run page
        private void CalculateScenes_Click(object sender, RoutedEventArgs e)
        {
            _vm.RefreshPreflight();
            if (_vm.CanRun) _vm.StartJob(LightCalcs.Domain.CalculationQuality.Full);
            else ShowPage(LightCalcsPage.Run);
        }

        // ============ Luminaires page ============

        private void ChoosePhotometry_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is LuminaireGroupViewModel row)) return;
            // Without a linked folder there is nothing to choose from but the disk
            if (_vm.LuminaireLibraryFolder.Length > 0) { OpenLibrary(row); return; }
            string file = LibraryWindow.AskFile(this, row);
            if (file != null) TellTurn(row.ChooseLightFile(file));
        }

        private void AddLightPart_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is LuminaireGroupViewModel row)) return;
            string file = null;
            if (_vm.LuminaireLibraryFolder.Length > 0)
            {
                var library = new LibraryWindow(_vm, row) { Owner = this };
                if (library.ShowDialog() == true) file = library.ChosenFile;
            }
            else file = LibraryWindow.AskFile(this, row);
            if (file != null) TellTurn(row.AddLightPart(file));
        }

        private void TellTurn(string text)
        {
            if (text.Length > 0) _vm.StatusMessage = text;
        }

        private void SaveTypeFiles_Click(object sender, RoutedEventArgs e) => _vm.SaveTypeFiles();
        private void TakeTypeFiles_Click(object sender, RoutedEventArgs e) => _vm.TakeTypeFiles();

        private void LuminaireLibrary_Click(object sender, RoutedEventArgs e) => OpenLibrary(_vm.SelectedLuminaireGroup);

        private void OpenLibrary(LuminaireGroupViewModel type)
        {
            var library = new LibraryWindow(_vm, type) { Owner = this };
            if (library.ShowDialog() == true && type != null) TellTurn(type.ChooseLightFile(library.ChosenFile));
        }

        // ============ Model page ============

        private void RefreshLinks_Click(object sender, RoutedEventArgs e)
        {
            _vm.RefreshLinks();
        }

        private void BrowseIfc_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = UiText.T("Original IFC file of the linked model"),
                Filter = UiText.T("IFC files (*.ifc)") + "|*.ifc",
                CheckFileExists = true
            };
            string current = _vm.SelectedLink?.IfcFilePath;
            if (!string.IsNullOrEmpty(current))
            {
                string dir = System.IO.Path.GetDirectoryName(current);
                if (System.IO.Directory.Exists(dir)) dialog.InitialDirectory = dir;
            }
            if (dialog.ShowDialog(this) == true) _vm.IfcFileOverride = dialog.FileName;
        }

        private void ClearIfcFile_Click(object sender, RoutedEventArgs e)
        {
            _vm.IfcFileOverride = "";
        }

        private void ReadRooms_Click(object sender, RoutedEventArgs e) => _vm.ReadRooms();

        private void UseAllRooms_Click(object sender, RoutedEventArgs e) => _vm.UseAllListedRooms();

        private void SelectBoundary_Click(object sender, RoutedEventArgs e)
        {
            _vm.SelectBoundary(
                hideWindow: () => this.Hide(),
                showWindow: () => { this.Show(); this.Activate(); });
        }

        private void AutoDetectWalls_Click(object sender, RoutedEventArgs e)
        {
            _vm.AutoDetectWalls();
        }

        private void ClearWalls_Click(object sender, RoutedEventArgs e)
        {
            _vm.ClearWalls();
        }

        private void RefreshLayout_Click(object sender, RoutedEventArgs e)
        {
            _vm.RefreshLayoutFromModel();
        }

        private void StoreAreasInModel_Click(object sender, RoutedEventArgs e) => _vm.StoreAreasInModel();

        private void LoadAreasFromModel_Click(object sender, RoutedEventArgs e) => _vm.LoadAreasFromModel();

        // ============ Luminaires page ============

        private void PickLuminaire_Click(object sender, RoutedEventArgs e)
        {
            _vm.PickLuminaire(
                hideWindow: () => this.Hide(),
                showWindow: () => { this.Show(); this.Activate(); });
        }

        private void PickLinkedLuminaire_Click(object sender, RoutedEventArgs e) =>
            _vm.PickLuminaire(() => Hide(), () => { Show(); Activate(); }, inLinks: true);

        private void ClearPickedLuminaires_Click(object sender, RoutedEventArgs e)
        {
            _vm.ClearPickedLuminaires();
        }

        private void RefreshLuminaires_Click(object sender, RoutedEventArgs e)
        {
            _vm.RefreshLuminairesFromModel();
        }

        // ============ Zones page ============

        private void AddEscapeRoute_Click(object sender, RoutedEventArgs e) =>
            _vm.AddEscapeRoute(() => Hide(), () => { Show(); Activate(); });

        private void AddOpenArea_Click(object sender, RoutedEventArgs e) => _vm.AddOpenAreaFromBoundary();

        private void AddOpenAreaLines_Click(object sender, RoutedEventArgs e) =>
            _vm.AddOpenAreaFromLines(() => Hide(), () => { Show(); Activate(); });

        private void AddHighRisk_Click(object sender, RoutedEventArgs e) => _vm.AddHighRiskAreas(() => Hide(), () => { Show(); Activate(); });

        private void AddPlaces_Click(object sender, RoutedEventArgs e) => _vm.AddPlaces(() => Hide(), () => { Show(); Activate(); });

        private void AddEquipment_Click(object sender, RoutedEventArgs e) => _vm.AddEquipment(() => Hide(), () => { Show(); Activate(); });

        private void DrawSurface_Click(object sender, RoutedEventArgs e) => _vm.DrawSurface(() => Hide(), () => { Show(); Activate(); });

        private void DrawTaskArea_Click(object sender, RoutedEventArgs e) => _vm.DrawTaskArea(() => Hide(), () => { Show(); Activate(); });

        private void PickTables_Click(object sender, RoutedEventArgs e) => _vm.PickTables(() => Hide(), () => { Show(); Activate(); });

        private void PickStairs_Click(object sender, RoutedEventArgs e) => _vm.PickStairs(() => Hide(), () => { Show(); Activate(); });

        private SafetyWindow _safety;

        /// <summary>Stays beside this window and not over it, because Revit works for it.</summary>
        private void SafetyEquipment_Click(object sender, RoutedEventArgs e)
        {
            CommitNumberField();
            if (_safety == null)
            {
                _safety = new SafetyWindow(_vm) { Owner = this };
                _safety.Closed += (s, a) => _safety = null;
                _safety.Show();
            }
            _safety.Activate();
        }

        private void DeleteZone_Click(object sender, RoutedEventArgs e) => _vm.DeleteSelectedZone();

        private void AddTaskAreas_Click(object sender, RoutedEventArgs e) => _vm.AddTaskAreas(() => Hide(), () => { Show(); Activate(); });

        private void DeleteTaskArea_Click(object sender, RoutedEventArgs e) => _vm.DeleteSelectedTaskArea();

        // ============ Status line ============

        private void Undo_Click(object sender, RoutedEventArgs e)
        {
            _vm.Undo();
        }

        // ============ Run page ============

        private void StartFull_Click(object sender, RoutedEventArgs e)
        {
            _vm.StartJob(LightCalcs.Domain.CalculationQuality.Full);
        }

        private void CancelJob_Click(object sender, RoutedEventArgs e)
        {
            _vm.CancelJob();
        }

        // ============ Results page ============

        private void Visualize_Click(object sender, RoutedEventArgs e)
        {
            _vm.VisualizeResults();
        }

        private void VisualizeZones_Click(object sender, RoutedEventArgs e)
        {
            _vm.VisualizeZones();
        }

        private void ClearVisualization_Click(object sender, RoutedEventArgs e)
        {
            _vm.ClearVisualization();
        }

        private void ImportResults_Click(object sender, RoutedEventArgs e)
        {
            _vm.ImportLatestResults();
        }

        private void RunAllAreas_Click(object sender, RoutedEventArgs e)
        {
            _vm.RunAllAreas(LightCalcs.Domain.CalculationQuality.Full);
        }

        private void CreateReport_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new ReportWindow(_vm) { Owner = this };
            dialog.ShowDialog();
        }

        // ============ Areas ============

        private void AreaPopup_Opened(object sender, EventArgs e)
        {
            // The press that closes the list must not open it again
            AreaButton.IsHitTestVisible = false;
            _vm.OpenAreaMenu();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!AreaPopup.IsOpen) return;
                if (_vm.HasAreaMenuFilter) AreaFilterBox.Focus(); else AreaList.Focus();
                ShowAreaLine();
            }), System.Windows.Threading.DispatcherPriority.Input);
        }

        private void AreaPopup_Closed(object sender, EventArgs e) =>
            Dispatcher.BeginInvoke(new Action(() => AreaButton.IsHitTestVisible = true), System.Windows.Threading.DispatcherPriority.Input);

        private void ShowAreaLine()
        {
            if (AreaList.SelectedItem != null) AreaList.ScrollIntoView(AreaList.SelectedItem);
        }

        // The arrows move in the list also while a name is typed; Enter chooses and Esc closes
        private void AreaPopup_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Down: MoveInAreas(1); break;
                case Key.Up: MoveInAreas(-1); break;
                case Key.Enter: ChooseArea(_vm.SelectedAreaMenuRow); break;
                case Key.Escape: AreaPopup.IsOpen = false; AreaButton.Focus(); break;
                default: return;
            }
            e.Handled = true;
        }

        private void MoveInAreas(int step)
        {
            if (AreaList.Items.Count == 0) return;
            AreaList.SelectedIndex = Math.Max(0, Math.Min(AreaList.Items.Count - 1, AreaList.SelectedIndex + step));
            ShowAreaLine();
        }

        private void AreaList_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (ItemsControl.ContainerFromElement(AreaList, e.OriginalSource as DependencyObject) is ListBoxItem item) ChooseArea(item.DataContext as AreaMenuRow);
        }

        private void ChooseArea(AreaMenuRow row)
        {
            if (row == null) return;
            AreaPopup.IsOpen = false;
            AreaButton.Focus();
            _vm.Choose(row);
        }

        private void AreaMore_Click(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.Placement = PlacementMode.Bottom;
            button.ContextMenu.IsOpen = true;
        }

        private void AddArea_Click(object sender, RoutedEventArgs e) => _vm.AddArea();

        private void DuplicateArea_Click(object sender, RoutedEventArgs e) => _vm.DuplicateArea();

        private void DeleteArea_Click(object sender, RoutedEventArgs e) => _vm.DeleteArea();

        /// <summary>Swaps the area list for a text field with the name; Enter or leaving it renames, Esc cancels.</summary>
        private void RenameArea_Click(object sender, RoutedEventArgs e)
        {
            AreaNameBox.Text = _vm.ActiveAreaName;
            AreaButton.Visibility = Visibility.Collapsed;
            AreaNameBox.Visibility = Visibility.Visible;
            AreaNameBox.Focus();
            AreaNameBox.SelectAll();
        }

        private void EndRename(bool commit)
        {
            if (AreaNameBox.Visibility != Visibility.Visible) return;
            if (commit) _vm.ActiveAreaName = AreaNameBox.Text;
            AreaNameBox.Visibility = Visibility.Collapsed;
            AreaButton.Visibility = Visibility.Visible;
        }

        private void AreaNameBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { EndRename(true); e.Handled = true; }
            else if (e.Key == Key.Escape) { EndRename(false); e.Handled = true; }
        }

        private void AreaNameBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => EndRename(true);
    }
}
