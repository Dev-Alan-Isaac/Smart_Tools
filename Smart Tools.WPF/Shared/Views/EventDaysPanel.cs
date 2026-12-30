using System.Collections;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using Smart_Tools.WPF.Modules;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Settings page of the event days and holidays. No tool reads them since the Date and Time Toolkit was removed; the page says so.</summary>
    public sealed class EventDaysPanel : NamedListsPanel
    {
        private static ObservableCollection<EventDay> All => AppSettingsStore.EventDays;

        // Set here, not in the constructor: the base constructor already asks for it.
        private readonly EventDayEditor _editor = new();

        public EventDaysPanel()
        {
            _editor.Edited += ShowWarnings;
            _editor.Committed += Changed;
        }

        protected override string Keys => "Str_Lists_Event_";
        protected override string ToolId => "settings";
        protected override IList Items => All;
        protected override FrameworkElement Editor => _editor;
        protected override void OnPicked(NamedItem item) => _editor.Show((EventDay)item);
        protected override void FocusEditor() => _editor.FocusDay();
        protected override void MoveItem(int from, int to) => All.Move(from, to);
        protected override void ResetItems() => AppSettingsStore.ResetEventDays();

        // Two days may share a name (Easter 2026, Easter 2027 as "Easter"); the same name on the same date is caught below.
        protected override string? NameProblem(string name, IEnumerable<string> otherNames) =>
            name.Trim().Length == 0 ? Loc.T("Str_Lists_Event_GiveName", "Give this day a name.") : null;

        protected override IReadOnlyList<string> ListWarnings() => All.Select(d =>
            d.ParsedDate == null ? Loc.T("Str_Lists_Event_BadDate", "There is no such date. Check the day, the month and the year.")
            : All.Any(o => !ReferenceEquals(o, d) && o.IsSameAs(d)) ? Loc.T("Str_Lists_Event_Duplicate", "This day is in the list twice.") : "").ToList();

        protected override NamedItem Add(string name)
        {
            var day = new EventDay { Name = name, Date = DateTime.Today.ToString(EventDay.DateFormat, CultureInfo.InvariantCulture) };
            All.Add(day);
            return day;
        }
    }
}
