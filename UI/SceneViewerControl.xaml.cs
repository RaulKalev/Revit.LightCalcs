using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Rendering;
using LightCalcs.Report;
using LightCalcs.Visualization;
using LightCalcs.UI.Language;
using LightCalcs.UI.Shortcuts;

namespace LightCalcs.UI
{
    /// <summary>
    /// The shown calculation in three dimensions: the light on floors, walls and ceilings, as it looks or in false colours.
    /// The light on the surfaces is calculated from the job's saved input when the view is first shown
    /// (<see cref="SurfaceSceneBuilder"/>); the graphics card draws it (<see cref="Direct3DView"/>), so only the camera changes
    /// while one moves. Pictures for a file or the report are drawn by <see cref="SceneRenderer"/> in the same colours.
    /// Furniture, doors and windows come from the model in Revit (<see cref="SceneFurnisher"/>): only to be seen.
    ///
    /// In false colours it looks as in DIALux evo: the same colours on every surface, and the calculation surface with its
    /// isolines lying in the room (<see cref="ScenePlane"/>), above a scale shared with the plan (<see cref="ColourScaleBar"/>).
    ///
    /// The mouse works as in Revit's 3D view: the wheel goes to the cursor, middle-drag moves, Shift and middle-drag turns, Ctrl and
    /// middle-drag goes closer, a double-click with the wheel shows everything. As Revit turns about what is selected, this turns about
    /// what was clicked last. Double-click a floor to stand there: then turning is looking around, and the wheel walks.
    /// The camera button makes a photorealistic picture of the same view with the building in Revit (<see cref="PhotoRenderer"/>); it stays
    /// until the view moves.
    /// Keys: ZF, ZE, ZA (as in Revit) or Home show everything, arrows turn, + and - go closer and back.
    /// </summary>
    public partial class SceneViewerControl : UserControl
    {
        SurfaceScene _scene;                 // with the furniture, when it is shown
        SurfaceScene _bare;                  // the calculated surfaces alone
        CalculationJobInput _input;          // the job the scene was made from
        SceneCamera _camera;
        Func<SurfaceScene, double, SceneCamera> _whole;   // makes the view of everything again for another window size, until the user moves it
        SceneShading _shading = SceneShading.Light;
        ScenePlane _plane;                   // the calculation surfaces with their isolines
        FalseColourScale _scale = FalseColourScale.Standard;
        bool _withPlane = true;

        /// <summary>What is behind the rooms: the appearance's background, as behind the plan.</summary>
        Color Back => (TryFindResource("Viewer.CanvasBrush") as SolidColorBrush)?.Color ?? Color.FromRgb(0x54, 0x54, 0x54);
        int _insideRoom = -1;

        string _sceneJob = "";               // the job the scene, or the message about it, belongs to
        string _sceneArea = "";              // the camera stays when the same area is calculated again
        CancellationTokenSource _loading;

        readonly Direct3DView _card = new Direct3DView { Visibility = Visibility.Hidden };
        bool _hasModels, _isClosed;
        int _version;                        // counts what changes the triangles

        bool _withFurniture = true;
        PhotoModel _model;                   // the furniture last read, for the rooms and luminaires in _modelKey
        string _modelKey = "";
        int _reading;                        // counts the readings of the model: only the last one counts
        bool _isReading;
        string _furnitureProblem = "";

        // How smoothly the view moved, for the log
        readonly DispatcherTimer _rest = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        readonly System.Diagnostics.Stopwatch _moving = new System.Diagnostics.Stopwatch();
        readonly List<double> _frameTimes = new List<double>();
        double _lastFrame;

        SKBitmap _photo;                     // shown instead of the 3D view until something moves
        string _photoText = "";
        PhotoRecord _photoRecord;            // the shown picture's saved file; null when it could not be saved
        CancellationTokenSource _photoWork;

        Point _last;                         // where the mouse is
        bool _isHeld;                        // the wheel is down
        double _depth;                       // how far ahead lies what the hand took hold of
        Vec3? _pivot;                        // what the view turns about; null = its middle
        DateTime _keyZ;                      // when Z was pressed, the first of two keys

        public static readonly DependencyProperty JobOutputProperty = DependencyProperty.Register(nameof(JobOutput), typeof(CalculationJobOutput),
            typeof(SceneViewerControl), new PropertyMetadata(null, (d, e) => ((SceneViewerControl)d).Load()));

        public CalculationJobOutput JobOutput
        {
            get => (CalculationJobOutput)GetValue(JobOutputProperty);
            set => SetValue(JobOutputProperty, value);
        }

        public static readonly DependencyProperty ShownRoomProperty = DependencyProperty.Register(nameof(ShownRoom), typeof(RoomPolygon),
            typeof(SceneViewerControl), new PropertyMetadata(null, (d, e) =>
            {
                var c = (SceneViewerControl)d;
                if (c._scene != null) c.LookAtWhole(c.FirstView); else c._camera = null;
            }));

        /// <summary>The room the view goes to; null for the whole area.</summary>
        public RoomPolygon ShownRoom
        {
            get => (RoomPolygon)GetValue(ShownRoomProperty);
            set => SetValue(ShownRoomProperty, value);
        }

        /// <summary>Called with a finished PNG and its caption when the user adds the view to the report; returns what to tell the user.</summary>
        public Func<byte[], string, string> OnPicture { get; set; }

