using System;
using System.Collections.Generic;
using System.Linq;

namespace LightCalcs.UI.Shortcuts
{
    /// <summary>What a key can do. <see cref="Id"/> is stored in the user's preferences: never rename one.</summary>
    public sealed class ShortcutAction
    {
        public string Id { get; }
        /// <summary>In English; the settings window translates it.</summary>
        public string Label { get; }
        public string DefaultKeys { get; }
        /// <summary>Works while the 3D view has the focus, so a key without Ctrl or Alt will do.</summary>
        public bool InScene { get; }

        public ShortcutAction(string id, string label, string defaultKeys, bool inScene = false)
        {
            Id = id; Label = label; DefaultKeys = defaultKeys; InScene = inScene;
        }
    }

    /// <summary>
    /// The keys of the window's actions: the standard ones with the user's changes. Keys are texts such as "Ctrl+1" or "Home"
    /// (<see cref="ShortcutKeys"/> makes them from a key press); an empty text is no key. No WPF here, so the unit tests cover it.
    /// </summary>
    public sealed class ShortcutMap
    {
        /// <summary>Every action, in the order the settings window lists them. A page's id is "Page" and its name.</summary>
        public static readonly IReadOnlyList<ShortcutAction> Actions = new[]
        {
            new ShortcutAction("PageModel", "Model page", "Ctrl+1"),
            new ShortcutAction("PageLuminaires", "Luminaires page", "Ctrl+2"),
            new ShortcutAction("PageZones", "Zones page", "Ctrl+3"),
            new ShortcutAction("PageGrid", "Grid page", "Ctrl+4"),
            new ShortcutAction("PageLayout", "Layout page", "Ctrl+5"),
            new ShortcutAction("PageRun", "Run page", "Ctrl+6"),
            new ShortcutAction("PageResults", "Results page", "Ctrl+7"),
            new ShortcutAction("PageScenes", "Scenes page", "Ctrl+8"),
            new ShortcutAction("PageEnergy", "Energy page", "Ctrl+9"),
            new ShortcutAction("Calculate", "Calculate the area", "F5"),
            new ShortcutAction("SwitchView", "Switch between the plan and the 3D view", "Ctrl+D"),
            new ShortcutAction("Undo", "Undo the last action", "Ctrl+Z"),
            new ShortcutAction("Save", "Save now", "Ctrl+S"),
            new ShortcutAction("Settings", "Open the settings", "Ctrl+,"),
            new ShortcutAction("SceneLeft", "Turn left", "Left", true),
            new ShortcutAction("SceneRight", "Turn right", "Right", true),
            new ShortcutAction("SceneUp", "Turn up", "Up", true),
            new ShortcutAction("SceneDown", "Turn down", "Down", true),
            new ShortcutAction("SceneCloser", "Closer", "+", true),
            new ShortcutAction("SceneFurther", "Further away", "-", true),
            new ShortcutAction("SceneWhole", "See the whole area", "Home", true)
        };

        // Moving in a text and selecting it
        private static readonly HashSet<string> TextKeys = new HashSet<string> { "Left", "Right", "Up", "Down", "Home", "End", "PageUp", "PageDown", "Insert", "Delete", "Space" };

        private static readonly HashSet<string> Reserved = new HashSet<string> { "Ctrl+C", "Ctrl+V", "Ctrl+X", "Ctrl+A", "Alt+F4", "Alt+Space" };

        private readonly Dictionary<string, string> _changed = new Dictionary<string, string>();

        /// <summary><paramref name="stored"/>: the user's changes by action id. What no longer fits is left out.</summary>
        public ShortcutMap(IDictionary<string, string> stored = null)
        {
            foreach (ShortcutAction a in Actions)
                if (stored != null && stored.TryGetValue(a.Id, out string keys) && keys != null && keys != a.DefaultKeys && (keys.Length == 0 || FormProblem(a, keys) == null))
                    _changed[a.Id] = keys;
            // Two actions on the same keys (the file was edited, or a new version has a new action): the change gives way
            for (ShortcutAction twice; (twice = Actions.FirstOrDefault(a => _changed.ContainsKey(a.Id) && Holder(a, KeysOf(a.Id)) != null)) != null;) _changed.Remove(twice.Id);
        }

