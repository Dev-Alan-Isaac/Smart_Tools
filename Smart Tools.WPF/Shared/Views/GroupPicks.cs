using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DataGrid = System.Windows.Controls.DataGrid;
using Point = System.Windows.Point;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// The highlighted groups of a grid while the mouse picks them: from the group that was pressed to the one under the
    /// pointer, alone or added to (or, when the pressed one was highlighted already, taken off) what was there before.
    /// </summary>
    internal sealed class GroupPicks
    {
        // Only open to classes derived from the grid. Without them every row is a change of its own: 25 s for 1,000 groups.
        private static readonly Action<MultiSelector> BeginUpdate = Protected("BeginUpdateSelectedItems"), EndUpdate = Protected("EndUpdateSelectedItems");

        private static Action<MultiSelector> Protected(string method) =>
            typeof(MultiSelector).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<Action<MultiSelector>>();

        private readonly DataGrid _grid;
        private readonly DispatcherTimer _scroll = new() { Interval = TimeSpan.FromMilliseconds(40) };
        private bool _picking;

        private List<IPickableGroup> _shown = [];
        private HashSet<IPickableRow> _before = [];
        private int _anchor = -1, _last = -1;
        private IPickableGroup? _anchorGroup;
        private bool _removing;
        private Point _pointer;

        public GroupPicks(DataGrid grid)
        {
            _grid = grid;
            _scroll.Tick += (_, _) => ScrollOn();
        }

        public bool IsDragging { get; private set; }

        public bool IsHighlighted(IPickableGroup group) => group.Rows.All(Highlighted().Contains);

        public void SelectionChanged()
        {
            if (!_picking) Mark(Highlighted());
        }

        public void Press(IPickableGroup group, ModifierKeys keys)
        {
            _shown = _grid.Items.Groups?.OfType<CollectionViewGroup>().Select(g => g.Name).OfType<IPickableGroup>().ToList() ?? [];
            int pressed = _shown.IndexOf(group), from = _anchorGroup == null ? -1 : _shown.IndexOf(_anchorGroup);
            bool range = (keys & ModifierKeys.Shift) != 0 && from >= 0, adding = !range && (keys & ModifierKeys.Control) != 0;

            _before = adding ? Highlighted() : [];
            _removing = adding && group.Rows.All(_before.Contains);
            _anchor = range ? from : pressed;
            _anchorGroup = _shown.ElementAtOrDefault(_anchor);
            _last = -1;
            IsDragging = true;
            Extend(pressed);
        }

        /// <param name="pointer">In the grid; may be outside it, then the list scrolls that way.</param>
        public void DragTo(Point pointer)
        {
            _pointer = pointer;
            Reach();
            _scroll.IsEnabled = Beyond() != 0;
        }

        public void Release()
        {
            IsDragging = false;
            _scroll.Stop();
            (_shown, _before) = ([], []);
        }

        /// <summary>Takes in the group under the pointer, or the nearest one in sight when it is outside the list.</summary>
        private void Reach()
        {
            var (top, bottom) = Edges();
            var at = new Point(Math.Clamp(_pointer.X, 4, Math.Max(4, _grid.ActualWidth - 30)), Math.Clamp(_pointer.Y, top, bottom));
            if (GroupPicker.GroupOf(VisualTreeHelper.HitTest(_grid, at)?.VisualHit, headerOnly: false) is { } group) Extend(_shown.IndexOf(group));
        }

        private (double Top, double Bottom) Edges()
        {
            double top = (_grid.HeadersVisibility & DataGridHeadersVisibility.Column) != 0 ? 40 : 4;
            return (top, Math.Max(top, _grid.ActualHeight - 6));
        }

        /// <summary>How far the pointer is above (negative) or below the list.</summary>
        private double Beyond()
        {
            var (top, bottom) = Edges();
            return _pointer.Y < top ? _pointer.Y - top : _pointer.Y > bottom ? _pointer.Y - bottom : 0;
        }

        private void ScrollOn()
        {
            double beyond = Beyond();
            if (!IsDragging || beyond == 0 || GridScroll.Find(_grid) is not { } viewer) { _scroll.Stop(); return; }
            for (int i = 0; i <= Math.Min(6, Math.Abs(beyond) / 25); i++)
                if (beyond < 0) viewer.LineUp(); else viewer.LineDown();
            _grid.UpdateLayout();
            Reach();
        }

        private void Extend(int to)
        {
            if (to < 0 || to == _last || _anchor < 0) return;
            _last = to;
            var rows = _shown.GetRange(Math.Min(_anchor, to), Math.Abs(to - _anchor) + 1).SelectMany(g => g.Rows);
            var wanted = new HashSet<IPickableRow>(_before);
            if (_removing) wanted.ExceptWith(rows); else wanted.UnionWith(rows);
            Highlight(wanted);
        }

        private HashSet<IPickableRow> Highlighted() => _grid.SelectedItems.OfType<IPickableRow>().ToHashSet();

        private void Highlight(HashSet<IPickableRow> wanted)
        {
            _picking = true;
            var now = Highlighted();
            if (!now.Overlaps(wanted)) { _grid.SelectedItems.Clear(); now.Clear(); }
            BeginUpdate(_grid);
            try
            {
                foreach (var row in now.Where(r => !wanted.Contains(r))) _grid.SelectedItems.Remove(row);
                foreach (var row in wanted.Where(r => !now.Contains(r))) _grid.SelectedItems.Add(row);
            }
            finally
            {
                EndUpdate(_grid);
                _picking = false;
            }
            Mark(wanted);
        }

        private void Mark(HashSet<IPickableRow> highlighted)
        {
            foreach (var group in _grid.Items.Groups?.OfType<CollectionViewGroup>().Select(g => g.Name).OfType<IPickableGroup>() ?? [])
                group.IsPicked = group.Rows.All(highlighted.Contains);
        }
    }
}