        /// <summary>
        /// Reads the model between two corners (metres) with the given luminaires marked, all of it or for the 3D view only what
        /// the last argument wants; the task fails with a sentence for the user.
        /// </summary>
        public Func<CalculationJobInput, ICollection<string>, Vec3, Vec3, Func<Vec3, Vec3, bool>, Task<PhotoModel>> OnReadModel { get; set; }

        /// <summary>How photorealistic pictures are made on this computer.</summary>
        public PhotoSettings PhotoSettings { get; set; } = new PhotoSettings();

        /// <summary>The folder a new photorealistic picture is saved to, asked before the project's first one; null when the user gave none.</summary>
        public Func<string> OnPhotoFolder { get; set; }

        /// <summary>Saves a finished picture: the project's key, the folder, the file, its extension and what it shows. Puts the path in the record.</summary>
        public Func<string, string, byte[], string, PhotoRecord, Task> OnKeepPhoto { get; set; }

        /// <summary>Called when the user adds a saved picture to the report; returns what to tell the user.</summary>
        public Func<PhotoRecord, string> OnUsePhoto { get; set; }

        /// <summary>The keys of the area's luminaires, also of those left out of the calculation, which are drawn grey and see-through.</summary>
        public Func<List<string>> OnListLuminaires { get; set; }

        /// <summary>The user moved a handle of the colour scale (false while it is still held).</summary>
        public Action<FalseColourScale, bool> OnScaleChanged { get; set; }

        /// <summary>The false colours run into each other instead of changing in steps.</summary>
        public bool IsSeamless
        {
            get => ScaleBar.IsSeamless;
            set { ScaleBar.ShowChoices(value, ScaleBar.IsLuminance, _scene?.HasReflections ?? false); MakeModels(); }
        }

        public SceneViewerControl()
        {
            InitializeComponent();
            IsVisibleChanged += (s, e) => Load();
            _rest.Tick += (s, e) => StopCounting();
            CardFrame.Child = _card;
            _card.Pressed += Press;
            _card.Moved += Move;
            _card.Released += () => _isHeld = false;
            _card.Left += Leave;
            _card.Wheeled += Wheel;
            _card.Failed += Say;
            SizeChanged += (s, e) => PlaceTools();
            SkCanvas.SizeChanged += (s, e) => FitWhole();
            SkCanvas.LostMouseCapture += (s, e) => _isHeld = false;
            Unloaded += (s, e) => { StopCounting(); _loading?.Cancel(); _photoWork?.Cancel(); };
            ScaleBar.ScaleChanged += (scale, isFinal) => { if (isFinal) ShowScale(scale); OnScaleChanged?.Invoke(scale, isFinal); };
            ScaleBar.ChoiceChanged += () => { DropPhoto(); UpdateTools(); MakeModels(); ShowReading(null); };
            ScaleBar.ShowChoices(false, false, false);
            Loaded += (s, e) => ApplyAppearance();
            UpdateTools();
        }

        /// <summary>Shows the false colours of another scale.</summary>
        public void ShowScale(FalseColourScale scale)
        {
            if (ReferenceEquals(scale, _scale)) return;
            _scale = scale;
            ScaleBar.Show(scale, "");
            if (_shading == SceneShading.FalseColours) MakeModels();
        }

        /// <summary>
        /// The window closes for good: stops what is under way and gives the graphics card back. Without this each closed window would
        /// keep its place on the card until Revit ends.
        /// </summary>
        public void Close()
        {
            if (_isClosed) return;
            _isClosed = true;
            StopCounting();
            _loading?.Cancel();
            _loading = null;
            _photoWork?.Cancel();
            _reading++;                                          // what is still being read or made is not shown
            _version++;
            _hasModels = false;
            int frames = _card.Frames;
            _card.Dispose();
            (Gallery.DataContext as IDisposable)?.Dispose();
            _scene = _bare = null;
            _plane = null;
            _input = null;
            _model = null;
            if (frames > 0) FileLogger.Log($"3D view closed after {frames} frames");
        }

        /// <summary>In a narrow view the tools go under the window's Plan / 3D switch, which is in the middle at the top.</summary>
        void PlaceTools()
        {
            const double edge = 10, switchHalf = 60, below = 54;
            ToolsFrame.Margin = new Thickness(edge, ToolsFrame.ActualWidth + 2 * edge + switchHalf > ActualWidth / 2 ? below : edge, edge, edge);
        }

        /// <summary>Call after the window's theme changes; the view itself looks the same in every appearance.</summary>
        public void ApplyAppearance()
        {
            _card.SetBackground(Back);
            SkCanvas.InvalidateVisual();
            UpdateTools();
        }

        // ------------------------------------------------------------------ the scene

