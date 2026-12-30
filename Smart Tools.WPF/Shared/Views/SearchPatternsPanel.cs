using System.Collections;
using System.Collections.ObjectModel;
using System.Windows;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Modules;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Settings page of Search Files: the saved patterns, each with its editor and a box to try them in.</summary>
    public sealed class SearchPatternsPanel : NamedListsPanel
    {
        private static ObservableCollection<SavedSearchPattern> All => AppSettingsStore.SavedPatterns;

        // Set here, not in the constructor: the base constructor already asks for it.
        private readonly PatternEditor _editor = new();

        public SearchPatternsPanel()
        {
            _editor.Edited += ShowWarnings;
            _editor.Committed += Changed;
        }

        protected override string Keys => "Str_Lists_Pattern_";
        protected override string ToolId => "search-files";
        protected override IList Items => All;
        protected override FrameworkElement Editor => _editor;
        protected override void OnPicked(NamedItem item) => _editor.Show((SavedSearchPattern)item);
        protected override void FocusEditor() => _editor.FocusPattern();
        protected override void MoveItem(int from, int to) => All.Move(from, to);
        protected override void ResetItems() => AppSettingsStore.ResetPatterns();
        protected override string? NameProblem(string name, IEnumerable<string> otherNames) => SettingsManager.ValidatePatternName(name, otherNames);
        protected override IReadOnlyList<string> ListWarnings() => All.Select(p => SettingsManager.ValidatePattern(p.Pattern, p.Type) ?? "").ToList();

        protected override NamedItem Add(string name)
        {
            var pattern = new SavedSearchPattern { Name = name };
            All.Add(pattern);
            return pattern;
        }
    }
}
