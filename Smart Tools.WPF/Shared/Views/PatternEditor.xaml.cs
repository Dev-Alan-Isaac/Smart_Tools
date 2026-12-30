using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Modules;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Edits one saved search pattern and shows what it finds in a text. The text is the same for every pattern and is not saved.</summary>
    public partial class PatternEditor : UserControl
    {
        private const int MaxRows = 200;

        /// <summary>The pattern changed while typing.</summary>
        public event Action? Edited;

        /// <summary>A change is finished and can be saved.</summary>
        public event Action? Committed;

        private readonly DispatcherTimer _tryTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
        private SavedSearchPattern? _pattern;
        private bool _showing;
        private bool _unsaved;

        public PatternEditor()
        {
            InitializeComponent();
            _tryTimer.Tick += (_, _) =>
            {
                _tryTimer.Stop();
                TryAll();
            };
        }

        public void FocusPattern() => TxtPattern.Focus();

        public void Show(SavedSearchPattern pattern)
        {
            _showing = true;
            _pattern = pattern;
            _unsaved = false;
            TxtPattern.Text = pattern.Pattern;
            _showing = false;
            ShowType();
            Try(pattern);
            TryLater();   // the others: they may be new since the last time
        }

        private void ShowType()
        {
            bool wildcard = _pattern!.Type == SettingsManager.PatternWildcard;
            RadioWildcard.IsChecked = wildcard;
            RadioRegex.IsChecked = !wildcard;
            TxtTypeNote.SetResourceReference(TextBlock.TextProperty, wildcard ? "Str_Lists_Pattern_WildcardNote" : "Str_Lists_Pattern_RegexNote");
            TxtPattern.SetResourceReference(TagProperty, wildcard ? "Str_Lists_Pattern_WildcardHint" : "Str_Lists_Pattern_RegexHint");
        }

        private void Type_Click(object sender, RoutedEventArgs e)
        {
            string type = RadioWildcard.IsChecked == true ? SettingsManager.PatternWildcard : SettingsManager.PatternRegex;
            if (_pattern == null || _pattern.Type == type) return;
            _pattern.Type = type;
            ShowType();
            Try(_pattern);
            Commit();
        }

        private void TxtPattern_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_showing || _pattern == null) return;
            _pattern.Pattern = TxtPattern.Text;
            _unsaved = true;
            ShowProblem();
            TryLater();
            Edited?.Invoke();
        }

        private void TxtPattern_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (_unsaved) Commit();
        }

        private void Commit()
        {
            _unsaved = false;
            Committed?.Invoke();
        }

        // An empty pattern is not an error yet: the hint in the box says what to type.
        private void ShowProblem()
        {
            string? problem = _pattern!.Pattern.Length == 0 ? null : SettingsManager.ValidatePattern(_pattern.Pattern, _pattern.Type);
            TxtProblem.Text = problem ?? "";
            TxtProblem.Visibility = problem != null ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---- trying it

        private void TxtTry_TextChanged(object sender, TextChangedEventArgs e) => TryLater();

        private void TryLater()
        {
            _tryTimer.Stop();
            _tryTimer.Start();
        }

        /// <summary>The picked pattern with its results, the others only for the number in the list.</summary>
        private void TryAll()
        {
            foreach (var other in AppSettingsStore.SavedPatterns)
                if (!ReferenceEquals(other, _pattern)) other.Found = SettingsManager.TryPattern(other.Pattern, other.Type, TxtTry.Text, 0)?.Count;
            if (_pattern != null) Try(_pattern);
        }

        private void Try(SavedSearchPattern pattern)
        {
            ShowProblem();
            string text = TxtTry.Text;
            bool usable = text.Length > 0 && SettingsManager.ValidatePattern(pattern.Pattern, pattern.Type) == null;
            var result = usable ? SettingsManager.TryPattern(pattern.Pattern, pattern.Type, text, MaxRows) : null;
            pattern.Found = result?.Count;

            Hits.ItemsSource = result?.Hits;
            bool any = result is { Count: > 0 };
            TxtNoHits.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            TxtNoHits.Text = text.Length == 0 ? Loc.T("Str_Lists_Pattern_NothingYet", "Type or paste some text above to see what this pattern finds.")
                : !usable ? Loc.T("Str_Lists_Pattern_NotUsable", "The pattern can't be used yet.")
                : result == null ? Loc.T("Str_Lists_Pattern_TooSlow", "This pattern is too slow on this text.")
                : Loc.T("Str_Lists_Pattern_NoMatch", "It finds nothing in this text.");

            PillFound.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            if (!any) return;
            PillFound.SetResourceReference(Border.BackgroundProperty, "StatusSuccessBg");
            TxtFound.SetResourceReference(TextBlock.ForegroundProperty, "StatusSuccessFg");
            TxtFound.Text = result!.Count > MaxRows
                ? Loc.F("Str_Lists_Pattern_FirstOf", "First {0} of {1:N0} matches", MaxRows, result.Count)
                : Loc.N(result.Count, "Str_SettingsMgr_OneMatch", "1 match", "Str_SettingsMgr_Matches", "{0:N0} matches", result.Count);
        }
    }
}
