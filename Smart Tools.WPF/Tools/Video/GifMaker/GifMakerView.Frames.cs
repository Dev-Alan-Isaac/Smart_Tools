using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Border = System.Windows.Controls.Border;
using Button = System.Windows.Controls.Button;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>GIF Maker, Images mode: the pictures of the group picked in the list, in the order they play.</summary>
    public partial class GifMakerView
    {
        private static readonly ObservableCollection<GifImageItem> NoImages = new();

        private ObservableCollection<GifImageItem> Images => _group?.Frames ?? NoImages;

        // =================================================================
        //  Images mode: the frames list
        // =================================================================

        private void UpdateFramesUi()
        {
            bool any = Images.Count > 0;
            UiMotion.FadeVisibility(FramesEmptyState, !any);
            UiMotion.FadeVisibility(DataGridFrames, any);
            FrameTools.Visibility = _group != null ? Visibility.Visible : Visibility.Collapsed;
            UpdateFrameButtons();
        }

        private void UpdateFrameButtons()
        {
            bool idle = !_isRunning;
            bool highlight = DataGridFrames.SelectedItems.Count > 0;
            BtnMoveUp.IsEnabled = idle && highlight;
            BtnMoveDown.IsEnabled = idle && highlight;
            BtnRemoveSelected.IsEnabled = idle && highlight;
            BtnSortByName.IsEnabled = idle && Images.Count > 1;
            BtnSortByDate.IsEnabled = idle && Images.Count > 1;
            BtnClearAll.IsEnabled = idle && _groups.Count > 0;
            BtnAddToGroup.IsEnabled = idle;
            BtnRenameGroup.IsEnabled = idle;
        }

        private void DataGridFrames_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_viewConstructed) UpdateFrameButtons();
        }

        private List<GifImageItem> HighlightedFrames() => DataGridFrames.SelectedItems.OfType<GifImageItem>().ToList();

        private void BtnMoveUp_Click(object sender, RoutedEventArgs e) => MoveHighlighted(-1);

        private void BtnMoveDown_Click(object sender, RoutedEventArgs e) => MoveHighlighted(+1);

        private void MoveHighlighted(int direction)
        {
            if (_isRunning) return;
            var chosen = HighlightedFrames();
            if (!GifMakerManager.Move(Images, chosen, direction)) return;
            Reselect(chosen);
            AfterPlanChanged();
        }

        private void BtnSortByName_Click(object sender, RoutedEventArgs e) => SortFrames(byDate: false);

        private void BtnSortByDate_Click(object sender, RoutedEventArgs e) => SortFrames(byDate: true);

        private void SortFrames(bool byDate)
        {
            if (_isRunning || Images.Count < 2) return;
            var chosen = HighlightedFrames();
            var sorted = GifMakerManager.Sorted(Images, byDate);
            Images.Clear();
            foreach (var item in sorted) Images.Add(item);
            GifMakerManager.Renumber(Images);
            Reselect(chosen);
            TxtProgress.Text = byDate ? "Frames sorted by date, oldest first." : "Frames sorted by name.";
            AfterPlanChanged();
        }

        /// <summary>Puts the highlight back after rows moved (replacing a row drops it) and keeps them in view.</summary>
        private void Reselect(IReadOnlyList<GifImageItem> chosen)
        {
            DataGridFrames.SelectedItems.Clear();
            foreach (var item in chosen) DataGridFrames.SelectedItems.Add(item);
            var first = chosen.OrderBy(c => c.Number).FirstOrDefault();
            if (first != null)
            {
                DataGridFrames.ScrollIntoView(first);
                DataGridFrames.CurrentItem = first;
            }
        }

        private void BtnRemoveFrame_Click(object sender, RoutedEventArgs e)
        {
            if (!_isRunning && sender is Button { Tag: GifImageItem item }) RemoveFrames(new[] { item });
        }

        private void BtnRemoveSelected_Click(object sender, RoutedEventArgs e)
        {
            if (!_isRunning) RemoveFrames(HighlightedFrames());
        }

        private void RemoveFrames(IReadOnlyCollection<GifImageItem> items)
        {
            if (items.Count == 0) return;
            int next = Images.TakeWhile(i => !items.Contains(i)).Count();
            foreach (var item in items)
            {
                _group?.Removed.Add(item.FullPath);
                Images.Remove(item);
            }
            GifMakerManager.Renumber(Images);
            if (Images.Count > 0)
            {
                var select = Images[Math.Clamp(next, 0, Images.Count - 1)];
                DataGridFrames.SelectedItem = select;
                DataGridFrames.CurrentItem = select;
            }
            _group?.Describe();
            UpdateFramesUi();
            AfterPlanChanged();
        }

        private void DataGridFrames_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.OriginalSource is Button) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Delete)
            {
                if (!_isRunning) RemoveFrames(HighlightedFrames());
                e.Handled = true;
            }
            else if (Keyboard.Modifiers == ModifierKeys.Alt && key is Key.Up or Key.Down)
            {
                MoveHighlighted(key == Key.Up ? -1 : +1);
                e.Handled = true;
            }
        }

        private void DataGridFrames_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var source = e.OriginalSource as DependencyObject;
            if (FindAncestor<Button>(source) != null) return;
            if (FindAncestor<DataGridRow>(source)?.Item is GifImageItem item) OpenWithShell(item.FullPath);
        }

    }
}