        /// <summary>The user's changes, to store; null when there are none.</summary>
        public Dictionary<string, string> Stored => _changed.Count > 0 ? new Dictionary<string, string>(_changed) : null;

        public static ShortcutAction Find(string id) => Actions.First(a => a.Id == id);

        public string KeysOf(string id) => _changed.TryGetValue(id, out string keys) ? keys : Find(id).DefaultKeys;

        public bool IsChanged(string id) => _changed.ContainsKey(id);

        /// <summary>The id of the action on these keys, of the window or of the 3D view; null when there is none.</summary>
        public string ActionOn(string keys, bool inScene) =>
            string.IsNullOrEmpty(keys) ? null : Actions.FirstOrDefault(a => a.InScene == inScene && KeysOf(a.Id) == keys)?.Id;

        /// <summary>Gives the action these keys (none when empty). Returns why not, in English, or null when it is done.</summary>
        public string Set(string id, string keys)
        {
            ShortcutAction action = Find(id);
            keys = keys ?? "";
            if (keys.Length > 0)
            {
                string problem = FormProblem(action, keys);
                if (problem != null) return problem;
                if (Holder(action, keys) is ShortcutAction other) return $"These keys are already used: {other.Label}.";
            }
            if (keys == action.DefaultKeys) _changed.Remove(id);
            else _changed[id] = keys;
            return null;
        }

        /// <summary>Back to the standard keys; not done while another action holds them.</summary>
        public string Reset(string id) => Set(id, Find(id).DefaultKeys);

        public void ResetAll() => _changed.Clear();

        private ShortcutAction Holder(ShortcutAction action, string keys) =>
            keys.Length == 0 ? null : Actions.FirstOrDefault(a => a.Id != action.Id && KeysOf(a.Id) == keys);

        private static string FormProblem(ShortcutAction action, string keys)
        {
            bool ctrl = keys.StartsWith("Ctrl+", StringComparison.Ordinal), alt = keys.StartsWith("Alt+", StringComparison.Ordinal) || keys.StartsWith("Ctrl+Alt+", StringComparison.Ordinal);
            // AltGr is Ctrl+Alt, and types @ and € on an Estonian keyboard
            if (ctrl && alt) return "Ctrl and Alt together type special characters. Choose other keys.";
            if (Reserved.Contains(keys)) return "Windows or the text fields use these keys. Choose others.";
            if (action.InScene) return keys == "Z" ? "Z begins Revit's own ZF, ZE and ZA, which show the whole area. Choose another key." : null;
            string key = KeyOf(keys);
            bool function = key.Length > 1 && key[0] == 'F' && key.Skip(1).All(char.IsDigit);
            if (function) return null;
            if (!ctrl && !alt) return "Use Ctrl or Alt with the key, or a function key (F1 to F12).";
            return TextKeys.Contains(key) ? "Windows or the text fields use these keys. Choose others." : null;
        }

        /// <summary>The key without Ctrl, Alt and Shift; the key itself can be "+".</summary>
        private static string KeyOf(string keys)
        {
            foreach (string modifier in new[] { "Ctrl+", "Alt+", "Shift+" })
                if (keys.StartsWith(modifier, StringComparison.Ordinal)) keys = keys.Substring(modifier.Length);
            return keys;
        }

        /// <summary>A button's tooltip with its keys in brackets at the end, or alone when the action has none.</summary>
        public static string WithKeys(string text, string keys, Func<string, string> translate) =>
            string.IsNullOrEmpty(keys) ? text : text + " (" + Shown(keys, translate) + ")";

        /// <summary>The keys as shown to the user; <paramref name="translate"/> gives a key's name ("Left arrow") in the user's language.</summary>
        public static string Shown(string keys, Func<string, string> translate)
        {
            if (string.IsNullOrEmpty(keys)) return "";
            string key = KeyOf(keys);
            string name = key == "Left" || key == "Right" || key == "Up" || key == "Down" ? translate(key + " arrow") : key == "Space" ? translate("Space bar") : key;
            return keys.Substring(0, keys.Length - key.Length) + name;
        }
    }
}
