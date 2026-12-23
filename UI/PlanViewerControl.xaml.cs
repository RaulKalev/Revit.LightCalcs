using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;
using LightCalcs.Domain;
using LightCalcs.UI.ViewModels;
using LightCalcs.Visualization;
using LightCalcs.UI.Language;

namespace LightCalcs.UI
{
    /// <summary>
    /// Real-time 2D results viewer. It shows a result the way DIALux evo does, so that who knows that program reads it at
    /// once: a white sheet with the walls as thin double lines and the luminaires to scale, and on the calculation surface
    /// isolines, false colours or a value chart (<see cref="PlanPainter"/>, shared with the report). SkiaSharp draws, WPF
    /// composites. The picture is made in the background when new results arrive.
    ///
    /// Pan: left-drag (glides on after a flick)   Zoom: scroll wheel (smoothed, anchored at the cursor)
    /// Fit: Fit button (animates to the fitted view). Every motion starts from the current view and stops the
    /// moment new input arrives; with reduced motion the view jumps instead.
    ///
    /// Skia draws in device pixels while WPF reports the mouse in DIPs: <see cref="ToCanvas"/> converts, so the
    /// plan stays under the cursor at any display scaling.
    /// </summary>
    public partial class PlanViewerControl : System.Windows.Controls.UserControl
    {
        // ── Colours: the sheet follows the appearance, the calculation surfaces look as in DIALux evo in each ──
        PlanSheet _sheet = PlanSheet.White;
        static readonly SKColor NoteBg      = new SKColor(0xFF, 0xFF, 0xFF, 0xF0);
        static readonly SKColor NoteEdge    = new SKColor(0xB4, 0xB4, 0xBA);
        static readonly SKColor TextBright  = new SKColor(0x1D, 0x1D, 0x1F);
        SKColor TextMid => _sheet.IsDark ? new SKColor(0xA8, 0xA8, 0xB0) : new SKColor(0x5F, 0x5F, 0x66);
        SKColor TextDim => _sheet.IsDark ? new SKColor(0x7C, 0x7C, 0x84) : new SKColor(0x8A, 0x8A, 0x91);
        static readonly SKColor AccentColor = new SKColor(0x00, 0x7A, 0xFF);
        static readonly SKColor PassColor   = new SKColor(0x1B, 0x8A, 0x3A);
        static readonly SKColor FailColor   = new SKColor(0xC4, 0x16, 0x1C);
        SKColor NoticeColor => _sheet.IsDark ? new SKColor(0xFF, 0xA0, 0x5A) : new SKColor(0xB4, 0x46, 0x00);

        readonly SKTypeface _face = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default;
        readonly SKTypeface _bold = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? SKTypeface.Default;

        // ── View transform ─────────────────────────────────────────────────
        float _panX, _panY;
        float _zoom = 50f;          // pixels per world-metre
        bool  _isWhole;              // the whole plan is in view and stays so in another window size, until the user moves it
        float _wholeW, _wholeH;
        bool  _fitPending = true;   // set whenever geometry/results change
        bool  _fitAll;               // the user asked for the whole plan while one room is shown

        // ── Pan input ──────────────────────────────────────────────────────
        bool              _isPanning;
        SKPoint           _lastMouse;   // device pixels
        // Recent pointer samples (time s, x, y) for the release velocity
        readonly List<(double T, float X, float Y)> _panHistory = new List<(double, float, float)>();

        // ── Motion: animated fit, smoothed zoom, glide ─────────────────────
        static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        static double Now => Clock.Elapsed.TotalSeconds;

        const double FitDuration   = 0.32;   // s, ease-out
        const float  ZoomTau       = 0.06f;  // s, time constant of the zoom smoothing
        const double GlideDecel    = 0.995;  // velocity kept per millisecond (Apple's scroll projection uses 0.998)
        const float  MinGlideSpeed = 150f;   // px/s at release to start a glide
        const float  StopSpeed     = 20f;    // px/s where a glide ends

        float  _canvasW, _canvasH;           // last painted size, device pixels
        bool   _hasView;                      // content has been shown (later fits animate)
        bool   _animateNextFit;
        bool   _ticking;
        double _lastFrame;

        bool   _fitAnimating;
        double _fitT0;
        float  _fromCx, _fromCy, _fromZoom, _toCx, _toCy, _toZoom;

        bool    _zoomAnimating;
        float   _zoomTarget;
        SKPoint _zoomAnchor;                  // screen point that keeps its world point during a zoom
        float   _anchorWx, _anchorWy;

        bool  _gliding;
        float _velX, _velY;                   // px/s

        LuminaireInstance _hoverLum;            // aimable luminaire under the cursor

        // ── Probe ──────────────────────────────────────────────────────────
        bool                    _probeMode;
        readonly List<ProbePin> _probePins = new List<ProbePin>();
        string                  _pinAreaId;   // area whose results the pins read

        // ── Luminaire rotation drag ──────────────────────────────────────────
        LuminaireInstance _rotatingLum;

        // ── Wall info card ─────────────────────────────────────────────────
        // A click (press and release without moving) on a wall line opens the card; it stays anchored to the
        // clicked world point while the plan pans and zooms. Esc, the close button or a click elsewhere close it.
        const float ClickSlopDip = 4f;     // pointer travel (DIP) that still counts as a click, not a pan
        const float WallHitDip   = 6f;     // pick tolerance around a wall line (DIP)
        WallLineGroupViewModel _selWall;   // group shown in the card (null = closed)
        WallSegment2D          _selSeg;    // clicked segment
        float                  _selWx, _selWy;   // clicked point, world metres
        SKPoint                _pressPos;  // where the current pan started, device pixels
        readonly TranslateTransform _wallCardShift = new TranslateTransform();

        /// <summary>
        /// Called when the user finishes dragging a luminaire's aim direction.
        /// Arguments: (ElementId, newAngleDegrees).
        /// </summary>
        public Action<string, double> OnLuminaireRotated { get; set; }

        // ── Flattened geometry caches ──────────────────────────────────────
        readonly List<WallSegment2D>   _walls    = new List<WallSegment2D>();
        // Group of each entry in _walls (same index), for the wall info card
        readonly List<WallLineGroupViewModel> _wallOwners = new List<WallLineGroupViewModel>();
        readonly List<LuminaireInstance> _luminaires = new List<LuminaireInstance>();

        // Luminaires whose horizontal aim affects the calculation (wall-mounted only):
        // only these show an aim line and can be rotated by dragging.
        readonly HashSet<LuminaireInstance> _aimableLuminaires = new HashSet<LuminaireInstance>();
        // Tilted ones: the plan shows which way they lean
        readonly HashSet<LuminaireInstance> _tilted = new HashSet<LuminaireInstance>();
        readonly List<LuminaireGroupViewModel> _luminaireGroupSubscriptions = new List<LuminaireGroupViewModel>();

        // Outline of each luminaire from its light file, metres; made in the background
        Dictionary<LuminaireInstance, List<Vec2>> _outlines = new Dictionary<LuminaireInstance, List<Vec2>>();
        int _outlinesVersion;

        // ── The shown result ───────────────────────────────────────────────
        PlanPainter      _painter;       // null while it is being made, and without a result
        int              _pictureVersion;
        PlanDisplay      _display = PlanDisplay.Isolines;
        FalseColourScale _scale = FalseColourScale.Standard;

        /// <summary>The user moved a handle of the colour scale (false while it is still held).</summary>
        public Action<FalseColourScale, bool> OnScaleChanged { get; set; }

        struct ProbePin
        {
            public float  WorldX, WorldY;
            /// <summary>The nearest result's values, indexed like the shown output's quantities.</summary>
            public double[] Values;
            public int    Index;
        }

        // ── Dependency Properties ──────────────────────────────────────────

        public static readonly DependencyProperty JobOutputProperty =
            DependencyProperty.Register(nameof(JobOutput), typeof(CalculationJobOutput),
                typeof(PlanViewerControl),
                new PropertyMetadata(null, (d, e) =>
                {
                    var c = (PlanViewerControl)d;
                    // The same calculation in another light scene stays where it is, also while a level is being moved
                    string job = (e.NewValue as CalculationJobOutput)?.JobId;
                    if (string.IsNullOrEmpty(job) || job != (e.OldValue as CalculationJobOutput)?.JobId)
                    {
                        c._fitPending = true;
                        c._animateNextFit = true;
                    }
                    c.RefreshPinValues();
                    c.MakePicture();
                }));

