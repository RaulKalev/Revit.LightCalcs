using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MaterialDesignThemes.Wpf;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;
using LightCalcs.Visualization;
using LightCalcs.UI.Language;

namespace LightCalcs.UI
{
    /// <summary>
    /// The colour scale under the plan and the 3D view, as in DIALux evo: the values of the colours, two handles that move 1 and
    /// 3000 lx to other colours, a button that puts them back, and in 3D what the colours show (lx or cd/m²) and how they change
    /// (seamless or in steps). Drawn by <see cref="ColourBarPainter"/>.
    /// </summary>
    public sealed class ColourScaleBar : UserControl
    {
        readonly SKElement _bar = new SKElement { Height = ColourBarPainter.Height, VerticalAlignment = VerticalAlignment.Center };
        readonly Button _reset, _lux, _luminance, _seamless, _steps;
        readonly TextBlock _unit;
        readonly StackPanel _choices = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        readonly SKTypeface _face = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default;

        ColourBands _bands = FalseColourScale.Standard;
        int _dragged;                                                    // -1 the low handle, 1 the high one, 0 none

        /// <summary>The user moved a handle; false while it is still held.</summary>
        public event Action<FalseColourScale, bool> ScaleChanged;
        /// <summary>The user chose <see cref="IsSeamless"/> or <see cref="IsLuminance"/>.</summary>
        public event Action ChoiceChanged;

        public bool IsSeamless { get; private set; }
        public bool IsLuminance { get; private set; }

        public ColourScaleBar()
        {
            AutomationProperties.SetName(this, UiText.T("Colour scale"));
            _reset = Tool(new PackIcon { Width = 16, Height = 16, Kind = PackIconKind.Restore }, "Standard colour scale", "Back to the standard colour scale", () => Move(FalseColourScale.Standard, true));
            _unit = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
            _unit.SetResourceReference(StyleProperty, "Type.Caption");
            _lux = Tool("lx", "Illuminance", "Illuminance on the surfaces, lx", () => Choose(IsSeamless, false));
            _luminance = Tool("cd/m²", "Luminance", "Luminance: the light the surfaces reflect, cd/m²", () => Choose(IsSeamless, true));
            _seamless = Tool("Seamless", "Seamless transition", "Colours run into each other", () => Choose(true, IsLuminance));
            _steps = Tool("Steps", "Increments", "Colours change in steps", () => Choose(false, IsLuminance));
            foreach (Button b in new[] { _lux, _luminance, _seamless, _steps }) _choices.Children.Add(b);

            var row = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(_reset, Dock.Left);
            DockPanel.SetDock(_choices, Dock.Right);
            DockPanel.SetDock(_unit, Dock.Right);
            row.Children.Add(_reset);
            row.Children.Add(_choices);
            row.Children.Add(_unit);
            row.Children.Add(_bar);
            Content = row;

            _bar.PaintSurface += Paint;
            _bar.MouseLeftButtonDown += (s, e) =>
            {
                if (!(_bands is FalseColourScale scale)) return;
                _dragged = ColourBarPainter.HandleAt(Box, scale, At(e), PixelScale);
                if (_dragged != 0) _bar.CaptureMouse();
                e.Handled = true;
            };
            _bar.MouseMove += (s, e) =>
            {
                if (!(_bands is FalseColourScale scale)) return;
                SKPoint p = At(e);
                if (_dragged == 0) { _bar.Cursor = ColourBarPainter.HandleAt(Box, scale, p, PixelScale) != 0 ? Cursors.SizeWE : Cursors.Arrow; return; }
                int band = ColourBarPainter.BandAt(scale, p.X / Math.Max(1, Box.Width));
                Move(_dragged < 0 ? scale.WithLow(band) : scale.WithHigh(band), false);
            };
            _bar.MouseLeftButtonUp += (s, e) => _bar.ReleaseMouseCapture();
            _bar.LostMouseCapture += (s, e) =>
            {
                if (_dragged == 0) return;
                _dragged = 0;
                if (_bands is FalseColourScale scale) ScaleChanged?.Invoke(scale, true);
            };
            _bar.ToolTip = UiText.T("Drag a handle to move the value 1 or 3000 lx to another colour");
            Update();
        }