        /// <summary>Calculates the scene of the shown job when the view is visible and does not have it yet.</summary>
        async void Load()
        {
            if (_isClosed) return;
            CalculationJobOutput output = JobOutput;
            string id = output != null && output.IsCompleted() && output.Has(ResultQuantity.Illuminance) ? output.JobId ?? "" : "";
            // A light scene is a view of its own
            string job = id.Length == 0 || output.SceneLevels == null ? id
                : id + "/" + string.Join(";", output.SceneLevels.OrderBy(l => l.Key, StringComparer.Ordinal).Select(l => FormattableString.Invariant($"{l.Key}={l.Value:0.###}")));
            if (job == _sceneJob && (_scene != null || _loading != null || job.Length == 0 && MessageText.Text.Length > 0)) return;
            _loading?.Cancel();
            _loading = null;
            SetScene(null);
            _sceneJob = job;
            if (job.Length == 0) { Say("Calculate the area to see it in 3D."); return; }
            if (!IsVisible) { _sceneJob = ""; return; }

            var cts = _loading = new CancellationTokenSource();
            Say("Calculating the light on the surfaces…");
            var progress = new Progress<double>(p => { if (_loading == cts) Say($"Calculating the light on the surfaces… {p * 100:0} %"); });
            string problem = null;
            SurfaceScene scene = null;
            CalculationJobInput input = null;
            ScenePlane plane = null;
            try
            {
                scene = await Task.Run(() =>
                {
                    input = JobSerializer.TryLoadInput(id);
                    if (input == null) throw new InvalidOperationException("The saved calculation is not on this computer. Calculate the area again.");
                    if (output.SceneLevels != null) input = LightScenes.Dimmed(input, output.SceneLevels);
                    SurfaceScene made = SurfaceSceneBuilder.ForJob(input, cts.Token, progress);
                    plane = ScenePlane.Of(made, PlanPicture.Of(output, ResultQuantity.Illuminance, null));
                    return made;
                });
            }
            catch (OperationCanceledException) { }
            catch (InvalidOperationException e) { problem = e.Message; }
            catch (Exception e)
            {
                FileLogger.Log($"3D view of {job} failed: {e}");
                problem = "The 3D view could not be made: " + e.Message;
            }
            if (_loading != cts) return;                 // another job is shown by now
            _loading = null;
            if (cts.IsCancellationRequested) { _sceneJob = ""; return; }
            if (scene == null) { Say(problem); return; }
            Say("");
            // The same place whichever lighting is shown: the camera stays when one changes between emergency and normal
            string area = string.IsNullOrEmpty(output.AreaId) ? id : output.AreaId;
            if (area != _sceneArea) _camera = null;
            _sceneArea = area;
            SetScene(scene, plane);
            _input = input;
            Furnish(false);
        }

        void SetScene(SurfaceScene scene, ScenePlane plane = null)
        {
            _scene = scene;
            _plane = plane;
            _input = null;
            _photoWork?.Cancel();
            DropPhoto();
            _bare = scene;
            _reading++;
            _isReading = false;
            _furnitureProblem = "";
            if (scene != null)
            {
                ScaleBar.ShowChoices(ScaleBar.IsSeamless, ScaleBar.IsLuminance, scene.HasReflections);
                if (_camera == null) { _insideRoom = -1; _whole = FirstView; _camera = _whole(scene, Aspect); }
                else if (_whole != null) _camera = _whole(scene, Aspect);
            }
            UpdateTools();
            ShowReading(null);
            MakeModels();
        }

        static SceneCamera Overview(SurfaceScene scene, double aspect) => SceneCamera.Overview(scene, aspect);

        /// <summary>The chosen room, or everything. Steeper than the whole: a neighbour's wall must not hide the floor.</summary>
        SceneCamera FirstView(SurfaceScene scene, double aspect)
        {
            int room = AreaMenu.IndexOf(scene.Rooms, ShownRoom);
            return room < 0 ? Overview(scene, aspect) : SceneCamera.Overview(scene, aspect, -65, room);
        }

        /// <summary>
        /// Everything stays in view when the window gets its size after the scene is there, or another one. A
        /// photorealistic picture keeps the view it was made from.
        /// </summary>
        void FitWhole()
        {
            if (_whole == null || _scene == null || _photo != null || _photoWork != null) return;
            _camera = _whole(_scene, Aspect);
            _card.Look(_camera);
        }

        void LookAtWhole(Func<SurfaceScene, double, SceneCamera> whole)
        {
            Look(whole(_scene, Aspect), -1);
            _whole = whole;
        }

        double Aspect => SkCanvas.ActualWidth > 1 && SkCanvas.ActualHeight > 1 ? SkCanvas.ActualWidth / SkCanvas.ActualHeight : 1.5;

        void Say(string text)
        {
            MessageText.Text = UiText.T(text ?? "");
            MessageText.Visibility = MessageText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowCard();
        }

        // ------------------------------------------------------------------ drawing

        /// <summary>The graphics card's window is there unless something else is to be seen in its place.</summary>
        void ShowCard() => _card.Visibility = _hasModels && _photo == null && MessageText.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;

        /// <summary>The view moved: the photorealistic picture is no longer of it.</summary>
        void Moved()
        {
            _whole = null;
            DropPhoto();
            if (!_moving.IsRunning) { _frameTimes.Clear(); _lastFrame = 0; _moving.Restart(); }
            _card.Look(_camera);
            double now = _moving.Elapsed.TotalMilliseconds;
            if (_lastFrame > 0) _frameTimes.Add(now - _lastFrame);
            _lastFrame = now;
            _rest.Stop();
            _rest.Start();
        }

        void StopCounting()
        {
            _rest.Stop();
            if (!_moving.IsRunning) return;
            _moving.Reset();
            if (_lastFrame < 1000 || _frameTimes.Count == 0) return;
            FileLogger.Log(string.Format(CultureInfo.InvariantCulture, "3D view moved for {0:0.0} s: {1:0} frames per second, longest frame {2:0} ms, {3} of {4} longer than 20 ms, {5} triangles, {6}x{7} pixels, {8}",
                _lastFrame / 1000, 1000 / _frameTimes.Average(), _frameTimes.Max(), _frameTimes.Count(t => t > 20), _frameTimes.Count, _card.Triangles, _card.PixelWidth, _card.PixelHeight, _card.Card));
        }

