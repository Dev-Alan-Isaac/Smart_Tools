using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListBoxItem = System.Windows.Controls.ListBoxItem;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>One thing the search can do: open a tool or run an app action.</summary>
    internal sealed record PaletteAction(string Title, string Subtitle, PackIconKind Icon, Action Run);

    /// <summary>
    /// The tool search in the title bar: a text box with a drop list under it. Type to filter the tools (and a few app actions),
    /// Up/Down to move, Enter to open, Esc or a click outside to close. With nothing typed it lists favorites, then recent tools,
    /// then the actions.
    /// </summary>
    internal partial class ToolSearchBox : UserControl
    {
        /// <summary>A list line; <see cref="Heading"/> is set on the first line of a group only.</summary>
        private sealed record Row(PaletteAction Action, string? Heading);

        private const double DropWidth = 480, DropHeight = 440, WindowGap = 24;
        private const int NonClientLeftButtonDown = 0x00A1;

        private Func<IReadOnlyList<ToolInfo>> _favorites = Array.Empty<ToolInfo>;
        private Func<IReadOnlyList<ToolInfo>> _recent = Array.Empty<ToolInfo>;
        private Func<IReadOnlyList<PaletteAction>> _actions = Array.Empty<PaletteAction>;
        private Action<string> _openTool = _ => { };
        private IInputElement? _focusBefore;
        private Window? _window;
        private bool _compact;

        public ToolSearchBox()
        {
            InitializeComponent();
            Drop.CustomPopupPlacementCallback = (popup, target, _) =>
                new[] { new CustomPopupPlacement(new Point((target.Width - popup.Width) / 2, target.Height + 6), PopupPrimaryAxis.Horizontal) };
            Loaded += (_, _) => WatchWindow();
        }

        /// <summary>True while the user is typing here: page shortcuts must not act on those keys.</summary>
        public bool IsTyping => Input.IsKeyboardFocused;

        /// <param name="favorites">Listed first before anything is typed.</param>
        /// <param name="recent">Listed after the favorites before anything is typed.</param>
        /// <param name="actions">App actions that match the typed text too (switch theme, open Settings...).</param>
        /// <param name="openTool">Opens a tool by catalog id.</param>
        public void Init(Func<IReadOnlyList<ToolInfo>> favorites, Func<IReadOnlyList<ToolInfo>> recent,
            Func<IReadOnlyList<PaletteAction>> actions, Action<string> openTool)
        {
            _favorites = favorites;
            _recent = recent;
            _actions = actions;
            _openTool = openTool;
        }

        /// <summary>Puts the cursor in the box and drops the list (Ctrl+K).</summary>
        public void Open()
        {
            if (ModalLayer.IsOpen(Window.GetWindow(this))) return;
            if (_compact) ShowList();   // the input lives in the list, so the list comes first
            if (Input.IsKeyboardFocused) ShowList();
            else Dispatcher.BeginInvoke(() => Input.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        }

        /// <summary>Fits the title bar: without the Ctrl+K tag, or (compact) only the icon with the input inside the list.</summary>
        public void SetFit(bool keyChip, bool compact)
        {
            KeyChip.Visibility = keyChip ? Visibility.Visible : Visibility.Collapsed;
            if (compact == _compact) return;
            Close(restoreFocus: true);
            _compact = compact;
            FieldHost.Child = null;
            CompactHost.Child = null;
            (compact ? CompactHost : FieldHost).Child = InputRow;
            CompactBar.Visibility = CompactIcon.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        }

        private void WatchWindow()
        {
            if (_window != null || Window.GetWindow(this) is not { } window) return;
            _window = window;
            window.Deactivated += (_, _) => Close(restoreFocus: true);
            window.LocationChanged += (_, _) => Close(restoreFocus: true);
            window.SizeChanged += (_, _) => Close(restoreFocus: true);
            window.PreviewMouseDown += (_, _) =>
            {
                if (Drop.IsOpen && !Field.IsMouseOver && !Card.IsMouseOver) Close(restoreFocus: true);
            };
            // The title bar's drag area raises no WPF mouse events.
            HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)?.AddHook(
                (IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    if (msg == NonClientLeftButtonDown) Close(restoreFocus: true);
                    return IntPtr.Zero;
                });
        }

        private void ShowList()
        {
            if (Drop.IsOpen || Window.GetWindow(this) is not { } window || ModalLayer.IsOpen(window)) return;
            Card.Width = Math.Max(_compact ? 0 : ActualWidth, Math.Min(DropWidth, window.ActualWidth - WindowGap));
            List.MaxHeight = Math.Max(120, Math.Min(DropHeight, window.ActualHeight - 130));
            Field.ToolTip = null;
            Drop.IsOpen = true;
            Fill();
        }

        private void Close(bool restoreFocus)
        {
            if (!Drop.IsOpen && !Input.IsKeyboardFocused) return;
            bool hadFocus = Input.IsKeyboardFocused;
            Drop.IsOpen = false;
            Field.SetResourceReference(ToolTipProperty, "Str_Shell_SearchTip");
            if (restoreFocus && hadFocus)
            {
                bool back = _focusBefore is UIElement { IsVisible: true } before && before.Focus();
                if (!back) _window?.Focus();
                if (Input.IsKeyboardFocused) Keyboard.ClearFocus();
            }
            Input.Clear();
        }
        private void Fill()
        {
            string query = Input.Text.Trim();
            if (MemorialEgg.Matches(query))
            {
                // Queued: this runs inside the text box's own change event.
                Dispatcher.BeginInvoke(() => Choose(() => _openTool(MemorialEgg.PageId)));
                return;
            }

            var rows = new List<Row>();
            if (query.Length == 0)
            {
                var favorites = _favorites().Take(8).ToList();
                var recent = _recent().Where(r => favorites.All(f => f.Id != r.Id)).Take(8 - favorites.Count);
                AddGroup(rows, Loc.T("Str_Home_Favorites", "Favorites"), favorites.Select(ToolAction));
                AddGroup(rows, Loc.T("Str_Home_Recent", "Recent"), recent.Select(ToolAction));
                AddGroup(rows, Loc.T("Str_Launcher_Actions", "Actions"), _actions());
            }
            else
            {
                // An action whose title starts with what was typed ("Home", "Settings") comes first: Enter then does what the words say.
                // Other matching actions stay after the tools.
                var matching = _actions().Where(a => a.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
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
            TxtEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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

        private void Input_TextChanged(object sender, TextChangedEventArgs e)
        {
            Placeholder.Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!Input.IsKeyboardFocused) return;
            if (Drop.IsOpen) Fill();
            else ShowList();
        }

        private void Input_GotFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (e.OldFocus is not (System.Windows.Controls.ContextMenu or System.Windows.Controls.MenuItem)) _focusBefore = e.OldFocus;
            ShowList();
        }

        private void Input_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            // The box's own right-click menu (Paste...) borrows the focus and gives it back.
            if (e.NewFocus is System.Windows.Controls.ContextMenu or System.Windows.Controls.MenuItem) return;
            Close(restoreFocus: false);
        }

        private void Field_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_compact)
            {
                if (Drop.IsOpen) Close(restoreFocus: true);
                else Open();
                e.Handled = true;
            }
            else if (Input.IsKeyboardFocused) ShowList();
            else if (!Input.IsMouseOver)
            {
                Input.Focus();
                e.Handled = true;
            }
        }

        private void Input_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Enter: e.Handled = true; RunSelected(); break;
                case Key.Down: e.Handled = true; if (Drop.IsOpen) Step(1); else ShowList(); break;
                case Key.Up: e.Handled = true; Step(-1); break;
                case Key.Escape: e.Handled = true; Close(restoreFocus: true); break;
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
            e.Handled = true;
            RunSelected();
        }

        private void RunSelected()
        {
            if (Drop.IsOpen && List.SelectedItem is Row row) Choose(row.Action.Run);
        }

        /// <summary>The list goes away first, then what was picked runs.</summary>
        private void Choose(Action action)
        {
            Close(restoreFocus: true);
            Dispatcher.BeginInvoke(action);
        }
    }
}
