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
    /// (<see cref="SurfaceSceneBuilder"/>); the picture is drawn by <see cref="SceneRenderer"/> on background threads, coarse
    /// while the view moves and fine once it rests.
    ///
    /// Left-drag turns, right- or middle-drag moves, the wheel goes closer. Double-click a floor to stand there.
    /// The camera button makes a photorealistic picture of the building in Revit (<see cref="PhotoRenderer"/>); it stays until
    /// the view moves.
    /// Keys: arrows turn, + and - go closer and back, Home shows everything.
    /// </summary>
    public partial class SceneViewerControl : UserControl
    {
        SurfaceScene _scene;
        CalculationJobInput _input;          // the job the scene was made from
        SceneCamera _camera;
        SceneShading _shading = SceneShading.Light;
        (double Min, double Max) _range;
        int _insideRoom = -1;

        string _sceneJob = "";               // the job the scene, or the message about it, belongs to
        string _sceneArea = "";              // the camera stays when the same area is calculated again
        CancellationTokenSource _loading;

        SKBitmap _picture;
        bool _rendering, _again, _isFine;
        int _version;                        // counts what changes the picture
        readonly DispatcherTimer _rest = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        double _coarseScale = 0.5;           // share of the pixels drawn while moving, by how long the last picture took
        int _canvasW, _canvasH;              // device pixels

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

        /// <summary>Reads the model between two corners (metres) with the calculation's luminaires marked; the task fails with a sentence for the user.</summary>
        public Func<CalculationJobInput, Vec3, Vec3, Task<PhotoModel>> OnReadModel { get; set; }

        public SceneViewerControl()
        {
            InitializeComponent();
            IsVisibleChanged += (s, e) => Load();
            _rest.Tick += (s, e) => { _rest.Stop(); Draw(true); };
            SkCanvas.LostMouseCapture += (s, e) => _isTurning = _isPanning = false;
            Unloaded += (s, e) => { _rest.Stop(); _loading?.Cancel(); _photoWork?.Cancel(); };
            UpdateTools();
        }

        public void ApplyAppearance() => Changed(true);

        // ------------------------------------------------------------------ the scene

        /// <summary>Calculates the scene of the shown job when the view is visible and does not have it yet.</summary>
        async void Load()
        {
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
        }

        void SetScene(SurfaceScene scene)
        {
            _scene = scene;
            _input = null;
            _photoWork?.Cancel();
            DropPhoto();
            _picture?.Dispose();
            _picture = null;
            if (scene != null)
            {
                _range = SceneRenderer.Range(scene);
                if (_camera == null) { _insideRoom = -1; _camera = SceneCamera.Overview(scene, Aspect); }
            }
            UpdateTools();
            ShowReading(null);
            Changed(true);
        }

        double Aspect => _canvasW > 0 && _canvasH > 0 ? (double)_canvasW / _canvasH : 1.5;

        void Say(string text)
        {
            MessageText.Text = text ?? "";
            MessageText.Visibility = MessageText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ------------------------------------------------------------------ drawing

        /// <summary>Something in the picture changed: draw it again, coarse first unless <paramref name="fine"/>.</summary>
        void Changed(bool fine)
        {
            _version++;
            DropPhoto();
            _rest.Stop();
            Draw(fine);
            if (!fine) _rest.Start();
        }

        SceneStyle StyleOf(int samples, Color background) => new SceneStyle
        {
            Shading = _shading, MinLux = _range.Min, MaxLux = _range.Max, Samples = samples, Background = new Rgba(background.R, background.G, background.B)
        };

        async void Draw(bool fine)
        {
            if (_scene == null || _camera == null || _canvasW < 2 || _canvasH < 2) { SkCanvas.InvalidateVisual(); return; }
            if (_rendering) { _again = true; if (fine) _rest.Start(); return; }
            _rendering = true;
            try
            {
                do
                {
                    _again = false;
                    int version = _version;
                    SurfaceScene scene = _scene;
                    SceneCamera camera = _camera.Clone();
                    double scale = fine ? 1 : _coarseScale;
                    int w = Math.Max(2, (int)(_canvasW * scale)), h = Math.Max(2, (int)(_canvasH * scale));
                    SceneStyle style = StyleOf(fine ? 2 : 1, ResourceColor("Viewer.Canvas", Color.FromRgb(0x1A, 0x1A, 0x1C)));
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    SceneImage image = await Task.Run(() => SceneRenderer.Render(scene, camera, w, h, style));
                    double ms = watch.Elapsed.TotalMilliseconds;
                    if (!fine) _coarseScale = Math.Max(0.25, Math.Min(1, _coarseScale * Math.Sqrt(22 / Math.Max(2, ms))));
                    if (_scene != scene) continue;       // the area changed meanwhile
                    _picture?.Dispose();
                    _picture = ToBitmap(image);
                    _isFine = fine && version == _version;
                    SkCanvas.InvalidateVisual();
                    if (version != _version) fine = false;
                }
                while (_again && _scene != null);
            }
            catch (Exception e)
            {
                FileLogger.Log($"3D view could not be drawn: {e}");
                Say("The 3D view could not be drawn: " + e.Message);
                _isFine = true;              // no retry until something changes
            }
            finally { _rendering = false; }
            if (!_isFine && _scene != null && !_rest.IsEnabled) _rest.Start();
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
            Color back = ResourceColor("Viewer.Canvas", Color.FromRgb(0x1A, 0x1A, 0x1C));
            canvas.Clear(new SKColor(back.R, back.G, back.B));
            if (e.Info.Width != _canvasW || e.Info.Height != _canvasH)
            {
                _canvasW = e.Info.Width; _canvasH = e.Info.Height;
                Dispatcher.BeginInvoke(new Action(() => { if (_photo == null) Changed(_picture == null); else _isFine = false; }), DispatcherPriority.Background);
            }
            if (_photo != null)
            {
                float k = Math.Min((float)e.Info.Width / _photo.Width, (float)e.Info.Height / _photo.Height), w = _photo.Width * k, h = _photo.Height * k;
                using (var paint = new SKPaint { FilterQuality = SKFilterQuality.High })
                    canvas.DrawBitmap(_photo, SKRect.Create((e.Info.Width - w) / 2, (e.Info.Height - h) / 2, w, h), paint);
                return;
            }
            if (_picture == null) return;
            using (var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium })
                canvas.DrawBitmap(_picture, SKRect.Create(0, 0, e.Info.Width, e.Info.Height), paint);
            if (_shading == SceneShading.FalseColours) DrawLegend(canvas, e.Info.Width);
        }

        void DrawLegend(SKCanvas canvas, float width)
        {
            float s = (float)PixelScale;
            SKColor Of(string key, Color fallback) { Color c = ResourceColor(key, fallback); return new SKColor(c.R, c.G, c.B, c.A); }
            List<LegendEntry> entries = PlanFigureBuilder.Legend(ResultQuantity.Illuminance, _range);
            using (SKTypeface face = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default)
            using (var back = new SKPaint { Color = Of("Viewer.Panel", Color.FromArgb(0xE0, 0x24, 0x24, 0x27)), IsAntialias = true })
            using (var head = new SKPaint { Color = Of("Viewer.TextSecondary", Colors.Gray), TextSize = 11 * s, IsAntialias = true, Typeface = face })
            using (var text = new SKPaint { Color = Of("Viewer.Text", Colors.White), TextSize = 11 * s, IsAntialias = true, Typeface = face })
            using (var swatch = new SKPaint())
            {
                string title = QuantityRegistry.Get(ResultQuantity.Illuminance).LegendTitle;
                float row = 20 * s, wide = Math.Max(head.MeasureText(title), 24 * s + entries.Max(x => text.MeasureText(x.Label))), left = width - wide - 20 * s, top = 10 * s;
                canvas.DrawRoundRect(left - 8 * s, top, wide + 16 * s, 26 * s + entries.Count * row, 6 * s, 6 * s, back);
                canvas.DrawText(title, left, top + 15 * s, head);
                for (int i = 0; i < entries.Count; i++)
                {
                    float y = top + 22 * s + i * row;
                    swatch.Color = new SKColor(entries[i].Color.R, entries[i].Color.G, entries[i].Color.B);
                    canvas.DrawRect(left, y, 16 * s, row - 2 * s, swatch);
                    canvas.DrawText(entries[i].Label, left + 23 * s, y + 13 * s, text);
                }
            }
        }

        double PixelScale => SkCanvas.ActualWidth > 0 && _canvasW > 0 ? _canvasW / SkCanvas.ActualWidth : 1;

        Color ResourceColor(string key, Color fallback)
        {
            object res = TryFindResource(key);
            return res is Color c ? c : res is SolidColorBrush b ? b.Color : fallback;
        }

        // ------------------------------------------------------------------ mouse and keys

        void Canvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            SkCanvas.Focus();
            if (_scene == null) return;
            _last = e.GetPosition(SkCanvas);
            if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2) { StandAt(_last); e.Handled = true; return; }
            _isTurning = e.ChangedButton == MouseButton.Left;
            _isPanning = !_isTurning;
            SkCanvas.CaptureMouse();
            e.Handled = true;
        }

        void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (_scene == null) return;
            Point p = e.GetPosition(SkCanvas);
            double dx = p.X - _last.X, dy = p.Y - _last.Y, height = Math.Max(1, SkCanvas.ActualHeight);
            if (!_isTurning && !_isPanning) { ShowReading(p); return; }
            _last = p;
            if (dx == 0 && dy == 0) return;
            // Inside, the room follows the hand; outside, the model turns with it
            if (_isPanning) _camera.Pan(-dx / height, dy / height);
            else if (_camera.IsInside) _camera.Turn(dx / height * _camera.FieldOfViewDeg, dy / height * _camera.FieldOfViewDeg);
            else _camera.Turn(-dx / height * 180, -dy / height * 120);
            Changed(false);
        }

        void Canvas_MouseUp(object sender, MouseButtonEventArgs e)
        {
            _isTurning = _isPanning = false;
            SkCanvas.ReleaseMouseCapture();
        }

        void Canvas_MouseLeave(object sender, MouseEventArgs e) { if (!_isTurning && !_isPanning) ShowReading(null); }

        void Canvas_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_scene == null) return;
            _camera.Zoom(Math.Pow(0.85, e.Delta / 120.0));
            Changed(false);
            e.Handled = true;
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
            Changed(false);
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
            string text = _scene == null ? "" : _scene.HasReflections ? "Illuminance on the surfaces, with reflections" : "Illuminance on the surfaces, direct light only";
            SceneHit hit = p is Point at && _scene != null ? At(at) : null;
            if (hit != null && !double.IsNaN(hit.Lux))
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
            Changed(true);
        }

        void UpdateTools()
        {
            foreach (Button b in new[] { OverviewBtn, TopBtn, InsideBtn, ColoursBtn, PictureBtn, PhotoBtn, SaveBtn })
                if (b != null) b.IsEnabled = _scene != null;
            PhotoBtn?.SetResourceReference(StyleProperty, _photo != null || _photoWork != null ? "ViewerTool.Active" : "ViewerTool");
            if (PhotoIcon != null) PhotoIcon.Kind = _photoWork != null ? MaterialDesignThemes.Wpf.PackIconKind.Close : MaterialDesignThemes.Wpf.PackIconKind.CameraOutline;
            if (PhotoBtn != null)
                PhotoBtn.ToolTip = _photoWork != null ? "Stop making the picture" : _photo != null ? "Back to the 3D view"
                    : "Photorealistic picture from here, with the model's materials and furniture";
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
            UpdateTools();
            Changed(true);
        }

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
            UpdateTools();
            ShowReading(null);
        }

        async void Photo_Click(object sender, RoutedEventArgs e)
        {
            if (_photoWork != null) { _photoWork.Cancel(); return; }
            if (_photo != null) { Changed(true); return; }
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
                int room = CyclesScene.RoomAt(input.Rooms, camera.Eye);
                double height = room >= 0 && room < _scene.CeilingHeights.Length ? _scene.CeilingHeights[room] : RoomPolygon.DefaultCeilingHeightM;
                (Vec3 min, Vec3 max) = CyclesScene.BoxOf(input.Rooms[Math.Max(0, room)], height);
                Reading("Reading the building from Revit…");
                Task<PhotoModel> reading = OnReadModel(input, min, max);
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
                _version++;                                      // a 3D picture still being drawn is out of date
                _isFine = false;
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
        }
    }
}
