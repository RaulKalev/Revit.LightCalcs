using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Visualization;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using D3D = SharpDX.Direct3D11;
using Point = System.Windows.Point;

namespace LightCalcs.UI
{
    /// <summary>
    /// The triangles of a scene drawn by the graphics card, straight into a window of its own inside ours. Revit runs WPF without
    /// the graphics card (<c>RenderOptions.ProcessRenderMode</c>), so WPF's own 3D is drawn by the processor there. Nothing of
    /// WPF can be drawn over this: hide it to show something in its place. Only on the window's thread. Dispose it before the window
    /// closes: WPF keeps the window of an HwndHost, and with it the card's memory, until Revit ends.
    /// </summary>
    public sealed class Direct3DView : HwndHost
    {
        public event Action<Point, MouseButton, bool> Pressed;
        public event Action<Point> Moved;
        public event Action Released, Left;
        public event Action<int> Wheeled;
        /// <summary>What to tell the user when the card, and Windows' stand-in for it, cannot be used.</summary>
        public event Action<string> Failed;

        /// <summary>The surface's size in device pixels.</summary>
        public int PixelWidth { get; private set; }
        public int PixelHeight { get; private set; }
        public int Triangles { get; private set; }
        /// <summary>Frames drawn since the start.</summary>
        public int Frames { get; private set; }
        public string Card { get; private set; } = "";

        List<SceneMesh> _scene = new List<SceneMesh>();
        Vec3 _centre;                        // the corners are kept from here, so they stay exact far from the model's origin
        SceneCamera _camera;
        System.Windows.Media.Color _back = Colors.Black;

        IntPtr _window;
        bool _isTracking, _hasFailed, _isBusy;

        // ------------------------------------------------------------------ what is shown

        public void Show(List<SceneMesh> scene)
        {
            _scene = scene ?? new List<SceneMesh>();
            Triangles = 0;
            foreach (SceneMesh m in _scene) Triangles += m.Triangles.Length / 3;
            _centre = _scene.Count > 0 ? new Vec3(_scene[0].Points[0], _scene[0].Points[1], _scene[0].Points[2]) : Vec3.Zero;
            if (_device != null) Try(Upload);
            Draw();
        }

        public void Look(SceneCamera camera) { _camera = camera; Draw(); }

        public void SetBackground(System.Windows.Media.Color c) { _back = c; Draw(); }

        // ------------------------------------------------------------------ the window

        protected override HandleRef BuildWindowCore(HandleRef parent)
        {
            const int child = 0x40000000, visible = 0x10000000, clipSiblings = 0x04000000, clipChildren = 0x02000000, notify = 0x100;
            _window = CreateWindowEx(0, "static", "", child | visible | clipSiblings | clipChildren | notify, 0, 0, 1, 1, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (_window == IntPtr.Zero) throw new InvalidOperationException("The window for the 3D view could not be made (" + Marshal.GetLastWin32Error() + ").");
            _hasFailed = false;
            return new HandleRef(this, _window);
        }

        protected override void DestroyWindowCore(HandleRef window)
        {
            _window = IntPtr.Zero;                               // nothing is drawn from here on
            Free();
            DestroyWindow(window.Handle);
        }

        protected override IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            handled = true;
            switch (msg)
            {
                case 0x84: return (IntPtr)1;                                            // hit test: the mouse is ours
                case 0x14: return (IntPtr)1;                                            // no background, it would flicker
                case 0x20: SetCursor(LoadCursor(IntPtr.Zero, (IntPtr)32512)); return (IntPtr)1;
                case 0x0F: ValidateRect(hwnd, IntPtr.Zero); Draw(); return IntPtr.Zero;
                case 0x201: case 0x203: Press(lParam, MouseButton.Left, msg == 0x203); return IntPtr.Zero;
                case 0x204: case 0x206: Press(lParam, MouseButton.Right, false); return IntPtr.Zero;
                case 0x207: case 0x209: Press(lParam, MouseButton.Middle, msg == 0x209); return IntPtr.Zero;
                case 0x202: case 0x205: case 0x208: ReleaseCapture(); return IntPtr.Zero; // the next one tells that it ended
                case 0x215: Released?.Invoke(); return IntPtr.Zero;
                case 0x200:
                    if (!_isTracking)
                    {
                        var track = new Tracking { Size = Marshal.SizeOf(typeof(Tracking)), Flags = 2, Window = hwnd };
                        _isTracking = TrackMouseEvent(ref track);
                    }
                    Moved?.Invoke(At(lParam));
                    return IntPtr.Zero;
                case 0x2A3: _isTracking = false; Left?.Invoke(); return IntPtr.Zero;
                case 0x20A: Wheeled?.Invoke((short)((long)wParam >> 16)); return IntPtr.Zero;
                case 0x05: handled = false; Draw(); return IntPtr.Zero;
            }
            handled = false;
            return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
        }

