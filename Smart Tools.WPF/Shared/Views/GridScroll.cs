using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DataGrid = System.Windows.Controls.DataGrid;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Keeps a list where it was while its items are replaced.</summary>
    internal static class GridScroll
    {
        public static double OffsetOf(DataGrid grid) => Find(grid)?.VerticalOffset ?? 0;

        public static void Restore(DataGrid grid, double offset)
        {
            if (offset <= 0 || !grid.IsVisible) return;
            grid.UpdateLayout();
            Find(grid)?.ScrollToVerticalOffset(offset);
        }

        private static ScrollViewer? Find(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is ScrollViewer viewer) return viewer;
                if (Find(child) is { } found) return found;
            }
            return null;
        }
    }
}