        SceneStyle StyleOf(int samples, Color background) => new SceneStyle
        {
            Shading = _shading, Scale = _scale, IsSeamless = ScaleBar.IsSeamless, IsLuminance = ScaleBar.IsLuminance, Plane = _withPlane ? _plane : null, Samples = samples,
            Background = new Rgba(background.R, background.G, background.B)
        };

        /// <summary>Makes the triangles of the shown scene in the shown colours; the old ones stay until then.</summary>
        async void MakeModels()
        {
            if (_isClosed) return;
            int version = ++_version;
            SurfaceScene scene = _scene;
            if (scene == null) { _hasModels = false; _card.Show(null); ShowCard(); return; }
            SceneStyle style = StyleOf(1, Colors.Black);
            try
            {
                List<SceneMesh> meshes = await Task.Run(() => SceneGeometry.Build(scene, style));
                if (version != _version) return;
                _card.Show(meshes);
                _hasModels = true;
                ShowCard();
                _card.Look(_camera);
            }
            catch (Exception e)
            {
                FileLogger.Log($"3D view could not be drawn: {e}");
                if (version == _version) Say("The 3D view could not be drawn: " + e.Message);
            }
        }

        static SKBitmap ToBitmap(SceneImage image)
        {
            var bmp = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
            Marshal.Copy(image.Bgra, 0, bmp.GetPixels(), image.Bgra.Length);
            bmp.NotifyPixelsChanged();
            return bmp;
        }

        void OnPaintSurface(object sender, SKPaintSurfaceEventArgs e)
        {
            SKCanvas canvas = e.Surface.Canvas;
            canvas.Clear(SKColors.Transparent);
            if (_photo != null)
            {
                canvas.Clear(new SKColor(Back.R, Back.G, Back.B));
                float k = Math.Min((float)e.Info.Width / _photo.Width, (float)e.Info.Height / _photo.Height), w = _photo.Width * k, h = _photo.Height * k;
                using (var paint = new SKPaint { FilterQuality = SKFilterQuality.High })
                    canvas.DrawBitmap(_photo, SKRect.Create((e.Info.Width - w) / 2, (e.Info.Height - h) / 2, w, h), paint);
            }
        }

        // ------------------------------------------------------------------ mouse and keys