        public static readonly DependencyProperty WallGroupsSourceProperty =
            DependencyProperty.Register(nameof(WallGroupsSource), typeof(IEnumerable),
                typeof(PlanViewerControl),
                new PropertyMetadata(null, (d, e) =>
                {
                    var c = (PlanViewerControl)d;
                    if (e.OldValue is INotifyCollectionChanged oldCol)
                        oldCol.CollectionChanged -= c.OnSourceCollectionChanged;
                    if (e.NewValue is INotifyCollectionChanged newCol)
                        newCol.CollectionChanged += c.OnSourceCollectionChanged;
                    c.RebuildGeometry();
                    c._fitPending = true;
                    c.Refresh();
                }));

        public static readonly DependencyProperty LuminaireGroupsSourceProperty =
            DependencyProperty.Register(nameof(LuminaireGroupsSource), typeof(IEnumerable),
                typeof(PlanViewerControl),
                new PropertyMetadata(null, (d, e) =>
                {
                    var c = (PlanViewerControl)d;
                    if (e.OldValue is INotifyCollectionChanged oldCol)
                        oldCol.CollectionChanged -= c.OnSourceCollectionChanged;
                    if (e.NewValue is INotifyCollectionChanged newCol)
                        newCol.CollectionChanged += c.OnSourceCollectionChanged;
                    c.RebuildGeometry();
                    c._fitPending = true;
                    c.Refresh();
                }));

        public static readonly DependencyProperty ModeProperty =
            DependencyProperty.Register(nameof(Mode), typeof(ResultQuantity),
                typeof(PlanViewerControl),
                new PropertyMetadata(ResultQuantity.Illuminance,
                    (d, _) => ((PlanViewerControl)d).MakePicture()));

        public static readonly DependencyProperty GridSpacingProperty =
            DependencyProperty.Register(nameof(GridSpacing), typeof(double),
                typeof(PlanViewerControl),
                new PropertyMetadata(1.0,
                    (d, _) => ((PlanViewerControl)d).Refresh()));

        public static readonly DependencyProperty ZonesProperty =
            DependencyProperty.Register(nameof(Zones), typeof(List<Report.FigureZone>),
                typeof(PlanViewerControl),
                new PropertyMetadata(null, (d, _) => ((PlanViewerControl)d).Refresh()));

        public static readonly DependencyProperty BoundarySourceProperty =
            DependencyProperty.Register(nameof(BoundarySource), typeof(IEnumerable),
                typeof(PlanViewerControl),
                new PropertyMetadata(null, (d, e) =>
                {
                    var c = (PlanViewerControl)d;
                    if (e.OldValue is INotifyCollectionChanged oldCol)
                        oldCol.CollectionChanged -= c.OnSourceCollectionChanged;
                    if (e.NewValue is INotifyCollectionChanged newCol)
                        newCol.CollectionChanged += c.OnSourceCollectionChanged;
                    c._fitPending = true;
                    c.Refresh();
                }));

        public static readonly DependencyProperty ShownRoomProperty =
            DependencyProperty.Register(nameof(ShownRoom), typeof(RoomPolygon),
                typeof(PlanViewerControl),
                new PropertyMetadata(null, (d, _) =>
                {
                    var c = (PlanViewerControl)d;
                    c._fitAll = false;
                    c._fitPending = true;
                    c._animateNextFit = true;
                    c.Refresh();
                }));

        // CLR wrappers
        /// <summary>The room the plan goes to and outlines; null for the whole area.</summary>
        public RoomPolygon ShownRoom
        {
            get => (RoomPolygon)GetValue(ShownRoomProperty);
            set => SetValue(ShownRoomProperty, value);
        }
        /// <summary>The edge of an outdoor area (<see cref="RoomPolygon"/>s), where no wall shows it; null indoors.</summary>
        public IEnumerable BoundarySource
        {
            get => (IEnumerable)GetValue(BoundarySourceProperty);
            set => SetValue(BoundarySourceProperty, value);
        }
        /// <summary>Escape routes and open areas with their verdicts.</summary>
        public List<Report.FigureZone> Zones
        {
            get => (List<Report.FigureZone>)GetValue(ZonesProperty);
            set => SetValue(ZonesProperty, value);
        }
        public CalculationJobOutput JobOutput
        {
            get => (CalculationJobOutput)GetValue(JobOutputProperty);
            set => SetValue(JobOutputProperty, value);
        }
        public IEnumerable WallGroupsSource
        {
            get => (IEnumerable)GetValue(WallGroupsSourceProperty);
            set => SetValue(WallGroupsSourceProperty, value);
        }
        public IEnumerable LuminaireGroupsSource
        {
            get => (IEnumerable)GetValue(LuminaireGroupsSourceProperty);
            set => SetValue(LuminaireGroupsSourceProperty, value);
        }
        public ResultQuantity Mode
        {
            get => (ResultQuantity)GetValue(ModeProperty);
            set => SetValue(ModeProperty, value);
        }
        public double GridSpacing
        {
            get => (double)GetValue(GridSpacingProperty);
            set => SetValue(GridSpacingProperty, value);
        }

        // ── Constructor ────────────────────────────────────────────────────
        public PlanViewerControl()
        {
            InitializeComponent();
            SkCanvas.LostMouseCapture += Canvas_LostMouseCapture;
            // The card moves with a render transform, so following the plan never re-runs layout
            WallCard.RenderTransform = _wallCardShift;
            WallCard.SizeChanged += (s, e) => PositionWallCard();
            Loaded += (s, e) => ApplyAppearance();
            Unloaded += (s, e) => StopMotion();
            ScaleBar.ScaleChanged += (scale, isFinal) => { ShowScale(scale); OnScaleChanged?.Invoke(scale, isFinal); };
            UpdateDisplay();
        }

        /// <summary>Call after the window's theme changes: the sheet takes its background.</summary>
        public void ApplyAppearance()
        {
            if (TryFindResource("Viewer.CanvasBrush") is SolidColorBrush b) _sheet = PlanSheet.On(new SKColor(b.Color.R, b.Color.G, b.Color.B));
            UpdateProbeBtn();
            UpdateDisplay();
        }

        // ── Collection change handler ──────────────────────────────────
        void OnSourceCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            RebuildGeometry();
            _fitPending = true;
            _animateNextFit = true;   // show where the new content is
            Refresh();
        }
        // ── Geometry cache ─────────────────────────────────────────────────
        void RebuildGeometry()
        {
            _walls.Clear();
            _wallOwners.Clear();
            _luminaires.Clear();
            _aimableLuminaires.Clear();
            _tilted.Clear();
            foreach (var svm in _luminaireGroupSubscriptions)
                svm.PropertyChanged -= OnLuminaireGroupPropertyChanged;
            _luminaireGroupSubscriptions.Clear();

            if (WallGroupsSource != null)
                foreach (WallLineGroupViewModel wvm in WallGroupsSource.OfType<WallLineGroupViewModel>())
                    foreach (var seg in wvm.GetGroup().Segments)
                    {
                        _walls.Add(seg);
                        _wallOwners.Add(wvm);
                    }

            if (LuminaireGroupsSource != null)
                foreach (LuminaireGroupViewModel svm in LuminaireGroupsSource.OfType<LuminaireGroupViewModel>())
                {
                    svm.PropertyChanged += OnLuminaireGroupPropertyChanged;
                    _luminaireGroupSubscriptions.Add(svm);
                    if (!svm.IsUsed) continue;
                    _luminaires.AddRange(svm.GetGroup().Instances);
                    if (svm.GetGroup().Mapping?.TiltDeg > 0) _tilted.UnionWith(svm.GetGroup().Instances);
                    if (JobInputBuilder.IsAimAdjustable(svm.Mounting))
                        foreach (var inst in svm.GetGroup().Instances)
                            _aimableLuminaires.Add(inst);
                }

            MakeOutlines();

            // The wall shown in the card may have gone (walls detected again, group removed)
            if (_selWall != null)
            {
                if (!_wallOwners.Contains(_selWall)) CloseWallCard();
                else
                {
                    if (!_selWall.GetGroup().Segments.Contains(_selSeg)) _selSeg = null;
                    UpdateWallCardText();
                }
            }
        }

