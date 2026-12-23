using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Report;
using LightCalcs.UI.Language;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>
    /// The Scenes page: luminaire groups and light scenes of normal lighting (<see cref="NormalLighting.LightGroups"/>). While the
    /// page is open, the plan and the 3D view show the chosen scene; everything else stays at full light.
    /// </summary>
    public partial class MainViewModel
    {
        private bool _scenesPageShown;
        private DispatcherTimer _scene3DTimer;

        /// <summary>The groups, then the luminaires in none of them.</summary>
        public List<LightGroupViewModel> LightGroupRows { get; private set; } = new List<LightGroupViewModel>();
        public List<LightSceneViewModel> LightSceneRows { get; private set; } = new List<LightSceneViewModel>();
        public List<SceneLevelViewModel> SceneLevelRows { get; private set; } = new List<SceneLevelViewModel>();

        public bool HasLightGroups => _normal.LightGroups.Count > 0;
        public bool HasLightScenes => _normal.LightScenes.Count > 0;

        /// <summary>Whether luminaires of links can be picked for a group.</summary>
        public bool HasLinkedLuminaires => LuminaireGroups.Any(g => g.GetGroup().Instances.Any(i => !string.IsNullOrEmpty(i.LinkId)));

        private LightSceneViewModel _selectedLightScene;
        public LightSceneViewModel SelectedLightScene
        {
            get => _selectedLightScene;
            set
            {
                if (_selectedLightScene == value || value == null && HasLightScenes) return;        // a list being filled again reports null
                _selectedLightScene = value;
                OnPropertyChanged(nameof(SelectedLightScene));
                ShowSceneLevels();
                RefreshZones();
            }
        }

        public bool HasSelectedLightScene => _selectedLightScene != null;

        /// <summary>The Scenes page is opened or left.</summary>
        public void ShowScenesPage(bool shown)
        {
            if (_scenesPageShown == shown) return;
            _scenesPageShown = shown;
            if (shown) ShowSceneRows(_selectedLightScene?.GetScene().Id);           // the luminaires may have changed
            RefreshZones();
            if (!shown) ShowSceneOnPlan();
        }

        /// <summary>Fills the page's lists from the area.</summary>
        private void ShowSceneRows(string selected)
        {
            Dictionary<string, string> groupOf = LightScenes.GroupOf(_normal);
            var used = new HashSet<string>(LuminaireGroups.Where(g => g.IsUsed).SelectMany(g => g.GetGroup().Instances)
                .Where(i => JobInputBuilder.IsIncluded(i, _groupFilter)).Select(i => i.Key));
            LightGroupRows = _normal.LightGroups.Select(g => new LightGroupViewModel(g, g.Luminaires.Count(k => used.Contains(k) && groupOf[k] == g.Id), OnSceneNamed)).ToList();
            int rest = used.Count(k => !groupOf.ContainsKey(k));
            if (rest > 0 && LightGroupRows.Count > 0) LightGroupRows.Add(new LightGroupViewModel(null, rest, OnSceneNamed));
            _selectedLightScene = null;                                             // first nothing chosen: a list filled again while a row is chosen does not mark the new one
            OnPropertyChanged(nameof(SelectedLightScene));
            LightSceneRows = _normal.LightScenes.Select(s => new LightSceneViewModel(s, OnSceneChanged)).ToList();
            OnPropertyChanged(nameof(LightSceneRows));
            _selectedLightScene = LightSceneRows.FirstOrDefault(s => s.GetScene().Id == selected) ?? LightSceneRows.FirstOrDefault();
            foreach (string p in new[] { nameof(LightGroupRows), nameof(HasLightGroups), nameof(HasLightScenes), nameof(HasLinkedLuminaires), nameof(SelectedLightScene) })
                OnPropertyChanged(p);
            ShowSceneLevels();
        }

        private void ShowSceneLevels()
        {
            SceneLevelRows = _selectedLightScene == null ? new List<SceneLevelViewModel>()
                : LightGroupRows.Select(g => new SceneLevelViewModel(_selectedLightScene.GetScene(), g, OnSceneChanged)).ToList();
            OnPropertyChanged(nameof(SceneLevelRows));
            OnPropertyChanged(nameof(HasSelectedLightScene));
        }

        private void OnSceneNamed() => ScheduleSave();

        private void OnSceneChanged()
        {
            ScheduleSave();
            RefreshZones();
        }

        /// <summary>After a change of the groups or of the list of scenes.</summary>
        private void StoreScenes(string selected)
        {
            ShowSceneRows(selected);
            SaveSettingsCore();
            RefreshZones();
        }

        /// <summary>What brings the groups and the scenes back as they are now.</summary>
        private Action RestoreScenes(string restored)
        {
            NormalLighting before = _normal.Clone();
            string areaId = _project?.ActiveArea?.Id, selected = _selectedLightScene?.GetScene().Id;
            return () =>
            {
                if (_project?.ActiveArea?.Id != areaId) { StatusMessage = "The change was made in another area and was not undone."; return; }
                _normal.LightGroups = before.LightGroups;
                _normal.LightScenes = before.LightScenes;
                StoreScenes(selected);
                StatusMessage = restored;
            };
        }

        // ---- Groups ----

        public void GroupByType() => MakeGroups(LightScenes.ByType(ShownArea()), "There are no luminaires yet. Pick them on the Luminaires page first.");

        public void GroupByParameter() => MakeGroups(LightScenes.ByParameter(ShownArea()), string.IsNullOrWhiteSpace(GroupParameterName)
            ? "Enter the name of the group parameter on the Grid page first, or make the groups another way."
            : $"No luminaire has a value in the parameter '{GroupParameterName}'. Fill it in in Revit and refresh the luminaires, or make the groups another way.");

        private void MakeGroups(List<LightGroup> groups, string none)
        {
            if (groups.Count == 0) { StatusMessage = none; return; }
            Action undo = RestoreScenes("The groups from before are back.");
            bool replaces = HasLightGroups;
            LightScenes.Replace(_normal, groups);
            StoreScenes(_selectedLightScene?.GetScene().Id);
            string text = $"{groups.Count} luminaire group(s) made.";
            if (replaces) OfferUndo(text, "Undo", undo);
            else StatusMessage = text;
        }

        /// <summary>Lets the user pick the luminaires of a new group in Revit, or more for <paramref name="target"/>.</summary>
        public void PickLightGroup(LightGroupViewModel target, bool inLinks, Action hideWindow, Action showWindow)
        {
            List<string> picked = PickLuminaireKeys(hideWindow, showWindow, inLinks);
            if (picked == null) return;
            var own = new HashSet<string>(LuminaireGroups.SelectMany(g => g.GetGroup().Instances).Select(i => i.Key));
            List<string> known = picked.Where(own.Contains).ToList();
            if (known.Count == 0) { StatusMessage = "None of these are luminaires of this area. Pick them on the Luminaires page first."; return; }
            Action undo = RestoreScenes("The groups from before are back.");
            LightGroup group = target?.GetGroup();
            if (group == null)
            {
                int n = 1;
                while (_normal.LightGroups.Any(g => g.Name == UiText.T("Group {0}", n))) n++;
                group = new LightGroup { Name = UiText.T("Group {0}", n) };
            }
            LightScenes.Move(_normal, known, group);
            StoreScenes(_selectedLightScene?.GetScene().Id);
            OfferUndo($"'{group.Name}': {known.Count} luminaire(s) added." + (known.Count < picked.Count ? $" {picked.Count - known.Count} left out, not in this area." : ""), "Undo", undo);
        }

        public void DeleteLightGroup(LightGroupViewModel row)
        {
            if (row?.GetGroup() == null) return;
            Action undo = RestoreScenes($"'{row.GroupName}' restored.");
            _normal.LightGroups.Remove(row.GetGroup());
            StoreScenes(_selectedLightScene?.GetScene().Id);
            OfferUndo($"'{row.GroupName}' removed.", "Undo", undo);
        }

        // ---- Scenes ----

        public void AddLightScene()
        {
            int n = _normal.LightScenes.Count + 1;
            while (_normal.LightScenes.Any(s => s.Name == UiText.T("Scene {0}", n))) n++;
            var scene = new LightScene { Name = UiText.T("Scene {0}", n) };
            _normal.LightScenes.Add(scene);
            StoreScenes(scene.Id);
            StatusMessage = $"'{scene.Name}' added at full light. Set the levels of the groups.";
        }

        public void CopyLightScene()
        {
            if (_selectedLightScene == null) return;
            LightScene scene = _selectedLightScene.GetScene().Clone();
            scene.Id = Guid.NewGuid().ToString("N");
            scene.Name = UiText.T("{0} (copy)", scene.Name);
            _normal.LightScenes.Insert(_normal.LightScenes.IndexOf(_selectedLightScene.GetScene()) + 1, scene);
            StoreScenes(scene.Id);
            StatusMessage = $"'{scene.Name}' added with the same levels.";
        }

        public void DeleteLightScene()
        {
            LightSceneViewModel row = _selectedLightScene;
            if (row == null) return;
            Action undo = RestoreScenes($"'{row.SceneName}' restored.");
            _normal.LightScenes.Remove(row.GetScene());
            StoreScenes(null);
            OfferUndo($"'{row.SceneName}' removed.", "Undo", undo);
        }

        /// <summary>Dims (or brightens) every group alike until the darkest room just has the scene's required average.</summary>
        public void DimToRequired()
        {
            SceneAssessment a = _selectedLightScene?.Assessment;
            if (a == null) { StatusMessage = "There are no results for this scene yet. Calculate the area first."; return; }
            if (a.Scene.RequiredAverageLx == null) { StatusMessage = "Enter the average the scene needs first."; return; }
            if (a.Output.MaintenanceFactor == null) { StatusMessage = "Enter the maintenance factor on the Grid page and calculate again: the required average is a maintained value."; return; }
            Dictionary<string, double> levels = a.LevelsToRequired(LightGroupRows.Select(g => g.GetGroup()?.Id ?? LightScenes.RestId));
            if (levels == null) { StatusMessage = "The scene gives no light. Raise the level of a group first."; return; }
            Action undo = RestoreScenes("The levels from before are back.");
            foreach (KeyValuePair<string, double> l in levels) a.Scene.Levels[l.Key] = l.Value;
            foreach (SceneLevelViewModel row in SceneLevelRows) row.Show();
            OnSceneChanged();
            OfferUndo(_selectedLightScene.Assessment?.Rooms.All(r => r.Reached == true) == true ? "The levels now give just the required average."
                : "The required average is not reached: the brightest group is at full light.", "Undo", undo);
        }

        // ---- Results ----

        private List<RoomResultRow> _sceneResults = new List<RoomResultRow>();
        /// <summary>The rooms and task areas of the chosen scene.</summary>
        public List<RoomResultRow> SceneResults
        {
            get => _sceneResults;
            private set { _sceneResults = value; OnPropertyChanged(nameof(SceneResults)); }
        }

        private string _scenesNote = "";
        /// <summary>What to do next, or why the scene is not shown or judged.</summary>
        public string ScenesNote
        {
            get => _scenesNote;
            private set { if (_scenesNote == value) return; _scenesNote = value; OnPropertyChanged(nameof(ScenesNote)); }
        }

        private bool _scenesNeedRun;
        /// <summary>Whether a calculation is what the page waits for.</summary>
        public bool ScenesNeedRun
        {
            get => _scenesNeedRun;
            private set { if (_scenesNeedRun == value) return; _scenesNeedRun = value; OnPropertyChanged(nameof(ScenesNeedRun)); }
        }

        /// <summary>Works every scene out from the last results; <paramref name="current"/>: no input changed since.</summary>
        private void RefreshScenes(bool current)
        {
            bool isNormal = IsNormalLighting && En12464.Applies(_lastOutput);
            foreach (LightSceneViewModel s in LightSceneRows)
                s.SetAssessment(isNormal && _scenesPageShown ? SceneAssessment.Of(_lastOutput, _normal, s.GetScene()) : null, current);
            SceneAssessment a = _selectedLightScene?.Assessment;
            var words = UiText.ReportWords;
            SceneResults = a == null ? new List<RoomResultRow>() : a.Rooms.SelectMany(r =>
            {
                RoomResultRow Row(string name, string detail, bool? reached) => new RoomResultRow
                {
                    RoomName = name, Detail = detail, IsPassed = current && reached == true, IsFailed = current && reached == false,
                    Verdict = !current || reached == null ? "" : CriteriaEvaluator.OutcomeText(reached == true ? RoomOutcome.Pass : RoomOutcome.Fail, words)
                };
                string room = PlanFigureBuilder.RoomDisplayName(r.Name);
                return new[] { Row(room, a.Line(r.Room, r.HighestUgr), r.TaskAreas.Count > 0 ? null : r.Reached) }
                    .Concat(r.TaskAreas.Select(t => Row(room + ": " + t.Area.Name, a.Line(t.Result.Task), a.Reaches(t.Result.Task.AverageLx))));
            }).ToList();

            ScenesNeedRun = IsNormalLighting && HasLightGroups && HasLightScenes && (a == null || !current);
            ScenesNote = !HasLightGroups ? "Start with the groups: the luminaires that are switched and dimmed together."
                : !HasLightScenes ? "Add a scene and set how much light each group gives in it."
                : !isNormal || _lastOutput.GroupLights.Count == 0 ? "Calculate the area once: after that every scene is shown at once."
                : a == null ? "The groups have changed. Calculate the area again to see this scene."
                : !current ? "The area has changed since it was calculated. The values are from before the change."
                : a.Scene.RequiredAverageLx != null && a.Output.MaintenanceFactor == null ? "Not judged: the maintenance factor is missing (Grid page)."
                : "The lux values are worked out from the last calculation. UGR at the points is for information: the limits of EN 12464-1 are for full light.";
            if (_scenesPageShown) ShowSceneOnPlan();
        }

        // ---- The plan and the 3D view ----

        /// <summary>The scene the plan shows; null at full light.</summary>
        private SceneAssessment ShownScene => _scenesPageShown && IsNormalLighting ? _selectedLightScene?.Assessment : null;

        public bool IsScenePreview => _previewGroups == null && ShownScene != null;

        /// <summary>The scene's name on the plan.</summary>
        public string ScenePreviewText => ShownScene?.Scene.Name ?? "";

        private void ShowSceneOnPlan()
        {
            foreach (string p in new[] { nameof(PlanOutput), nameof(IsScenePreview), nameof(ScenePreviewText) }) OnPropertyChanged(p);
            ShowSceneIn3D(true);
        }

        private CalculationJobOutput _view3DOutput;
        /// <summary>What the 3D view shows: the plan's scene, a moment later, because it takes a calculation of its own.</summary>
        public CalculationJobOutput View3DOutput => _view3DOutput;

        private void ShowSceneIn3D(bool later)
        {
            if (_scene3DTimer == null)
            {
                _scene3DTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
                _scene3DTimer.Tick += (s, e) => ShowSceneIn3D(false);
            }
            _scene3DTimer.Stop();
            if (later) { _scene3DTimer.Start(); return; }
            CalculationJobOutput now = ShownScene?.Output ?? _lastOutput;
            if (ReferenceEquals(now, _view3DOutput)) return;
            _view3DOutput = now;
            OnPropertyChanged(nameof(View3DOutput));
        }
    }
}
