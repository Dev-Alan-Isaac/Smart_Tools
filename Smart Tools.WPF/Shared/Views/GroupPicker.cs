using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Modules;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using ContextMenu = System.Windows.Controls.ContextMenu;
using DataGrid = System.Windows.Controls.DataGrid;
using MenuItem = System.Windows.Controls.MenuItem;
using Orientation = System.Windows.Controls.Orientation;

namespace Smart_Tools.WPF.Views
{
    public interface IPickableRow
    {
        bool IsSelected { get; set; }
        IPickableGroup? Owner { get; }
    }

    public interface IPickableGroup
    {
        IReadOnlyList<IPickableRow> Rows { get; }

        /// <summary>Every row is highlighted; the header shows it, also while the group is folded.</summary>
        bool IsPicked { set; }

        void CheckAllButKept();
        void Refresh();
    }

    /// <summary>
    /// For a grid grouped into files: click a group header to highlight the group (Ctrl adds, Shift takes a range),
    /// and a "This group / These groups" submenu that checks or unchecks the highlighted groups.
    /// </summary>
    public static class GroupPicker
    {
        public static void Attach(DataGrid grid, ContextMenu menu, Func<bool> canRun, Action applied)
        {
            IPickableGroup? anchor = null;
            bool picking = false;

            List<IPickableGroup> Shown() => grid.Items.Groups?.OfType<CollectionViewGroup>()
                .Select(g => g.Name).OfType<IPickableGroup>().ToList() ?? new();

            void Mark()
            {
                var highlighted = grid.SelectedItems.OfType<IPickableRow>().ToHashSet();
                foreach (var g in Shown()) g.IsPicked = g.Rows.All(highlighted.Contains);
            }

            void Highlight(IEnumerable<IPickableGroup> groups, bool clear)
            {
                picking = true;
                if (clear) grid.SelectedItems.Clear();
                foreach (var row in groups.SelectMany(g => g.Rows))
                    if (!grid.SelectedItems.Contains(row)) grid.SelectedItems.Add(row);
                picking = false;
                Mark();
            }

            bool IsHighlighted(IPickableGroup g) => g.Rows.All(grid.SelectedItems.Contains);

            grid.SelectionChanged += (_, _) => { if (!picking) Mark(); };

            grid.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (HeaderGroup(e.OriginalSource as DependencyObject) is not { } group) return;
                var all = Shown();
                int from = anchor == null ? -1 : all.IndexOf(anchor);

                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 && from >= 0)
                {
                    int to = all.IndexOf(group);
                    Highlight(all.GetRange(Math.Min(from, to), Math.Abs(to - from) + 1), clear: true);
                }
                else
                {
                    anchor = group;
                    if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) Highlight(new[] { group }, clear: true);
                    else if (!IsHighlighted(group)) Highlight(new[] { group }, clear: false);
                    else
                    {
                        foreach (var row in group.Rows) grid.SelectedItems.Remove(row);
                    }
                }
                grid.Focus();
                e.Handled = true;
            };

            // Right-click on a header that isn't highlighted yet picks that group alone, like a right-click on a row.
            grid.PreviewMouseRightButtonDown += (_, e) =>
            {
                if (HeaderGroup(e.OriginalSource as DependencyObject) is { } group && !IsHighlighted(group))
                {
                    anchor = group;
                    Highlight(new[] { group }, clear: true);
                }
            };

            AppendMenu(grid, menu, canRun, applied);
        }

        /// <summary>The group whose header was clicked; null for a row, a button or anything outside a group.</summary>
        private static IPickableGroup? HeaderGroup(DependencyObject? current)
        {
            while (current != null)
            {
                if (current is DataGridRow or ButtonBase) return null;
                if (current is GroupItem item) return (item.DataContext as CollectionViewGroup)?.Name as IPickableGroup;
                current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
            }
            return null;
        }

        private static void AppendMenu(DataGrid grid, ContextMenu menu, Func<bool> canRun, Action applied)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());

            var parent = new MenuItem();
            List<IPickableGroup> Targets() => grid.SelectedItems.OfType<IPickableRow>()
                .Select(r => r.Owner).OfType<IPickableGroup>().Distinct().ToList();

            void Add(string key, string fallback, PackIconKind icon, Action<IPickableGroup> apply)
            {
                var item = new MenuItem { Header = Header(Loc.T(key, fallback), icon) };
                item.Click += (_, _) =>
                {
                    if (!canRun()) return;
                    var groups = Targets();
                    foreach (var g in groups)
                    {
                        apply(g);
                        g.Refresh();
                    }
                    if (groups.Count > 0) applied();
                };
                parent.Items.Add(item);
            }

            Add("Str_Similar_GroupCheckAll", "Check all copies", PackIconKind.CheckboxMultipleMarkedOutline,
                g => { foreach (var r in g.Rows) r.IsSelected = true; });
            Add("Str_Similar_GroupUncheckAll", "Uncheck all copies", PackIconKind.CheckboxMultipleBlankOutline,
                g => { foreach (var r in g.Rows) r.IsSelected = false; });
            Add("Str_Similar_GroupInvert", "Invert checks", PackIconKind.SwapHorizontal,
                g => { foreach (var r in g.Rows) r.IsSelected = !r.IsSelected; });
            Add("Str_Similar_GroupCheckOthers", "Check all except the kept copy", PackIconKind.CheckboxMarkedCircleOutline,
                g => g.CheckAllButKept());

            menu.Opened += (_, _) =>
            {
                int count = Targets().Count;
                parent.Header = Header(count > 1 ? Loc.T("Str_Similar_GroupMenuMany", "These groups") : Loc.T("Str_Similar_GroupMenu", "This group"),
                    PackIconKind.ViewAgendaOutline);
                parent.IsEnabled = count > 0 && canRun();
            };
            menu.Items.Add(parent);
        }

        private static StackPanel Header(string text, PackIconKind icon)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(new PackIcon { Kind = icon, Width = 15, Height = 15, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            return panel;
        }
    }
}
