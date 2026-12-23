using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using Autodesk.Revit.UI;
using LightCalcs.UI.Converters;
using LightCalcs.UI.ViewModels;

namespace LightCalcs.UI
{
    /// <summary>The window's pages, in sidebar order.</summary>
    public enum LightCalcsPage { Model, Luminaires, Zones, Grid, Layout, Run, Results }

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
        private LightCalcsPage _page = LightCalcsPage.Model;

        public MainWindow(UIApplication uiApp)
        {
            InitializeComponent();
            _theme = new ThemeManager(this);
            _theme.ApplyTheme();
            _theme.ThemeChanged += (s, e) => OnAppearanceChanged();
            UpdateThemeButton();

            var prefs = _theme.Preferences;
            Width = Math.Max(MinWidth, prefs.WindowWidth);
            Height = Math.Max(MinHeight, prefs.WindowHeight);
            Left = Math.Max(SystemParameters.VirtualScreenLeft, Math.Min(SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - Width, prefs.WindowLeft));
            Top = Math.Max(SystemParameters.VirtualScreenTop, Math.Min(SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - Height, prefs.WindowTop));
            PageColumn.Width = new GridLength(Math.Max(PageColumn.MinWidth, prefs.PanelWidth));

            _vm = new MainViewModel(uiApp);
            DataContext = _vm;

            UpdateDocumentTitle();
            _vm.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.ProjectName)) UpdateDocumentTitle();
            };
            // Revit may have another document active when the window comes back: open that project's areas
            Activated += (s, e) => _vm.CheckActiveDocument();

            // Wire luminaire rotation: viewer drag → ViewModel → Revit ExtensibleStorage
            PlanViewer.OnLuminaireRotated = (luminaireKey, angleDeg) =>
            {
                if (!_vm.IsLayoutPreview) _vm.SetLuminaireAimAngle(luminaireKey, angleDeg);     // a proposed layout has no elements
            };

            SceneViewer.OnPicture = _vm.AddReportPicture;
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

            NavButton(page).IsChecked = true;
            PageTitleText.Text = page.ToString();
            PageSubtitleText.Text = PageSubtitle(page);
            _vm?.ShowLayoutPage(page == LightCalcsPage.Layout);
        }

        private static string PageSubtitle(LightCalcsPage page)
        {
            switch (page)
            {
                case LightCalcsPage.Model: return "Linked model, room boundary and walls";
                case LightCalcsPage.Luminaires: return "Picked luminaires and their type settings";
                case LightCalcsPage.Zones: return "Escape routes, open areas and task areas";
                case LightCalcsPage.Grid: return "What is calculated, the grid and the display";
                case LightCalcsPage.Layout: return "Find and place the luminaires of a room";
                case LightCalcsPage.Run: return "Run the calculation";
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
                default: return NavResults;
            }
        }

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            // Checked fires while InitializeComponent is still creating the pages (NavModel starts checked).
            if (ResultsPage == null) return;
            if (sender == NavModel) ShowPage(LightCalcsPage.Model);
            else if (sender == NavLuminaires) ShowPage(LightCalcsPage.Luminaires);
            else if (sender == NavZones) ShowPage(LightCalcsPage.Zones);
            else if (sender == NavGrid) ShowPage(LightCalcsPage.Grid);
            else if (sender == NavLayout) ShowPage(LightCalcsPage.Layout);
            else if (sender == NavRun) ShowPage(LightCalcsPage.Run);
            else if (sender == NavResults) ShowPage(LightCalcsPage.Results);
        }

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
            foreach (FrameworkElement el in new FrameworkElement[] { SidebarBorder, TitleArea, AreaBar, ModelPage, LuminairesPage, ZonesPage, GridPage, LayoutPage, RunPage, ResultsPage, StatusLine })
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
            MaximizeButton.ToolTip = maximized ? "Restore down" : "Maximize";
            System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, maximized ? "Restore down" : "Maximize");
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
            UpdateThemeButton();
            PlanViewer.ApplyAppearance();
            SceneViewer.ApplyAppearance();
        }

        private void UpdateThemeButton()
        {
            ThemeIcon.Kind = _theme.IsDarkMode ? MaterialDesignThemes.Wpf.PackIconKind.WeatherNight : MaterialDesignThemes.Wpf.PackIconKind.WhiteBalanceSunny;
            ThemeText.Text = _theme.IsDarkMode ? "Dark appearance" : "Light appearance";
        }

        private void ToggleTheme_Click(object sender, RoutedEventArgs e) => _theme.ToggleTheme();

        private void CardTest_Click(object sender, RoutedEventArgs e) => new CardTestWindow { Owner = this }.ShowDialog();

        // ------------------------------------------------------------------ keyboard

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) CommitNumberField();
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            switch (key)
            {
                // Text fields keep their own Ctrl+Z (typing undo).
                case Key.Z when _vm.CanUndo && !(Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase):
                    _vm.Undo(); e.Handled = true; break;
                case Key.D1: case Key.NumPad1: ShowPage(LightCalcsPage.Model); e.Handled = true; break;
                case Key.D2: case Key.NumPad2: ShowPage(LightCalcsPage.Luminaires); e.Handled = true; break;
                case Key.D3: case Key.NumPad3: ShowPage(LightCalcsPage.Zones); e.Handled = true; break;
                case Key.D4: case Key.NumPad4: ShowPage(LightCalcsPage.Grid); e.Handled = true; break;
                case Key.D5: case Key.NumPad5: ShowPage(LightCalcsPage.Layout); e.Handled = true; break;
                case Key.D6: case Key.NumPad6: ShowPage(LightCalcsPage.Run); e.Handled = true; break;
                case Key.D7: case Key.NumPad7: ShowPage(LightCalcsPage.Results); e.Handled = true; break;
                case Key.S: CommitNumberField(); _vm.SaveSettings(); e.Handled = true; break;
            }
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
                path == nameof(MainViewModel.MaintenanceFactorText) || path == nameof(MainViewModel.UtilisationProfileText) || TaskAreaViewModel.IsEdit(path) || MainViewModel.IsNormalField(path) || MainViewModel.IsLayoutField(path)) binding.UpdateSource();
        }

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

        // ============ Luminaires page ============

        private void ChoosePhotometry_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is LuminaireGroupViewModel row)) return;
            // Without a linked folder there is nothing to choose from but the disk
            if (_vm.LuminaireLibraryFolder.Length > 0) { OpenLibrary(row); return; }
            string file = LibraryWindow.AskFile(this, row);
            if (file != null) row.PhotometricFilePath = file;
        }

        private void SaveTypeFiles_Click(object sender, RoutedEventArgs e) => _vm.SaveTypeFiles();
        private void TakeTypeFiles_Click(object sender, RoutedEventArgs e) => _vm.TakeTypeFiles();

        private void LuminaireLibrary_Click(object sender, RoutedEventArgs e) => OpenLibrary(_vm.SelectedLuminaireGroup);

        private void OpenLibrary(LuminaireGroupViewModel type)
        {
            var library = new LibraryWindow(_vm, type) { Owner = this };
            if (library.ShowDialog() == true && type != null) type.PhotometricFilePath = library.ChosenFile;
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
                Title = "Original IFC file of the linked model",
                Filter = "IFC files (*.ifc)|*.ifc",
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

        private void AddPlaces_Click(object sender, RoutedEventArgs e) => _vm.AddPlaces(() => Hide(), () => { Show(); Activate(); });

        private void AddEquipment_Click(object sender, RoutedEventArgs e) => _vm.AddEquipment(() => Hide(), () => { Show(); Activate(); });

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

        private void AddArea_Click(object sender, RoutedEventArgs e) => _vm.AddArea();

        private void DuplicateArea_Click(object sender, RoutedEventArgs e) => _vm.DuplicateArea();

        private void DeleteArea_Click(object sender, RoutedEventArgs e) => _vm.DeleteArea();

        /// <summary>Swaps the area list for a text field with the name; Enter or leaving it renames, Esc cancels.</summary>
        private void RenameArea_Click(object sender, RoutedEventArgs e)
        {
            AreaNameBox.Text = _vm.ActiveAreaName;
            AreaCombo.Visibility = Visibility.Collapsed;
            AreaNameBox.Visibility = Visibility.Visible;
            AreaNameBox.Focus();
            AreaNameBox.SelectAll();
        }

        private void EndRename(bool commit)
        {
            if (AreaNameBox.Visibility != Visibility.Visible) return;
            if (commit) _vm.ActiveAreaName = AreaNameBox.Text;
            AreaNameBox.Visibility = Visibility.Collapsed;
            AreaCombo.Visibility = Visibility.Visible;
        }

        private void AreaNameBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { EndRename(true); e.Handled = true; }
            else if (e.Key == Key.Escape) { EndRename(false); e.Handled = true; }
        }

        private void AreaNameBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => EndRename(true);
    }
}
