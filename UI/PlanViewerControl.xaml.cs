using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;
using LightCalcs.Domain;
using LightCalcs.UI.ViewModels;
using LightCalcs.Visualization;

namespace LightCalcs.UI
{
    /// <summary>
    /// Real-time 2D results viewer.
    ///
    /// Renders boundary walls, picked element symbols and a heatmap of a result quantity onto a
    /// SkiaSharp surface that WPF GPU-composites via DirectX.
    ///
    /// LOD progression: when new results arrive the heatmap is first drawn at
    /// 4× block size (coarse, instant), then sharpened to 2× after ~350 ms,
    /// and to native grid resolution after ~700 ms — giving a "focus-in" feel.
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
        // ── Heatmap colours: red (low) → green (high) ──
        // Gradient stops and interpolation live in HeatmapMath so the headless
        // harness renders exactly the same colours.
        // Legacy discrete palette used only for the legend swatches
        static readonly SKColor[] HeatColors = HeatmapMath.ViewerLegendColors()
            .Select(c => new SKColor(c.R, c.G, c.B))
            .ToArray();

        static readonly SKColor LuminaireFill    = new SKColor(0x40, 0x90, 0xFF);
        static readonly SKColor LuminaireRing    = new SKColor(0x80, 0xB8, 0xFF);
        static readonly SKColor DirColor       = new SKColor(0xFF, 0xFF, 0x60, 200);

        // ── Canvas colours: follow the window's appearance (Viewer.* keys in the palettes) ──
        SKColor BgColor      = new SKColor(0x1A, 0x1A, 0x1C);
        SKColor WallColor    = new SKColor(0xAE, 0xB9, 0xC6);
        SKColor LegendBg     = new SKColor(0x24, 0x24, 0x27, 0xE0);
        SKColor TextBright   = new SKColor(0xF2, 0xF2, 0xF5);
        SKColor TextMid      = new SKColor(0xA8, 0xA8, 0xB0);
        SKColor TextDim      = new SKColor(0x6A, 0x6A, 0x72);
        SKColor AccentColor  = new SKColor(0x0A, 0x84, 0xFF);
        SKColor PassColor    = new SKColor(0x32, 0xD7, 0x4B);
        SKColor FailColor    = new SKColor(0xFF, 0x69, 0x61);

        // ── View transform ─────────────────────────────────────────────────
        float _panX, _panY;
        float _zoom = 50f;          // pixels per world-metre
        bool  _fitPending = true;   // set whenever geometry/results change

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
        public Action<int, double> OnLuminaireRotated { get; set; }

        // ── LOD state ──────────────────────────────────────────────────────
        // lodStep = 4 → sample every 4th receiver, draw 4× blocks (coarse)
        // lodStep = 2 → every 2nd receiver, 2× blocks
        // lodStep = 1 → all receivers, exact grid spacing (full HD)
        int             _lodStep = 1;
        DispatcherTimer _lodTimer;

        // ── Flattened geometry caches ──────────────────────────────────────
        readonly List<WallSegment2D>   _walls    = new List<WallSegment2D>();
        // Group of each entry in _walls (same index), for the wall info card
        readonly List<WallLineGroupViewModel> _wallOwners = new List<WallLineGroupViewModel>();
        readonly List<LuminaireInstance> _luminaires = new List<LuminaireInstance>();

        // Luminaires whose horizontal aim affects the calculation (wall-mounted only):
        // only these show an aim line and can be rotated by dragging.
        readonly HashSet<LuminaireInstance> _aimableLuminaires = new HashSet<LuminaireInstance>();
        readonly List<LuminaireGroupViewModel> _luminaireGroupSubscriptions = new List<LuminaireGroupViewModel>();

