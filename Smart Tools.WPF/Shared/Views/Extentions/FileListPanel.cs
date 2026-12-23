using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using Smart_Tools.WPF.Engines;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Control = System.Windows.Controls.Control;
using DataGrid = System.Windows.Controls.DataGrid;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;

namespace Smart_Tools.WPF.Controls
{
    /// <summary>
    /// The card that lists the files a tool works on, the same in every tool and modelled on the Image Editor's: title and count, move
    /// and sort buttons, the files (tick, picture or icon, name and detail, X), and under them select all / none, take the ticked ones off and
    /// empty the list. The look is the FileListPanel style in Themes\Controls.xaml. A tool calls <see cref="Attach"/> once with its rows
    /// and what to do when a file is clicked, taken off, or all are.
    /// </summary>
    public sealed class FileListPanel : Control
    {
        public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(nameof(Header), typeof(object), typeof(FileListPanel));
        public static readonly DependencyProperty HeaderIconProperty = DependencyProperty.Register(nameof(HeaderIcon), typeof(PackIconKind), typeof(FileListPanel), new PropertyMetadata(PackIconKind.FileMultipleOutline));
        public static readonly DependencyProperty RowIconProperty = DependencyProperty.Register(nameof(RowIcon), typeof(PackIconKind), typeof(FileListPanel), new PropertyMetadata(PackIconKind.FileOutline));
        public static readonly DependencyProperty RowActionsProperty = DependencyProperty.Register(nameof(RowActions), typeof(DataTemplate), typeof(FileListPanel));
        public static readonly DependencyProperty ExtraProperty = DependencyProperty.Register(nameof(Extra), typeof(object), typeof(FileListPanel));
        public static readonly DependencyProperty TickTipProperty = DependencyProperty.Register(nameof(TickTip), typeof(object), typeof(FileListPanel));
        public static readonly DependencyProperty IsLockedProperty = DependencyProperty.Register(nameof(IsLocked), typeof(bool), typeof(FileListPanel));
        private static readonly DependencyPropertyKey CountTextKey = DependencyProperty.RegisterReadOnly(nameof(CountText), typeof(string), typeof(FileListPanel), new PropertyMetadata(""));
        public static readonly DependencyProperty CountTextProperty = CountTextKey.DependencyProperty;

        public object Header { get => GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
        public PackIconKind HeaderIcon { get => (PackIconKind)GetValue(HeaderIconProperty); set => SetValue(HeaderIconProperty, value); }

        /// <summary>Shown in place of a picture.</summary>
        public PackIconKind RowIcon { get => (PackIconKind)GetValue(RowIconProperty); set => SetValue(RowIconProperty, value); }

        /// <summary>One more small button per row, left of the X (Play, Copy). Its click is the tool's own.</summary>
        public DataTemplate? RowActions { get => (DataTemplate?)GetValue(RowActionsProperty); set => SetValue(RowActionsProperty, value); }

        /// <summary>Anything a tool needs at the right end of the button row (back / next).</summary>
        public object? Extra { get => GetValue(ExtraProperty); set => SetValue(ExtraProperty, value); }

        /// <summary>Tooltip of the tick boxes.</summary>
        public object TickTip { get => GetValue(TickTipProperty); set => SetValue(TickTipProperty, value); }

        /// <summary>While the tool works through the list: it can be read and scrolled, not changed.</summary>
        public bool IsLocked { get => (bool)GetValue(IsLockedProperty); set => SetValue(IsLockedProperty, value); }

        public string CountText => (string)GetValue(CountTextProperty);

        /// <summary>Show a small picture of each file (loaded for the rows near the screen only).</summary>
        public bool ShowThumbnails { get; set; }

        /// <summary>Ctrl and Shift highlight several rows, which are then moved and taken off together.</summary>
        public bool MultiSelect { get; set; }

        /// <summary>The ticks mean something to the tool ("put this on the sheet"), so the remove button takes the highlighted rows instead.</summary>
        public bool TicksAreChoices { get; set; }

        /// <summary>Room for <see cref="RowActions"/>.</summary>
        public double RowActionsWidth { get; set; } = 30;

