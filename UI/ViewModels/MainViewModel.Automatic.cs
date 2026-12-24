using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Revit;

namespace LightCalcs.UI.ViewModels
{
    // The two things LightCalcs can do by itself: follow the luminaires of the model, and calculate again after a change.
    public partial class MainViewModel
    {
        // Revit reports every step of a change apart, and a drag of many luminaires is many steps: wait until it is quiet
        private static readonly TimeSpan QuietModel = TimeSpan.FromMilliseconds(600), LongestQuiet = TimeSpan.FromSeconds(10), QuietInputs = TimeSpan.FromMilliseconds(800);

        private ModelWatcher _watcher;
        private DispatcherTimer _followTimer, _automaticTimer;
        private TimeSpan _followTook;
        private bool _followPending, _followQueued;
        private string _followNote = "";

        // Hand-picked luminaires the model lost while it was followed: undoing the deletion in Revit brings them back
        private readonly HashSet<string> _lostLuminaires = new HashSet<string>();

        /// <summary>Writes the field being edited in the window, before the lists are made anew.</summary>
        public Action CommitEdits { get; set; }

        /// <summary>A message about what LightCalcs did by itself. It does not take away the Undo of what the user did just before.</summary>
        private void SayByItself(string text)
        {
            if (!CanUndo) StatusMessage = text;
        }

        /// <summary>A message of the calculation going on, whoever started it.</summary>
        private void SayOfRun(string text)
        {
            if (_runIsAutomatic) SayByItself(text);
            else StatusMessage = text;
        }

        /// <summary>Call in Revit's API context.</summary>
        private void StartAutomatic()
        {
            _followTimer = new DispatcherTimer();
            _followTimer.Tick += (s, e) => { _followTimer.Stop(); FollowModel(); };
            _automaticTimer = new DispatcherTimer { Interval = QuietInputs };
            _automaticTimer.Tick += (s, e) => { _automaticTimer.Stop(); RunAutomatically(); };
            _watcher = new ModelWatcher(_uiApp.Application, WatchedInModel, FollowModelSoon);
            FollowModelSoon();
            RunAutomaticallySoon();
        }

        private void StopAutomatic()
        {
            _followTimer?.Stop();
            _automaticTimer?.Stop();
            ModelWatcher watcher = _watcher;
            _watcher = null;
            if (watcher != null) _dispatcher.Enqueue(_ => watcher.Stop());
        }

        /// <summary>The area's project is the active document again: what waited for it goes on.</summary>
        private void ResumeAutomatic()
        {
            if (_followPending) FollowModelSoon();
            RunAutomaticallySoon();
        }

        // ---- Luminaires of the model ----

        /// <summary>Whether the luminaire list follows the model by itself, in every project on this computer.</summary>
        public bool FollowsLuminaires
        {
            get => _userSettings.FollowLuminaires;
            set
            {
                if (_userSettings.FollowLuminaires == value) return;
                _userSettings.FollowLuminaires = value;
                OnPropertyChanged(nameof(FollowsLuminaires));
                ScheduleSave();
                FollowModelSoon();
            }
        }

        private ModelInterest WatchedInModel()
        {
            if (_closed || !FollowsLuminaires || !CanRefreshLuminaires) return null;
            var ids = new HashSet<int>();
            foreach (string key in _pickedLuminaireIds)
                if (LuminaireKeys.TryParse(key, out string link, out int id) && link.Length == 0) ids.Add(id);
            return new ModelInterest { Document = _projectDocument, ElementIds = ids, Category = RevitDataCollector.ParseCategory(LuminaireCategoryName), Rooms = BoundaryFromRooms };
        }

        private void FollowModelSoon()
        {
            if (_closed || !FollowsLuminaires || _followTimer == null) return;
            _followPending = true;
            _followTimer.Stop();
            // In a model that is slow to read, Revit gets most of the time
            TimeSpan quiet = TimeSpan.FromTicks(_followTook.Ticks * 4);
            _followTimer.Interval = quiet < QuietModel ? QuietModel : quiet > LongestQuiet ? LongestQuiet : quiet;
            _followTimer.Start();
        }

        private void FollowModel()
        {
            if (_closed || !FollowsLuminaires || _followQueued) return;
            if (!CanEditAreas) { FollowModelSoon(); return; }       // the calculation going on uses the list as it is
            _followQueued = true;
            InRevit("Refresh", app =>
            {
                _followQueued = false;
                var watch = Stopwatch.StartNew();
                try { FollowModel(app); }
                finally { _followTook = watch.Elapsed; }
            });
        }

