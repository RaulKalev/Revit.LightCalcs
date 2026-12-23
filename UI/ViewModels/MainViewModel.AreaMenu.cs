using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using LightCalcs.UI.Language;

namespace LightCalcs.UI.ViewModels
{
    /// <summary>A line of the list above the pages: an area with the state of its results, or a room under it.</summary>
    public class AreaMenuRow
    {
        public AreaMenuRow(AreaMenuEntry entry, AreaItem area, bool isFirst) { Entry = entry; Area = area; HasLine = !isFirst && !entry.IsRoom; }

        public AreaMenuEntry Entry { get; }
        public AreaItem Area { get; }
        public bool IsRoom => Entry.IsRoom;
        /// <summary>A line above parts it from the area before.</summary>
        public bool HasLine { get; }
        public string Title => Entry.Title;
        public string Detail => IsRoom ? $"{Entry.AreaM2:F1} m²" : UiText.T(Area.StatusText);

        public override string ToString() => Title;
    }

    // What the window shows: an area, or one room of it. The pages' settings are the area's in both cases.
    public partial class MainViewModel
    {
        private const int FilterFrom = 6;        // lines from which finding one by typing helps

        private string _shownRoomKey = "", _shownRoomAreaId = "";
        private string _areaMenuFilter = "";
        private List<AreaMenuRow> _areaMenuRows = new List<AreaMenuRow>();
        private AreaMenuRow _selectedAreaMenuRow;

        /// <summary>The room the plan, the 3D view and the Results page show; null for the whole area. Not stored: it is a view only.</summary>
        public RoomPolygon ShownRoom { get; private set; }

        public bool IsRoomShown => ShownRoom != null;

        /// <summary>The room's name, or the area's.</summary>
        public string ShownTitle => ShownRoom?.Name ?? ActiveAreaName;

        /// <summary>The room's area, or the state of the area's results.</summary>
        public string ShownDetail => ShownRoom != null ? ActiveAreaName : UiText.T(ActiveAreaStatus);

        /// <summary>Said on the Results page while it shows one room.</summary>
        public string ShownRoomNote => ShownRoom == null ? "" : UiText.T("Results of {0}. Choose the area above the pages to see all its rooms.", ShownRoom.Name);

        public List<AreaMenuRow> AreaMenuRows
        {
            get => _areaMenuRows;
            private set { _areaMenuRows = value; OnPropertyChanged(nameof(AreaMenuRows)); }
        }

        /// <summary>The line the arrow keys are on; Enter or a click chooses it.</summary>
        public AreaMenuRow SelectedAreaMenuRow
        {
            get => _selectedAreaMenuRow;
            set { _selectedAreaMenuRow = value; OnPropertyChanged(nameof(SelectedAreaMenuRow)); }
        }

        public bool HasAreaMenuFilter { get; private set; }

        /// <summary>Part of the name of a room or an area.</summary>
        public string AreaMenuFilter
        {
            get => _areaMenuFilter;
            set
            {
                _areaMenuFilter = value ?? "";
                OnPropertyChanged(nameof(AreaMenuFilter));
                ListAreas();
                int first = AreaMenu.FirstMatch(_areaMenuRows.Select(r => r.Entry).ToList(), _areaMenuFilter);
                SelectedAreaMenuRow = first < 0 ? null : _areaMenuRows[first];
            }
        }

        /// <summary>Lists the areas and their rooms as they are now, on the line that is shown.</summary>
        public void OpenAreaMenu()
        {
            if (_project == null) return;
            _areaMenuFilter = "";
            OnPropertyChanged(nameof(AreaMenuFilter));
            ListAreas();
            HasAreaMenuFilter = _areaMenuRows.Count >= FilterFrom;
            OnPropertyChanged(nameof(HasAreaMenuFilter));
            string area = _project.ActiveArea.Id, room = ShownRoom?.ModelRoomKey ?? "";
            SelectedAreaMenuRow = _areaMenuRows.FirstOrDefault(r => r.Entry.AreaId == area && r.Entry.RoomKey == room) ??
                                  _areaMenuRows.FirstOrDefault(r => r.Entry.AreaId == area);
        }

        private void ListAreas()
        {
            var items = Areas.ToDictionary(a => a.Id);
            AreaMenuRows = AreaMenu.Entries(_project.Areas.Where(a => items.ContainsKey(a.Id)),
                    a => a.Id == _project.ActiveArea.Id ? (IEnumerable<RoomPolygon>)DetectedRooms : a.BoundaryRooms, _areaMenuFilter)
                .Select((e, i) => new AreaMenuRow(e, items[e.AreaId], i == 0)).ToList();
        }

        /// <summary>Shows the line's area, or its room in it; the same line again brings the view back to it.</summary>
        public void Choose(AreaMenuRow row)
        {
            if (row == null || !SwitchArea(row.Entry.AreaId)) return;
            _shownRoomAreaId = row.Entry.AreaId;
            _shownRoomKey = row.Entry.RoomKey;
            FollowShownRoom(again: true);
        }

        /// <summary>
        /// Finds the chosen room among the shown area's rooms, which may have changed or be another area's: then the whole
        /// area is shown. <paramref name="again"/> moves the views to it also when it is as before.
        /// </summary>
        private void FollowShownRoom(bool again = false)
        {
            RoomPolygon room = _shownRoomKey.Length > 0 && _shownRoomAreaId == _project?.ActiveArea?.Id
                ? DetectedRooms.FirstOrDefault(r => r.ModelRoomKey == _shownRoomKey) : null;
            bool same = room == null ? ShownRoom == null
                : ShownRoom != null && ShownRoom.ModelRoomKey == room.ModelRoomKey && ShownRoom.Name == room.Name && ShownRoom.Vertices.SequenceEqual(room.Vertices);
            if (!same || (again && room != null))
            {
                ShownRoom = room?.Clone();                       // a new one each time, so that the views notice
                OnPropertyChanged(nameof(ShownRoom));
                OnPropertyChanged(nameof(IsRoomShown));
                OnPropertyChanged(nameof(ShownRoomNote));
                OnPropertyChanged(nameof(ResultSummaryRows));
                OnPropertyChanged(nameof(ShownPointCount));
                RefreshZones();
            }
            TellShown();
        }

        private void TellShown()
        {
            OnPropertyChanged(nameof(ShownTitle));
            OnPropertyChanged(nameof(ShownDetail));
        }

        /// <summary>Calculation points of the shown room or area.</summary>
        public int ShownPointCount => AreaMenu.ResultsIn(_lastOutput, ShownRoom)?.ReceiverCount ?? 0;

        /// <summary>The zones in the shown room or area.</summary>
        public List<ZoneViewModel> ResultZones => Zones.Where(z => ShownRoom == null || AreaMenu.IsIn(z.GetZone(), ShownRoom)).ToList();
    }
}