        void Press(IntPtr at, MouseButton button, bool twice)
        {
            SetCapture(_window);
            Pressed?.Invoke(At(at), button, twice);
        }

        Point At(IntPtr lParam)
        {
            long v = (long)lParam;
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            return new Point((short)v / dpi.DpiScaleX, (short)(v >> 16) / dpi.DpiScaleY);
        }

        // ------------------------------------------------------------------ the graphics card

        /// <summary>The computer's graphics cards as Windows lists them, a line each, for the graphics card test.</summary>
        public static List<string> Cards()
        {
            var lines = new List<string>();
            using (var factory = new Factory1())
                foreach (Adapter1 a in factory.Adapters1)
                    using (a)
                    {
                        AdapterDescription1 d = a.Description1;
                        if ((d.Flags & AdapterFlags.Software) != 0) continue;
                        string driver = a.IsInterfaceSupported(typeof(SharpDX.DXGI.Device), out long v) ? $", driver {v >> 48 & 0xffff}.{v >> 32 & 0xffff}.{v >> 16 & 0xffff}.{v & 0xffff}" : "";
                        lines.Add($"{d.Description.TrimEnd('\0', ' ')}, {(long)d.DedicatedVideoMemory / (1024 * 1024)} MB of its own{driver}");
                    }
            return lines;
        }

        /// <summary>Which card the 3D view gets, found the way <see cref="Start"/> does it.</summary>
        public static string CardInUse()
        {
            try
            {
                using (var device = new D3D.Device(DriverType.Hardware, DeviceCreationFlags.BgraSupport, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0))
                using (var dxgi = device.QueryInterface<SharpDX.DXGI.Device1>())
                using (Adapter adapter = dxgi.Adapter)
                    return $"Drawn by {adapter.Description.Description.TrimEnd('\0', ' ')} (Direct3D {device.FeatureLevel.ToString().Replace("Level_", "").Replace('_', '.')})";
            }
            catch (SharpDXException e) { return $"NOT drawn by a graphics card but by the processor ({e.Message.Trim()})"; }
        }

        static readonly string Shaders = FormattableString.Invariant(
            $"static const float LEAST = {SceneGeometry.LeastValue}, MOST = {SceneGeometry.MostValue}, SHADES = {SceneGeometry.Shades};") + @"
cbuffer View : register(b0) { float4 Across, Up, Away, Near; };
Texture2D Colours : register(t0);
SamplerState Even : register(s0);
struct Corner { float4 At : SV_POSITION; float2 Place : TEXCOORD0; };
Corner SceneVS(float3 at : POSITION, float place : TEXCOORD0)
{
    float4 p = float4(at, 1);
    Corner c;
    // The nearest has depth 1, the farthest 0: exact at every distance
    c.At = float4(dot(p, Across), dot(p, Up), Near.x, dot(p, Away));
    c.Place = float2(place, 0.5);
    return c;
}
// A place of 2 and more is a value and 2: its colour is looked up at four points of the pixel, so the steps have smooth edges
float4 OfValue(float v)
{
    float share = saturate(log(max(v, LEAST) / LEAST) / log(MOST / LEAST));
    return Colours.SampleLevel(Even, float2((share * (SHADES - 1) + 0.5) / SHADES, 0.5), 0);
}
float4 ColourPS(Corner c) : SV_TARGET
{
    float v = c.Place.x - 2, x = ddx(v), y = ddy(v);
    if (c.Place.x < 1.5) return Colours.SampleLevel(Even, c.Place, 0);
    return (OfValue(v + 0.125 * x + 0.375 * y) + OfValue(v - 0.375 * x + 0.125 * y) + OfValue(v + 0.375 * x - 0.125 * y) + OfValue(v - 0.125 * x - 0.375 * y)) / 4;
}";

        [StructLayout(LayoutKind.Sequential)]
        struct View { public RawVector4 Across, Up, Away, Near; }

        sealed class Mesh
        {
            public D3D.Buffer Corners, Triangles;
            public ShaderResourceView Colours;
            public int Count;
            public bool IsTwoSided, IsLines, IsModel;
            public int Order;
            public SceneObject InWall;
        }

