using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Report;
using LightCalcs.UI.Language;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>A row of the Scenes page: luminaires that are dimmed together.</summary>
    public class LightGroupViewModel : INotifyPropertyChanged
    {
        private readonly LightGroup _group;
        private readonly Action _changed;

        /// <param name="group">Null for the luminaires in no group.</param>
        /// <param name="count">How many of its luminaires are calculated in the area.</param>
        public LightGroupViewModel(LightGroup group, int count, Action changed)
        {
            _group = group;
            _changed = changed;
            Count = count;
        }

        public LightGroup GetGroup() => _group;
        public bool IsGroup => _group != null;
        public int Count { get; }
        public string CountText => $"{Count} luminaire{(Count == 1 ? "" : "s")}";

        /// <summary>The name, also for the luminaires in no group.</summary>
        public string DisplayName => _group?.Name ?? UiText.T("Other luminaires");

        public string GroupName
        {
            get => _group?.Name ?? "";
            set
            {
                if (_group != null && !string.IsNullOrWhiteSpace(value) && value.Trim() != _group.Name)
                {
                    _group.Name = value.Trim();
                    _changed();
                }
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GroupName)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    /// <summary>The level of one group in the chosen scene.</summary>
    public class SceneLevelViewModel : INotifyPropertyChanged
    {
        private readonly LightScene _scene;
        private readonly string _groupId;
        private readonly Action _changed;

        public SceneLevelViewModel(LightScene scene, LightGroupViewModel group, Action changed)
        {
            _scene = scene;
            _groupId = group.GetGroup()?.Id ?? LightScenes.RestId;
            _changed = changed;
            Group = group;
        }

        public LightGroupViewModel Group { get; }

        /// <summary>Per cent of the light; the slider gives whole ones.</summary>
        public double Percent
        {
            get => Math.Round(_scene.LevelOf(_groupId) * 100, 1);
            set
            {
                double level = Math.Max(0, Math.Min(100, value)) / 100;
                if (Math.Abs(level - _scene.LevelOf(_groupId)) > 1e-6)
                {
                    _scene.Levels[_groupId] = level;
                    _changed();
                }
                Show();
            }
        }

        /// <summary>The same as typed; a text that is no number from 0 to 100 leaves the level as it was.</summary>
        public string PercentText
        {
            get => NumberInput.Format(Percent);
            set { if (NumberInput.TryParse(value, out double v) && v >= 0 && v <= 100) Percent = v; else Show(); }
        }

        /// <summary>Shows the scene's level again.</summary>
        public void Show()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Percent)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PercentText)));
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    /// <summary>A light scene in the Scenes page's list, with what it gives.</summary>
    public class LightSceneViewModel : INotifyPropertyChanged
    {
        private readonly LightScene _scene;
        private readonly Action _changed;
        private string _summary = "";
        private bool? _isReached;

        public LightSceneViewModel(LightScene scene, Action changed) { _scene = scene; _changed = changed; }

        public LightScene GetScene() => _scene;
        public override string ToString() => SceneName;

        public string SceneName
        {
            get => _scene.Name;
            set
            {
                if (!string.IsNullOrWhiteSpace(value) && value.Trim() != _scene.Name) { _scene.Name = value.Trim(); _changed(); }
                Changed(nameof(SceneName));
            }
        }

        /// <summary>Required average in lux; empty = not checked. A text that is no such number leaves it as it was.</summary>
        public string SceneLuxText
        {
            get => _scene.RequiredAverageLx is double v ? NumberInput.Format(v) : "";
            set
            {
                double? now = string.IsNullOrWhiteSpace(value) ? (double?)null
                    : NumberInput.TryParse(value, out double v) && v >= 1 && v <= 100000 ? v : _scene.RequiredAverageLx;
                if (now != _scene.RequiredAverageLx) { _scene.RequiredAverageLx = now; _changed(); }
                Changed(nameof(SceneLuxText));
            }
        }

        /// <summary>Fields that are written when they lose the focus (the window commits them before it closes).</summary>
        public static bool IsEdit(string property) => property == nameof(SceneName) || property == nameof(SceneLuxText) ||
            property == nameof(SceneLevelViewModel.PercentText) || property == nameof(LightGroupViewModel.GroupName);

        /// <summary>The scene's results; null when there are none it can be made from.</summary>
        public SceneAssessment Assessment { get; private set; }

        public void SetAssessment(SceneAssessment a, bool isJudged)
        {
            Assessment = a;
            _summary = a == null || a.Rooms.Count == 0 ? ""
                : a.Rooms.Count == 1 ? $"{En12464.Lux(a.Rooms[0].JudgedLx, a.Scene.RequiredAverageLx)} lx"
                : string.Join("–", En12464.Lux(a.Rooms.Min(r => r.JudgedLx), a.Scene.RequiredAverageLx), En12464.Lux(a.Rooms.Max(r => r.JudgedLx))) + " lx";
            _isReached = !isJudged || a == null || a.Rooms.Count == 0 || a.Rooms.Any(r => r.Reached == null) ? (bool?)null : a.Rooms.All(r => r.Reached == true);
            foreach (string p in new[] { nameof(Summary), nameof(IsPassed), nameof(IsFailed) }) Changed(p);
        }

        /// <summary>The average of the room, or from the darkest to the brightest one.</summary>
        public string Summary => _summary;
        public bool IsPassed => _isReached == true;
        public bool IsFailed => _isReached == false;

        public event PropertyChangedEventHandler PropertyChanged;
        private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