        /// <summary>"3 clips" instead of "3 files".</summary>
        public Func<int, string>? CountFormat { get; set; }

        /// <summary>Another way to read the small pictures (path, size); the shared thumbnails when not set.</summary>
        public Func<string, int, object?>? PictureReader { get; set; }

        /// <summary>The user ticked or unticked rows (once, also for "select all").</summary>
        public event EventHandler? TicksChanged;

        /// <summary>The rows are about to be moved or sorted (undo is saved here).</summary>
        public event EventHandler? Reordering;

        /// <summary>The user moved or sorted the rows (the collection already has the new order).</summary>
        public event EventHandler? Reordered;

        private const int ThumbnailSize = 84;   // the tile is 42, twice that stays sharp on a scaled screen

        private DataGrid? _grid;
        private ThumbnailWindow<FileListRow>? _thumbs;
        private System.Collections.IEnumerable? _source;
        private Func<IReadOnlyList<FileListRow>> _rows = () => Array.Empty<FileListRow>();
        private Action<int, int> _move = (_, _) => { };
        private Action<IReadOnlyList<FileListRow>> _replace = _ => { };
        private Action<FileListRow> _pick = _ => { };
        private Action<IReadOnlyList<FileListRow>> _remove = _ => { };
        private Action _clear = () => { };
        private Dictionary<string, int>? _order;   // set once the user has moved or sorted
        private bool _ticksPending;

        public FileListPanel()
        {
            Focusable = false;
            SetResourceReference(HeaderProperty, "Str_Common_FilesTitle");
            SetResourceReference(TickTipProperty, "Str_FileList_Tick");
            AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(Button_Click));
        }

        public void Attach<T>(BulkObservableCollection<T> rows, Action<T> pick, Action<IReadOnlyList<T>> remove, Action clear) where T : FileListRow
        {
            if (_source is INotifyCollectionChanged old)   // a tool that shows one of several lists
            {
                old.CollectionChanged -= Rows_CollectionChanged;
                foreach (var row in _rows())
                {
                    row.PropertyChanged -= Row_PropertyChanged;
                    row.Thumbnail = null;
                }
                _order = null;
            }
            _source = rows;
            _rows = () => rows;
            _move = rows.Move;
            _replace = sorted => rows.ReplaceAll(sorted.Cast<T>().ToList());
            _pick = row => pick((T)row);
            _remove = gone => remove(gone.Cast<T>().ToList());
            _clear = clear;
            rows.CollectionChanged += Rows_CollectionChanged;
            if (_grid != null) _grid.ItemsSource = rows;
            Rows_CollectionChanged(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
            SelectCurrent();
        }

        /// <summary>For tools that make their rows anew: call before clearing the old ones. Keeps the order the user chose and the ticks.</summary>
        public List<T> Arrange<T>(IEnumerable<T> fresh) where T : FileListRow
        {
            var list = fresh.ToList();
            var ticked = _rows().Where(r => r.IsChecked).Select(r => r.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var row in list) row.IsChecked = ticked.Contains(row.FullPath);
            return _order == null ? list : list.OrderBy(r => _order.GetValueOrDefault(r.FullPath, int.MaxValue)).ToList();
        }

        public void ScrollIntoView(FileListRow row) => _grid?.ScrollIntoView(row);

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            _grid = (DataGrid)GetTemplateChild("Rows");
            _grid.Columns[^1].Width = RowActions == null ? 38 : 38 + RowActionsWidth;
            if (MultiSelect) _grid.SelectionMode = DataGridSelectionMode.Extended;
            if (TicksAreChoices) ((Button)GetTemplateChild("BtnRemoveTicked")).SetResourceReference(ToolTipProperty, "Str_FileList_RemoveSelected");
            _grid.ItemsSource = _source;
            _grid.PreviewMouseLeftButtonUp += (_, e) =>
            {
                if (MultiSelect && Keyboard.Modifiers != ModifierKeys.None) return;   // highlighting several
                if (Ancestor<ButtonBase>(e.OriginalSource) == null && Ancestor<TextBoxBase>(e.OriginalSource) == null && Ancestor<DataGridRow>(e.OriginalSource)?.Item is FileListRow row) Pick(row);
            };
            _grid.PreviewKeyDown += Grid_PreviewKeyDown;
            _grid.ContextMenuOpening += Grid_ContextMenuOpening;
            _grid.ContextMenu = new ContextMenu();   // filled when it opens, for the row under the mouse
            if (ShowThumbnails)
                _thumbs = new ThumbnailWindow<FileListRow>(_grid, () => _rows(), r => r.Thumbnail, (r, v) => r.Thumbnail = (System.Windows.Media.Imaging.BitmapSource?)v,
                    async (r, token) => PictureReader is { } read
                        ? await Task.Run(() => read(r.PicturePath, ThumbnailSize), token)
                        : await ThumbnailService.GetThumbnailAsync(r.PicturePath, ThumbnailSize, token))
                { Supports = r => ThumbnailService.SupportsThumbnail(r.PicturePath) };
            SelectCurrent();
        }