        Button Tool(object content, string name, string tip, Action click)
        {
            var b = new Button { Content = content, Cursor = Cursors.Arrow, ToolTip = UiText.T(tip) };
            if (content is string text) { b.Content = new TextBlock { Text = UiText.T(text), FontSize = 12, Margin = new Thickness(8, 0, 8, 0) }; b.Width = double.NaN; }
            AutomationProperties.SetName(b, UiText.T(name));
            b.SetResourceReference(StyleProperty, "ViewerTool");
            b.Click += (s, e) => click();
            return b;
        }

        /// <summary>Shows the scale of the colours in the view, and for a quantity without choices its unit.</summary>
        public void Show(ColourBands bands, string unit)
        {
            _bands = bands ?? FalseColourScale.Standard;
            _unit.Text = unit ?? "";
            Update();
        }

        /// <summary>Shows the choices of the 3D view; luminance only when the surfaces' reflectances are known.</summary>
        public void ShowChoices(bool isSeamless, bool isLuminance, bool hasLuminance)
        {
            _choices.Visibility = Visibility.Visible;
            IsSeamless = isSeamless;
            IsLuminance = isLuminance && hasLuminance;
            _luminance.IsEnabled = hasLuminance;
            _luminance.ToolTip = UiText.T(hasLuminance ? "Luminance: the light the surfaces reflect, cd/m²" : "Luminance needs normal lighting, where the surfaces' reflectances are known");
            ToolTipService.SetShowOnDisabled(_luminance, true);
            Update();
        }

        void Choose(bool isSeamless, bool isLuminance)
        {
            if (isSeamless == IsSeamless && isLuminance == IsLuminance) return;
            IsSeamless = isSeamless;
            IsLuminance = isLuminance;
            Update();
            ChoiceChanged?.Invoke();
        }

        void Move(FalseColourScale scale, bool isFinal)
        {
            if (!(_bands is FalseColourScale old) || old.Low == scale.Low && old.High == scale.High) return;
            _bands = scale;
            Update();
            ScaleChanged?.Invoke(scale, isFinal);
        }

        void Update()
        {
            var scale = _bands as FalseColourScale;
            _reset.Visibility = scale != null ? Visibility.Visible : Visibility.Collapsed;
            _reset.IsEnabled = scale != null && !scale.IsStandard;
            _unit.Visibility = _unit.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            void Mark(Button b, bool on) => b.SetResourceReference(StyleProperty, on ? "ViewerTool.Active" : "ViewerTool");
            Mark(_lux, !IsLuminance); Mark(_luminance, IsLuminance); Mark(_seamless, IsSeamless); Mark(_steps, !IsSeamless);
            _bar.InvalidateVisual();
        }

        // The canvas is in device pixels, the mouse is not
        float PixelScale => (float)VisualTreeHelper.GetDpi(this).DpiScaleX;
        SKRect Box => new SKRect(0, 0, (float)_bar.ActualWidth * PixelScale, (float)_bar.ActualHeight * PixelScale);
        SKPoint At(MouseEventArgs e) { Point p = e.GetPosition(_bar); return new SKPoint((float)p.X * PixelScale, (float)p.Y * PixelScale); }

        void Paint(object sender, SKPaintSurfaceEventArgs e)
        {
            e.Surface.Canvas.Clear(SKColors.Transparent);
            ColourBarPainter.Draw(e.Surface.Canvas, new SKRect(0, 0, e.Info.Width, e.Info.Height), _bands, IsSeamless, PixelScale, _face, new SKColor(0xA0, 0xA0, 0xA0), _bands is FalseColourScale);
        }
    }
}
