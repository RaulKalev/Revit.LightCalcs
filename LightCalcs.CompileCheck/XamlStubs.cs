// XAML-generated members (InitializeComponent + x:Name fields), stubbed so the plugin
// C# compiles on Linux where the WPF markup compiler is unavailable. Keep in sync with
// the x:Name attributes in UI/*.xaml that code-behind references.
using System.Windows.Controls;
using MaterialDesignThemes.Wpf;

namespace LightCalcs.UI
{
    public partial class PlanViewerControl
    {
        internal SkiaSharp.Views.WPF.SKElement SkCanvas = null;
        internal Button ClearPinsBtn = null, ProbeBtn = null, FitBtn = null, WallCardCloseBtn = null, IsolinesBtn = null, ColoursBtn = null, ValuesBtn = null;
        internal System.Windows.Controls.Border WallCard = null, ScaleFrame = null;
        internal ColourScaleBar ScaleBar = null;
        internal TextBlock WallCardTitle = null, WallCardSubtitle = null, WallCardType = null,
            WallCardHeight = null, WallCardSegment = null, WallCardGroup = null;
        public void InitializeComponent() { }
    }
    public partial class SceneViewerControl
    {
        internal SkiaSharp.Views.WPF.SKElement SkCanvas = null;
        internal Button OverviewBtn = null, TopBtn = null, InsideBtn = null, ColoursBtn = null, SurfaceBtn = null, FurnitureBtn = null, PictureBtn = null, PhotoBtn = null, SaveBtn = null;
        internal System.Windows.Controls.Primitives.Popup GalleryPopup = null;
        internal PhotoGallery Gallery = null;
        internal PackIcon PhotoIcon = null;
        internal TextBlock MessageText = null, ReadingText = null;
        internal Border ReadingFrame = null, CardFrame = null, ToolsFrame = null, ScaleFrame = null;
        internal ColourScaleBar ScaleBar = null;
        public void InitializeComponent() { }
    }
    public partial class MainWindow
    {
        internal SceneViewerControl SceneViewer = null;
        internal RadioButton PlanTab = null, SceneTab = null;
        internal PlanViewerControl PlanViewer = null;
        internal ListBox LinksListBox = null;
        internal ComboBox CategoryCombo = null;
        internal System.Windows.Controls.Primitives.ToggleButton AreaButton = null;
        internal System.Windows.Controls.Primitives.Popup AreaPopup = null;
        internal ListBox AreaList = null;
        internal TextBox AreaNameBox = null, AreaFilterBox = null;
        internal Grid RootGrid = null, LuminairesPage = null, ZonesPage = null;
        internal System.Windows.Controls.DataGridTextColumn TiltColumn = null, LightAboveColumn = null;
        internal ColumnDefinition SidebarColumn = null, PageColumn = null;
        internal TextBlock DocumentTitleText = null, PageTitleText = null, PageSubtitleText = null;
        internal PackIcon MaximizeIcon = null;
        internal Button SettingsButton = null, DialuxButton = null, ContinueToRunButton = null, UndoButton = null, MaximizeButton = null;
        internal RadioButton NavModel = null, NavLuminaires = null, NavZones = null, NavGrid = null, NavLayout = null, NavRun = null, NavResults = null, NavScenes = null, NavEnergy = null;
        internal ScrollViewer ModelPage = null, GridPage = null, LayoutPage = null, RunPage = null, ResultsPage = null, ScenesPage = null, EnergyPage = null;
        internal Border ViewerFrame = null, SidebarBorder = null, AreaBar = null;
        internal DockPanel TitleArea = null, StatusLine = null;
        public void InitializeComponent() { }
    }
    public partial class SettingsWindow
    {
        internal ComboBox LanguageCombo = null, ThemeCombo = null, PhotoSizeCombo = null, PhotoShapeCombo = null, PhotoQualityCombo = null, PhotoBrightnessCombo = null, PhotoFormatCombo = null, PhotoDeviceCombo = null;
        internal TextBlock LanguageHint = null, ShortcutHint = null, PageTitleText = null;
        internal RadioButton NavGeneral = null, NavKeys = null, NavSceneKeys = null, NavCard = null, NavPhoto = null;
        internal ScrollViewer GeneralPage = null, KeysPage = null, SceneKeysPage = null, CardPage = null, PhotoPage = null;
        internal Border SidebarBorder = null;
        internal Grid ContentGrid = null;
        internal Button ResetAllButton = null;
        internal StackPanel WindowRows = null, SceneRows = null;
        public void InitializeComponent() { }
    }
    public partial class PhotoGallery
    {
        public void InitializeComponent() { }
    }
    public partial class CardTestWindow
    {
        internal TextBlock VerdictText = null, PlaceText = null;
        internal TextBox LogBox = null;
        internal ProgressBar Progress = null;
        internal Button AgainButton = null, CopyButton = null, FolderButton = null;
        public void InitializeComponent() { }
    }
    public partial class DialuxWindow
    {
        public void InitializeComponent() { }
    }
    public partial class SafetyWindow
    {
        internal TextBox SearchBox = null;
        internal DataGrid TypeList = null;
        public void InitializeComponent() { }
    }
    public partial class LibraryWindow
    {
        internal SkiaSharp.Views.WPF.SKElement PolarCanvas = null;
        internal DataGrid LuminaireList = null;
        internal TextBox SearchBox = null;
        public void InitializeComponent() { }
    }
    public partial class ReportWindow
    {
        internal SkiaSharp.Views.WPF.SKElement PreviewCanvas = null;
        internal CheckBox CsvCheck = null;
        internal Button OpenButton = null;
        internal TextBlock ExportStatus = null;
        public void InitializeComponent() { }
    }
}