        // ── Heatmap bitmap cache ───────────────────────────────────────────
        SKBitmap          _heatBitmap;
        CalculationJobOutput _heatBitmapSource;
        ResultQuantity _heatBitmapMode;
        SKRect            _heatWorldRect;
        double            _heatMinVal, _heatMaxVal;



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
                new PropertyMetadata(null, (d, _) =>
                {
                    var c = (PlanViewerControl)d;
                    c._fitPending = true;
                    c._animateNextFit = true;
                    c.RefreshPinValues();
                    c.StartLodProgression();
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
                    (d, _) => ((PlanViewerControl)d).Refresh()));

        public static readonly DependencyProperty GridSpacingProperty =
            DependencyProperty.Register(nameof(GridSpacing), typeof(double),
                typeof(PlanViewerControl),
                new PropertyMetadata(1.0,
                    (d, _) => ((PlanViewerControl)d).Refresh()));

        public static readonly DependencyProperty ZonesProperty =
            DependencyProperty.Register(nameof(Zones), typeof(List<Report.FigureZone>),
                typeof(PlanViewerControl),
                new PropertyMetadata(null, (d, _) => ((PlanViewerControl)d).Refresh()));

        // CLR wrappers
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
        }

        /// <summary>
        /// Re-reads the canvas colours from the active palette (dark, light or high contrast) and redraws.
        /// Call after the window's theme changes; the WPF parts follow on their own through DynamicResource.
        /// </summary>
        public void ApplyAppearance()
        {
            BgColor    = ResourceColor("Viewer.Canvas", BgColor);
            WallColor  = ResourceColor("Viewer.Wall", WallColor);
            LegendBg   = ResourceColor("Viewer.Panel", LegendBg);
            TextBright = ResourceColor("Viewer.Text", TextBright);
            TextMid    = ResourceColor("Viewer.TextSecondary", TextMid);
            TextDim    = ResourceColor("Viewer.TextTertiary", TextDim);
            AccentColor = ResourceColor("Accent", AccentColor);
            PassColor  = ResourceColor("Status.Ok", PassColor);
            FailColor  = ResourceColor("Status.Error", FailColor);
            UpdateProbeBtn();
            Refresh();
        }

        SKColor ResourceColor(string key, SKColor fallback)
        {
            object res = TryFindResource(key);
            if (res is Color c) return new SKColor(c.R, c.G, c.B, c.A);
            if (res is SolidColorBrush b) return new SKColor(b.Color.R, b.Color.G, b.Color.B, b.Color.A);
            return fallback;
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
                    if (JobInputBuilder.IsAimAdjustable(svm.Mounting))
                        foreach (var inst in svm.GetGroup().Instances)
                            _aimableLuminaires.Add(inst);
                }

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

        // Mounting changes (ceiling → wall-mounted) change which elements can be aimed; types that are not used are not drawn
        void OnLuminaireGroupPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(LuminaireGroupViewModel.Mounting) && e.PropertyName != nameof(LuminaireGroupViewModel.IsUsed)) return;
            RebuildGeometry();
            Refresh();
        }

        // ── LOD progression ────────────────────────────────────────────────
        void StartLodProgression()
        {
            _lodTimer?.Stop();
            _lodStep = 4;
            Refresh();

            int phase = 0;
            _lodTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _lodTimer.Tick += (_, __) =>
            {
                phase++;
                if (phase == 1)
                {
                    _lodStep = 2;
                    Refresh();
                }
                else
                {
                    _lodStep = 1;
                    Refresh();
                    _lodTimer.Stop();
                }
            };
            _lodTimer.Start();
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
        }

        // Animates from the current view to the fitted one (the user sees where the content went).
        void StartFitAnimation(float canvasW, float canvasH)
        {
            _fitPending = false;
            if (!ComputeFit(canvasW, canvasH, out _toCx, out _toCy, out _toZoom)) return;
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

            foreach (var w in _walls)
            {
                pts.Add(((float)w.Start.X, (float)w.Start.Y));
                pts.Add(((float)w.End.X,   (float)w.End.Y));
            }
            foreach (var s in _luminaires)
                pts.Add(((float)s.Position.X, (float)s.Position.Y));

            if (JobOutput != null)
                foreach (var r in JobOutput.Results)
                    pts.Add(((float)r.Position.X, (float)r.Position.Y));

            if (pts.Count == 0) return false;

            float xMin = pts.Min(p => p.x), xMax = pts.Max(p => p.x);
            float yMin = pts.Min(p => p.y), yMax = pts.Max(p => p.y);
            float bw = Math.Max(xMax - xMin, 0.1f);
            float bh = Math.Max(yMax - yMin, 0.1f);

            const float pad = 64f;
            zoom = Math.Min((canvasW - 2f * pad) / bw, (canvasH - 2f * pad) / bh);
            zoom = Math.Max(zoom, 1f);

            cx = (xMin + xMax) * 0.5f;
            cy = (yMin + yMax) * 0.5f;
            return true;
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

            bool hasContent = _walls.Count > 0 || _luminaires.Count > 0 ||
                              (JobOutput != null && JobOutput.Results.Count > 0);

            if (_fitPending && w > 0 && h > 0)
            {
                // The first view appears in place; later fits move there so the change is easy to follow.
                if (_animateNextFit && _hasView && hasContent && !ThemeManager.ReducedMotion) StartFitAnimation(w, h);
                else FitView(w, h);
                _animateNextFit = false;
            }

            canvas.Clear(BgColor);

            if (!hasContent)
            {
                DrawEmptyMessage(canvas, w, h);
                return;
            }
            _hasView = true;

            // ── World-space layer ─────────────────────────────────────────
            // Transform: screenX = worldX * _zoom + _panX
            //            screenY = -worldY * _zoom + _panY   (Y axis flipped)
            canvas.Save();
            canvas.Translate(_panX, _panY);
            canvas.Scale(_zoom, -_zoom);

            DrawHeatmap(canvas);
            DrawContours(canvas);
            DrawWalls(canvas);
            DrawZones(canvas);
            DrawLuminaires(canvas);
            DrawPinMarkers(canvas);

            canvas.Restore();

            // ── Screen-space overlays ─────────────────────────────────────
            DrawLegend(canvas, w, h);
            DrawLodBadge(canvas, w, h);
            DrawScaleBar(canvas, w, h);
            DrawContourLabels(canvas);
            DrawZoneLabels(canvas, w);
            DrawPinLabels(canvas, w, h);
            DrawAimHint(canvas);
            PositionWallCard();
        }

        // ── Heatmap ────────────────────────────────────────────────────────
        void DrawHeatmap(SKCanvas canvas)
        {
            if (JobOutput == null || JobOutput.Results.Count == 0 || !JobOutput.Has(Mode))
            {
                // No results (a new area), or none for this quantity: nothing to draw (and no stale legend)
                _heatBitmap?.Dispose();
                _heatBitmap = null;
                _heatBitmapSource = null;
                return;
            }

            // Rebuild bitmap only when the output or mode changes.
            if (_heatBitmap == null ||
                !ReferenceEquals(_heatBitmapSource, JobOutput) ||
                _heatBitmapMode != Mode)
            {
                var results = JobOutput.Results;
                double[] vals = JobOutput.ValuesOf(Mode);

                (_heatMinVal, _heatMaxVal) = HeatmapMath.ComputeViewerRange(vals, Mode);

                _heatBitmap?.Dispose();
                // Spacing comes from the results themselves, not the live Grid Spacing field,
                // so editing that field after a run can't scramble the bitmap.
                double spacing = HeatmapMath.ViewerGridSpacing(results);
                _heatBitmap       = BuildHeatmapBitmap(results, vals, _heatMinVal, _heatMaxVal - _heatMinVal, spacing, out _heatWorldRect);
                _heatBitmapSource = JobOutput;
                _heatBitmapMode   = Mode;
            }

            if (_heatBitmap == null) return;

            // Bilinear filtering gives smooth zoom-independent interpolation
            // between grid cells — no blur needed, no zoom-dependent artefacts.
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium };
            canvas.DrawBitmap(_heatBitmap, _heatWorldRect, paint);
        }

        static SKBitmap BuildHeatmapBitmap(
            List<ReceiverResult> results, double[] vals,
            double minVal, double range, double spacing, out SKRect worldRect)
        {
            HeatmapGrid grid = HeatmapMath.BuildViewerGrid(results, vals, minVal, range, spacing);
            if (grid == null) { worldRect = SKRect.Empty; return null; }

            var bmp = new SKBitmap(grid.Cols, grid.Rows, SKColorType.Bgra8888, SKAlphaType.Premul);
            bmp.Erase(SKColors.Transparent);

            for (int row = 0; row < grid.Rows; row++)
            {
                for (int col = 0; col < grid.Cols; col++)
                {
                    int idx = row * grid.Cols + col;
                    if (!grid.Filled[idx]) continue;
                    Rgba c = grid.Pixels[idx];
                    bmp.SetPixel(col, row, new SKColor(c.R, c.G, c.B, c.A));
                }
            }

            worldRect = new SKRect(
                (float)grid.WorldLeft, (float)grid.WorldBottom,
                (float)grid.WorldRight, (float)grid.WorldTop);
            return bmp;
        }

        // ── Walls ──────────────────────────────────────────────────────────
        void DrawWalls(SKCanvas canvas)
        {
            if (_walls.Count == 0) return;

            // Keep stroke at a constant 2 screen-pixels regardless of zoom
            float sw = 2f / _zoom;

            using var paint = new SKPaint
            {
                Color       = WallColor,
                StrokeWidth = sw,
                Style       = SKPaintStyle.Stroke,
                IsAntialias = true,
                StrokeCap   = SKStrokeCap.Round,
            };

            foreach (var w in _walls)
                canvas.DrawLine(
                    (float)w.Start.X, (float)w.Start.Y,
                    (float)w.End.X,   (float)w.End.Y,
                    paint);

            // Wall shown in the info card: its whole group in the accent colour, the clicked segment stronger
            if (_selWall == null) return;
            paint.Color       = AccentColor.WithAlpha(0xB0);
            paint.StrokeWidth = 3f * PixelScale / _zoom;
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

        // The evaluated part's outline in the verdict's colour (on a dark or light edge, so it shows on the heatmap),
        // the centre line dashed and the place of the lowest value as a square
        void DrawZones(SKCanvas canvas)
        {
            if (Zones == null) return;
            float px = PixelScale / _zoom;
            foreach (Report.FigureZone z in Zones)
            {
                SKColor color = ZoneColor(z.Outcome);
                using var edge = new SKPaint { Color = BgColor.WithAlpha(0xC0), StrokeWidth = 5f * px, Style = SKPaintStyle.Stroke, IsAntialias = true };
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
            using var text = new SKPaint { TextSize = 11f * PixelScale, IsAntialias = true, Typeface = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default };
            using var bg = new SKPaint { Color = LegendBg, IsAntialias = true };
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
                canvas.DrawText(label, box.Left + pad, box.MidY + text.TextSize * 0.35f, text);
            }
        }

        // ── Luminaire symbols ────────────────────────────────────────────────
        void DrawLuminaires(SKCanvas canvas)
        {
            if (_luminaires.Count == 0) return;

            // Radius: 8 screen-pixels, minimum 0.25 m in world space
            float radius = Math.Max(0.25f, 8f / _zoom);
            float sw     = 1.5f / _zoom;

            using var fill   = new SKPaint { Color = LuminaireFill.WithAlpha(200), Style = SKPaintStyle.Fill, IsAntialias = true };
            using var ring   = new SKPaint { Color = LuminaireRing,   StrokeWidth = sw, Style = SKPaintStyle.Stroke, IsAntialias = true };
            using var dir    = new SKPaint { Color = DirColor,       StrokeWidth = sw, Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeCap = SKStrokeCap.Round };

            foreach (var s in _luminaires)
            {
                float sx = (float)s.Position.X;
                float sy = (float)s.Position.Y;

                // Project FacingDirection to XY plane for direction indicator
                float dx = (float)s.FacingDirection.X;
                float dy = (float)s.FacingDirection.Y;
                float hLen = (float)Math.Sqrt(dx * dx + dy * dy);

                if (hLen > 0.15f && _aimableLuminaires.Contains(s))
                {
                    // Scale the indicator to 2.5× the symbol radius
                    float scale = radius * 2.5f / hLen;
                    canvas.DrawLine(sx, sy, sx + dx * scale, sy + dy * scale, dir);
                }

                canvas.DrawCircle(sx, sy, radius, fill);
                canvas.DrawCircle(sx, sy, radius, ring);

                // Aimable luminaire under the cursor or being dragged: a halo says it can be grabbed
                if (s == _hoverLum || s == _rotatingLum)
                {
                    using var halo = new SKPaint { Color = DirColor, StrokeWidth = 2f * sw, Style = SKPaintStyle.Stroke, IsAntialias = true };
                    canvas.DrawCircle(sx, sy, radius * 1.7f, halo);
                }

                // Draw the group label (A/B) centered on the luminaire icon
                if (!string.IsNullOrEmpty(s.Group))
                {
                    canvas.Save();
                    canvas.Translate(sx, sy);
                    // Undo the world-space zoom and Y-flip so text renders upright at screen-pixel size
                    canvas.Scale(1f / _zoom, -1f / _zoom);
                    float fontSize = 9f;
                    using var labelPaint = new SKPaint
                    {
                        Color       = SKColors.White,
                        TextSize    = fontSize,
                        IsAntialias = true,
                        TextAlign   = SKTextAlign.Center,
                        Typeface    = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default,
                        FakeBoldText = true
                    };
                    canvas.DrawText(s.Group, 0f, fontSize * 0.35f, labelPaint);
                    canvas.Restore();
                }
            }
        }

        // ── Rotation hint (screen-space): "Drag to rotate" on hover, the live angle while dragging ──
        void DrawAimHint(SKCanvas canvas)
        {
            LuminaireInstance s = _rotatingLum ?? _hoverLum;
            if (s == null) return;

            string text = _rotatingLum != null
                ? $"{(Math.Atan2(s.FacingDirection.Y, s.FacingDirection.X) * 180.0 / Math.PI + 360.0) % 360.0:F0}°"
                : "Drag to rotate";
            float sx =  (float)s.Position.X * _zoom + _panX;
            float sy = -(float)s.Position.Y * _zoom + _panY;
            float r  = Math.Max(0.25f * _zoom, 8f) * 1.7f;

            using var tf = new SKPaint
            {
                Color       = TextBright,
                TextSize    = 11f * PixelScale,
                IsAntialias = true,
                Typeface    = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default,
            };
            using var bg = new SKPaint { Color = LegendBg, Style = SKPaintStyle.Fill, IsAntialias = true };
            float tw = tf.MeasureText(text);
            float padX = 6f * PixelScale, h = 18f * PixelScale;
            float bx = sx + r + 4f * PixelScale;
            float by = sy - h * 0.5f;
            canvas.DrawRoundRect(bx, by, tw + 2 * padX, h, h * 0.5f, h * 0.5f, bg);
            canvas.DrawText(text, bx + padX, by + h * 0.5f + tf.TextSize * 0.35f, tf);
        }

        // ── Colour legend (screen-space) ───────────────────────────────────
        void DrawLegend(SKCanvas canvas, float cw, float ch)
        {
            if (_heatBitmap == null) return;  // nothing rendered yet

            QuantityInfo info = QuantityRegistry.Get(Mode);

            // Use the same range that was used to build the heatmap bitmap
            double minVal = _heatMinVal;
            double maxVal = _heatMaxVal;

            const float swW  = 16f;
            const float swH  = 18f;
            const float gap  = 2f;
            const float pad  = 8f;
            const float txtX = swW + 6f;
            using var header = new SKPaint
            {
                Color       = TextMid,
                TextSize    = 10f,
                IsAntialias = true,
                Typeface    = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default,
            };
            // Synthetic test data says so in the legend, on as many lines as it needs
            string[] title = info.IsSyntheticTestData
                ? info.LegendTitle.Split(new[] { " – " }, StringSplitOptions.RemoveEmptyEntries)
                : new[] { info.LegendTitle };
            float titleH  = 14f * title.Length;
            float panelW  = 108f;
            foreach (string line in title) panelW = Math.Max(panelW, header.MeasureText(line));
            float totalH  = (swH + gap) * HeatColors.Length + pad + titleH - 14f;
            float ox      = cw - panelW - 6f;
            float oy      = 10f;

            using var bg = new SKPaint { Color = LegendBg, Style = SKPaintStyle.Fill };
            canvas.DrawRoundRect(ox - pad, oy - pad, panelW + pad * 2f, totalH + pad, 4f, 4f, bg);

            using var swatch = new SKPaint { Style = SKPaintStyle.Fill };
            using var tf = new SKPaint
            {
                Color      = TextBright,
                TextSize   = 10f,
                IsAntialias = true,
                Typeface   = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default,
            };
            if (info.IsSyntheticTestData) header.Color = TextBright;
            for (int li = 0; li < title.Length; li++)
                canvas.DrawText(title[li], ox, oy + 1f + 14f * li, header);

            float rowStart = oy + titleH;
            // Draw bands from high (top) to low (bottom) so the legend reads max→min top-down
            for (int i = HeatColors.Length - 1; i >= 0; i--)
            {
                int row = HeatColors.Length - 1 - i;
                float sy = rowStart + row * (swH + gap);

                swatch.Color = HeatColors[i];
                canvas.DrawRect(ox, sy, swW, swH, swatch);

                double lo = minVal + (maxVal - minVal) * i       / HeatColors.Length;
                double hi = minVal + (maxVal - minVal) * (i + 1) / HeatColors.Length;
                string label = HeatmapMath.ViewerLegendLabel(lo, hi, info);
                canvas.DrawText(label, ox + txtX, sy + swH - 4f, tf);
            }
        }

        // ── LOD quality badge ──────────────────────────────────────────────
        void DrawLodBadge(SKCanvas canvas, float cw, float ch)
        {
            if (JobOutput == null || JobOutput.Results.Count == 0) return;

            string label = _lodStep == 1 ? "HD" : _lodStep == 2 ? "▲HD" : "...";
            var color = _lodStep == 1
                ? new SKColor(0x40, 0xCC, 0x60)
                : new SKColor(0xFF, 0xA0, 0x40);

            using var paint = new SKPaint
            {
                Color      = color,
                TextSize   = 10f,
                IsAntialias = true,
                Typeface   = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default,
            };
            canvas.DrawText(label, 10f, ch - 8f, paint);
        }

        // ── Scale bar ──────────────────────────────────────────────────────
        void DrawScaleBar(SKCanvas canvas, float cw, float ch)
        {
            // Target bar: roughly 80 px wide → find nearest nice world distance
            float targetPx = 80f;
            float worldDist = targetPx / _zoom;

            // Round to a nice number
            float[] nice = { 0.1f, 0.25f, 0.5f, 1f, 2f, 5f, 10f, 20f, 50f, 100f };
            float barWorld = nice.OrderBy(n => Math.Abs(n - worldDist)).First();
            float barPx    = barWorld * _zoom;

            float bx = 10f;
            float by = ch - 22f;

            using var linePaint = new SKPaint
            {
                Color = TextMid,
                StrokeWidth = 1.5f,
                Style = SKPaintStyle.Stroke,
                IsAntialias = true,
            };
            using var textPaint = new SKPaint
            {
                Color      = TextMid,
                TextSize   = 9f,
                IsAntialias = true,
                Typeface   = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default,
            };

            // Horizontal line with end ticks
            canvas.DrawLine(bx, by, bx + barPx, by, linePaint);
            canvas.DrawLine(bx, by - 3f, bx, by + 3f, linePaint);
            canvas.DrawLine(bx + barPx, by - 3f, bx + barPx, by + 3f, linePaint);

            string label = barWorld >= 1f ? $"{barWorld:F0} m" : $"{barWorld * 100f:F0} cm";
            canvas.DrawText(label, bx + barPx * 0.5f - 12f, by - 5f, textPaint);
        }

        // ── Empty state message ────────────────────────────────────────────
        void DrawEmptyMessage(SKCanvas canvas, float cw, float ch)
        {
            using var primary = new SKPaint
            {
                Color      = TextMid,
                TextSize   = 13f,
                IsAntialias = true,
                Typeface   = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default,
                TextAlign  = SKTextAlign.Center,
            };
            using var hint = primary.Clone();
            hint.TextSize = 10f;
            hint.Color    = TextDim;

            canvas.DrawText("Select boundary lines or pick luminaires",     cw * 0.5f, ch * 0.5f - 12f, primary);
            canvas.DrawText("to see the 2D scene, then run the calculation.",    cw * 0.5f, ch * 0.5f + 6f,  primary);
            canvas.DrawText("Pan: left-drag  ·  Zoom: scroll wheel",      cw * 0.5f, ch * 0.5f + 26f, hint);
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
                if (turned > 0.5) OnLuminaireRotated?.Invoke(_rotatingLum.ElementId, angleDeg);
                else _rotatingLum.FacingDirection = _rotateStartFacing;
                _rotatingLum = null;
                SkCanvas.ReleaseMouseCapture();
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
            _fitPending = true;
            _animateNextFit = true;
            Refresh();
        }

        // ── Probe button ───────────────────────────────────────────────────
        // ── Contour lines ──────────────────────────────────────────────────
        bool _showContours;
        List<Report.FigureIsoline> _contours;
        CalculationJobOutput _contoursSource;
        ResultQuantity _contoursMode;

        void ContoursBtn_Click(object sender, RoutedEventArgs e)
        {
            _showContours = !_showContours;
            if (TryFindResource(_showContours ? "ViewerTool.Active" : "ViewerTool") is Style style)
                ContoursBtn.Style = style;
            ContoursBtn.ToolTip = _showContours
                ? "Contour lines are on. Click to hide them."
                : "Contour lines: isolines (lines of equal value) on the heatmap";
            Refresh();
        }

        /// <summary>The same contour lines as the report's plans (per room, round levels of the colour range).</summary>
        void DrawContours(SKCanvas canvas)
        {
            if (!_showContours || _heatBitmap == null || JobOutput == null || JobOutput.Results.Count == 0) return;
            if (_contours == null || !ReferenceEquals(_contoursSource, JobOutput) || _contoursMode != Mode)
            {
                var results = JobOutput.Results;
                double[] vals = JobOutput.ValuesOf(Mode);
                HeatmapGrid grid = HeatmapMath.BuildViewerGrid(results, vals, _heatMinVal, _heatMaxVal - _heatMinVal,
                    HeatmapMath.ViewerGridSpacing(results));
                _contours = Report.PlanFigureBuilder.Isolines(grid, JobOutput, Mode, _heatMinVal, _heatMaxVal);
                _contoursSource = JobOutput;
                _contoursMode = Mode;
            }
            using var paint = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.2f * PixelScale / _zoom,
                Color = new SKColor(0, 0, 0, 160),
                IsAntialias = true
            };
            foreach (var iso in _contours)
                foreach (var line in iso.Lines)
                {
                    if (line.Count < 2) continue;
                    using var path = new SKPath();
                    path.MoveTo((float)line[0].X, (float)line[0].Y);
                    for (int i = 1; i < line.Count; i++) path.LineTo((float)line[i].X, (float)line[i].Y);
                    canvas.DrawPath(path, paint);
                }
        }

        /// <summary>Each level's value at the middle of its longest line, in screen space.</summary>
        void DrawContourLabels(SKCanvas canvas)
        {
            if (!_showContours || _contours == null || _heatBitmap == null) return;
            using var text = new SKPaint
            {
                Color = new SKColor(0x10, 0x10, 0x10),
                TextSize = 11f * PixelScale,
                IsAntialias = true,
                Typeface = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? SKTypeface.Default
            };
            using var halo = text.Clone();
            halo.Color = new SKColor(0xFF, 0xFF, 0xFF, 220);
            halo.Style = SKPaintStyle.Stroke;
            halo.StrokeWidth = 3f * PixelScale;
            foreach (var iso in _contours)
            {
                List<Vec2> longest = null;
                double best = 0;
                foreach (var line in iso.Lines)
                {
                    double len = 0;
                    for (int i = 1; i < line.Count; i++) len += Vec2.Distance(line[i - 1], line[i]);
                    if (len > best) { best = len; longest = line; }
                }
                if (longest == null || best * _zoom < 60 * PixelScale) continue;
                Vec2 mid = longest[longest.Count / 2];
                float sx = (float)mid.X * _zoom + _panX, sy = -(float)mid.Y * _zoom + _panY;
                float tw = text.MeasureText(iso.Label);
                canvas.DrawText(iso.Label, sx - tw / 2, sy + 4f * PixelScale, halo);
                canvas.DrawText(iso.Label, sx - tw / 2, sy + 4f * PixelScale, text);
            }
        }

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
            ProbeBtn.ToolTip = _probeMode
                ? "Probe is on: click the plan to pin a reading. Click here to turn it off."
                : "Probe: click the plan to pin a reading";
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

            WallCardTitle.Text = string.IsNullOrWhiteSpace(g.LineStyleName) ? "Wall" : g.LineStyleName;
            WallCardTitle.ToolTip = WallCardTitle.Text;
            WallCardSubtitle.Text = g.UserEdited == false ? "Wall group · type estimated" : "Wall group";
            WallCardType.Text = type.DisplayName;
            WallCardHeight.Text = g.HeightM > 0 ? $"{g.HeightM:F2} m (low wall)" : "Full height";

            if (_selSeg != null)
            {
                string thick = _selSeg.ThicknessM > 0 ? $"{_selSeg.ThicknessM * 1000.0:F0} mm thick" : "thickness not set";
                WallCardSegment.Text = $"{_selSeg.Length:F2} m long · {thick}";
            }
            else WallCardSegment.Text = "—";

            int count = g.Segments.Count > 0 ? g.Segments.Count : g.SegmentCount;
            double total = g.TotalLengthM > 0 ? g.TotalLengthM : g.Segments.Sum(s => s.Length);
            WallCardGroup.Text = $"{count} segment{(count == 1 ? "" : "s")} · {total:F1} m";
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
            using var typeface = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default;
            using var bgPaint   = new SKPaint { Color = new SKColor(0x12, 0x12, 0x12, 0xEE), Style = SKPaintStyle.Fill };
            using var brdPaint  = new SKPaint { Color = new SKColor(0xFF, 0xE0, 0x40, 0xB0), StrokeWidth = 1f, Style = SKPaintStyle.Stroke, IsAntialias = true };
            using var stemPaint = new SKPaint { Color = new SKColor(0xFF, 0xE0, 0x40, 0x80), StrokeWidth = 1f, Style = SKPaintStyle.Stroke, IsAntialias = true };
            using var hdrPaint  = new SKPaint { Color = new SKColor(0xFF, 0xE0, 0x40), TextSize = 10f, Typeface = typeface, IsAntialias = true };
            using var valPaint  = new SKPaint { Color = new SKColor(0xCC, 0xCC, 0xCC), TextSize = 9.5f, Typeface = typeface, IsAntialias = true };

            const float lineH = 13f;
            const float padX  = 6f;
            const float padY  = 4f;

            foreach (var p in _probePins)
            {
                float sx =  p.WorldX * _zoom + _panX;
                float sy = -p.WorldY * _zoom + _panY;

                string header = $"Pin {p.Index}";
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
