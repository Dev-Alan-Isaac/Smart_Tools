using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Smart_Tools.WPF.Modules;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Edits one event day. A date that doesn't exist is never stored: the day keeps the last good one.</summary>
    public partial class EventDayEditor : UserControl
    {
        /// <summary>The date changed while typing.</summary>
        public event Action? Edited;

        /// <summary>A change is finished and can be saved.</summary>
        public event Action? Committed;

        private EventDay? _day;
        private bool _showing;
        private bool _unsaved;

        public EventDayEditor() => InitializeComponent();

        public void FocusDay()
        {
            TxtDay.Focus();
            TxtDay.SelectAll();
        }

        public void Show(EventDay day)
        {
            _day = day;
            _unsaved = false;
            _showing = true;
            try
            {
                var date = day.ParsedDate;
                CmbMonth.ItemsSource = EventDay.Culture.DateTimeFormat.MonthNames.Take(12).Select(m => EventDay.Culture.TextInfo.ToTitleCase(m)).ToList();
                TxtDay.Text = date?.Day.ToString(CultureInfo.InvariantCulture) ?? "";
                CmbMonth.SelectedIndex = (date?.Month ?? 0) - 1;
                TxtYear.Text = date?.Year.ToString(CultureInfo.InvariantCulture) ?? "";
                ChkRepeats.IsChecked = day.Repeats;
                ChkDayOff.IsChecked = day.NonWorking;
            }
            finally
            {
                _showing = false;
            }
            ShowState();
        }

        /// <summary>The date in the boxes, or null when there is no such day. A yearly day has no year box, so it keeps its own year (or a leap one, for 29 February).</summary>
        private DateTime? Typed()
        {
            if (!int.TryParse(TxtDay.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int day) || CmbMonth.SelectedIndex < 0) return null;
            int month = CmbMonth.SelectedIndex + 1;
            if (_day!.Repeats) return EventDay.Make(_day.ParsedDate?.Year ?? 2024, month, day) ?? EventDay.Make(2024, month, day);
            return TxtYear.Text.Trim().Length == 4 && int.TryParse(TxtYear.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int year) ? EventDay.Make(year, month, day) : null;
        }

        private void Date_Changed(object sender, TextChangedEventArgs e) => TakeDate();

        private void Month_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (TakeDate()) Commit();
        }

        private bool TakeDate()
        {
            if (_showing || _day == null) return false;
            var date = Typed();
            bool changed = date is { } d && d != _day.ParsedDate;
            if (changed)
            {
                _day.Date = date!.Value.ToString(EventDay.DateFormat, CultureInfo.InvariantCulture);
                _unsaved = true;
            }
            ShowState();
            Edited?.Invoke();
            return changed;
        }

        private void Date_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (_unsaved) Commit();
        }

        private void Repeats_Click(object sender, RoutedEventArgs e)
        {
            if (_day == null) return;
            // Once only: the year of the next one, not the old year a yearly day may carry.
            if (ChkRepeats.IsChecked != true && _day.ParsedDate < DateTime.Today && _day.Next(DateTime.Today) is { } next)
                _day.Date = next.ToString(EventDay.DateFormat, CultureInfo.InvariantCulture);
            _day.Repeats = ChkRepeats.IsChecked == true;
            Show(_day);
            Commit();
        }

        private void DayOff_Click(object sender, RoutedEventArgs e)
        {
            if (_day == null) return;
            _day.NonWorking = ChkDayOff.IsChecked == true;
            Commit();
        }

        private void Commit()
        {
            _unsaved = false;
            Committed?.Invoke();
        }

        private void ShowState()
        {
            var date = Typed();
            YearBar.Visibility = _day!.Repeats ? Visibility.Collapsed : Visibility.Visible;
            TxtProblem.Text = date == null ? Loc.T("Str_Lists_Event_BadDate", "There is no such date. Check the day, the month and the year.") : "";
            TxtProblem.Visibility = date == null ? Visibility.Visible : Visibility.Collapsed;
            NextCard.Visibility = date == null ? Visibility.Collapsed : Visibility.Visible;
            if (date == null) return;

            var shown = _day.Next(DateTime.Today) ?? date.Value;
            int days = (shown - DateTime.Today).Days;
            string text = shown.ToString("D", EventDay.Culture);
            TxtNextDate.Text = char.ToUpper(text[0], EventDay.Culture) + text[1..];
            TxtNextIn.Text = days == 0 ? Loc.T("Str_Lists_Event_Today", "Today")
                : days > 0 ? Loc.N(days, "Str_Lists_Event_InOne", "Tomorrow", "Str_Lists_Event_InMany", "In {0:N0} days", days)
                : Loc.N(-days, "Str_Lists_Event_AgoOne", "Yesterday", "Str_Lists_Event_AgoMany", "{0:N0} days ago", -days);
        }
    }
}