        D3D.Device _device;
        DeviceContext _context;
        SwapChain1 _chain;
        Texture2D _target, _depth;
        RenderTargetView _targetView;
        DepthStencilView _depthView;
        VertexShader _sceneShader;
        PixelShader _colourShader;
        InputLayout _layout;
        D3D.Buffer _view;
        SamplerState _even;
        RasterizerState _oneSided, _twoSided;
        readonly RasterizerState[] _modelFront = new RasterizerState[SceneRenderer.NearerSteps], _modelBack = new RasterizerState[SceneRenderer.NearerSteps];
        DepthStencilState _nearest;
        BlendState _mix;
        readonly List<Mesh> _meshes = new List<Mesh>();
        readonly List<IDisposable> _made = new List<IDisposable>();

        T Made<T>(T thing) where T : IDisposable { _made.Add(thing); return thing; }

        void Start()
        {
            var levels = new[] { FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 };
            try { _device = new D3D.Device(DriverType.Hardware, DeviceCreationFlags.BgraSupport, levels); }
            catch (SharpDXException e)
            {
                FileLogger.Log($"3D view: no graphics card with Direct3D 11 ({e.Message.Trim()}), the processor draws");
                _device = new D3D.Device(DriverType.Warp, DeviceCreationFlags.BgraSupport, levels);
            }
            _context = _device.ImmediateContext;
            using (var dxgi = _device.QueryInterface<SharpDX.DXGI.Device1>())
            using (Adapter adapter = dxgi.Adapter)
            using (var factory = adapter.GetParent<Factory2>())
            {
                dxgi.MaximumFrameLatency = 1;                    // the picture follows the hand
                Card = adapter.Description.Description.TrimEnd('\0', ' ');
                var d = new SwapChainDescription1
                {
                    Width = PixelWidth, Height = PixelHeight, Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
                    Usage = Usage.RenderTargetOutput, BufferCount = 2, SwapEffect = SwapEffect.FlipDiscard, Scaling = Scaling.Stretch, AlphaMode = AlphaMode.Ignore
                };
                _chain = new SwapChain1(factory, _device, _window, ref d);
                factory.MakeWindowAssociation(_window, WindowAssociationFlags.IgnoreAll);
            }
            using (CompilationResult scene = ShaderBytecode.Compile(Shaders, "SceneVS", "vs_4_0"), colour = ShaderBytecode.Compile(Shaders, "ColourPS", "ps_4_0"))
            {
                _sceneShader = Made(new VertexShader(_device, scene));
                _colourShader = Made(new PixelShader(_device, colour));
                _layout = Made(new InputLayout(_device, scene, new[] { new InputElement("POSITION", 0, Format.R32G32B32_Float, 0, 0), new InputElement("TEXCOORD", 0, Format.R32_Float, 12, 0) }));
            }
            _view = Made(new D3D.Buffer(_device, Utilities.SizeOf<View>(), ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None, ResourceOptionFlags.None, 0));
            _even = Made(new SamplerState(_device, new SamplerStateDescription
            {
                Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp,
                ComparisonFunction = Comparison.Never, MaximumAnisotropy = 1, MaximumLod = float.MaxValue
            }));
            RasterizerState Sides(CullMode cull, int nearer = 0) => Made(new RasterizerState(_device, new RasterizerStateDescription
            { FillMode = FillMode.Solid, CullMode = cull, IsFrontCounterClockwise = true, IsDepthClipEnabled = true, IsMultisampleEnabled = true, DepthBias = nearer }));
            _oneSided = Sides(CullMode.Back);
            _twoSided = Sides(CullMode.None);
            // Steps of 2^-23 to 2^-24 of the depth itself, which grows towards the eye
            for (int i = 0; i < SceneRenderer.NearerSteps; i++)
            {
                _modelFront[i] = Sides(CullMode.Back, (int)(SceneRenderer.Nearer(i, true) * (1 << 23)));
                _modelBack[i] = Sides(CullMode.Front, (int)(SceneRenderer.Nearer(i, false) * (1 << 23)));
            }
            _nearest = Made(new DepthStencilState(_device, new DepthStencilStateDescription { IsDepthEnabled = true, DepthWriteMask = DepthWriteMask.All, DepthComparison = Comparison.GreaterEqual }));
            BlendStateDescription mix = BlendStateDescription.Default();
            mix.RenderTarget[0] = new RenderTargetBlendDescription(true, BlendOption.SourceAlpha, BlendOption.InverseSourceAlpha, BlendOperation.Add, BlendOption.One, BlendOption.InverseSourceAlpha, BlendOperation.Add, ColorWriteMaskFlags.All);
            _mix = Made(new BlendState(_device, mix));
            Surfaces();
            Upload();
        }

