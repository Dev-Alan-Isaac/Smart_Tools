using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenFolderDialog = Microsoft.Win32.OpenFolderDialog;

namespace Smart_Tools.WPF.Views
{
    /// <summary>The list of added files: one is previewed at a time, and all of them can be optimized in one go.</summary>
    public partial class SvgToolView
    {
        private const int MaxFiles = 500;

        private readonly ObservableCollection<SvgFileRow> _files = new();
        private SvgFileRow? _shownRow;   // null while the picture on screen was pasted
        private CancellationTokenSource? _batchCts;

        private void InitFiles()
        {
            InputCard.ItemsSource = _groups;
            FilesList.ItemsSource = _files;
            _files.CollectionChanged += (_, _) => RebuildGroups();
            InputCard.FileFilterProvider = () => Str("Str_SvgTool_FilterOpen");
        }

        private readonly ObservableCollection<SourceRowGroup> _groups = new();   // what the input card shows: the files by parent folder

        private void RebuildGroups()
        {
            _groups.Clear();
            foreach (var g in SourceRowGroup.Build(_files, f => f.Path, _ => false, f => f.Display, _ => "")) _groups.Add(g);
        }

        private async void BtnRemoveGroup_Click(object sender, RoutedEventArgs e)
        {
            if (_batchCts != null || (sender as FrameworkElement)?.Tag is not SourceRowGroup group) return;
            var rows = group.Members.Cast<SvgFileRow>().ToList();
            foreach (var row in rows) _files.Remove(row);
            RefreshList();
            if (_shownRow == null || !rows.Contains(_shownRow)) return;
            if (_files.Count == 0) ClearDocument();
            else await ShowFileAsync(_files[0]);
        }

        private async void InputCard_PathsAdded(object? sender, InputPathsEventArgs e) => await AddFilesAsync(e.Paths);

        private void InputCard_ClearRequested(object? sender, EventArgs e)
        {
            _files.Clear();
            RefreshList();
            ClearDocument();
        }

        private async Task AddFilesAsync(IEnumerable<string> paths)
        {
            if (_batchCts != null) return;
            bool subfolders = InputCard.IncludeSubfolders;
            var (found, _) = await Task.Run(() => BatchFiles.Find(paths, subfolders, SvgToolManager.CanOpen, MaxFiles));
            if (found.Count == 0)
            {
                ShowError(Str("Str_SvgTool_NoFiles"));
                return;
            }

            SvgFileRow? first = null;
            foreach (var path in found)
            {
                var row = _files.FirstOrDefault(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase));
                if (row == null) _files.Add(row = new SvgFileRow(path));
                first ??= row;
            }
            RefreshList();
            await ShowFileAsync(first!);
        }

        private async Task ShowFileAsync(SvgFileRow row)
        {
            MarkShown(row);
            await OpenPathAsync(row.Path);
        }

        private void MarkShown(SvgFileRow? row)
        {
            if (_shownRow != null) _shownRow.IsShown = false;
            _shownRow = row;
            if (row != null) row.IsShown = true;
        }

        private void RefreshList()
        {
            InputCard.SetEmpty(_files.Count == 0);
            FilesPanel.Visibility = _files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            MiSaveAll.Visibility = _files.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            UpdateStage();
            if (_files.Count < 2) BatchPanel.Visibility = Visibility.Collapsed;
        }

        /// <summary>Back to "nothing open".</summary>
        private void ClearDocument()
        {
            MarkShown(null);
            _loadVersion++;
            _optimizeVersion++;
            _optimizeTimer.Stop();
            _doc = null;
            _optimized = null;
            _codeShownFor = null;
            SetVersion(SvgVersion.Original);
            RadioVerOptimized.IsEnabled = false;
            DocHeader.SetResourceReference(ContentControl.ContentProperty, "Str_Common_PreviewHeader");
            DocHeader.ToolTip = null;
            UpdateExportSizeText();
            UpdateStage();
        }

        private async void FileRow_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is SvgFileRow row) await ShowFileAsync(row);
        }

        private async void BtnRemoveFile_Click(object sender, RoutedEventArgs e)
        {
            if (_batchCts != null || (sender as FrameworkElement)?.DataContext is not SvgFileRow row) return;
            int index = _files.IndexOf(row);
            _files.Remove(row);
            RefreshList();
            if (row != _shownRow) return;
            if (_files.Count == 0) ClearDocument();
            else await ShowFileAsync(_files[Math.Min(index, _files.Count - 1)]);
        }

        private async void BtnSaveAll_Click(object sender, RoutedEventArgs e)
        {
            if (_batchCts != null)
            {
                _batchCts.Cancel();
                return;
            }

            var dialog = new OpenFolderDialog { Title = Str("Str_SvgTool_SaveAllTitle") };
            if (dialog.ShowDialog() != true) return;

            var options = ReadOptions();
            var rows = _files.ToList();
            var cts = _batchCts = new CancellationTokenSource();
            SetBatch(true);
            int saved = 0, failed = 0;
            long before = 0, after = 0;
            try
            {
                for (int i = 0; i < rows.Count && !cts.IsCancellationRequested; i++)
                {
                    TxtBatch.Text = string.Format(Str("Str_SvgTool_BatchProgress"), i + 1, rows.Count);
                    string path = rows[i].Path;
                    if (await Task.Run(() => SvgToolManager.SaveOptimizedCopy(path, dialog.FolderName, options)) is { } sizes)
                    {
                        saved++;
                        before += sizes.Before;
                        after += sizes.After;
                    }
                    else failed++;
                    ProgressBatch.Value = 100.0 * (i + 1) / rows.Count;
                }
            }
            finally
            {
                _batchCts = null;
                cts.Dispose();
                SetBatch(false);
            }

            TxtBatch.Text = string.Format(Str("Str_SvgTool_BatchDone"), saved, SvgToolManager.FormatBytes(before), SvgToolManager.FormatBytes(after))
                            + (failed > 0 ? "  ·  " + string.Format(Str("Str_SvgTool_BatchFailed"), failed) : "");
        }

        private void SetBatch(bool on)
        {
            InputCard.IsLocked = on;
            BtnSaveAll.Visibility = on ? Visibility.Visible : Visibility.Collapsed;   // it is the Stop button while a batch runs
            if (on)
            {
                BatchPanel.Visibility = Visibility.Visible;
                ProgressBatch.Value = 0;
            }
            TxtSaveAll.SetResourceReference(TextBlock.TextProperty, on ? "Str_SvgTool_Stop" : "Str_SvgTool_SaveAll");
            IconSaveAll.Kind = on ? PackIconKind.Stop : PackIconKind.ContentSaveAllOutline;
        }
    }

    /// <summary>One file in the list.</summary>
    public sealed class SvgFileRow : INotifyPropertyChanged
    {
        private bool _isShown;

        public SvgFileRow(string path) => Path = path;

        public string Path { get; }
        public string Display => System.IO.Path.GetFileName(Path);

        public bool IsShown
        {
            get => _isShown;
            set { _isShown = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsShown))); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
