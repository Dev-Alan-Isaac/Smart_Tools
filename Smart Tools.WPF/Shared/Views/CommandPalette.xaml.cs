using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListBoxItem = System.Windows.Controls.ListBoxItem;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>One thing the launcher can do: open a tool or run an app action.</summary>
    internal sealed record PaletteAction(string Title, string Subtitle, PackIconKind Icon, Action Run);

    /// <summary>
    /// Ctrl+K from any page: a search card over the window. Type to filter the tools (and a few app actions), Up/Down to move,
    /// Enter to open, Esc or a click outside to close. With nothing typed it lists favorites, then recent tools, then the actions.
    /// </summary>
    internal partial class CommandPalette : UserControl
    {
        /// <summary>A list line; <see cref="Heading"/> is set on the first line of a group only.</summary>
        private sealed record Row(PaletteAction Action, string? Heading);

        private const double CardWidth = 640, CardHeight = 540, WindowGap = 48;

        private readonly Func<IReadOnlyList<ToolInfo>> _favorites;
        private readonly Func<IReadOnlyList<ToolInfo>> _recent;
        private readonly IReadOnlyList<PaletteAction> _actions;
        private readonly Action<string> _openTool;
        private Action? _close;
        private Action? _chosen;

        private CommandPalette(Func<IReadOnlyList<ToolInfo>> favorites, Func<IReadOnlyList<ToolInfo>> recent,
            IReadOnlyList<PaletteAction> actions, Action<string> openTool)
        {
            _favorites = favorites;
            _recent = recent;
            _actions = actions;
            _openTool = openTool;
            InitializeComponent();
            Loaded += (_, _) => Fill();
            AppModal.CancelOnEscape(this, Close);
        }

        /// <summary>Shows the launcher over <paramref name="owner"/>; what was picked runs after the card is gone.</summary>
        /// <param name="favorites">Listed first before anything is typed.</param>
        /// <param name="recent">Listed after the favorites before anything is typed.</param>
        /// <param name="actions">App actions that match the typed text too (switch theme, open Settings...).</param>
        /// <param name="openTool">Opens a tool by catalog id.</param>
        public static void Show(Window owner, Func<IReadOnlyList<ToolInfo>> favorites, Func<IReadOnlyList<ToolInfo>> recent,
            IReadOnlyList<PaletteAction> actions, Action<string> openTool)
        {
            var palette = new CommandPalette(favorites, recent, actions, openTool)
            {
                Width = Math.Min(CardWidth, owner.ActualWidth - WindowGap),
                // A fixed height, so the card does not jump while the list changes as you type.
                Height = Math.Min(CardHeight, owner.ActualHeight - WindowGap),
            };
            AppModal.Present(owner, close =>
            {
                palette._close = close;
                return (palette, palette.Box);
            }, minWidth: 0, maxWidth: CardWidth, bare: true, dismissOnOutsideClick: true);
            palette._chosen?.Invoke();
        }

        private void Fill()
        {
            if (_close == null) return;
            string query = Box.Text.Trim();
            if (MemorialEgg.Matches(query))
            {
                Choose(() => _openTool(MemorialEgg.PageId));
                return;
            }

            var rows = new List<Row>();
            if (query.Length == 0)
            {
                var favorites = _favorites().Take(8).ToList();
                var recent = _recent().Where(r => favorites.All(f => f.Id != r.Id)).Take(8 - favorites.Count);
                AddGroup(rows, Loc.T("Str_Home_Favorites", "Favorites"), favorites.Select(ToolAction));
                AddGroup(rows, Loc.T("Str_Home_Recent", "Recent"), recent.Select(ToolAction));
                AddGroup(rows, Loc.T("Str_Launcher_Actions", "Actions"), _actions);
            }
            else
            {
                // An action whose title starts with what was typed ("Home", "Settings") comes first: Enter then does what the words say.
                // Other matching actions stay after the tools.
                var matching = _actions.Where(a => a.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
                var exact = matching.Where(a => a.Title.StartsWith(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
                AddGroup(rows, Loc.T("Str_Launcher_Actions", "Actions"), exact);
                AddGroup(rows, Loc.T("Str_Launcher_Tools", "Tools"), ToolCatalogManager.Search(query).Take(10).Select(ToolAction));
                AddGroup(rows, Loc.T("Str_Launcher_Actions", "Actions"), matching.Except(exact));
            }

            List.ItemsSource = rows;
            if (rows.Count > 0)
            {
                List.SelectedIndex = 0;
                List.ScrollIntoView(rows[0]);
            }
            Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (rows.Count == 0) TxtEmpty.Text = Loc.F("Str_Home_NoResults", "No tool matches \"{0}\"", query);
        }

        private static void AddGroup(List<Row> rows, string heading, IEnumerable<PaletteAction> actions)
        {
            string? next = heading;
            foreach (var action in actions)
            {
                rows.Add(new Row(action, next));
                next = null;
            }
        }

        private PaletteAction ToolAction(ToolInfo tool) =>
            new(tool.Name, tool.CategoryTitle, Enum.TryParse<PackIconKind>(tool.Icon, out var icon) ? icon : PackIconKind.Apps, () => _openTool(tool.Id));

        private void Box_TextChanged(object sender, TextChangedEventArgs e)
        {
            Placeholder.Visibility = Box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Fill();
        }

        private void Box_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Enter: e.Handled = true; RunSelected(); break;
                case Key.Down: e.Handled = true; Step(1); break;
                case Key.Up: e.Handled = true; Step(-1); break;
            }
        }

        private void Step(int step)
        {
            if (List.Items.Count == 0) return;
            List.SelectedIndex = Math.Clamp(List.SelectedIndex + step, 0, List.Items.Count - 1);
            List.ScrollIntoView(List.SelectedItem);
        }

        private void Item_MouseMove(object sender, MouseEventArgs e) => ((ListBoxItem)sender).IsSelected = true;

        private void Item_Click(object sender, MouseButtonEventArgs e)
        {
            ((ListBoxItem)sender).IsSelected = true;
            RunSelected();
        }

        private void RunSelected()
        {
            if (List.SelectedItem is Row row) Choose(row.Action.Run);
        }

        private void Choose(Action action)
        {
            _chosen = action;
            Close();
        }

        private void Close() => _close?.Invoke();
    }
}
