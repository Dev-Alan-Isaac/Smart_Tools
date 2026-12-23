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
        private readonly BulkObservableCollection<GifImageItem> _noImages = new();

        private BulkObservableCollection<GifImageItem> Images => _group?.Frames ?? _noImages;

        private void UpdateFramesUi()
        {
            UiMotion.FadeVisibility(FramesEmptyState, Images.Count == 0);
            UpdateFrameButtons();
        }

        private void UpdateFrameButtons() => BtnAddToGroup.IsEnabled = BtnRenameGroup.IsEnabled = !_isRunning && _group != null;

        private void RemoveFrames(IReadOnlyList<GifImageItem> gone)
        {
            if (_isRunning) return;
            foreach (var item in gone) _group?.Removed.Add(item.FullPath);
            Images.RemoveWhere(gone.ToHashSet().Contains);
            FramesChanged();
        }

        private void FramesChanged()
        {
            GifMakerManager.Renumber(Images);
            _group?.Describe();
            UpdateFramesUi();
            AfterPlanChanged();
        }

        /// <summary>A double click opens the picture in its program.</summary>
        private void FramesPanel_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var source = e.OriginalSource as DependencyObject;
            if (FindAncestor<System.Windows.Controls.Primitives.ButtonBase>(source) == null && FindAncestor<DataGridRow>(source)?.Item is GifImageItem item) OpenWithShell(item.FullPath);
        }
    }
}
