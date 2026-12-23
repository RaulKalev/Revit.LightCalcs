using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using LightCalcs.UI.Language;
using LightCalcs.UI.Shortcuts;
using MaterialDesignThemes.Wpf;

namespace LightCalcs.UI
{
    /// <summary>
    /// The user's own settings: language, appearance, the graphics card test and the keyboard shortcuts. They live in the main
    /// window's <see cref="ThemeManager"/> (its preferences are written again when that window closes) and are saved at once.
    /// </summary>
    public partial class SettingsWindow : Window
    {
        private sealed class Row
        {
            public ShortcutAction Action;
            public Button Keys, Restore;
        }

        private readonly ThemeManager _theme;
        private readonly ShortcutMap _shortcuts;
        private readonly Func<UiLanguage, string> _changeLanguage;
        private readonly List<Row> _rows = new List<Row>();
        private readonly bool _isReady;
        private Row _asking;                                     // the row that waits for its new keys

        /// <summary>The keys of an action changed.</summary>
        public event Action ShortcutsChanged;

        /// <param name="changeLanguage">Opens the main window in the language; returns why not, or null when it will.</param>
        public SettingsWindow(ThemeManager theme, ShortcutMap shortcuts, Func<UiLanguage, string> changeLanguage)
        {
            _theme = theme;
            _shortcuts = shortcuts;
            _changeLanguage = changeLanguage;
            InitializeComponent();
            ApplyAppearance(null, null);
            _theme.ThemeChanged += ApplyAppearance;
            Closed += (s, e) => _theme.ThemeChanged -= ApplyAppearance;

            ShowLanguage();
            ThemeCombo.SelectedIndex = _theme.IsDarkMode ? 0 : 1;
            foreach (ShortcutAction a in ShortcutMap.Actions) AddRow(a);
            ShowKeys(null);
            PreviewKeyDown += OnPreviewKeyDown;
            StateChanged += (s, e) => FitMaximized();
            ApplyTextScale();
            Deactivated += (s, e) => { if (_asking != null) ShowKeys(null); };
            _isReady = true;
        }

        private void ApplyAppearance(object sender, EventArgs e) => _theme.ApplyTheme(Resources);

        // ------------------------------------------------------------------ frame and sections

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (!_isReady) return;                               // while the window is being made
            ShowKeys(null);
            Show(NavGeneral, GeneralPage);
            Show(NavKeys, KeysPage);
            Show(NavSceneKeys, SceneKeysPage);
            Show(NavCard, CardPage);
        }

        private void Show(RadioButton item, FrameworkElement page)
        {
            bool isShown = item.IsChecked == true;
            page.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
            if (isShown) PageTitleText.Text = AutomationProperties.GetName(item);
        }

        /// <summary>Windows' "Text size" (Accessibility), as in the main window.</summary>
        private void ApplyTextScale()
        {
            double by = ThemeManager.TextScaleFactor;
            if (by <= 1.01) return;
            var scale = new System.Windows.Media.ScaleTransform(by, by);
            SidebarBorder.LayoutTransform = scale;
            ContentGrid.LayoutTransform = scale;
        }

        /// <summary>A maximized window with its own frame extends past the work area by the resize frame.</summary>
        private void FitMaximized()
        {
            Thickness frame = SystemParameters.WindowResizeBorderThickness;
            RootGrid.Margin = WindowState == WindowState.Maximized ? new Thickness(frame.Left + 4, frame.Top + 4, frame.Right + 4, frame.Bottom + 4) : new Thickness(0);
        }

        // ------------------------------------------------------------------ general

        private void ShowLanguage() => LanguageCombo.SelectedIndex = UiText.Language == UiLanguage.Estonian ? 1 : 0;

