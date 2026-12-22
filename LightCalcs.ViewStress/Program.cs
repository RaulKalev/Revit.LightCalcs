// Opens and closes a small window with LightCalcs' 3D view many times, without Revit. Usage: ViewStress dispose|leak <times>
// or: ViewStress cardtest <picture.png>, which runs the graphics card test in its window and saves how the window looks
using System; using System.Collections.Generic; using System.Diagnostics; using System.Linq; using System.Reflection; using System.Runtime.InteropServices;
using System.Windows; using System.Windows.Interop; using System.Windows.Threading;
using LightCalcs.Domain; using LightCalcs.UI; using LightCalcs.Visualization;
static class Program
{
    [DllImport("user32.dll")] static extern int GetGuiResources(IntPtr p, int what);
    static void Set(object o, string n, object v) => o.GetType().GetProperty(n).GetSetMethod(true).Invoke(o, new[] { v });
    static List<SceneMesh> Scene()
    {
        const int n = 300; var p = new float[n * n * 3]; var place = new float[n * n]; var t = new List<int>();
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) { int i = y * n + x; p[i * 3] = x * 10f / n; p[i * 3 + 1] = y * 10f / n; p[i * 3 + 2] = (float)Math.Sin(x * .1) * .2f; place[i] = x / (float)n;
            if (x < n - 1 && y < n - 1) t.AddRange(new[] { i, i + 1, i + n, i + 1, i + n + 1, i + n }); }
        var c = new byte[SceneGeometry.Shades * 4]; for (int i = 0; i < c.Length; i++) c[i] = (byte)(i % 4 == 3 ? 255 : i / 32);
        var m = (SceneMesh)Activator.CreateInstance(typeof(SceneMesh), true);
        Set(m, "Points", p); Set(m, "Place", place); Set(m, "Triangles", t.ToArray()); Set(m, "Colours", c); Set(m, "IsTwoSided", true);
        return new List<SceneMesh> { m };
    }
    static void Pump(double ms)
    {
        var f = new DispatcherFrame(); var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (s, e) => { t.Stop(); f.Continue = false; }; t.Start(); Dispatcher.PushFrame(f);
    }
    static void Report(string what)
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); var q = Process.GetCurrentProcess(); q.Refresh();
        Console.WriteLine($"{what}: private {q.PrivateMemorySize64 >> 20} MB, handles {q.HandleCount}, threads {q.Threads.Count}, user objects {GetGuiResources(q.Handle, 1)}, gdi {GetGuiResources(q.Handle, 0)}");
    }
    [STAThread] static int Main(string[] a)
    {
        if (a[0] == "cardtest") return CardTest(a[1]);
        bool dispose = a[0] == "dispose"; int times = int.Parse(a[1]); string failed = null; int frames = 0; double slowest = 0;
        RenderOptions();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var scene = Scene(); Report("start");
        for (int k = 1; k <= times; k++)
        {
            var v = new Direct3DView(); v.Failed += s => failed = s;
            var w = new Window { Width = 420, Height = 320, Left = 20, Top = 20, ShowActivated = false, ShowInTaskbar = false, Title = "LightCalcs view test", Content = v };
            var cam = SceneCamera.Standing(new Vec3(5, -6, 4), 90);
            v.Show(scene); v.Look(cam); w.Show(); Pump(60);
            for (int i = 0; i < 5; i++) { cam.Turn(1, 0); v.Look(cam); Pump(1); }
            if (k % 5 == 0) { w.Width = 500; Pump(20); }
            frames += v.Frames; var s2 = Stopwatch.StartNew();
            if (dispose) w.Closing += (s, e) => v.Dispose();
            w.Close(); Pump(20); slowest = Math.Max(slowest, s2.Elapsed.TotalMilliseconds);
            if (k == 1) Console.WriteLine("card: " + v.Card);
            if (k % 20 == 0 || k == times) Report($"after {k}");
        }
        var p = Process.GetCurrentProcess(); TimeSpan c0 = p.TotalProcessorTime; Pump(5000); p.Refresh();
        Console.WriteLine($"mode {a[0]}, frames {frames}, slowest close {slowest:0} ms, processor in 5 s of rest {(p.TotalProcessorTime - c0).TotalMilliseconds:0} ms, failed: {failed ?? "no"}");
        return failed == null && frames > 0 ? 0 : 1;
    }
    static int CardTest(string png)
    {
        RenderOptions();
        new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var w = new CardTestWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = 20, Top = 20, ShowActivated = false };
        w.Show();
        var again = (System.Windows.Controls.Button)w.FindName("AgainButton");
        for (int i = 0; i < 1200 && (i < 4 || !again.IsEnabled); i++) Pump(500);
        var root = (FrameworkElement)w.Content;
        var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.ActualWidth * 2, (int)w.ActualHeight * 2, 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
        var all = new System.Windows.Media.DrawingVisual();
        using (var d = all.RenderOpen())
        {
            d.DrawRectangle(w.Background, null, new Rect(0, 0, w.ActualWidth, w.ActualHeight));
            d.DrawRectangle(new System.Windows.Media.VisualBrush(root) { Stretch = System.Windows.Media.Stretch.None }, null, new Rect(root.Margin.Left, root.Margin.Top, root.ActualWidth, root.ActualHeight));
        }
        picture.Render(all);
        var file = new System.Windows.Media.Imaging.PngBitmapEncoder(); file.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture));
        using (var s = System.IO.File.Create(png)) file.Save(s);
        Console.WriteLine(((System.Windows.Controls.TextBlock)w.FindName("VerdictText")).Text);
        Console.WriteLine(((System.Windows.Controls.TextBox)w.FindName("LogBox")).Text);
        bool done = again.IsEnabled; w.Close(); return done ? 0 : 1;
    }
    static void RenderOptions() => System.Windows.Media.RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
}