        /// <summary>The surfaces drawn on, as large as the window, four samples a pixel.</summary>
        void Surfaces()
        {
            Texture2D Surface(Format format, BindFlags use) => new Texture2D(_device, new Texture2DDescription
            { Width = PixelWidth, Height = PixelHeight, ArraySize = 1, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(4, 0), Usage = ResourceUsage.Default, BindFlags = use });
            _target = Surface(Format.B8G8R8A8_UNorm, BindFlags.RenderTarget);
            _targetView = new RenderTargetView(_device, _target);
            _depth = Surface(Format.D32_Float, BindFlags.DepthStencil);
            _depthView = new DepthStencilView(_device, _depth);
        }

        void FreeSurfaces()
        {
            if (_context != null && _context.NativePointer != IntPtr.Zero) _context.OutputMerger.ResetTargets();
            Utilities.Dispose(ref _targetView); Utilities.Dispose(ref _target);
            Utilities.Dispose(ref _depthView); Utilities.Dispose(ref _depth);
        }

        ShaderResourceView Picture(byte[] bgra, int width, int height)
        {
            GCHandle pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
            try
            {
                var d = new Texture2DDescription
                {
                    Width = width, Height = height, ArraySize = 1, MipLevels = 1, Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource
                };
                using (var t = new Texture2D(_device, d, new DataRectangle(pin.AddrOfPinnedObject(), width * 4))) return new ShaderResourceView(_device, t);
            }
            finally { pin.Free(); }
        }

        void FreeMeshes()
        {
            foreach (Mesh m in _meshes) { m.Corners?.Dispose(); m.Triangles?.Dispose(); m.Colours?.Dispose(); }
            _meshes.Clear();
        }

        void Upload()
        {
            FreeMeshes();
            foreach (SceneMesh m in _scene)
            {
                int n = m.Place.Length;
                var corners = new float[n * 4];
                // From the middle of the first colour to the middle of the last one; the shader finds the place of a value itself
                const float shades = SceneGeometry.Shades;
                for (int i = 0; i < n; i++)
                {
                    corners[i * 4] = (float)(m.Points[i * 3] - _centre.X);
                    corners[i * 4 + 1] = (float)(m.Points[i * 3 + 1] - _centre.Y);
                    corners[i * 4 + 2] = (float)(m.Points[i * 3 + 2] - _centre.Z);
                    corners[i * 4 + 3] = m.IsValue ? 2 + m.Place[i] : (m.Place[i] * (shades - 1) + 0.5f) / shades;
                }
                var mesh = new Mesh { Count = m.Triangles.Length, IsTwoSided = m.IsTwoSided, IsLines = m.IsLines, IsModel = m.IsModel, Order = m.Order, InWall = m.Object };
                _meshes.Add(mesh);
                mesh.Corners = D3D.Buffer.Create(_device, BindFlags.VertexBuffer, corners, 0, ResourceUsage.Immutable);
                mesh.Triangles = D3D.Buffer.Create(_device, BindFlags.IndexBuffer, m.Triangles, 0, ResourceUsage.Immutable);
                mesh.Colours = Picture(m.Colours, SceneGeometry.Shades, 1);
            }
        }

        /// <summary>
        /// Gives everything back. A view that nobody disposed comes here after the garbage collector took its parts, in any order: each
        /// step stands alone, so nothing is thrown into Revit's message loop. The card's memory is lost then: only Dispose gives it back.
        /// </summary>
        void Free()
        {
            void Step(Action work)
            {
                try { work(); }
                catch (Exception e) { FileLogger.Log($"3D view, giving back: {e.Message}"); }
            }
            bool isThere = _context != null && _context.NativePointer != IntPtr.Zero;
            if (isThere) Step(() => _context.ClearState());
            Step(FreeSurfaces);
            Step(FreeMeshes);
            foreach (IDisposable d in _made) Step(d.Dispose);
            _made.Clear();
            Step(() => Utilities.Dispose(ref _chain));
            if (isThere) Step(() => _context.Flush());           // the window's surface goes only now
            _context = null;                                     // goes with its device
            Step(() => Utilities.Dispose(ref _device));
            _device = null;
        }

        // ------------------------------------------------------------------ drawing

        /// <summary>Draws now and waits for the screen's turn, so a movement gives one frame for each picture of the screen.</summary>
        void Draw()
        {
            if (_window == IntPtr.Zero || _camera == null || _hasFailed || !IsVisible || !GetClientRect(_window, out Box box)) return;
            int w = box.Right - box.Left, h = box.Bottom - box.Top;
            if (w < 8 || h < 8) return;
            Try(() =>
            {
                if (_device == null) { PixelWidth = w; PixelHeight = h; Start(); }
                else if (w != PixelWidth || h != PixelHeight)
                {
                    PixelWidth = w; PixelHeight = h;
                    FreeSurfaces();
                    _chain.ResizeBuffers(0, w, h, Format.Unknown, SwapChainFlags.None);
                    Surfaces();
                }
                Paint();
            });
        }