        private void Language_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_isReady || !(LanguageCombo.SelectedItem is ComboBoxItem item)) return;
            UiLanguage language = UiText.FromCode(item.Tag as string);
            if (language == UiText.Language) return;
            string problem = _changeLanguage(language);
            if (problem == null) { Close(); return; }
            LanguageHint.Text = UiText.T(problem);
            ShowLanguage();
        }

        private void Theme_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_isReady && ThemeCombo.SelectedIndex == 0 != _theme.IsDarkMode) _theme.ToggleTheme();
        }

        private void CardTest_Click(object sender, RoutedEventArgs e) => new CardTestWindow { Owner = this }.ShowDialog();

        // ------------------------------------------------------------------ shortcuts

        private void AddRow(ShortcutAction action)
        {
            string label = UiText.T(action.Label);
            var row = new Row { Action = action, Keys = new Button { Width = 150, VerticalAlignment = VerticalAlignment.Center } };
            row.Keys.SetResourceReference(StyleProperty, "Button.Secondary");
            row.Keys.Click += (s, e) => { if (_asking == row) ShowKeys(null); else Ask(row); };
            row.Restore = new Button
            {
                Width = 32, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0),
                Content = new PackIcon { Kind = PackIconKind.Restore, Width = 16, Height = 16 }, ToolTip = UiText.T("Back to the standard keys")
            };
            row.Restore.SetResourceReference(StyleProperty, "Button.Plain");
            AutomationProperties.SetName(row.Restore, label + ": " + UiText.T("Back to the standard keys"));
            row.Restore.Click += (s, e) => Changed(_shortcuts.Reset(action.Id));

            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
            text.SetResourceReference(StyleProperty, "Type.RowLabel");
            var panel = new DockPanel { LastChildFill = true };
            panel.SetResourceReference(StyleProperty, "SettingRow");
            panel.MinHeight = 40;
            DockPanel.SetDock(row.Keys, Dock.Right);
            DockPanel.SetDock(row.Restore, Dock.Right);
            panel.Children.Add(row.Keys);
            panel.Children.Add(row.Restore);
            panel.Children.Add(text);
            (action.InScene ? SceneRows : WindowRows).Children.Add(panel);
            _rows.Add(row);
        }

        private void Ask(Row row)
        {
            ShowKeys(null);
            _asking = row;
            row.Keys.Content = UiText.T("Press the keys…");
            ShortcutHint.SetResourceReference(TextBlock.ForegroundProperty, "Accent.Text");
            ShortcutHint.Text = UiText.T("Press the new keys. Backspace leaves the action without keys, Esc keeps the old ones.");
        }

        /// <summary>Shows every action's keys, and what went wrong with the last change.</summary>
        private void ShowKeys(string problem)
        {
            _asking = null;
            foreach (Row row in _rows)
            {
                string keys = ShortcutMap.Shown(_shortcuts.KeysOf(row.Action.Id), UiText.T);
                if (keys.Length == 0) keys = UiText.T("No keys");
                row.Keys.Content = keys;
                AutomationProperties.SetName(row.Keys, UiText.T(row.Action.Label) + ": " + keys);
                row.Restore.Visibility = _shortcuts.IsChanged(row.Action.Id) ? Visibility.Visible : Visibility.Hidden;
            }
            ResetAllButton.Visibility = _shortcuts.Stored != null ? Visibility.Visible : Visibility.Hidden;
            ShortcutHint.Text = UiText.T(problem ?? "Changes are saved at once, for this Windows user.");
            ShortcutHint.SetResourceReference(TextBlock.ForegroundProperty, problem != null ? "Status.Error" : "Text.Secondary");
        }

        private void Changed(string problem)
        {
            ShowKeys(problem);
            if (problem != null) return;
            _theme.Preferences.Shortcuts = _shortcuts.Stored;
            _theme.Save();
            ShortcutsChanged?.Invoke();
        }

        private void ResetAll_Click(object sender, RoutedEventArgs e)
        {
            _shortcuts.ResetAll();
            Changed(null);
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_asking == null) return;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            e.Handled = true;                                    // Esc would close the window, Space would press the button
            if (e.IsRepeat) return;
            if (key == Key.Escape) { ShowKeys(null); return; }
            string id = _asking.Action.Id;
            if (key == Key.Back) { Changed(_shortcuts.Set(id, "")); return; }
            if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt || key == Key.LeftShift || key == Key.RightShift || key == Key.LWin || key == Key.RWin) return;
            string keys = ShortcutKeys.Of(e);
            Changed(keys == null ? "This key cannot be a shortcut. Choose another one." : _shortcuts.Set(id, keys));
        }
    }
}
