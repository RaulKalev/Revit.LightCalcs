using System.Windows.Input;

namespace LightCalcs.UI.Shortcuts
{
    /// <summary>A key press as the text <see cref="ShortcutMap"/> uses, such as "Ctrl+1".</summary>
    public static class ShortcutKeys
    {
        /// <summary>Null for Ctrl, Alt or Shift alone and for keys that cannot be a shortcut (Enter, Tab, Esc, õ, ä…).</summary>
        public static string Of(KeyEventArgs e)
        {
            ModifierKeys held = Keyboard.Modifiers;
            string key = Name(e.Key == Key.System ? e.SystemKey : e.Key);
            if (key == null || (held & ModifierKeys.Windows) != 0) return null;
            return ((held & ModifierKeys.Control) != 0 ? "Ctrl+" : "") + ((held & ModifierKeys.Alt) != 0 ? "Alt+" : "") + ((held & ModifierKeys.Shift) != 0 ? "Shift+" : "") + key;
        }

        /// <summary>The number pad's keys count as the same keys elsewhere on the keyboard.</summary>
        private static string Name(Key key)
        {
            if (key >= Key.A && key <= Key.Z) return key.ToString();
            if (key >= Key.D0 && key <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
            if (key >= Key.NumPad0 && key <= Key.NumPad9) return ((char)('0' + (key - Key.NumPad0))).ToString();
            if (key >= Key.F1 && key <= Key.F12) return "F" + (key - Key.F1 + 1);
            switch (key)
            {
                case Key.Add: case Key.OemPlus: return "+";
                case Key.Subtract: case Key.OemMinus: return "-";
                case Key.OemComma: return ",";
                case Key.OemPeriod: return ".";
                case Key.Left: return "Left";
                case Key.Right: return "Right";
                case Key.Up: return "Up";
                case Key.Down: return "Down";
                case Key.Home: return "Home";
                case Key.End: return "End";
                case Key.PageUp: return "PageUp";
                case Key.PageDown: return "PageDown";
                case Key.Insert: return "Insert";
                case Key.Delete: return "Delete";
                case Key.Space: return "Space";
                default: return null;
            }
        }
    }
}
