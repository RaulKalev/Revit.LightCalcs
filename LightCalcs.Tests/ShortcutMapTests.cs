using System.Collections.Generic;
using System.Linq;
using LightCalcs.UI.Shortcuts;
using Xunit;

namespace LightCalcs.Tests
{
    public class ShortcutMapTests
    {
        [Fact]
        public void StandardKeysAreUniqueAndAllowed()
        {
            Assert.Equal(ShortcutMap.Actions.Count, ShortcutMap.Actions.Select(a => a.DefaultKeys).Distinct().Count());
            Assert.Equal(ShortcutMap.Actions.Count, ShortcutMap.Actions.Select(a => a.Id).Distinct().Count());
            var map = new ShortcutMap();
            foreach (ShortcutAction a in ShortcutMap.Actions)
            {
                Assert.Null(map.Set(a.Id, a.DefaultKeys));
                Assert.Equal(a.Id, map.ActionOn(a.DefaultKeys, a.InScene));
            }
            Assert.Null(map.Stored);
        }

        [Fact]
        public void ChangedKeysWorkAndAreStored()
        {
            var map = new ShortcutMap();
            Assert.Null(map.Set("Save", "Ctrl+Shift+S"));
            Assert.Null(map.ActionOn("Ctrl+S", false));
            Assert.Equal("Save", new ShortcutMap(map.Stored).ActionOn("Ctrl+Shift+S", false));
            Assert.Null(map.Reset("Save"));
            Assert.Null(map.Stored);
        }

        [Theory]
        [InlineData("Save", "Ctrl+Z")]          // another action has them
        [InlineData("Save", "Home")]            // also one of the 3D view
        [InlineData("Save", "S")]               // would swallow typing
        [InlineData("Save", "Shift+S")]
        [InlineData("Save", "Ctrl+C")]
        [InlineData("Save", "Ctrl+Left")]
        [InlineData("Save", "Ctrl+Alt+S")]      // AltGr
        [InlineData("Save", "Alt+F4")]
        [InlineData("SceneLeft", "Ctrl+S")]
        [InlineData("SceneLeft", "Z")]          // Revit's ZF
        public void RefusesKeysThatWouldNotWork(string action, string keys)
        {
            var map = new ShortcutMap();
            Assert.NotNull(map.Set(action, keys));
            Assert.Null(map.Stored);
        }

        [Fact]
        public void AnActionCanBeWithoutKeysAndTheyAreFreeForAnother()
        {
            var map = new ShortcutMap();
            Assert.Null(map.Set("Undo", ""));
            Assert.Null(map.Set("Save", "Ctrl+Z"));
            Assert.NotNull(map.Reset("Undo"));
            var again = new ShortcutMap(map.Stored);
            Assert.Equal("Save", again.ActionOn("Ctrl+Z", false));
            Assert.Equal("", again.KeysOf("Undo"));
            Assert.Null(again.ActionOn("", false));
            Assert.Null(again.ActionOn(null, true));
        }

        [Fact]
        public void StoredKeysThatDoNotFitAreLeftOut()
        {
            var map = new ShortcutMap(new Dictionary<string, string> { ["Save"] = "Ctrl+Z", ["Calculate"] = "K", ["Gone"] = "F9", ["Settings"] = "F9", ["PageRun"] = null });
            Assert.Equal("Ctrl+S", map.KeysOf("Save"));
            Assert.Equal("F5", map.KeysOf("Calculate"));
            Assert.Equal("F9", map.KeysOf("Settings"));
            Assert.Equal("Ctrl+6", map.KeysOf("PageRun"));
        }

        [Fact]
        public void ShownKeysHaveNamesInTheUsersLanguage()
        {
            Assert.Equal("<Left arrow>", ShortcutMap.Shown("Left", s => "<" + s + ">"));
            Assert.Equal("Ctrl+1", ShortcutMap.Shown("Ctrl+1", s => "?"));
            Assert.Equal("Ctrl++", ShortcutMap.Shown("Ctrl++", s => "?"));
            Assert.Equal("", ShortcutMap.Shown("", s => "?"));
            Assert.Equal("Calculate (F5)", ShortcutMap.WithKeys("Calculate", "F5", s => "?"));
            Assert.Equal("Calculate", ShortcutMap.WithKeys("Calculate", "", s => "?"));
        }
    }
}
