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

namespace LightCalcs.UI
{
    /// <summary>
    /// The shown calculation in three dimensions: the light on floors, walls and ceilings, as it looks or in false colours.
    /// The light on the surfaces is calculated from the job's saved input when the view is first shown
    /// (<see cref="SurfaceSceneBuilder"/>); the graphics card draws it (<see cref="Direct3DView"/>), so only the camera changes
    /// while one moves. Pictures for a file or the report are drawn by <see cref="SceneRenderer"/> in the same colours.
    /// Furniture, doors and windows come from the model in Revit (<see cref="SceneFurnisher"/>): only to be seen.
    ///
    /// Left-drag turns, right- or middle-drag moves, the wheel goes closer. Double-click a floor to stand there.
    /// The camera button makes a photorealistic picture of the building in Revit (<see cref="PhotoRenderer"/>); it stays until
    /// the view moves.
    /// Keys: arrows turn, + and - go closer and back, Home shows everything.
    /// </summary>
    public partial class SceneViewerControl : UserControl
    {
        SurfaceScene _scene;                 // with the furniture, when it is shown
        SurfaceScene _bare;                  // the calculated surfaces alone
        CalculationJobInput _input;          // the job the scene was made from
        SceneCamera _camera;
        SceneShading _shading = SceneShading.Light;
        (double Min, double Max) _range;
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
        CancellationTokenSource _photoWork;

        Point _last;
        bool _isTurning, _isPanning;

        public static readonly DependencyProperty JobOutputProperty = DependencyProperty.Register(nameof(JobOutput), typeof(CalculationJobOutput),
            typeof(SceneViewerControl), new PropertyMetadata(null, (d, e) => ((SceneViewerControl)d).Load()));

        public CalculationJobOutput JobOutput
        {
            get => (CalculationJobOutput)GetValue(JobOutputProperty);
            set => SetValue(JobOutputProperty, value);
        }

        /// <summary>Called with a finished PNG and its caption when the user adds the view to the report; returns what to tell the user.</summary>
        public Func<byte[], string, string> OnPicture { get; set; }

        /// <summary>
        /// Reads the model between two corners (metres) with the calculation's luminaires marked, all of it or for the 3D view only what
        /// the last argument wants; the task fails with a sentence for the user.
        /// </summary>
        public Func<CalculationJobInput, Vec3, Vec3, Func<Vec3, Vec3, bool>, Task<PhotoModel>> OnReadModel { get; set; }

