using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Shell;
using LightCalcs.UI.Language;
using MaterialDesignThemes.Wpf;

namespace LightCalcs.UI
{
    /// <summary>
    /// The main window's frame for the plugin's other windows: no Windows title bar; the top strip moves the window and has the
    /// same buttons. The window's top <see cref="CaptionHeight"/> units must hold no controls of its own.
    /// </summary>
    public static class DialogFrame
    {
        public const double CaptionHeight = 52;

        /// <summary>Call after InitializeComponent.</summary>
        public static void Apply(Window window)
        {
            WindowChrome.SetWindowChrome(window, new WindowChrome
            {
                CaptionHeight = CaptionHeight, CornerRadius = new CornerRadius(0), GlassFrameThickness = new Thickness(0, 0, 0, 1),
                NonClientFrameEdges = NonClientFrameEdges.None, ResizeBorderThickness = new Thickness(6), UseAeroCaptionButtons = false
            });

            var content = (UIElement)window.Content;
            window.Content = null;
            var root = new Grid();
            root.SetResourceReference(Panel.BackgroundProperty, "Window.Background");
            root.Children.Add(content);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
            PackIcon size = null;
            Button resize = null;
            if (window.ResizeMode == ResizeMode.CanResize || window.ResizeMode == ResizeMode.CanResizeWithGrip)
            {
                resize = CaptionButton(size = Icon(PackIconKind.WindowMaximize), "CaptionButton", "Maximize");
                resize.Click += (s, e) =>
                {
                    if (window.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(window);
                    else SystemCommands.MaximizeWindow(window);
                };
                buttons.Children.Add(resize);
            }
            Button close = CaptionButton(Icon(PackIconKind.WindowClose), "CaptionCloseButton", "Close");
            close.Click += (s, e) => window.Close();
            buttons.Children.Add(close);
            root.Children.Add(buttons);
            window.Content = root;

            window.StateChanged += (s, e) =>
            {
                // A maximized window with its own frame extends past the work area by the resize frame
                bool isMaximized = window.WindowState == WindowState.Maximized;
                Thickness frame = SystemParameters.WindowResizeBorderThickness;
                root.Margin = isMaximized ? new Thickness(frame.Left + 4, frame.Top + 4, frame.Right + 4, frame.Bottom + 4) : new Thickness(0);
                if (resize == null) return;
                size.Kind = isMaximized ? PackIconKind.WindowRestore : PackIconKind.WindowMaximize;
                Name(resize, isMaximized ? "Restore down" : "Maximize");
            };
        }

        private static PackIcon Icon(PackIconKind kind) => new PackIcon { Kind = kind, Width = 14, Height = 14 };

        private static Button CaptionButton(PackIcon icon, string style, string name)
        {
            var button = new Button { Content = icon };
            button.SetResourceReference(FrameworkElement.StyleProperty, style);
            Name(button, name);
            return button;
        }

        private static void Name(Button button, string name)
        {
            button.ToolTip = UiText.T(name);
            AutomationProperties.SetName(button, UiText.T(name));
        }
    }
}