        /// <summary>
        /// When the card was taken away (new driver, sleep) all is made again, once. Making or freeing the surface can send this window
        /// messages that ask for a picture: those are left out while something is under way.
        /// </summary>
        void Try(Action work)
        {
            if (_isBusy) return;
            _isBusy = true;
            try { TryTwice(work); }
            finally { _isBusy = false; }
        }

        void TryTwice(Action work)
        {
            for (int again = 0; ; again++)
                try { work(); return; }
                catch (Exception e)
                {
                    FileLogger.Log($"3D view on {Card}: {e}");
                    Free();
                    if (again == 0 && e is SharpDXException) { work = () => { if (PixelWidth > 0) { Start(); Paint(); } }; continue; }
                    _hasFailed = true;
                    Failed?.Invoke("The graphics card could not draw the 3D view: " + e.Message.Trim());
                    return;
                }
        }

        void Paint()
        {
            if (_camera == null) return;
            DeviceContext c = _context;
            c.OutputMerger.SetTargets(_depthView, _targetView);
            c.ClearRenderTargetView(_targetView, new RawColor4(_back.R / 255f, _back.G / 255f, _back.B / 255f, 1));
            c.ClearDepthStencilView(_depthView, DepthStencilClearFlags.Depth, 0, 0);
            c.Rasterizer.SetViewport(0, 0, PixelWidth, PixelHeight);
            c.VertexShader.SetConstantBuffer(0, _view);
            c.PixelShader.Set(_colourShader);
            c.PixelShader.SetSampler(0, _even);

            Vec3 eye = _camera.Eye - _centre, f = _camera.Forward, up = _camera.Up, right = Vec3.Cross(f, up);
            double tall = 1 / Math.Tan(_camera.FieldOfViewDeg * Math.PI / 360), wide = tall * PixelHeight / PixelWidth;
            RawVector4 Along(Vec3 axis, double scale) => new RawVector4((float)(axis.X * scale), (float)(axis.Y * scale), (float)(axis.Z * scale), (float)(-Vec3.Dot(axis, eye) * scale));
            var view = new View { Across = Along(right, wide), Up = Along(up, tall), Away = Along(f, 1), Near = new RawVector4(0.03f, 0, 0, 0) };
            c.UpdateSubresource(ref view, _view);
            c.VertexShader.Set(_sceneShader);
            c.InputAssembler.InputLayout = _layout;
            c.OutputMerger.SetDepthStencilState(_nearest);
            c.OutputMerger.SetBlendState(_mix);
            // What one sees through comes last in the scene
            foreach (Mesh m in _meshes)
            {
                if (m.InWall != null && !m.InWall.IsSeenFrom(_camera.Eye)) continue;
                c.Rasterizer.State = m.IsModel ? _modelFront[m.Order % SceneRenderer.NearerSteps] : m.IsTwoSided ? _twoSided : _oneSided;
                c.InputAssembler.PrimitiveTopology = m.IsLines ? PrimitiveTopology.LineList : PrimitiveTopology.TriangleList;
                c.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(m.Corners, 16, 0));
                c.InputAssembler.SetIndexBuffer(m.Triangles, Format.R32_UInt, 0);
                c.PixelShader.SetShaderResource(0, m.Colours);
                c.DrawIndexed(m.Count, 0, 0);
                if (!m.IsModel || !m.IsTwoSided) continue;
                c.Rasterizer.State = _modelBack[m.Order % SceneRenderer.NearerSteps];
                c.DrawIndexed(m.Count, 0, 0);
            }
            using (Texture2D screen = _chain.GetBackBuffer<Texture2D>(0)) c.ResolveSubresource(_target, 0, screen, 0, Format.B8G8R8A8_UNorm);
            _chain.Present(1, PresentFlags.None);
            Frames++;
        }

        // ------------------------------------------------------------------ Windows

        [StructLayout(LayoutKind.Sequential)] struct Box { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct Tracking { public int Size, Flags; public IntPtr Window; public int HoverTime; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateWindowEx(int exStyle, string className, string name, int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr window);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window, out Box box);
        [DllImport("user32.dll")] static extern bool ValidateRect(IntPtr window, IntPtr box);
        [DllImport("user32.dll")] static extern IntPtr SetCapture(IntPtr window);
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr cursor);
        [DllImport("user32.dll", EntryPoint = "LoadCursorW")] static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);
        [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref Tracking track);
    }
}