        // The canvas has the mouse while a finished picture is on it, otherwise the graphics card's window
        void Canvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_scene != null) SkCanvas.CaptureMouse();
            Press(e.GetPosition(SkCanvas), e.ChangedButton, e.ClickCount == 2);
            e.Handled = true;
        }

        void Canvas_MouseMove(object sender, MouseEventArgs e) => Move(e.GetPosition(SkCanvas));

        void Canvas_MouseUp(object sender, MouseButtonEventArgs e) => SkCanvas.ReleaseMouseCapture();

        void Canvas_MouseLeave(object sender, MouseEventArgs e) => Leave();

        void Canvas_MouseWheel(object sender, MouseWheelEventArgs e) { Wheel(e.Delta); e.Handled = true; }

        void Press(Point p, MouseButton button, bool twice)
        {
            Focus();
            if (_scene == null) return;
            _last = p;
            if (button == MouseButton.Left)
            {
                if (twice) StandAt(p);
                else { _pivot = PointAt(p); ShowReading(p); }
                return;
            }
            if (button != MouseButton.Middle) return;
            if (twice) { LookAtWhole(Overview); return; }
            _isHeld = true;
            _depth = PointAt(p) is Vec3 at ? Vec3.Dot(at - _camera.Eye, _camera.Forward) : 0;
        }

        void Move(Point p)
        {
            double dx = p.X - _last.X, dy = p.Y - _last.Y, height = Math.Max(1, SkCanvas.ActualHeight);
            _last = p;
            if (_scene == null) return;
            if (!_isHeld) { ShowReading(p); return; }
            if (dx == 0 && dy == 0) return;
            // The keys count while one drags, as in Revit. What is seen turns with the hand; inside, the room does
            ModifierKeys keys = Keyboard.Modifiers;
            if ((keys & ModifierKeys.Shift) != 0)
            {
                if (_camera.IsInside) _camera.Turn(dx / height * _camera.FieldOfViewDeg, dy / height * _camera.FieldOfViewDeg);
                else _camera.Turn(-dx / height * 180, -dy / height * 180, _pivot);
            }
            else if ((keys & ModifierKeys.Control) != 0) _camera.Zoom(Math.Exp(dy / height * 3));
            else _camera.Pan(-dx / height, dy / height, _depth);
            Moved();
        }

        void Leave() { if (!_isHeld) ShowReading(null); }

        void Wheel(int delta)
        {
            if (_scene == null) return;
            Vec3 ray = _camera.Ray(_last.X, _last.Y, SkCanvas.ActualWidth, SkCanvas.ActualHeight);
            _camera.Zoom(Math.Pow(0.85, delta / 120.0), PointAt(_last) ?? _camera.Eye + ray * (_camera.IsInside ? 1 : _camera.OrbitM));
            Moved();
        }

        Vec3? PointAt(Point p) => SceneRenderer.PointAt(_scene, _camera, (int)Math.Max(1, SkCanvas.ActualWidth), (int)Math.Max(1, SkCanvas.ActualHeight), p.X, p.Y);

        /// <summary>The keys that turn and zoom the view, as the user set them; the main window gives its own.</summary>
        internal static ShortcutMap Shortcuts { get; set; } = new ShortcutMap();

        void Viewer_KeyDown(object sender, KeyEventArgs e)
        {
            if (_scene == null) return;
            // Revit's own ZF, ZE and ZA are always there, beside the keys the user can change
            bool plain = Keyboard.Modifiers == ModifierKeys.None, second = plain && (DateTime.UtcNow - _keyZ).TotalSeconds < 2;
            _keyZ = plain && e.Key == Key.Z ? DateTime.UtcNow : DateTime.MinValue;
            if (plain && e.Key == Key.Z) { e.Handled = true; return; }
            string action = second && (e.Key == Key.F || e.Key == Key.E || e.Key == Key.A) ? "SceneWhole" : Shortcuts.ActionOn(ShortcutKeys.Of(e), inScene: true);
            const double step = 5;
            switch (action)
            {
                case "SceneLeft": _camera.Turn(_camera.IsInside ? step : -step, 0, _pivot); break;
                case "SceneRight": _camera.Turn(_camera.IsInside ? -step : step, 0, _pivot); break;
                case "SceneUp": _camera.Turn(0, _camera.IsInside ? step : -step, _pivot); break;
                case "SceneDown": _camera.Turn(0, _camera.IsInside ? -step : step, _pivot); break;
                case "SceneCloser": _camera.Zoom(0.85); break;
                case "SceneFurther": _camera.Zoom(1 / 0.85); break;
                case "SceneWhole": LookAtWhole(Overview); e.Handled = true; return;
                default: return;
            }
            Moved();
            e.Handled = true;
        }

        SceneHit At(Point p) => SceneRenderer.Pick(_scene, _camera, (int)Math.Max(1, SkCanvas.ActualWidth), (int)Math.Max(1, SkCanvas.ActualHeight), p.X, p.Y,
            _withPlane && _shading == SceneShading.FalseColours && !ScaleBar.IsLuminance ? _plane : null);

        void StandAt(Point p)
        {
            SceneHit hit = At(p);
            if (hit == null || hit.Piece.Part != ScenePart.Floor && hit.Piece.Part != ScenePart.CalculationSurface || hit.Piece.Room < 0) return;
            Look(SceneCamera.StandingOn(_scene, hit.Piece.Room, hit.Point), hit.Piece.Room);
        }

        void ShowReading(Point? p)
        {
            if (_photoWork != null) return;                      // it tells how far the picture is
            if (_photo != null) { Reading(_photoText); return; }
            string text = _scene == null ? "" : _isReading ? "Reading furniture, doors and windows from Revit…" : _furnitureProblem.Length > 0 ? _furnitureProblem : _scene.HasReflections ? "Illuminance on the surfaces, with reflections" : "Illuminance on the surfaces, direct light only";
            if (_scene != null && !_isReading && _furnitureProblem.Length == 0 && _scene.Objects.Any(o => o.IsFaint)) text += ". Grey luminaires give no light in this calculation";
            SceneHit hit = p is Point at && _scene != null ? At(at) : null;
            if (hit != null && hit.IsHidden) text = "From the model: only shown, not in the calculation";
            else if (hit != null && !double.IsNaN(hit.Lux))
            {
                string room = hit.Piece.Room >= 0 && hit.Piece.Room < _scene.Rooms.Count ? PlanFigureBuilder.RoomDisplayName(_scene.Rooms[hit.Piece.Room].Name) : "";
                bool luminance = _shading == SceneShading.FalseColours && ScaleBar.IsLuminance;
                text = $"{UiText.T(NameOf(hit.Piece.Part))}: {FalseColourScale.ThreeDigits(luminance ? hit.Lux * hit.Piece.Reflectance / Math.PI : hit.Lux)} {(luminance ? "cd/m²" : "lx")}" + (room.Length > 0 ? " · " + room : "");
            }
            Reading(text);
        }

        void Reading(string text)
        {
            ReadingText.Text = UiText.T(text ?? "");
            ReadingFrame.Visibility = ReadingText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        static string NameOf(ScenePart part) => part == ScenePart.CalculationSurface ? "Calculation surface" : part == ScenePart.Glazing ? "Glazing" : part == ScenePart.Ceiling ? "Ceiling" : part == ScenePart.Floor ? "Floor" : "Wall";

        // ------------------------------------------------------------------ tools

        void Look(SceneCamera camera, int insideRoom)
        {
            if (camera == null) return;
            _camera = camera;
            _whole = null;
            _pivot = null;
            _insideRoom = insideRoom;
            DropPhoto();
            _card.Look(_camera);
        }

        void UpdateTools()
        {
            foreach (Button b in new[] { OverviewBtn, TopBtn, InsideBtn, ColoursBtn, SurfaceBtn, FurnitureBtn, PictureBtn, PhotoBtn, SaveBtn })
                if (b != null) b.IsEnabled = _scene != null;
            PhotoBtn?.SetResourceReference(StyleProperty, _photo != null || _photoWork != null ? "ViewerTool.Active" : "ViewerTool");
            if (PhotoIcon != null) PhotoIcon.Kind = _photoWork != null ? MaterialDesignThemes.Wpf.PackIconKind.Close : MaterialDesignThemes.Wpf.PackIconKind.CameraOutline;
            if (PhotoBtn != null)
                PhotoBtn.ToolTip = UiText.T(_photoWork != null ? "Stop making the picture" : _photo != null ? "Back to the 3D view"
                    : "Photorealistic picture from here, with the model's materials and furniture");
            FurnitureBtn?.SetResourceReference(StyleProperty, _withFurniture ? "ViewerTool.Active" : "ViewerTool");
            bool colours = _shading == SceneShading.FalseColours, surface = colours && _plane != null && !ScaleBar.IsLuminance;
            ColoursBtn?.SetResourceReference(StyleProperty, colours ? "ViewerTool.Active" : "ViewerTool");
            SurfaceBtn?.SetResourceReference(StyleProperty, surface && _withPlane ? "ViewerTool.Active" : "ViewerTool");
            if (SurfaceBtn != null) SurfaceBtn.IsEnabled = surface;
            if (ScaleFrame != null) ScaleFrame.Visibility = colours && _scene != null ? Visibility.Visible : Visibility.Collapsed;
        }

        void Overview_Click(object sender, RoutedEventArgs e) => LookAtWhole(Overview);

        void Top_Click(object sender, RoutedEventArgs e) => LookAtWhole(SceneCamera.Top);

        /// <summary>Stands in the next room that has a place to stand; the first is the chosen one, or the one with the most luminaires.</summary>
        void Inside_Click(object sender, RoutedEventArgs e)
        {
            int chosen = AreaMenu.IndexOf(_scene.Rooms, ShownRoom);
            Dictionary<int, int> lights = _scene.Pieces.Where(p => p.Part == ScenePart.LuminousOpening).GroupBy(p => p.Room).ToDictionary(g => g.Key, g => g.Count());
            List<int> rooms = Enumerable.Range(0, _scene.Rooms.Count).OrderByDescending(i => i == chosen).ThenByDescending(i => lights.TryGetValue(i, out int n) ? n : 0).ToList();
            int start = rooms.IndexOf(_insideRoom) + 1;
            for (int i = 0; i < rooms.Count; i++)
            {
                int room = rooms[(start + i) % rooms.Count];
                SceneCamera camera = SceneCamera.Inside(_scene, room);
                if (camera == null) continue;
                Look(camera, room);
                return;
            }
        }

        void Colours_Click(object sender, RoutedEventArgs e)
        {
            _shading = _shading == SceneShading.Light ? SceneShading.FalseColours : SceneShading.Light;
            DropPhoto();
            UpdateTools();
            MakeModels();
        }

        void Surface_Click(object sender, RoutedEventArgs e)
        {
            _withPlane = !_withPlane;
            DropPhoto();
            UpdateTools();
            MakeModels();
        }

        void Furniture_Click(object sender, RoutedEventArgs e)
        {
            _withFurniture = !_withFurniture;
            UpdateTools();
            Furnish(_withFurniture);                             // switched on again, it is read again: the model may have changed
        }

        /// <summary>Shows the model's furniture, doors and windows in the scene, or takes them away. Reads them from Revit unless they are the last ones read.</summary>
        async void Furnish(bool again)
        {
            int reading = ++_reading;
            _isReading = false;
            _furnitureProblem = "";
            SurfaceScene bare = _bare;
            CalculationJobInput input = _input;
            if (bare == null || input == null) return;
            if (!_withFurniture || OnReadModel == null)
            {
                if (!ReferenceEquals(_scene, bare)) { _scene = bare; MakeModels(); }
                ShowReading(null);
                return;
            }
            try
            {
                List<string> luminaires = LuminairesOf(input);
                string key = KeyOf(input, luminaires);
                PhotoModel model = !again && key == _modelKey ? _model : null;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                if (model == null)
                {
                    _isReading = true;
                    ShowReading(null);
                    (Vec3 min, Vec3 max) = SceneFurnisher.BoxOf(input);
                    model = await OnReadModel(input, luminaires, min, max, SceneFurnisher.Wanted(input));
                    if (reading != _reading) return;
                    _model = model;
                    _modelKey = key;
                }
                double read = watch.Elapsed.TotalSeconds;
                SurfaceScene full = await Task.Run(() => SceneFurnisher.Furnish(bare, model));
                if (reading != _reading) return;
                FileLogger.Log(string.Format(CultureInfo.InvariantCulture, "3D view: {0} triangles read from the model in {1:0.0} s, {2} shown, ready after {3:0.0} s",
                    model.Meshes.Sum(m => m.Triangles.Count / 3), read, full.Objects.Sum(o => o.Triangles.Length / 3), watch.Elapsed.TotalSeconds));
                _scene = full;
                MakeModels();
            }
            catch (Exception e)
            {
                if (reading != _reading) return;
                if (!(e is InvalidOperationException)) FileLogger.Log($"The furniture could not be shown: {e}");
                _furnitureProblem = "The model's furniture is not shown. " + e.Message;
            }
            _isReading = false;
            ShowReading(null);
        }

        static List<string> Calculated(CalculationJobInput input) => input.Sources.Select(s => s.LuminaireKey).Where(k => !string.IsNullOrEmpty(k)).ToList();

        /// <summary>The calculation's luminaires and the area's others, sorted: the same for emergency and normal lighting, so changing between them does not read the model again.</summary>
        List<string> LuminairesOf(CalculationJobInput input)
        {
            List<string> own = Calculated(input);
            // An old calculation that does not know its luminaires: they would all seem to be left out
            if (own.Count == input.Sources.Count && OnListLuminaires != null) own.AddRange(OnListLuminaires());
            return own.Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();
        }

        /// <summary>What the reading of the model depends on.</summary>
        static string KeyOf(CalculationJobInput input, List<string> luminaires) => (input.ProjectKey ?? "") + "|" +
            string.Join("|", input.Rooms.Select(r => FormattableString.Invariant($"{r.FloorElevationM:0.###};{r.CeilingHeightM:0.###};") +
                string.Join(";", r.Vertices.Select(v => FormattableString.Invariant($"{v.X:0.###},{v.Y:0.###}"))))) + "|" +
            FormattableString.Invariant($"{input.Normal?.CeilingHeightM}|{(input.Mode == CalculationMode.Exterior ? "outdoors" : "")}|") + string.Join(",", luminaires);

        /// <summary>The shown view as a PNG with its caption: the photorealistic picture, or the 3D view drawn larger.</summary>
        async Task<(byte[] Png, string Caption)> TakePicture()
        {
            string area = (JobOutput?.AreaName ?? "") + (string.IsNullOrEmpty(JobOutput?.SceneName) ? "" : ", " + JobOutput.SceneName);
            if (_photo != null)
            {
                SKBitmap photo = _photo.Copy();
                return (await Task.Run(() => { using (photo) return Png(photo); }), area + ", photorealistic picture");
            }
            SurfaceScene scene = _scene;
            SceneCamera camera = _camera.Clone();
            SceneStyle style = StyleOf(3, Colors.White);
            // The window's own shape, large enough for a full-width picture on A4
            int w = 1600, h = (int)Math.Max(500, Math.Min(1600, w / Aspect));
            return (await Task.Run(() => { using (SKBitmap bmp = WithScale(ToBitmap(SceneRenderer.Render(scene, camera, w, h, style)), style)) return Png(bmp); }), area);
        }

        /// <summary>A picture in false colours gets their scale below it.</summary>
        static SKBitmap WithScale(SKBitmap picture, SceneStyle style)
        {
            if (style.Shading != SceneShading.FalseColours) return picture;
            const float unit = 1.7f, edge = 10 * unit;
            var all = new SKBitmap(new SKImageInfo(picture.Width, picture.Height + (int)(ColourBarPainter.BandHeight * unit + 2 * edge), SKColorType.Bgra8888, SKAlphaType.Opaque));
            using (picture)
            using (var canvas = new SKCanvas(all))
            using (SKTypeface face = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default)
            using (var text = new SKPaint { TextSize = 12 * unit, IsAntialias = true, Typeface = face })
            {
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(picture, 0, 0);
                string name = style.IsLuminance ? "cd/m²" : "lx";
                float right = all.Width - edge - text.MeasureText(name), bottom = all.Height - edge;
                ColourBarPainter.Draw(canvas, new SKRect(edge, bottom - ColourBarPainter.Height * unit, right - edge, bottom), style.Scale, style.IsSeamless, unit, face, SKColors.Gray, false);
                canvas.DrawText(name, right, bottom - 5 * unit, text);
            }
            return all;
        }

        static byte[] Png(SKBitmap bmp) => Encoded(bmp, SKEncodedImageFormat.Png);

        static byte[] Encoded(SKBitmap bmp, SKEncodedImageFormat format)
        {
            using (SKImage img = SKImage.FromBitmap(bmp))
            using (SKData data = img.Encode(format, 92)) return data.ToArray();
        }

        async void Picture_Click(object sender, RoutedEventArgs e)
        {
            if (_scene == null || OnPicture == null) return;
            // A saved picture needs no copy
            if (_photo != null && _photoRecord != null && OnUsePhoto != null) { Reading(OnUsePhoto(_photoRecord)); return; }
            PictureBtn.IsEnabled = false;
            try
            {
                (byte[] png, string caption) = await TakePicture();
                Reading(OnPicture(png, caption));
            }
            catch (Exception ex)
            {
                FileLogger.Log($"3D picture failed: {ex}");
                Reading("The picture could not be saved: " + ex.Message);
            }
            finally { UpdateTools(); }
        }

        async void Save_Click(object sender, RoutedEventArgs e)
        {
            if (_scene == null) return;
            string name = string.Join("_", ((JobOutput?.AreaName ?? "") + " " + JobOutput?.SceneName + " 3D").Replace("  ", " ").Trim().Split(System.IO.Path.GetInvalidFileNameChars()));
            SaveBtn.IsEnabled = false;
            try
            {
                (byte[] png, _) = await TakePicture();       // before the dialog, so it is the view that was there
                var dialog = new Microsoft.Win32.SaveFileDialog { Filter = UiText.T("PNG picture") + "|*.png", FileName = name + ".png", AddExtension = true };
                if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
                System.IO.File.WriteAllBytes(dialog.FileName, png);
                Reading("Saved: " + dialog.FileName);
            }
            catch (Exception ex)
            {
                FileLogger.Log($"3D picture could not be saved: {ex}");
                Reading("The picture could not be saved: " + ex.Message);
            }
            finally { UpdateTools(); }
        }

        // ------------------------------------------------------------------ the photorealistic picture

        void DropPhoto()
        {
            if (_photo == null) return;
            _photo.Dispose();
            _photo = null;
            _photoRecord = null;
            SkCanvas.InvalidateVisual();
            ShowCard();
            UpdateTools();
            ShowReading(null);
        }

        /// <summary>Saves the finished picture to the project's folder; returns where it is, or why it could not be saved. The picture is shown either way.</summary>
        async Task<string> Keep(SKBitmap picture, PhotoFormat format, string projectKey, string folder, PhotoRecord record)
        {
            if (OnKeepPhoto == null) return "";
            try
            {
                bool isJpeg = format == PhotoFormat.Jpeg;
                byte[] file;
                using (SKBitmap copy = picture.Copy())           // the view may let go of the shown one meanwhile
                    file = await Task.Run(() => Encoded(copy, isJpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png));
                await OnKeepPhoto(projectKey, folder, file, isJpeg ? ".jpg" : ".png", record);
                if (ReferenceEquals(_photo, picture)) _photoRecord = record;
                return "Saved: " + record.Path;
            }
            catch (Exception ex)
            {
                FileLogger.Log($"Photorealistic picture could not be saved to {folder}: {ex}");
                return "The picture could not be saved: " + ex.Message;
            }
        }

        /// <summary>Gives the list of saved pictures its content.</summary>
        internal void ShowGallery(UI.ViewModels.PhotoGalleryViewModel pictures)
        {
            Gallery.DataContext = pictures;
            Gallery.OnDialog = () => GalleryPopup.IsOpen = false;
        }

        void Gallery_Click(object sender, RoutedEventArgs e)
        {
            (Gallery.DataContext as UI.ViewModels.PhotoGalleryViewModel)?.Read();        // files may have been deleted meanwhile
            GalleryPopup.IsOpen = true;
        }

        async void Photo_Click(object sender, RoutedEventArgs e)
        {
            if (_photoWork != null) { _photoWork.Cancel(); return; }
            if (_photo != null) { DropPhoto(); return; }
            if (_scene == null || _input == null || OnReadModel == null) return;
            if (CyclesRunner.Find() == null) { Reading(PhotoRenderer.NotInstalled); return; }
            string folder = OnPhotoFolder?.Invoke();
            if (folder == null) { Reading("No folder was chosen for the pictures, so none was made."); return; }
            if (_scene == null || _input == null || _photoWork != null) return;      // the question may have taken a while

            CalculationJobInput input = _input;
            SurfaceScene shown = _bare;
            SceneCamera camera = _camera.Clone();
            PhotoSettings settings = PhotoSettings.Clone();
            (int w, int h) = settings.SizeFor(Aspect);
            int room = CyclesScene.RoomAt(input.Rooms, camera.Eye);
            CalculationJobOutput output = JobOutput;
            var record = new PhotoRecord
            {
                AreaId = output?.AreaId ?? "", AreaName = output?.AreaName ?? "", SceneName = output?.SceneName ?? "", Mode = input.Mode, Width = w, Height = h,
                RoomName = room >= 0 ? PlanFigureBuilder.RoomDisplayName(input.Rooms[room].Name) : "", CalculatedUtc = output?.Timestamp.ToUniversalTime()
            };
            var cts = _photoWork = new CancellationTokenSource();
            UpdateTools();
            string end = "";
            try
            {
                (Vec3 min, Vec3 max) = CyclesScene.BoxOf(input, camera.Eye);
                Reading("Reading the building from Revit…");
                Task<PhotoModel> reading = OnReadModel(input, LuminairesOf(input), min, max, null);
                var stop = new TaskCompletionSource<bool>();
                using (cts.Token.Register(() => stop.TrySetResult(true)))
                    if (await Task.WhenAny(reading, stop.Task) != reading) throw new OperationCanceledException();
                PhotoModel model = await reading;
                cts.Token.ThrowIfCancellationRequested();
                Reading("Preparing the picture…");
                var progress = new Progress<(double Share, string Device)>(p =>
                {
                    if (_photoWork == cts) Reading(p.Share < 1 ? $"Making the picture on the {p.Device}… {p.Share * 100:0} %" : "Removing the noise…");
                });
                PhotoResult result = await PhotoRenderer.Render(input, shown, model, camera, w, h, settings, cts.Token, progress);
                Color back = Back;
                SKBitmap bitmap = await Task.Run(() => ToBitmap(new SceneImage { Width = result.Picture.Width, Height = result.Picture.Height, Bgra = result.Picture.ToBgra(settings.BrightnessStops, new[] { back.B, back.G, back.R }) }));
                if (cts.IsCancellationRequested) { bitmap.Dispose(); throw new OperationCanceledException(); }
                _photo = bitmap;
                // One may have moved meanwhile: the view goes on from where the picture was made
                if (_whole == null) { _camera = camera; _card.Look(_camera); }
                _photoText = $"Photorealistic picture ({result.Seconds.ToString("0", CultureInfo.InvariantCulture)} s, {result.Device}). The brightness is adjusted; surfaces reflect as the model's materials do."
                             + (input.Mode != CalculationMode.Normal ? " Reflected light is in the picture, unlike in the values." : "")
                             + string.Concat(result.Notes.Select(n => " Note: " + n + "."));
                record.MadeUtc = DateTime.UtcNow;
                record.Seconds = result.Seconds;
                _photoText += " " + await Keep(bitmap, settings.Format, input.ProjectKey, folder, record);
            }
            catch (OperationCanceledException) { end = "The picture was stopped."; }
            catch (InvalidOperationException ex) { end = ex.Message; }
            catch (Exception ex)
            {
                FileLogger.Log($"Photorealistic picture failed: {ex}");
                end = "The picture could not be made: " + ex.Message;
            }
            _photoWork = null;
            cts.Dispose();
            UpdateTools();
            ShowReading(null);
            if (end.Length > 0 && _scene != null) Reading(end);
            SkCanvas.InvalidateVisual();
            ShowCard();
        }
    }
}