        // Mounting changes (ceiling → wall-mounted) change which elements can be aimed; types that are not used are not drawn;
        // the light file gives the outline
        void OnLuminaireGroupPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(LuminaireGroupViewModel.PhotometricFilePath) || e.PropertyName == nameof(LuminaireGroupViewModel.PhotometryTurnDeg) || LuminaireGroupViewModel.IsNumberField(e.PropertyName)) MakeOutlines();
            if (e.PropertyName != nameof(LuminaireGroupViewModel.Mounting) && e.PropertyName != nameof(LuminaireGroupViewModel.TiltText) && e.PropertyName != nameof(LuminaireGroupViewModel.IsUsed)) return;
            RebuildGeometry();
            Refresh();
        }

        /// <summary>Reads the luminaires' sizes from their light files; until then the old outlines, or small squares, are drawn.</summary>
        async void MakeOutlines()
        {
            int version = ++_outlinesVersion;
            var sources = new List<(LuminaireInstance Instance, ComputeSource Source)>();
            foreach (LuminaireGroupViewModel svm in _luminaireGroupSubscriptions)
                if (svm.IsUsed)
                    foreach (LuminaireInstance inst in svm.GetGroup().Instances)
                        sources.Add((inst, JobInputBuilder.BuildSource(inst, svm.GetGroup().Mapping, "")));
            try
            {
                var outlines = await Task.Run(() =>
                {
                    var made = new Dictionary<LuminaireInstance, List<Vec2>>();
                    foreach (var s in sources) made[s.Instance] = Report.LuminaireArticle.OutlineOrPlace(s.Source);
                    return made;
                });
                if (version != _outlinesVersion) return;
                _outlines = outlines;
                Refresh();
            }
            catch (Exception e) { IO.FileLogger.Log($"Luminaire outlines could not be made: {e}"); }
        }

        // ── The result's picture ───────────────────────────────────────────
        /// <summary>Makes the isolines, colours and values of the shown result in the background; until then the plan is without them.</summary>
        async void MakePicture()
        {
            int version = ++_pictureVersion;
            _painter?.Dispose();
            _painter = null;
            UpdateDisplay();
            CalculationJobOutput output = JobOutput;
            ResultQuantity mode = Mode;
            FalseColourScale scale = _scale;
            if (output == null || output.Results.Count == 0 || !output.Has(mode)) return;
            try
            {
                PlanPainter painter = await Task.Run(() => new PlanPainter(PlanPicture.Of(output, mode, scale)));
                if (version != _pictureVersion) { painter.Dispose(); return; }
                _painter = painter;
                if (!ReferenceEquals(scale, _scale)) Recolour();
                UpdateDisplay();
            }
            catch (Exception e) { IO.FileLogger.Log($"The result could not be drawn on the plan: {e}"); }
        }

        void Recolour()
        {
            if (_painter == null) return;
            PlanPicture picture = _painter.Picture.With(_scale);
            if (ReferenceEquals(picture, _painter.Picture)) return;
            _painter.Dispose();
            _painter = new PlanPainter(picture);
        }

        /// <summary>What the plan shows of the result.</summary>
        public PlanDisplay Display
        {
            get => _display;
            set { _display = Enum.IsDefined(typeof(PlanDisplay), value) ? value : PlanDisplay.Isolines; UpdateDisplay(); }
        }

        /// <summary>Shows the false colours of another scale.</summary>
        public void ShowScale(FalseColourScale scale)
        {
            if (ReferenceEquals(scale, _scale)) return;
            _scale = scale;
            Recolour();
            UpdateDisplay();
        }

        // Each button shows its picture; the one that is on already leaves the plan without results
        void Display_Click(object sender, RoutedEventArgs e)
        {
            PlanDisplay wanted = sender == ColoursBtn ? PlanDisplay.FalseColours : sender == ValuesBtn ? PlanDisplay.ValueChart : PlanDisplay.Isolines;
            Display = _display == wanted ? PlanDisplay.None : wanted;
        }

        void UpdateDisplay()
        {
            void Mark(System.Windows.Controls.Button b, PlanDisplay d) => b?.SetResourceReference(StyleProperty, _display == d ? "ViewerTool.Active" : "ViewerTool");
            Mark(IsolinesBtn, PlanDisplay.Isolines);
            Mark(ColoursBtn, PlanDisplay.FalseColours);
            Mark(ValuesBtn, PlanDisplay.ValueChart);
            bool scale = _painter != null && _display == PlanDisplay.FalseColours;
            ScaleFrame.Visibility = scale ? Visibility.Visible : Visibility.Collapsed;
            if (scale)
            {
                QuantityInfo info = QuantityRegistry.Get(Mode);
                ScaleBar.Show(_painter.Picture.Colours, info.Unit.Length > 0 ? info.Unit : info.ShortName);
            }
            Refresh();
        }

        void Refresh() => SkCanvas.InvalidateVisual();

        // ── Fit-to-content ─────────────────────────────────────────────────
        void FitView(float canvasW, float canvasH)
        {
            if (!ComputeFit(canvasW, canvasH, out float cx, out float cy, out float zoom))
            {
                _zoom = 50f;
                _panX = canvasW / 2f;
                _panY = canvasH / 2f;
                _fitPending = false;
                return;
            }
            SetView(cx, cy, zoom);
            _fitPending = false;
            KeepWhole(canvasW, canvasH);
        }

        void KeepWhole(float canvasW, float canvasH)
        {
            _isWhole = true;
            _wholeW = canvasW;
            _wholeH = canvasH;
        }

        // Animates from the current view to the fitted one (the user sees where the content went).
        void StartFitAnimation(float canvasW, float canvasH)
        {
            _fitPending = false;
            if (!ComputeFit(canvasW, canvasH, out _toCx, out _toCy, out _toZoom)) return;
            KeepWhole(canvasW, canvasH);
            _gliding = false;
            _zoomAnimating = false;
            CurrentCenter(out _fromCx, out _fromCy);
            _fromZoom = _zoom;
            _fitT0 = Now;
            _fitAnimating = true;
            EnsureTicking();
        }

        // World point at the canvas centre.
        void CurrentCenter(out float cx, out float cy)
        {
            cx = (_canvasW * 0.5f - _panX) / _zoom;
            cy = (_panY - _canvasH * 0.5f) / _zoom;
        }

        // Centres the world point (cx, cy) at the given zoom.
        void SetView(float cx, float cy, float zoom)
        {
            _zoom = zoom;
            _panX = _canvasW * 0.5f - cx * zoom;
            _panY = _canvasH * 0.5f + cy * zoom;   // Y flipped: screen↓ = world↑
        }

        bool ComputeFit(float canvasW, float canvasH, out float cx, out float cy, out float zoom)
        {
            cx = cy = 0f;
            zoom = 50f;
            var pts = new List<(float x, float y)>();

            if (ShownRoom != null && !_fitAll) pts.AddRange(ShownRoom.Vertices.Select(v => ((float)v.X, (float)v.Y)));
            else CollectAll(pts);
            if (pts.Count == 0) return false;

            float xMin = pts.Min(p => p.x), xMax = pts.Max(p => p.x);
            float yMin = pts.Min(p => p.y), yMax = pts.Max(p => p.y);
            float bw = Math.Max(xMax - xMin, 0.1f);
            float bh = Math.Max(yMax - yMin, 0.1f);

            // Clear of the buttons above and of the colour scale below, whether it is shown or not: the plan stays where it is
            float side = 32f * PixelScale, above = 56f * PixelScale, below = 64f * PixelScale;
            zoom = Math.Min((canvasW - 2f * side) / bw, (canvasH - above - below) / bh);
            zoom = Math.Max(zoom, 1f);

            cx = (xMin + xMax) * 0.5f;
            cy = (yMin + yMax) * 0.5f - (below - above) * 0.5f / zoom;
            return true;
        }

        void CollectAll(List<(float x, float y)> pts)
        {
            foreach (var w in _walls)
            {
                pts.Add(((float)w.Start.X, (float)w.Start.Y));
                pts.Add(((float)w.End.X,   (float)w.End.Y));
            }
            foreach (var s in _luminaires)
                pts.Add(((float)s.Position.X, (float)s.Position.Y));

            foreach (RoomPolygon b in Boundary)
                pts.AddRange(b.Vertices.Select(v => ((float)v.X, (float)v.Y)));

            if (JobOutput != null)
                foreach (var r in JobOutput.Results)
                    pts.Add(((float)r.Position.X, (float)r.Position.Y));
        }

        // ── Motion loop: runs only while something moves ──────────────────
        void EnsureTicking()
        {
            if (_ticking) return;
            _ticking = true;
            _lastFrame = Now;
            CompositionTarget.Rendering += OnFrame;
        }

        void StopTickingIfIdle()
        {
            if (!_ticking || _fitAnimating || _zoomAnimating || _gliding) return;
            CompositionTarget.Rendering -= OnFrame;
            _ticking = false;
        }

        /// <summary>Stops every motion where it is (new input takes over from the current view).</summary>
        void StopMotion()
        {
            _fitAnimating = _zoomAnimating = _gliding = false;
            StopTickingIfIdle();
        }

        void OnFrame(object sender, EventArgs e)
        {
            double now = Now;
            float dt = (float)Math.Min(0.05, Math.Max(0, now - _lastFrame));
            _lastFrame = now;

            if (_fitAnimating)
            {
                double p = Math.Min(1.0, (now - _fitT0) / FitDuration);
                float k = (float)(1 - Math.Pow(1 - p, 3));                    // ease-out: fast start, gentle landing
                float z = (float)Math.Exp(Lerp((float)Math.Log(_fromZoom), (float)Math.Log(_toZoom), k)); // zoom in log space
                SetView(Lerp(_fromCx, _toCx, k), Lerp(_fromCy, _toCy, k), z);
                if (p >= 1.0) _fitAnimating = false;
            }

            if (_zoomAnimating)
            {
                float a = 1f - (float)Math.Exp(-dt / ZoomTau);
                float lz = (float)Math.Log(_zoom);
                float lt = (float)Math.Log(_zoomTarget);
                if (Math.Abs(lt - lz) < 0.002f) { _zoom = _zoomTarget; _zoomAnimating = false; }
                else _zoom = (float)Math.Exp(lz + (lt - lz) * a);
                _panX = _zoomAnchor.X - _anchorWx * _zoom;
                _panY = _zoomAnchor.Y + _anchorWy * _zoom;
            }

            if (_gliding)
            {
                _panX += _velX * dt;
                _panY += _velY * dt;
                float keep = (float)Math.Pow(GlideDecel, dt * 1000.0);
                _velX *= keep;
                _velY *= keep;
                if (Math.Sqrt(_velX * _velX + _velY * _velY) < StopSpeed) _gliding = false;
            }

            Refresh();
            StopTickingIfIdle();
        }

        static float Lerp(float a, float b, float t) => a + (b - a) * t;

        // Mouse position (DIPs) → canvas device pixels.
        SKPoint ToCanvas(System.Windows.Point p)
        {
            float s = PixelScale;
            return new SKPoint((float)p.X * s, (float)p.Y * s);
        }

        // Device pixels per DIP, as the Skia surface was last sized (1 at 100 % display scaling).
        float PixelScale => SkCanvas.ActualWidth > 0 && _canvasW > 0 ? (float)(_canvasW / SkCanvas.ActualWidth) : 1f;

        // ── SKElement PaintSurface ─────────────────────────────────────────
        void OnPaintSurface(object sender, SKPaintSurfaceEventArgs e)
        {
            SKCanvas canvas = e.Surface.Canvas;
            float w = e.Info.Width;
            float h = e.Info.Height;
            _canvasW = w;
            _canvasH = h;

            bool hasContent = _walls.Count > 0 || Boundary.Any() || _luminaires.Count > 0 ||
                              (JobOutput != null && JobOutput.Results.Count > 0);

            if (_isWhole && (w != _wholeW || h != _wholeH)) _fitPending = true;
            if (_fitPending && w > 0 && h > 0)
            {
                // The first view appears in place; later fits move there so the change is easy to follow.
                if (_animateNextFit && _hasView && hasContent && !ThemeManager.ReducedMotion) StartFitAnimation(w, h);
                else FitView(w, h);
                _animateNextFit = false;
            }

            canvas.Clear(_sheet.Paper);

            if (!hasContent)
            {
                DrawEmptyMessage(canvas, w, h);
                return;
            }
            _hasView = true;

            // The walls lie under the surfaces, which DIALux evo outlines too; names and marks come on top of everything
            var view = new PlanView(_zoom, _panX, _panY);
            float unit = PixelScale;
            PlanPainter.DrawWalls(canvas, view, _walls.Select((s, i) => (s.Start, s.End, JobInputBuilder.IsOpening(_wallOwners[i].GetGroup().WallType) ? 0 : s.ThicknessM)), unit, _sheet);
            _painter?.Draw(canvas, view, _display, unit, PlanPainter.MeasureNames(_painter.Picture, view, unit, _bold), isMoving: _zoomAnimating || _fitAnimating, sheet: _sheet);
            void Marks(PlanSheet sheet)
            {
                PlanPainter.DrawLuminaires(canvas, view, _luminaires.Select(l => _outlines.TryGetValue(l, out List<Vec2> o) ? o : new List<Vec2> { new Vec2(l.Position.X, l.Position.Y) }), unit, sheet);
                if (_painter != null) PlanPainter.DrawNames(canvas, _painter.Picture, view, unit, _bold, sheet);
            }
            if (_painter != null) _painter.OnSheet(canvas, view, _display, _sheet, Marks); else Marks(_sheet);

            // ── World-space layer ─────────────────────────────────────────
            // Transform: screenX = worldX * _zoom + _panX
            //            screenY = -worldY * _zoom + _panY   (Y axis flipped)
            canvas.Save();
            canvas.Translate(_panX, _panY);
            canvas.Scale(_zoom, -_zoom);

            DrawBoundary(canvas);
            DrawShownRoom(canvas);
            DrawSelectedWall(canvas);
            DrawZones(canvas);
            DrawAims(canvas);
            DrawPinMarkers(canvas);

            canvas.Restore();

            // ── Screen-space overlays ─────────────────────────────────────
            DrawNotice(canvas, w);
            DrawScaleBar(canvas, w, h);
            DrawZoneLabels(canvas, w);
            DrawPinLabels(canvas, w, h);
            DrawAimHint(canvas);
            PositionWallCard();
        }

        // ── Synthetic test data says so ────────────────────────────────────
        void DrawNotice(SKCanvas canvas, float width)
        {
            if (_painter == null || !QuantityRegistry.Get(_painter.Picture.Quantity).IsSyntheticTestData) return;
            using var text = new SKPaint { Color = NoticeColor, TextSize = 12f * PixelScale, IsAntialias = true, Typeface = _bold, TextAlign = SKTextAlign.Center };
            canvas.DrawText(QuantityRegistry.Get(_painter.Picture.Quantity).LegendTitle, width / 2, 64f * PixelScale, text);
        }

        // ── The edge of an outdoor area ────────────────────────────────────
        IEnumerable<RoomPolygon> Boundary => BoundarySource?.OfType<RoomPolygon>().Where(b => b.Vertices.Count >= 3) ?? Enumerable.Empty<RoomPolygon>();

        void DrawBoundary(SKCanvas canvas)
        {
            float px = PixelScale / _zoom;
            using var line = new SKPaint
            {
                Color = AccentColor, StrokeWidth = 1.5f * px, Style = SKPaintStyle.Stroke, IsAntialias = true,
                PathEffect = SKPathEffect.CreateDash(new[] { 8f * px, 4f * px }, 0)
            };
            foreach (RoomPolygon b in Boundary)
            {
                using var path = new SKPath();
                path.AddPoly(b.Vertices.Select(v => new SKPoint((float)v.X, (float)v.Y)).ToArray(), true);
                canvas.DrawPath(path, line);
            }
        }

        void DrawShownRoom(SKCanvas canvas)
        {
            if (ShownRoom == null) return;
            using var line = new SKPaint { Color = AccentColor, StrokeWidth = 2.5f * PixelScale / _zoom, Style = SKPaintStyle.Stroke, IsAntialias = true };
            using var path = new SKPath();
            foreach (List<Vec2> ring in ShownRoom.Rings())
                path.AddPoly(ring.Select(v => new SKPoint((float)v.X, (float)v.Y)).ToArray(), true);
            canvas.DrawPath(path, line);
        }

        // ── The wall of the info card ──────────────────────────────────────
        void DrawSelectedWall(SKCanvas canvas)
        {
            // Wall shown in the info card: its whole group in the accent colour, the clicked segment stronger
            if (_selWall == null) return;
            using var paint = new SKPaint
            {
                Color       = AccentColor.WithAlpha(0xB0),
                StrokeWidth = 3f * PixelScale / _zoom,
                Style       = SKPaintStyle.Stroke,
                IsAntialias = true,
                StrokeCap   = SKStrokeCap.Round,
            };
            for (int i = 0; i < _walls.Count; i++)
            {
                if (_wallOwners[i] != _selWall) continue;
                var w = _walls[i];
                canvas.DrawLine((float)w.Start.X, (float)w.Start.Y, (float)w.End.X, (float)w.End.Y, paint);
            }
            if (_selSeg != null)
            {
                paint.Color       = AccentColor;
                paint.StrokeWidth = 5f * PixelScale / _zoom;
                canvas.DrawLine((float)_selSeg.Start.X, (float)_selSeg.Start.Y,
                                (float)_selSeg.End.X,   (float)_selSeg.End.Y, paint);
            }
        }

        // ── Escape routes and open areas ───────────────────────────────────
        SKColor ZoneColor(Report.RoomOutcome o) =>
            o == Report.RoomOutcome.Pass ? PassColor : o == Report.RoomOutcome.Fail ? FailColor : AccentColor;

        // The evaluated part's outline in the verdict's colour (on a white edge, so it shows on the colours),
        // the centre line dashed and the place of the lowest value as a square
        void DrawZones(SKCanvas canvas)
        {
            if (Zones == null) return;
            float px = PixelScale / _zoom;
            foreach (Report.FigureZone z in Zones)
            {
                SKColor color = ZoneColor(z.Outcome);
                using var edge = new SKPaint { Color = _sheet.Paper.WithAlpha(0xC0), StrokeWidth = 5f * px, Style = SKPaintStyle.Stroke, IsAntialias = true };
                using var line = new SKPaint { Color = color, StrokeWidth = 2.5f * px, Style = SKPaintStyle.Stroke, IsAntialias = true };
                foreach (var ring in z.Evaluated)
                {
                    using var path = new SKPath();
                    path.AddPoly(ring.Select(v => new SKPoint((float)v.X, (float)v.Y)).ToArray(), true);
                    canvas.DrawPath(path, edge);
                    canvas.DrawPath(path, line);
                }
                using var dash = new SKPaint
                {
                    Color = color, StrokeWidth = 1.5f * px, Style = SKPaintStyle.Stroke, IsAntialias = true,
                    PathEffect = SKPathEffect.CreateDash(new[] { 7f * px, 5f * px }, 0)
                };
                for (int i = 1; i < z.CentreLine.Count; i++)
                    canvas.DrawLine((float)z.CentreLine[i - 1].X, (float)z.CentreLine[i - 1].Y, (float)z.CentreLine[i].X, (float)z.CentreLine[i].Y, dash);
                using var dot = new SKPaint { Color = color, IsAntialias = true };
                foreach (Vec2 v in z.Dark) canvas.DrawCircle((float)v.X, (float)v.Y, 1.5f * px, dot);
                float around = Math.Max(0.25f, 8f / _zoom) + 5f * px;                 // around the luminaire's symbol
                foreach (Vec2 v in z.Glaring)
                {
                    canvas.DrawCircle((float)v.X, (float)v.Y, around, edge);
                    canvas.DrawCircle((float)v.X, (float)v.Y, around, line);
                }
                if (z.MinAt is Vec2 at)
                {
                    var box = SKRect.Create((float)at.X - 4f * px, (float)at.Y - 4f * px, 8f * px, 8f * px);
                    using var fill = new SKPaint { Color = color, IsAntialias = true };
                    canvas.DrawRect(box, edge);
                    canvas.DrawRect(box, fill);
                }
            }
        }

        // Name and lowest value beside the marker, or the name at the zone's first point before there are values (screen-space)
        void DrawZoneLabels(SKCanvas canvas, float width)
        {
            if (Zones == null || Zones.Count == 0) return;
            using var text = new SKPaint { TextSize = 11f * PixelScale, IsAntialias = true, Typeface = _face };
            using var bg = new SKPaint { Color = NoteBg, IsAntialias = true };
            using var edge = new SKPaint { Color = NoteEdge, Style = SKPaintStyle.Stroke, StrokeWidth = PixelScale, IsAntialias = true };
            var placed = new List<SKRect>();
            foreach (Report.FigureZone z in Zones)
            {
                Vec2? at = z.MinAt ?? (z.CentreLine.Count > 0 ? z.CentreLine[0] : z.Evaluated.Count > 0 ? z.Evaluated[0][0] : (Vec2?)null);
                if (at == null) continue;
                string label = z.Label;
                float h = 18f * PixelScale, pad = 6f * PixelScale;
                float x = (float)at.Value.X * _zoom + _panX + 9f * PixelScale, y = -(float)at.Value.Y * _zoom + _panY - h * 0.5f;
                var box = SKRect.Create(x, y, text.MeasureText(label) + 2 * pad, h);
                // At the right edge the label goes to the left of its point, as far as it fits
                float over = box.Right + 4f * PixelScale - width;
                if (over > 0) box.Offset(-Math.Max(0, Math.Min(box.Width + 18f * PixelScale, box.Left - 4f * PixelScale)), 0);
                // Zones that share their lowest point get their labels under each other
                while (placed.Any(p => p.IntersectsWith(box))) box.Offset(0, h + 2f * PixelScale);
                placed.Add(box);
                text.Color = z.Outcome == Report.RoomOutcome.NotAssessed ? TextBright : ZoneColor(z.Outcome);
                canvas.DrawRoundRect(box, h * 0.5f, h * 0.5f, bg);
                canvas.DrawRoundRect(box, h * 0.5f, h * 0.5f, edge);
                canvas.DrawText(label, box.Left + pad, box.MidY + text.TextSize * 0.35f, text);
            }
        }

        // ── Aim of wall-mounted luminaires, and the group letters ──────────
        void DrawAims(SKCanvas canvas)
        {
            float px = PixelScale / _zoom, radius = Math.Max(0.25f, 8f * px);
            using var dir = new SKPaint { Color = AccentColor, StrokeWidth = 1.5f * px, Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
            using var letter = new SKPaint { Color = AccentColor, TextSize = 11f * PixelScale, IsAntialias = true, Typeface = _bold };
            foreach (var s in _luminaires)
            {
                float sx = (float)s.Position.X, sy = (float)s.Position.Y;
                float dx = (float)s.FacingDirection.X, dy = (float)s.FacingDirection.Y;
                float hLen = (float)Math.Sqrt(dx * dx + dy * dy);
                if (hLen > 0.15f && (_aimableLuminaires.Contains(s) || _tilted.Contains(s)))
                    canvas.DrawLine(sx, sy, sx + dx * radius * 2.5f / hLen, sy + dy * radius * 2.5f / hLen, dir);

                // Aimable luminaire under the cursor or being dragged: a ring says it can be grabbed
                if (s == _hoverLum || s == _rotatingLum) canvas.DrawCircle(sx, sy, radius * 1.7f, dir);

                // The group (A/B) beside the luminaire, upright at screen size
                if (string.IsNullOrEmpty(s.Group)) continue;
                canvas.Save();
                canvas.Translate(sx, sy);
                canvas.Scale(1f / _zoom, -1f / _zoom);
                canvas.DrawText(s.Group, 6f * PixelScale, -6f * PixelScale, letter);
                canvas.Restore();
            }
        }

        // ── Rotation hint (screen-space): "Drag to rotate" on hover, the live angle while dragging ──
        void DrawAimHint(SKCanvas canvas)
        {
            LuminaireInstance s = _rotatingLum ?? _hoverLum;
            if (s == null) return;

            string text = _rotatingLum != null
                ? $"{(Math.Atan2(s.FacingDirection.Y, s.FacingDirection.X) * 180.0 / Math.PI + 360.0) % 360.0:F0}°"
                : UiText.T("Drag to rotate");
            float sx =  (float)s.Position.X * _zoom + _panX;
            float sy = -(float)s.Position.Y * _zoom + _panY;
            float r  = Math.Max(0.25f * _zoom, 8f) * 1.7f;

            using var tf = new SKPaint
            {
                Color       = TextBright,
                TextSize    = 11f * PixelScale,
                IsAntialias = true,
                Typeface    = _face,
            };
            using var bg = new SKPaint { Color = NoteBg, Style = SKPaintStyle.Fill, IsAntialias = true };
            using var edge = new SKPaint { Color = NoteEdge, Style = SKPaintStyle.Stroke, StrokeWidth = PixelScale, IsAntialias = true };
            float tw = tf.MeasureText(text);
            float padX = 6f * PixelScale, h = 18f * PixelScale;
            float bx = sx + r + 4f * PixelScale;
            float by = sy - h * 0.5f;
            canvas.DrawRoundRect(bx, by, tw + 2 * padX, h, h * 0.5f, h * 0.5f, bg);
            canvas.DrawRoundRect(bx, by, tw + 2 * padX, h, h * 0.5f, h * 0.5f, edge);
            canvas.DrawText(text, bx + padX, by + h * 0.5f + tf.TextSize * 0.35f, tf);
        }

        // ── Scale bar ──────────────────────────────────────────────────────
        void DrawScaleBar(SKCanvas canvas, float cw, float ch)
        {
            // Target bar: roughly 80 px wide → find nearest nice world distance
            float unit = PixelScale;
            float targetPx = 80f * unit;
            float worldDist = targetPx / _zoom;

            // Round to a nice number
            float[] nice = { 0.1f, 0.25f, 0.5f, 1f, 2f, 5f, 10f, 20f, 50f, 100f };
            float barWorld = nice.OrderBy(n => Math.Abs(n - worldDist)).First();
            float barPx    = barWorld * _zoom;

            // Above the colour scale when there is one
            float bx = 12f * unit;
            float by = ch - 14f * unit - (ScaleFrame.Visibility == Visibility.Visible ? (float)(ScaleFrame.ActualHeight + 8) * unit : 0f);

            using var linePaint = new SKPaint
            {
                Color = TextMid,
                StrokeWidth = 1.5f * unit,
                Style = SKPaintStyle.Stroke,
                IsAntialias = true,
            };
            using var textPaint = new SKPaint
            {
                Color      = TextMid,
                TextSize   = 10f * unit,
                TextAlign  = SKTextAlign.Center,
                IsAntialias = true,
                Typeface   = _face,
            };

            // Horizontal line with end ticks
            canvas.DrawLine(bx, by, bx + barPx, by, linePaint);
            canvas.DrawLine(bx, by - 3f * unit, bx, by + 3f * unit, linePaint);
            canvas.DrawLine(bx + barPx, by - 3f * unit, bx + barPx, by + 3f * unit, linePaint);

            string label = barWorld >= 1f ? $"{barWorld:F0} m" : $"{barWorld * 100f:F0} cm";
            canvas.DrawText(label, bx + barPx * 0.5f, by - 5f * unit, textPaint);
        }

        // ── Empty state message ────────────────────────────────────────────
        void DrawEmptyMessage(SKCanvas canvas, float cw, float ch)
        {
            float unit = PixelScale;
            using var primary = new SKPaint
            {
                Color      = TextMid,
                TextSize   = 13f * unit,
                IsAntialias = true,
                Typeface   = _face,
                TextAlign  = SKTextAlign.Center,
            };
            using var hint = primary.Clone();
            hint.TextSize = 10f * unit;
            hint.Color    = TextDim;

            canvas.DrawText(UiText.T("Select boundary lines or pick luminaires"),     cw * 0.5f, ch * 0.5f - 12f * unit, primary);
            canvas.DrawText(UiText.T("to see the 2D scene, then run the calculation."),    cw * 0.5f, ch * 0.5f + 6f * unit, primary);
            canvas.DrawText(UiText.T("Pan: left-drag  ·  Zoom: scroll wheel"),      cw * 0.5f, ch * 0.5f + 26f * unit, hint);
        }

        // ── Input: mouse ───────────────────────────────────────────────────
        void Canvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                // Grabbing the plan stops any glide or animated fit exactly where it is.
                StopMotion();
                var mpos = ToCanvas(e.GetPosition(SkCanvas));

                if (_probeMode)
                {
                    PlaceProbePin(mpos.X, mpos.Y);
                    e.Handled = true;
                    return;
                }

                // Start luminaire-rotation drag when clicking near a luminaire symbol
                var lum  = HitTestLuminaire(mpos.X, mpos.Y);
                if (lum != null)
                {
                    _rotatingLum = lum;
                    _rotateStartFacing = lum.FacingDirection;
                    SkCanvas.CaptureMouse();
                    Refresh();
                    e.Handled = true;
                    return;
                }

                _isPanning  = true;
                _lastMouse  = mpos;
                _pressPos   = mpos;
                _panHistory.Clear();
                _panHistory.Add((Now, mpos.X, mpos.Y));
                SkCanvas.CaptureMouse();
            }
        }

        void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            var cur = ToCanvas(e.GetPosition(SkCanvas));

            if (_rotatingLum != null)
            {
                float wx = (cur.X - _panX) / _zoom;
                float wy = -(cur.Y - _panY) / _zoom;
                double dx   = wx - _rotatingLum.Position.X;
                double dy   = wy - _rotatingLum.Position.Y;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist > 0.05)   // ignore jitter when cursor is right on top
                {
                    double fz   = _rotatingLum.FacingDirection.Z;
                    double hLen = Math.Sqrt(Math.Max(0.0, 1.0 - fz * fz));
                    if (hLen < 1e-6) hLen = 1.0;
                    _rotatingLum.FacingDirection = new Vec3(
                        dx / dist * hLen, dy / dist * hLen, fz);
                }
                Refresh();
                return;
            }

            if (_isPanning)
            {
                // 1:1 with the pointer: the point grabbed stays under it
                if (cur != _lastMouse) _isWhole = false;
                _panX += cur.X - _lastMouse.X;
                _panY += cur.Y - _lastMouse.Y;
                _lastMouse = cur;
                double now = Now;
                _panHistory.Add((now, cur.X, cur.Y));
                _panHistory.RemoveAll(s => now - s.T > 0.1);
                Refresh();
                return;
            }

            // Hover: highlight an aimable luminaire and label it ("Drag to rotate"); the canvas keeps its pan cursor.
            if (!_probeMode)
            {
                var lum = HitTestLuminaire(cur.X, cur.Y);
                if (lum != _hoverLum)
                {
                    _hoverLum = lum;
                    Refresh();
                }
            }
        }

        void Canvas_MouseLeave(object sender, MouseEventArgs e)
        {
            if (_hoverLum == null || _rotatingLum != null) return;
            _hoverLum = null;
            Refresh();
        }

        // Facing of the luminaire being aimed when the drag started
        Vec3 _rotateStartFacing;

        // Capture lost mid-drag (a Revit dialog, Alt+Tab): end the drag without committing it, so the plan
        // doesn't keep panning or aiming on hover
        void Canvas_LostMouseCapture(object sender, MouseEventArgs e)
        {
            if (_rotatingLum != null)
            {
                _rotatingLum.FacingDirection = _rotateStartFacing;
                _rotatingLum = null;
                Refresh();
            }
            _isPanning = false;
        }

        void Canvas_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_rotatingLum != null)
            {
                double angleDeg = Math.Atan2(
                    _rotatingLum.FacingDirection.Y,
                    _rotatingLum.FacingDirection.X) * 180.0 / Math.PI;
                double startDeg = Math.Atan2(_rotateStartFacing.Y, _rotateStartFacing.X) * 180.0 / Math.PI;
                double turned = Math.Abs(Math.IEEERemainder(angleDeg - startDeg, 360));
                // A click without a drag aims nothing (no model change, no undo entry)
                if (turned > 0.5) OnLuminaireRotated?.Invoke(_rotatingLum.Key, angleDeg);
                else _rotatingLum.FacingDirection = _rotateStartFacing;
                _rotatingLum = null;
                SkCanvas.ReleaseMouseCapture();
                MakeOutlines();
                Refresh();
                return;
            }

            if (!_isPanning) return;
            _isPanning = false;
            SkCanvas.ReleaseMouseCapture();

            // Press and release in (about) the same place: a click, which picks a wall or closes the card
            var up = ToCanvas(e.GetPosition(SkCanvas));
            float slop = ClickSlopDip * PixelScale;
            float mdx = up.X - _pressPos.X, mdy = up.Y - _pressPos.Y;
            if (mdx * mdx + mdy * mdy <= slop * slop)
            {
                SelectWallAt(up.X, up.Y);
                return;
            }
            StartGlide();
        }

        // Continues a flick at the release velocity and lets it slow down (no glide after a pause).
        void StartGlide()
        {
            if (ThemeManager.ReducedMotion || _panHistory.Count < 2) return;
            var first = _panHistory[0];
            var last = _panHistory[_panHistory.Count - 1];
            double span = last.T - first.T;
            if (span < 0.01 || Now - last.T > 0.05) return;

            _velX = (float)((last.X - first.X) / span);
            _velY = (float)((last.Y - first.Y) / span);
            float speed = (float)Math.Sqrt(_velX * _velX + _velY * _velY);
            if (speed < MinGlideSpeed) return;
            const float maxSpeed = 6000f;
            if (speed > maxSpeed)
            {
                _velX *= maxSpeed / speed;
                _velY *= maxSpeed / speed;
            }
            _gliding = true;
            EnsureTicking();
        }

        void Canvas_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            var pos = ToCanvas(e.GetPosition(SkCanvas));
            _isWhole = false;
            _fitAnimating = false;
            _gliding = false;

            // World point under the cursor now; it stays under the cursor while the zoom settles.
            _zoomAnchor = pos;
            _anchorWx =  (pos.X - _panX) / _zoom;
            _anchorWy = -(pos.Y - _panY) / _zoom;

            // Proportional to the wheel delta, so precision touchpads zoom in small steps
            float factor = (float)Math.Pow(1.15, e.Delta / 120.0);
            float from = _zoomAnimating ? _zoomTarget : _zoom;
            _zoomTarget = Math.Min(Math.Max(from * factor, 2f), 8000f);

            if (ThemeManager.ReducedMotion)
            {
                _zoom = _zoomTarget;
                _panX = pos.X - _anchorWx * _zoom;
                _panY = pos.Y + _anchorWy * _zoom;
                Refresh();
                return;
            }
            _zoomAnimating = true;
            EnsureTicking();
        }

        // ── Fit button ─────────────────────────────────────────────────────
        void FitBtn_Click(object sender, RoutedEventArgs e)
        {
            _fitAll = true;
            _fitPending = true;
            _animateNextFit = true;
            Refresh();
        }

        // ── Probe button ───────────────────────────────────────────────────
        void ProbeBtn_Click(object sender, RoutedEventArgs e)
        {
            _probeMode = !_probeMode;
            UpdateProbeBtn();
            SkCanvas.Cursor = _probeMode ? Cursors.Cross : Cursors.Hand;
        }

        // The active tool gets the accent fill, like a selected toolbar item.
        void UpdateProbeBtn()
        {
            if (TryFindResource(_probeMode ? "ViewerTool.Active" : "ViewerTool") is Style style)
                ProbeBtn.Style = style;
            ProbeBtn.ToolTip = UiText.T(_probeMode
                ? "Probe is on: click the plan to pin a reading. Click here to turn it off."
                : "Probe: click the plan to pin a reading");
        }

        void ClearPinsBtn_Click(object sender, RoutedEventArgs e)
        {
            _probePins.Clear();
            UpdateClearPinsBtn();
            Refresh();
        }

        void UpdateClearPinsBtn()
            => ClearPinsBtn.Visibility = _probePins.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // ── Probe placement ────────────────────────────────────────────────
        void PlaceProbePin(float screenX, float screenY)
        {
            if (JobOutput == null || JobOutput.Results.Count == 0) return;
            float wx =  (screenX - _panX) / _zoom;
            float wy = -(screenY - _panY) / _zoom;
            var r = FindNearestResult(wx, wy);
            if (r == null) return;
            _probePins.Add(new ProbePin
            {
                WorldX      = (float)r.Position.X,
                WorldY      = (float)r.Position.Y,
                Values      = r.Values,
                Index       = _probePins.Count + 1,
            });
            UpdateClearPinsBtn();
            Refresh();
        }

        // Hit-test: returns the luminaire within 8 screen pixels of (screenX, screenY), or null.
        LuminaireInstance HitTestLuminaire(float screenX, float screenY)
        {
            if (_luminaires.Count == 0) return null;
            float wx   = (screenX - _panX) / _zoom;
            float wy   = -(screenY - _panY) / _zoom;
            float hitR = 10f * PixelScale / _zoom;  // 10 DIP hit radius
            LuminaireInstance best  = null;
            double          bestD = hitR;
            foreach (var s in _aimableLuminaires)
            {
                double dx = s.Position.X - wx;
                double dy = s.Position.Y - wy;
                double d  = Math.Sqrt(dx * dx + dy * dy);
                if (d < bestD) { bestD = d; best = s; }
            }
            return best;
        }

        // True when (screenX, screenY) is on any luminaire symbol (aimable or not): luminaires win over walls.
        bool IsOnLuminaire(float screenX, float screenY)
        {
            if (_luminaires.Count == 0) return false;
            float wx   = (screenX - _panX) / _zoom;
            float wy   = -(screenY - _panY) / _zoom;
            float hitR = Math.Max(0.25f, 10f * PixelScale / _zoom);   // the drawn symbol, at least 10 DIP
            foreach (var s in _luminaires)
            {
                double dx = s.Position.X - wx;
                double dy = s.Position.Y - wy;
                if (dx * dx + dy * dy <= hitR * hitR) return true;
            }
            return false;
        }

        // ── Wall info card ─────────────────────────────────────────────────

        // Click on the plan (not a pan): opens the card for the wall line under the pointer, or closes it.
        void SelectWallAt(float screenX, float screenY)
        {
            int idx = -1;
            float wx = (screenX - _panX) / _zoom;
            float wy = -(screenY - _panY) / _zoom;
            if (!IsOnLuminaire(screenX, screenY))
                idx = HeatmapMath.NearestWallSegment(_walls, wx, wy, WallHitDip * PixelScale / _zoom);

            if (idx < 0)
            {
                CloseWallCard();
                return;
            }

            var group = _wallOwners[idx];
            if (group != _selWall)
            {
                if (_selWall != null) _selWall.PropertyChanged -= OnSelectedWallChanged;
                _selWall = group;
                _selWall.PropertyChanged += OnSelectedWallChanged;
            }
            _selSeg = _walls[idx];
            _selWx = wx;
            _selWy = wy;
            UpdateWallCardText();
            WallCard.Visibility = Visibility.Visible;
            SkCanvas.Focus();   // so Esc reaches Viewer_KeyDown
            Refresh();          // highlight + position the card
        }

        void CloseWallCard()
        {
            if (_selWall == null && WallCard.Visibility != Visibility.Visible) return;
            if (_selWall != null) _selWall.PropertyChanged -= OnSelectedWallChanged;
            _selWall = null;
            _selSeg = null;
            WallCard.Visibility = Visibility.Collapsed;
            Refresh();
        }

        // Wall type or height edited on the Model page while the card is open
        void OnSelectedWallChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e) => UpdateWallCardText();

        void UpdateWallCardText()
        {
            if (_selWall == null) return;
            WallLineGroup g = _selWall.GetGroup();
            WallTypeInfo type = g.WallType ?? WallTypeCatalog.Default;

            WallCardTitle.Text = string.IsNullOrWhiteSpace(g.LineStyleName) ? UiText.T("Wall") : g.LineStyleName;
            WallCardTitle.ToolTip = WallCardTitle.Text;
            WallCardSubtitle.Text = UiText.T(g.UserEdited == false ? "Wall group · type estimated" : "Wall group");
            WallCardType.Text = UiText.T(type.DisplayName);
            WallCardHeight.Text = UiText.T(g.HeightM > 0 ? $"{g.HeightM:F2} m (low wall)" : "Full height");

            if (_selSeg != null)
            {
                string thick = _selSeg.ThicknessM > 0 ? $"{_selSeg.ThicknessM * 1000.0:F0} mm thick" : "thickness not set";
                WallCardSegment.Text = UiText.T($"{_selSeg.Length:F2} m long · {thick}");
            }
            else WallCardSegment.Text = "—";

            int count = g.Segments.Count > 0 ? g.Segments.Count : g.SegmentCount;
            double total = g.TotalLengthM > 0 ? g.TotalLengthM : g.Segments.Sum(s => s.Length);
            WallCardGroup.Text = UiText.T($"{count} segment{(count == 1 ? "" : "s")} · {total:F1} m");
        }

        // Keeps the card beside the clicked point (flipped to stay inside the viewer); hidden while that point is
        // off screen. Called after every paint, so it follows panning, zooming, glides and animated fits.
        void PositionWallCard()
        {
            if (_selWall == null || WallCard.Visibility != Visibility.Visible) return;
            float scale = PixelScale;
            double ax = ( _selWx * _zoom + _panX) / scale;
            double ay = (-_selWy * _zoom + _panY) / scale;
            double vw = ActualWidth, vh = ActualHeight;

            bool onScreen = ax >= 0 && ay >= 0 && ax <= vw && ay <= vh;
            WallCard.Opacity = onScreen ? 1.0 : 0.0;
            WallCard.IsHitTestVisible = onScreen;
            if (!onScreen) return;

            double cw = WallCard.ActualWidth > 0 ? WallCard.ActualWidth : WallCard.Width;
            double ch = WallCard.ActualHeight > 0 ? WallCard.ActualHeight : 180;
            const double gap = 14, edge = 8;
            double x = ax + gap, y = ay + gap;
            if (x + cw > vw - edge) x = ax - gap - cw;
            if (y + ch > vh - edge) y = ay - gap - ch;
            _wallCardShift.X = Math.Max(edge, Math.Min(x, vw - edge - cw));
            _wallCardShift.Y = Math.Max(edge, Math.Min(y, vh - edge - ch));
        }

        void WallCardCloseBtn_Click(object sender, RoutedEventArgs e) => CloseWallCard();

        void Viewer_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || _selWall == null) return;
            CloseWallCard();
            e.Handled = true;
        }

        ReceiverResult FindNearestResult(float wx, float wy)
        {
            if (JobOutput == null) return null;
            ReceiverResult best  = null;
            double         bestD = double.MaxValue;
            foreach (var r in JobOutput.Results)
            {
                double dx = r.Position.X - wx;
                double dy = r.Position.Y - wy;
                double d2 = dx * dx + dy * dy;
                if (d2 < bestD) { bestD = d2; best = r; }
            }
            return best;
        }

        // Re-sample all placed pins against the current JobOutput results.
        // Called whenever a new analysis result arrives.
        void RefreshPinValues()
        {
            // Pins belong to the area they were placed in: another area's results start without any
            if (JobOutput != null && JobOutput.AreaId != _pinAreaId)
            {
                _pinAreaId = JobOutput.AreaId;
                _probePins.Clear();
                UpdateClearPinsBtn();
            }
            if (JobOutput == null || JobOutput.Results.Count == 0 || _probePins.Count == 0) return;
            for (int i = 0; i < _probePins.Count; i++)
            {
                var pin = _probePins[i];
                var r   = FindNearestResult(pin.WorldX, pin.WorldY);
                if (r == null) continue;
                pin.Values      = r.Values;
                _probePins[i]   = pin;
            }
        }

        // ── Pin markers (world-space) ──────────────────────────────────────
        void DrawPinMarkers(SKCanvas canvas)
        {
            if (_probePins.Count == 0 || JobOutput == null) return;
            float r  = 5f / _zoom;
            float sw = 1.5f / _zoom;
            using var fill = new SKPaint { Color = new SKColor(0xFF, 0xE0, 0x40, 230), Style = SKPaintStyle.Fill, IsAntialias = true };
            using var ring = new SKPaint { Color = new SKColor(0x22, 0x22, 0x22, 220), StrokeWidth = sw, Style = SKPaintStyle.Stroke, IsAntialias = true };
            foreach (var p in _probePins)
            {
                canvas.DrawCircle(p.WorldX, p.WorldY, r, fill);
                canvas.DrawCircle(p.WorldX, p.WorldY, r, ring);
            }
        }

        // ── Pin callout labels (screen-space) ──────────────────────────────
        void DrawPinLabels(SKCanvas canvas, float cw, float ch)
        {
            if (_probePins.Count == 0 || JobOutput == null) return;
            using var bgPaint   = new SKPaint { Color = new SKColor(0x12, 0x12, 0x12, 0xEE), Style = SKPaintStyle.Fill };
            using var brdPaint  = new SKPaint { Color = new SKColor(0xFF, 0xE0, 0x40, 0xB0), StrokeWidth = 1f, Style = SKPaintStyle.Stroke, IsAntialias = true };
            using var stemPaint = new SKPaint { Color = new SKColor(0xFF, 0xE0, 0x40, 0x80), StrokeWidth = 1f, Style = SKPaintStyle.Stroke, IsAntialias = true };
            using var hdrPaint  = new SKPaint { Color = new SKColor(0xFF, 0xE0, 0x40), TextSize = 10f, Typeface = _face, IsAntialias = true };
            using var valPaint  = new SKPaint { Color = new SKColor(0xCC, 0xCC, 0xCC), TextSize = 9.5f, Typeface = _face, IsAntialias = true };

            const float lineH = 13f;
            const float padX  = 6f;
            const float padY  = 4f;

            foreach (var p in _probePins)
            {
                float sx =  p.WorldX * _zoom + _panX;
                float sy = -p.WorldY * _zoom + _panY;

                string header = UiText.T("Pin {0}", p.Index);
                List<string> lines = ProbeLines(p);

                float tw   = hdrPaint.MeasureText(header);
                foreach (string l in lines) tw = Math.Max(tw, valPaint.MeasureText(l));
                float boxW = tw + 2f * padX;
                float boxH = (1 + lines.Count) * lineH + 2f * padY;

                float bx = sx + 10f;
                float by = sy - boxH - 10f;
                if (bx + boxW > cw - 4f) bx = sx - boxW - 10f;
                if (by < 4f)              by = sy + 10f;

                canvas.DrawLine(sx, sy, bx + boxW * 0.5f, by + boxH, stemPaint);
                canvas.DrawRoundRect(bx, by, boxW, boxH, 3f, 3f, bgPaint);
                canvas.DrawRoundRect(bx, by, boxW, boxH, 3f, 3f, brdPaint);
                canvas.DrawText(header, bx + padX, by + padY + lineH,        hdrPaint);
                for (int li = 0; li < lines.Count; li++)
                    canvas.DrawText(lines[li], bx + padX, by + padY + lineH * (2f + li), valPaint);
            }
        }

        /// <summary>One line per quantity of the shown results its registry entry prints on probe pins ("E  12.5 lx").</summary>
        List<string> ProbeLines(ProbePin p)
        {
            var lines = new List<string>();
            var quantities = JobOutput?.Quantities;
            if (quantities == null || p.Values == null) return lines;
            for (int k = 0; k < quantities.Count && k < p.Values.Length; k++)
            {
                if (!QuantityRegistry.IsRegistered(quantities[k])) continue;
                QuantityInfo info = QuantityRegistry.Get(quantities[k]);
                if (info.ShowInProbe) lines.Add(info.Key + "  " + info.FormatWithUnit(p.Values[k]));
            }
            return lines;
        }
    }
}