        /// <summary>
        /// Brings the shown area's luminaires in step with the model, and first the rooms they are found by. The lists are touched only
        /// when something is different, so an edit going on in the window is not disturbed by a change elsewhere in the model.
        /// </summary>
        private void FollowModel(UIApplication app)
        {
            if (_closed || !FollowsLuminaires) return;
            Document doc = app.ActiveUIDocument?.Document;
            if (doc == null || !doc.Equals(_projectDocument)) return;          // still pending: goes on when the project is active again
            if (!CanEditAreas) { FollowModelSoon(); return; }
            _followPending = false;
            if (!CanRefreshLuminaires || !FromCurrentProject(_luminairesProjectKey, _luminairesProjectName, "luminaire list", out _) ||
                BoundaryFromRooms && !FromCurrentProject(_layoutProjectKey, _layoutProjectName, "boundary", out _)) return;

            CommitEdits?.Invoke();
            var reader = new AreaModelReader(doc);
            var parts = new List<string>();
            var roomsBefore = DetectedRooms.ToList();
            string note = "";
            if (BoundaryFromRooms)
            {
                var keys = roomsBefore.Where(r => r.IsModelRoom).Select(r => r.ModelRoomKey).ToList();
                List<ModelRoom> read = reader.ReadRooms(keys);
                // A room whose walls are being changed may be open for a moment: its last outline stays until the user refreshes the rooms
                if (read.Count < keys.Count) note = $" {keys.Count - read.Count} room(s) could not be read and stay as they were.";
                else if (!ModelRooms.AreSame(roomsBefore, _wallsDetected ? null : WallLineGroups.Select(w => w.GetGroup()), read))
                {
                    ShowModelRooms(read, replaceWalls: !_wallsDetected);
                    FollowSafetyEquipment(doc);
                    parts.Add("rooms changed");
                }
            }

            var listed = _pickedLuminaireIds.ToList();
            List<string> wanted;
            if (BoundaryFromRooms)
            {
                RoomLuminaireResult found = reader.LuminairesOfRooms(ShownArea(), roomsBefore, true);
                wanted = found.Wanted;
                string State(IEnumerable<LuminaireLink> links) => string.Join("|", links.Select(l => $"{l.Id};{l.Name};{l.IsUsed};{l.Count};{l.IsLoaded}"));
                if (State(found.Links) != State(LuminaireLinks.Select(l => l.Link))) ShowLuminaireLinks(found.Links);
            }
            else wanted = listed.Union(_lostLuminaires).ToList();

            ReadTypeFiles(doc);
            LuminaireSyncResult result = reader.ReadLuminaires(ShownArea(), wanted, true, KnownMappings(), _unsavedAims);
            if (!ModelSync.SameLuminaires(LuminaireGroups.Select(g => g.GetGroup()), result.Groups))
            {
                ApplyLuminaireGroups(result.Groups);
                MarkLuminairesFromCurrentProject();
                List<string> gone = result.MissingIds.Intersect(listed).ToList();
                if (!BoundaryFromRooms)
                {
                    _lostLuminaires.UnionWith(gone);
                    _lostLuminaires.ExceptWith(_pickedLuminaireIds);
                }
                int left = listed.Except(_pickedLuminaireIds).Except(gone).Count();
                if (result.Moved > 0) parts.Add($"{result.Moved} moved");
                if (result.Added > 0) parts.Add($"{result.Added} new");
                if (left > 0) parts.Add($"{left} no longer in the rooms (removed)");
                if (result.Retyped > 0) parts.Add($"{result.Retyped} changed type");
                if (gone.Count > 0) parts.Add($"{gone.Count} deleted (removed)");
                if (parts.Count == 0) parts.Add("luminaire data changed");
            }
            RefreshTypeFiles();
            bool isNewNote = note != _followNote;
            _followNote = note;
            if (parts.Count == 0)
            {
                if (isNewNote && note.Length > 0) SayByItself(note.Trim());
                return;
            }

            SaveSettingsCore();
            RefreshPreflight();
            string text = string.Join(", ", parts);
            FileLogger.Log("Followed the model: " + text + "." + note);
            SayByItself($"Updated from the model: {text}." + note + (HasResults && !IsActiveAreaCurrent && !CalculatesAutomatically ? " Run the calculation again to update the results." : ""));
        }

