using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using LightCalcs.UI.Language;
using LightCalcs.UI.Shortcuts;

namespace LightCalcs.UI
{
    /// <summary>
    /// The tooltip of a button whose action also has keys: what it does and, in brackets at the end, its keys.
    /// <c>ui:ShortcutTip.Action="Calculate" ui:ShortcutTip.Text="{t:T '…'}"</c> in the XAML, in place of ToolTip. A page's action
    /// ("PageRun") needs no text: it is the page's subtitle. The keys are read again as the tooltip opens, because the user can change them.
    /// </summary>
    public static class ShortcutTip
    {
        /// <summary>The keys as the user set them; the main window gives its own.</summary>
        internal static ShortcutMap Map { get; set; } = new ShortcutMap();

        /// <summary>The id of the action in <see cref="ShortcutMap.Actions"/>.</summary>
        public static readonly DependencyProperty ActionProperty = DependencyProperty.RegisterAttached(
            "Action", typeof(string), typeof(ShortcutTip), new PropertyMetadata(null, OnActionChanged));

        /// <summary>What the button does, in the window's language.</summary>
        public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
            "Text", typeof(string), typeof(ShortcutTip), new PropertyMetadata(null, (d, e) => Show(d as FrameworkElement)));

        public static string GetAction(DependencyObject d) => (string)d.GetValue(ActionProperty);
        public static void SetAction(DependencyObject d, string value) => d.SetValue(ActionProperty, value);
        public static string GetText(DependencyObject d) => (string)d.GetValue(TextProperty);
        public static void SetText(DependencyObject d, string value) => d.SetValue(TextProperty, value);

        private static void OnActionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is FrameworkElement element)) return;
            element.ToolTipOpening -= OnOpening;
            element.ToolTipOpening += OnOpening;
            Show(element);
        }

        private static void OnOpening(object sender, ToolTipEventArgs e) => Show((FrameworkElement)sender);

        private static void Show(FrameworkElement element)
        {
            string action = element == null ? null : GetAction(element);
            if (action == null) return;
            // A checklist item without a page to go to has no such action
            bool known = ShortcutMap.Actions.Any(a => a.Id == action);
            string tip = known ? ShortcutMap.WithKeys(GetText(element) ?? PageText(action), Map.KeysOf(action), UiText.T) : GetText(element);
            if (!Equals(element.ToolTip, tip)) element.ToolTip = tip;
        }

        private static string PageText(string action) =>
            action.StartsWith("Page", StringComparison.Ordinal) && Enum.TryParse(action.Substring("Page".Length), out LightCalcsPage page) ? UiText.T(MainWindow.PageSubtitle(page)) : "";
    }
}