        public SceneViewerControl()
        {
            InitializeComponent();
            IsVisibleChanged += (s, e) => Load();
            _rest.Tick += (s, e) => StopCounting();
            CardFrame.Child = _card;
            _card.Pressed += Press;
            _card.Moved += Move;
            _card.Released += () => _isTurning = _isPanning = false;
            _card.Left += Leave;
            _card.Wheeled += Wheel;
            _card.Failed += Say;
            SizeChanged += (s, e) => PlaceTools();
            SkCanvas.LostMouseCapture += (s, e) => _isTurning = _isPanning = false;
            Unloaded += (s, e) => { StopCounting(); _loading?.Cancel(); _photoWork?.Cancel(); };
            UpdateTools();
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
            _scene = _bare = null;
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

        public void ApplyAppearance()
        {
            SkCanvas.InvalidateVisual();
            _card.SetBackground(ResourceColor("Viewer.Canvas", Color.FromRgb(0x1A, 0x1A, 0x1C)));
            ShowLegend();
        }

        // ------------------------------------------------------------------ the scene

        /// <summary>Calculates the scene of the shown job when the view is visible and does not have it yet.</summary>
        async void Load()
        {
            if (_isClosed) return;
            CalculationJobOutput output = JobOutput;
            string job = output != null && output.IsCompleted() && output.Has(ResultQuantity.Illuminance) ? output.JobId ?? "" : "";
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
            try
            {
                scene = await Task.Run(() =>
                {
                    input = JobSerializer.TryLoadInput(job);
                    if (input == null) throw new InvalidOperationException("The saved calculation is not on this computer. Calculate the area again.");
                    return SurfaceSceneBuilder.ForJob(input, cts.Token, progress);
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
            string area = (output.AreaId ?? "") + "|" + input.Mode;
            if (area != _sceneArea) _camera = null;
            _sceneArea = area;
            SetScene(scene);
            _input = input;
            Furnish(false);
        }

        void SetScene(SurfaceScene scene)
        {
            _scene = scene;
            _input = null;
            _photoWork?.Cancel();
            DropPhoto();
            _bare = scene;
            _reading++;
            _isReading = false;
            _furnitureProblem = "";
            if (scene != null)
            {
                _range = SceneRenderer.Range(scene);
                if (_camera == null) { _insideRoom = -1; _camera = SceneCamera.Overview(scene, Aspect); }
            }
            UpdateTools();
            ShowReading(null);
            MakeModels();
        }

        double Aspect => SkCanvas.ActualWidth > 1 && SkCanvas.ActualHeight > 1 ? SkCanvas.ActualWidth / SkCanvas.ActualHeight : 1.5;

        void Say(string text)
        {
            MessageText.Text = text ?? "";
            MessageText.Visibility = MessageText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowCard();
        }

        // ------------------------------------------------------------------ drawing

        /// <summary>The graphics card's window is there unless something else is to be seen in its place.</summary>
        void ShowCard() => _card.Visibility = _hasModels && _photo == null && MessageText.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;

        /// <summary>The view moved: the photorealistic picture is no longer of it.</summary>
        void Moved()
        {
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
            Shading = _shading, MinLux = _range.Min, MaxLux = _range.Max, Samples = samples, Background = new Rgba(background.R, background.G, background.B)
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
                ApplyAppearance();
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
                Color back = ResourceColor("Viewer.Canvas", Color.FromRgb(0x1A, 0x1A, 0x1C));
                canvas.Clear(new SKColor(back.R, back.G, back.B));
                float k = Math.Min((float)e.Info.Width / _photo.Width, (float)e.Info.Height / _photo.Height), w = _photo.Width * k, h = _photo.Height * k;
                using (var paint = new SKPaint { FilterQuality = SKFilterQuality.High })
                    canvas.DrawBitmap(_photo, SKRect.Create((e.Info.Width - w) / 2, (e.Info.Height - h) / 2, w, h), paint);
            }
        }

        /// <summary>The legend of the false colours, in the corner of the graphics card's picture.</summary>
        void ShowLegend()
        {
            if (_scene == null || _shading != SceneShading.FalseColours) { _card.SetCorner(null, 0, 0, 0); return; }
            float s = (float)VisualTreeHelper.GetDpi(this).DpiScaleX;
            SKColor Of(string key, Color fallback) { Color c = ResourceColor(key, fallback); return new SKColor(c.R, c.G, c.B, c.A); }
            List<LegendEntry> entries = PlanFigureBuilder.Legend(ResultQuantity.Illuminance, _range);
            using (SKTypeface face = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default)
            using (var back = new SKPaint { Color = Of("Viewer.Panel", Color.FromArgb(0xE0, 0x24, 0x24, 0x27)), IsAntialias = true })
            using (var head = new SKPaint { Color = Of("Viewer.TextSecondary", Colors.Gray), TextSize = 11 * s, IsAntialias = true, Typeface = face })
            using (var text = new SKPaint { Color = Of("Viewer.Text", Colors.White), TextSize = 11 * s, IsAntialias = true, Typeface = face })
            using (var swatch = new SKPaint())
            {
                string title = QuantityRegistry.Get(ResultQuantity.Illuminance).LegendTitle;
                float row = 20 * s, left = 8 * s, wide = Math.Max(head.MeasureText(title), 24 * s + entries.Max(x => text.MeasureText(x.Label)));
                using (var bmp = new SKBitmap(new SKImageInfo((int)Math.Ceiling(wide + 16 * s), (int)Math.Ceiling(26 * s + entries.Count * row), SKColorType.Bgra8888, SKAlphaType.Premul)))
                using (var canvas = new SKCanvas(bmp))
                {
                    canvas.Clear(SKColors.Transparent);
                    canvas.DrawRoundRect(0, 0, bmp.Width, bmp.Height, 6 * s, 6 * s, back);
                    canvas.DrawText(title, left, 15 * s, head);
                    for (int i = 0; i < entries.Count; i++)
                    {
                        float y = 22 * s + i * row;
                        swatch.Color = new SKColor(entries[i].Color.R, entries[i].Color.G, entries[i].Color.B);
                        canvas.DrawRect(left, y, 16 * s, row - 2 * s, swatch);
                        canvas.DrawText(entries[i].Label, left + 23 * s, y + 13 * s, text);
                    }
                    canvas.Flush();
                    _card.SetCorner(bmp.Bytes, bmp.Width, bmp.Height, (int)(10 * s));
                }
            }
        }

        Color ResourceColor(string key, Color fallback)
        {
            object res = TryFindResource(key);
            return res is Color c ? c : res is SolidColorBrush b ? b.Color : fallback;
        }

        // ------------------------------------------------------------------ mouse and keys

        // The canvas has the mouse while a finished picture is on it, otherwise the graphics card's window
        void Canvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_scene != null) SkCanvas.CaptureMouse();
            Press(e.GetPosition(SkCanvas), e.ChangedButton, e.ChangedButton == MouseButton.Left && e.ClickCount == 2);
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
            if (twice) { StandAt(p); return; }
            _isTurning = button == MouseButton.Left;
            _isPanning = !_isTurning;
        }

        void Move(Point p)
        {
            if (_scene == null) return;
            double dx = p.X - _last.X, dy = p.Y - _last.Y, height = Math.Max(1, SkCanvas.ActualHeight);
            if (!_isTurning && !_isPanning) { ShowReading(p); return; }
            _last = p;
            if (dx == 0 && dy == 0) return;
            // Inside, the room follows the hand; outside, the model turns with it
            if (_isPanning) _camera.Pan(-dx / height, dy / height);
            else if (_camera.IsInside) _camera.Turn(dx / height * _camera.FieldOfViewDeg, dy / height * _camera.FieldOfViewDeg);
            else _camera.Turn(-dx / height * 180, -dy / height * 120);
            Moved();
        }

        void Leave() { if (!_isTurning && !_isPanning) ShowReading(null); }

        void Wheel(int delta)
        {
            if (_scene == null) return;
            _camera.Zoom(Math.Pow(0.85, delta / 120.0));
            Moved();
        }

        void Viewer_KeyDown(object sender, KeyEventArgs e)
        {
            if (_scene == null || Keyboard.Modifiers != ModifierKeys.None) return;
            const double step = 5;
            switch (e.Key)
            {
                case Key.Left: _camera.Turn(_camera.IsInside ? step : -step, 0); break;
                case Key.Right: _camera.Turn(_camera.IsInside ? -step : step, 0); break;
                case Key.Up: _camera.Turn(0, _camera.IsInside ? step : -step); break;
                case Key.Down: _camera.Turn(0, _camera.IsInside ? -step : step); break;
                case Key.Add: case Key.OemPlus: _camera.Zoom(0.85); break;
                case Key.Subtract: case Key.OemMinus: _camera.Zoom(1 / 0.85); break;
                case Key.Home: Look(SceneCamera.Overview(_scene, Aspect), -1); break;
                default: return;
            }
            Moved();
            e.Handled = true;
        }

        SceneHit At(Point p) => SceneRenderer.Pick(_scene, _camera, (int)Math.Max(1, SkCanvas.ActualWidth), (int)Math.Max(1, SkCanvas.ActualHeight), p.X, p.Y);

        void StandAt(Point p)
        {
            SceneHit hit = At(p);
            if (hit == null || hit.Piece.Part != ScenePart.Floor || hit.Piece.Room < 0) return;
            Look(SceneCamera.StandingOn(_scene, hit.Piece.Room, hit.Point), hit.Piece.Room);
        }

        void ShowReading(Point? p)
        {
            if (_photoWork != null) return;                      // it tells how far the picture is
            if (_photo != null) { Reading(_photoText); return; }
            string text = _scene == null ? "" : _isReading ? "Reading furniture, doors and windows from Revit…" : _furnitureProblem.Length > 0 ? _furnitureProblem : _scene.HasReflections ? "Illuminance on the surfaces, with reflections" : "Illuminance on the surfaces, direct light only";
            SceneHit hit = p is Point at && _scene != null ? At(at) : null;
            if (hit != null && hit.IsHidden) text = "From the model: only shown, not in the calculation";
            else if (hit != null && !double.IsNaN(hit.Lux))
            {
                string room = hit.Piece.Room >= 0 && hit.Piece.Room < _scene.Rooms.Count ? PlanFigureBuilder.RoomDisplayName(_scene.Rooms[hit.Piece.Room].Name) : "";
                text = $"{NameOf(hit.Piece.Part)}: {hit.Lux.ToString(hit.Lux < 10 ? "0.00" : hit.Lux < 100 ? "0.0" : "0", CultureInfo.InvariantCulture)} lx" + (room.Length > 0 ? " · " + room : "");
            }
            Reading(text);
        }

        void Reading(string text)
        {
            ReadingText.Text = text ?? "";
            ReadingFrame.Visibility = ReadingText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        static string NameOf(ScenePart part) => part == ScenePart.Glazing ? "Glazing" : part == ScenePart.Ceiling ? "Ceiling" : part == ScenePart.Floor ? "Floor" : "Wall";

        // ------------------------------------------------------------------ tools

        void Look(SceneCamera camera, int insideRoom)
        {
            if (camera == null) return;
            _camera = camera;
            _insideRoom = insideRoom;
            DropPhoto();
            _card.Look(_camera);
        }

        void UpdateTools()
        {
            foreach (Button b in new[] { OverviewBtn, TopBtn, InsideBtn, ColoursBtn, FurnitureBtn, PictureBtn, PhotoBtn, SaveBtn })
                if (b != null) b.IsEnabled = _scene != null;
            PhotoBtn?.SetResourceReference(StyleProperty, _photo != null || _photoWork != null ? "ViewerTool.Active" : "ViewerTool");
            if (PhotoIcon != null) PhotoIcon.Kind = _photoWork != null ? MaterialDesignThemes.Wpf.PackIconKind.Close : MaterialDesignThemes.Wpf.PackIconKind.CameraOutline;
            if (PhotoBtn != null)
                PhotoBtn.ToolTip = _photoWork != null ? "Stop making the picture" : _photo != null ? "Back to the 3D view"
                    : "Photorealistic picture from here, with the model's materials and furniture";
            FurnitureBtn?.SetResourceReference(StyleProperty, _withFurniture ? "ViewerTool.Active" : "ViewerTool");
            ColoursBtn?.SetResourceReference(StyleProperty, _shading == SceneShading.FalseColours ? "ViewerTool.Active" : "ViewerTool");
        }

        void Overview_Click(object sender, RoutedEventArgs e) => Look(SceneCamera.Overview(_scene, Aspect), -1);

        void Top_Click(object sender, RoutedEventArgs e) => Look(SceneCamera.Top(_scene, Aspect), -1);

        /// <summary>Stands in the next room that has a place to stand; the first is the one with the most luminaires.</summary>
        void Inside_Click(object sender, RoutedEventArgs e)
        {
            Dictionary<int, int> lights = _scene.Pieces.Where(p => p.Part == ScenePart.LuminousOpening).GroupBy(p => p.Room).ToDictionary(g => g.Key, g => g.Count());
            List<int> rooms = Enumerable.Range(0, _scene.Rooms.Count).OrderByDescending(i => lights.TryGetValue(i, out int n) ? n : 0).ToList();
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
                string key = KeyOf(input);
                PhotoModel model = !again && key == _modelKey ? _model : null;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                if (model == null)
                {
                    _isReading = true;
                    ShowReading(null);
                    (Vec3 min, Vec3 max) = SceneFurnisher.BoxOf(input.Rooms, input.Normal);
                    model = await OnReadModel(input, min, max, SceneFurnisher.Wanted(input.Rooms, input.Normal));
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

        /// <summary>What the reading of the model depends on.</summary>
        static string KeyOf(CalculationJobInput input) => (input.ProjectKey ?? "") + "|" +
            string.Join("|", input.Rooms.Select(r => FormattableString.Invariant($"{r.FloorElevationM:0.###};{r.CeilingHeightM:0.###};") +
                string.Join(";", r.Vertices.Select(v => FormattableString.Invariant($"{v.X:0.###},{v.Y:0.###}"))))) + "|" +
            FormattableString.Invariant($"{input.Normal?.CeilingHeightM}|") + string.Join(",", input.Sources.Select(s => s.ElementId));

        /// <summary>The shown view as a PNG with its caption: the photorealistic picture, or the 3D view drawn larger.</summary>
        async Task<(byte[] Png, string Caption)> TakePicture()
        {
            string area = JobOutput?.AreaName ?? "";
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
            string caption = area + (style.Shading == SceneShading.FalseColours
                ? string.Format(CultureInfo.InvariantCulture, ", E {0:0.#}–{1:0.#} lx (P2–P98)", _range.Min, _range.Max) : "");
            return (await Task.Run(() => { using (SKBitmap bmp = ToBitmap(SceneRenderer.Render(scene, camera, w, h, style))) return Png(bmp); }), caption);
        }

        static byte[] Png(SKBitmap bmp)
        {
            using (SKImage img = SKImage.FromBitmap(bmp))
            using (SKData data = img.Encode(SKEncodedImageFormat.Png, 90)) return data.ToArray();
        }

        async void Picture_Click(object sender, RoutedEventArgs e)
        {
            if (_scene == null || OnPicture == null) return;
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
            string name = string.Join("_", ((JobOutput?.AreaName ?? "") + " 3D").Trim().Split(System.IO.Path.GetInvalidFileNameChars()));
            SaveBtn.IsEnabled = false;
            try
            {
                (byte[] png, _) = await TakePicture();       // before the dialog, so it is the view that was there
                var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "PNG picture|*.png", FileName = name + ".png", AddExtension = true };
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
            SkCanvas.InvalidateVisual();
            ShowCard();
            UpdateTools();
            ShowReading(null);
        }

        async void Photo_Click(object sender, RoutedEventArgs e)
        {
            if (_photoWork != null) { _photoWork.Cancel(); return; }
            if (_photo != null) { DropPhoto(); return; }
            if (_scene == null || _input == null || OnReadModel == null) return;
            if (CyclesRunner.Find() == null) { Reading(PhotoRenderer.NotInstalled); return; }
            if (!_camera.IsInside) Inside_Click(sender, e);      // from outside one would see the backs of walls and the roof
            if (!_camera.IsInside) return;

            CalculationJobInput input = _input;
            SceneCamera camera = _camera.Clone();
            int w = 1920, h = (int)Math.Round(w / Aspect);
            if (h > 1920) { h = 1920; w = Math.Max(200, (int)Math.Round(h * Aspect)); }
            var cts = _photoWork = new CancellationTokenSource();
            UpdateTools();
            string end = "";
            try
            {
                (Vec3 min, Vec3 max) = CyclesScene.BoxOf(input, camera.Eye);
                Reading("Reading the building from Revit…");
                Task<PhotoModel> reading = OnReadModel(input, min, max, null);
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
                PhotoResult result = await PhotoRenderer.Render(input, model, camera, w, h, cts.Token, progress);
                SKBitmap bitmap = await Task.Run(() => ToBitmap(new SceneImage { Width = result.Picture.Width, Height = result.Picture.Height, Bgra = result.Picture.ToBgra() }));
                if (cts.IsCancellationRequested) { bitmap.Dispose(); throw new OperationCanceledException(); }
                _photo = bitmap;
                _photoText = $"Photorealistic picture ({result.Seconds.ToString("0", CultureInfo.InvariantCulture)} s, {result.Device}). The brightness is adjusted; surfaces reflect as the model's materials do."
                             + (input.Mode == CalculationMode.Emergency ? " Reflected light is in the picture, unlike in the values." : "")
                             + string.Concat(result.Notes.Select(n => " Note: " + n + "."));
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