        // ---- Calculation ----

        private readonly AutomaticRuns _automaticRuns = new AutomaticRuns();
        private bool _runIsAutomatic, _runIsSuperseded;
        private CalculationMode _runningMode;

        // Jobs of automatic runs that newer ones replace, by area and lighting: their files are not kept
        private readonly Dictionary<string, List<string>> _automaticJobs = new Dictionary<string, List<string>>();

        /// <summary>Whether the shown area is calculated by itself when its results do not match its inputs, in every project on this computer.</summary>
        public bool CalculatesAutomatically
        {
            get => _userSettings.CalculateAutomatically;
            set
            {
                if (_userSettings.CalculateAutomatically == value) return;
                _userSettings.CalculateAutomatically = value;
                OnPropertyChanged(nameof(CalculatesAutomatically));
                ScheduleSave();
                _automaticRuns.Clear();
                RunAutomaticallySoon();
            }
        }

        /// <summary>A calculation the user started, which others wait for; one that started by itself gives way.</summary>
        private bool IsUserRun => _isRunning && !_runIsAutomatic;

        /// <summary>
        /// Called whenever the area was saved. Outdated results start a run after a quiet moment; an automatic run going on for inputs that
        /// have changed since is ended first.
        /// </summary>
        private void RunAutomaticallySoon()
        {
            if (_loading || _closed || _automaticTimer == null || _runQueue != null || _project?.ActiveArea == null) return;
            if (_isRunning)
            {
                if (_runIsAutomatic && !_runIsSuperseded && _runningFingerprint != null && _runningFingerprint != AreaFingerprint.Compute(_project.ActiveArea))
                {
                    SupersedeRun();
                    SayByItself("Something changed: the calculation starts again.");
                }
                return;
            }
            _automaticTimer.Stop();
            if (CalculatesAutomatically && !IsActiveAreaCurrent) _automaticTimer.Start();
        }

        private void RunAutomatically()
        {
            // A save on its way comes back here
            if (_closed || !CalculatesAutomatically || _isRunning || _runQueue != null || _isFindingLayout || HasErrors || _saveTimer.IsEnabled) return;
            Document doc = _uiApp.ActiveUIDocument?.Document;
            if (doc == null || !doc.Equals(_projectDocument)) return;          // ResumeAutomatic
            AnalysisArea area = _project.ActiveArea;
            string inputs = AreaFingerprint.Compute(area);
            if (IsActiveAreaCurrent || !_automaticRuns.MayStart(area.Id, area.Mode, inputs)) return;
            RefreshPreflight();
            if (!CanRun) return;                                               // the Run page says why
            _automaticRuns.Started(area.Id, area.Mode, inputs);
            StartJob(CalculationQuality.Full, automatic: true);
        }

        /// <summary>Ends an automatic run whose results nobody will need.</summary>
        private void SupersedeRun()
        {
            if (!_isRunning || !_runIsAutomatic || _runIsSuperseded) return;
            _runIsSuperseded = true;
            _jobRunner.Cancel();
        }

        /// <summary>After a superseded run has ended, whether it was stopped in time or not.</summary>
        private void AfterSupersededRun(string jobId)
        {
            _runIsSuperseded = false;
            _automaticRuns.Superseded(_runningAreaId, _runningMode);
            JobSerializer.Delete(jobId);
            RunAutomaticallySoon();
        }

        /// <summary>The user stopped a calculation: the inputs as they are now are not calculated by themselves.</summary>
        private void KeepStopped()
        {
            if (_project?.ActiveArea is AnalysisArea area) _automaticRuns.Started(area.Id, area.Mode, AreaFingerprint.Compute(area));
        }

        /// <summary>
        /// Deletes the files of automatic runs that newer ones have replaced; otherwise every small change would leave a file for good.
        /// The one before the newest stays, because the 3D view may still be reading it.
        /// </summary>
        private void ForgetReplacedJobs(AnalysisArea area, string jobId)
        {
            string key = area.Id + "/" + area.Mode;
            if (!_automaticJobs.TryGetValue(key, out List<string> jobs)) _automaticJobs[key] = jobs = new List<string>();
            jobs.Add(jobId);
            while (jobs.Count > 2)
            {
                JobSerializer.Delete(jobs[0]);
                jobs.RemoveAt(0);
            }
        }
    }
}