        private void Rows_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            foreach (var row in e.Action == NotifyCollectionChangedAction.Reset ? _rows() : e.NewItems?.Cast<FileListRow>() ?? Array.Empty<FileListRow>())
            {
                row.PropertyChanged -= Row_PropertyChanged;
                row.PropertyChanged += Row_PropertyChanged;
            }
            int count = _rows().Count;
            if (count == 0) _order = null;
            SetValue(CountTextKey, CountFormat?.Invoke(count) ?? Loc.N(count, "Str_FileList_CountOne", "{0:N0} file", "Str_FileList_CountMany", "{0:N0} files", count));
            _thumbs?.Refresh();
        }

        /// <summary>The highlighted row follows the open file, also when the tool changed it (back / next).</summary>
        private void Row_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(FileListRow.IsCurrent) && sender is FileListRow { IsCurrent: true }) SelectCurrent();
            else if (e.PropertyName == nameof(FileListRow.PicturePath)) _thumbs?.Refresh();
            else if (e.PropertyName == nameof(FileListRow.IsChecked) && !_ticksPending)
            {
                _ticksPending = true;
                Dispatcher.BeginInvoke(() =>
                {
                    _ticksPending = false;
                    TicksChanged?.Invoke(this, EventArgs.Empty);
                });
            }
        }

        private void SelectCurrent()
        {
            if (_grid != null && _rows().FirstOrDefault(r => r.IsCurrent) is { } current) _grid.SelectedItem = current;
        }

        /// <summary>The highlighted rows, top to bottom.</summary>
        private List<FileListRow> Highlighted()
        {
            if (_grid == null) return new();
            var chosen = _grid.SelectedItems.OfType<FileListRow>().ToHashSet();
            return _rows().Where(chosen.Contains).ToList();
        }

        private void Pick(FileListRow row)
        {
            if (IsLocked) return;
            _pick(row);
            SelectCurrent();   // the tool may have refused it (unsaved work kept, file gone)
        }

        private void Remove(IReadOnlyList<FileListRow> rows)
        {
            if (IsLocked || rows.Count == 0) return;
            int at = _rows().TakeWhile(r => !rows.Contains(r)).Count();
            _remove(rows);
            // Lists without an open file: the next row is highlighted, so Delete can be pressed again.
            if (MultiSelect && _grid is { SelectedItem: null } && _rows() is { Count: > 0 } left) _grid.SelectedItem = left[Math.Min(at, left.Count - 1)];
        }

        private void Grid_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (Keyboard.Modifiers == ModifierKeys.Alt && key is Key.Up or Key.Down && !IsLocked)
            {
                Move(key == Key.Up ? -1 : 1);
                e.Handled = true;
                return;
            }
            if (e.OriginalSource is TextBoxBase || Keyboard.Modifiers != ModifierKeys.None || _grid!.SelectedItem is not FileListRow row) return;
            if (e.Key == Key.Enter) Pick(row);
            else if (e.Key == Key.Delete) Remove(Highlighted());
            else return;
            e.Handled = true;
        }

        private void Grid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if ((Ancestor<DataGridRow>(e.OriginalSource)?.Item ?? _grid!.SelectedItem) is not FileListRow row)
            {
                e.Handled = true;
                return;
            }
            var menu = _grid!.ContextMenu!;
            menu.Items.Clear();
            if (row.FullPath.Length > 0) menu.Items.Add(Entry(PackIconKind.FolderOpenOutline, "Str_Validate_MenuShowInFolder", () =>
            {
                if (ShellExplorer.Show(row.FullPath) == ShellExplorer.ShowResult.NotFound)
                    ToastNotificationManager.ShowToast(row.Name, Loc.T("Str_FileList_Gone", "That file is no longer there."));
            }));
            if (!IsLocked)
            {
                var chosen = Highlighted();
                bool several = chosen.Count > 1 && chosen.Contains(row);
                menu.Items.Add(Entry(PackIconKind.Close, several ? "Str_FileList_RemoveSelected" : "Str_FileList_RemoveOne", () => Remove(several ? chosen : new[] { row })));
            }
            if (menu.Items.Count == 0) e.Handled = true;
        }

        private static MenuItem Entry(PackIconKind icon, string key, Action run)
        {
            var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            text.SetResourceReference(TextBlock.TextProperty, key);
            var header = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            header.Children.Add(new PackIcon { Kind = icon, Width = 15, Height = 15, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            header.Children.Add(text);
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => run();
            return item;
        }

        /// <summary>The buttons of the template, told apart by name. A tool's own row button is not one of them and goes on to its handler.</summary>
        private void Button_Click(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is not Button button || IsLocked) return;
            var rows = _rows();
            switch (button.Name)
            {
                case "BtnRowRemove" when button.DataContext is FileListRow row: Remove(new[] { row }); break;
                case "BtnRowUp": Move(-1); break;
                case "BtnRowDown": Move(1); break;
                case "BtnRowsByName": Sort(rows.OrderBy(r => r.SortName, NaturalStringComparer.Instance)); break;
                case "BtnRowsByDate": Sort(rows.OrderBy(r => r.Modified)); break;
                case "BtnTickAll": foreach (var row in rows) row.IsChecked = true; break;
                case "BtnTickNone": foreach (var row in rows) row.IsChecked = false; break;
                case "BtnRemoveTicked":
                    var ticked = TicksAreChoices ? Highlighted() : rows.Where(r => r.IsChecked).ToList();
                    if (ticked.Count == 0) ticked = Highlighted();
                    Remove(ticked);
                    break;
                case "BtnRemoveAll": if (rows.Count > 0) _clear(); break;
                default: return;
            }
            e.Handled = true;
        }

        private void Move(int by)
        {
            var rows = _rows();
            var chosen = Highlighted();
            if (chosen.Count == 0 || ReferenceEquals(chosen[by < 0 ? 0 : ^1], rows[by < 0 ? 0 : ^1])) return;   // already at the end
            Reordering?.Invoke(this, EventArgs.Empty);
            var set = chosen.ToHashSet();
            var places = Enumerable.Range(0, rows.Count).Where(i => set.Contains(rows[i])).ToList();
            if (by > 0) places.Reverse();
            foreach (int place in places) _move(place, place + by);
            AfterReorder(chosen);
        }

        private void Sort(IEnumerable<FileListRow> sorted)
        {
            var list = sorted.ToList();
            if (list.SequenceEqual(_rows())) return;
            var chosen = Highlighted();
            Reordering?.Invoke(this, EventArgs.Empty);
            _replace(list);
            AfterReorder(chosen);
        }

        private void AfterReorder(IReadOnlyList<FileListRow> keep)
        {
            _order = _rows().Select((r, i) => (r.FullPath, i)).GroupBy(x => x.FullPath, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().i, StringComparer.OrdinalIgnoreCase);
            if (keep.Count > 0)
            {
                _grid!.SelectedItem = keep[0];   // moving rows drops the highlight
                if (MultiSelect) foreach (var row in keep.Skip(1)) _grid.SelectedItems.Add(row);
                _grid.ScrollIntoView(keep[0]);
            }
            Reordered?.Invoke(this, EventArgs.Empty);
        }

        private static T? Ancestor<T>(object source) where T : DependencyObject
        {
            var at = source as DependencyObject;
            while (at != null && at is not T) at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at);
            return at as T;
        }
    }
}
