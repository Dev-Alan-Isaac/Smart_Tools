using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ListBoxItem = System.Windows.Controls.ListBoxItem;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace Smart_Tools.WPF.Views
{
    // The files the person brought in (the input card's buttons, drop on the page or the timeline). The Media panel
    // lists them; the input card in the sidebar only says which folders they came from. Each is read with ffprobe
    // once. Dragging one onto the timeline puts it where it is dropped; double-click adds it at the end.
    public partial class VideoEditorView
    {
        private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".m4v", ".mpg", ".mpeg", ".ts", ".mts", ".m2ts", ".flv", ".3gp",
            ".mp3", ".wav", ".m4a", ".aac", ".flac", ".ogg", ".opus", ".wma", ".aiff", ".aif",
        };

        private const int MaxMedia = 500;

        private Point _dragFrom;
        private readonly ObservableCollection<MediaFolderRow> _folders = new();

        /// <summary>One folder on the input card, with how many of its files are in the list.</summary>
        public sealed record MediaFolderRow(string Folder, string CountText)
        {
            public string Name => System.IO.Path.GetFileName(Folder) is { Length: > 0 } n ? n : Folder;   // a drive root has no name
        }

        /// <summary>Reads the files (ffprobe), adds the new ones to the list, returns what could be read in the given order.</summary>
        private async Task<List<MediaFileInfo>> ImportAsync(IEnumerable<string> paths)
        {
            var list = paths.Where(p => MediaExtensions.Contains(Path.GetExtension(p)) && File.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var result = new List<MediaFileInfo>();
            if (list.Count == 0) return result;
            SetStatus(Loc.N(list.Count, "Str_VideoEditor_ReadingOne", "Reading {0} file...", "Str_VideoEditor_ReadingMany", "Reading {0} files...", list.Count));
            var infos = await Task.WhenAll(list.Select(p => VideoEditorManager.ProbeAsync(p, CancellationToken.None)));
            int failed = 0;
            foreach (var info in infos)
            {
                if (info == null || (!info.HasVideo && !info.HasAudio)) { failed++; continue; }
                Remember(info);
                result.Add(info);
            }
            SetStatus(failed == 0 ? null : Loc.N(failed, "Str_VideoEditor_UnreadableOne", "{0} file could not be read as video or sound.", "Str_VideoEditor_UnreadableMany", "{0} files could not be read as video or sound.", failed),
                      failed == 0 ? "TextSecondary" : "StatusWarningFg");
            return result;
        }

        private void Remember(MediaFileInfo info)
        {
            _missing.Remove(info.Path);
            if (_mediaByPath.ContainsKey(info.Path))
            {
                _mediaByPath[info.Path] = info;
                return;
            }
            _mediaByPath[info.Path] = info;
            _media.Add(info);
            UpdateMediaEmpty();
        }

        private void UpdateMediaEmpty()
        {
            PanelMediaEmpty.Visibility = _media.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            BtnMediaToTimeline.IsEnabled = _media.Count > 0;
            InputCard.SetEmpty(_media.Count == 0);
            _folders.Clear();
            foreach (var g in _media.GroupBy(x => Path.GetDirectoryName(x.Path) ?? "", StringComparer.OrdinalIgnoreCase))
                _folders.Add(new MediaFolderRow(g.Key, Loc.N(g.Count(), "Str_VideoEditor_FilesOne", "{0} file", "Str_VideoEditor_FilesMany", "{0} files", g.Count())));
        }

        private void MediaFolderRemove_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is MediaFolderRow row)
                RemoveFromList(_media.Where(x => string.Equals(Path.GetDirectoryName(x.Path) ?? "", row.Folder, StringComparison.OrdinalIgnoreCase)).ToList());
        }

        /// <summary>Reads every file an opened project uses; files that are gone are marked (drawn red, export refuses).</summary>
        private async Task LoadProjectMediaAsync(VideoProject p)
        {
            _missing.Clear();
            foreach (string f in p.Files) if (!File.Exists(f)) _missing.Add(f);
            await ImportAsync(p.Files.Where(File.Exists));
            if (_missing.Count > 0)
                SetStatus(Loc.N(_missing.Count, "Str_VideoEditor_MissingOne", "{0} file of this project is no longer there (red on the timeline).",
                                "Str_VideoEditor_MissingMany", "{0} files of this project are no longer there (red on the timeline).", _missing.Count), "StatusWarningFg");
            UpdateMediaEmpty();
        }

        private void InitMedia()
        {
            ListMedia.ItemsSource = _media;
            InputCard.ItemsSource = _folders;
            InputCard.FileFilterProvider = () => Loc.T("Str_VideoEditor_MediaFilter", "Videos and sounds") + "|" + string.Join(";", MediaExtensions.Select(x => "*" + x)) + "|"
                                                + Loc.T("Str_VideoEditor_AllFiles", "All files") + "|*.*";
        }

        /// <summary>Adds files and the media inside folders to the Media list. Nothing goes on the timeline until the person puts it there.</summary>
        private async Task AddPathsAsync(IEnumerable<string> paths)
        {
            bool subfolders = InputCard.IncludeSubfolders;
            var files = await Task.Run(() => BatchFiles.Find(paths, subfolders, p => MediaExtensions.Contains(Path.GetExtension(p)), MaxMedia).Files);
            files.Sort(NaturalStringComparer.Instance);
            await ImportAsync(files);
        }

        private async void InputCard_PathsAdded(object? sender, InputPathsEventArgs e) => await AddPathsAsync(e.Paths);

        private void InputCard_ClearRequested(object? sender, EventArgs e) => RemoveFromList(_media.ToList());

        private void Root_DragOver(object sender, DragEventArgs e)
        {
            if (e.Handled) return;
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        /// <summary>Files dropped anywhere on the page (not on the timeline) go to the media list.</summary>
        private async void Root_Drop(object sender, DragEventArgs e)
        {
            if (e.Handled || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
            e.Handled = true;
            await AddPathsAsync(paths);
        }

        private async void Timeline_MediaDropped(object? sender, (string[] Paths, TimelineRow Row, double Time) e)
        {
            var infos = new List<MediaFileInfo>();
            var unknown = new List<string>();
            foreach (string p in e.Paths)
            {
                if (_mediaByPath.TryGetValue(p, out var known)) infos.Add(known);
                else unknown.Add(p);
            }
            if (unknown.Count > 0) infos.AddRange(await ImportAsync(unknown));
            if (infos.Count == 0) return;

            var project = _project;
            switch (e.Row)
            {
                case TimelineRow.Video:
                {
                    int index = (int)e.Time;
                    foreach (var m in infos.Where(m => m.HasVideo))
                        project = TimelineEdit.AddVideo(project, m, index++, out _);
                    break;
                }
                case TimelineRow.Audio1:
                case TimelineRow.Audio2:
                {
                    double at = e.Time;
                    foreach (var m in infos.Where(m => m.HasAudio))
                    {
                        project = TimelineEdit.AddAudio(project, m, e.Row == TimelineRow.Audio1 ? 0 : 1, at, out string id);
                        if (project.Audio.FirstOrDefault(a => a.Id == id) is { } a) at = a.End;
                    }
                    break;
                }
                case TimelineRow.Titles:
                    project = TimelineEdit.AddTitle(project, Loc.T("Str_VideoEditor_NewTitle", "Your title"), e.Time, 3, out _);
                    break;
            }
            Change(project);
        }

        /// <summary>Adds media to the timeline: videos at the end of the video track, sounds at the playhead on a free audio track.</summary>
        private void AddToTimeline(IEnumerable<MediaFileInfo> items, bool toEnd)
        {
            var project = _project;
            foreach (var m in items)
            {
                if (m.HasVideo)
                {
                    project = TimelineEdit.AddVideo(project, m, int.MaxValue, out _);
                }
                else
                {
                    double at = toEnd ? 0 : Timeline.Playhead;
                    int track = project.Audio.Any(a => a.Track == 0 && a.Start < at + m.Seconds && a.End > at) ? 1 : 0;
                    project = TimelineEdit.AddAudio(project, m, track, at, out _);
                }
            }
            bool wasEmpty = _project.IsEmpty;
            Change(project);
            if (wasEmpty) Dispatcher.BeginInvoke(Timeline.ZoomToFit, System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private List<MediaFileInfo> PickedMedia() => ListMedia.SelectedItems.OfType<MediaFileInfo>().ToList();

        private void ListMedia_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (ItemUnder(e.OriginalSource) is MediaFileInfo m) AddToTimeline(new[] { m }, toEnd: false);
        }

        private void MiMediaAdd_Click(object sender, RoutedEventArgs e)
        {
            var picked = PickedMedia();
            if (picked.Count == 0 && _media.Count > 0 && ReferenceEquals(sender, BtnMediaToTimeline)) picked = _media.ToList();
            if (picked.Count > 0) AddToTimeline(picked, toEnd: false);
        }

        /// <summary>The sound of the picked files (videos too) on an audio track at the playhead.</summary>
        private void MiMediaMusic_Click(object sender, RoutedEventArgs e)
        {
            var project = _project;
            double at = Timeline.Playhead;
            foreach (var m in PickedMedia().Where(m => m.HasAudio))
            {
                int track = project.Audio.Any(a => a.Track == 0 && a.Start < at + m.Seconds && a.End > at) ? 1 : 0;
                project = TimelineEdit.AddAudio(project, m, track, at, out string id);
                if (project.Audio.FirstOrDefault(a => a.Id == id) is { } a) at = a.End;
            }
            Change(project);
        }

        private void MiMediaShow_Click(object sender, RoutedEventArgs e)
        {
            if (PickedMedia().FirstOrDefault() is { } m) ShellOpen.Reveal(m.Path);
        }

        /// <summary>Removes files from the list (not from disk). Files the timeline still uses stay.</summary>
        private void RemoveFromList(IEnumerable<MediaFileInfo> items)
        {
            var used = new HashSet<string>(_project.Files, StringComparer.OrdinalIgnoreCase);
            int kept = 0;
            foreach (var m in items)
            {
                if (used.Contains(m.Path)) { kept++; continue; }
                _media.Remove(m);
                _mediaByPath.Remove(m.Path);
            }
            UpdateMediaEmpty();
            if (kept > 0) SetStatus(Loc.T("Str_VideoEditor_StillUsed", "Files used on the timeline stay in the list."));
        }

        private void MiMediaRemove_Click(object sender, RoutedEventArgs e) => RemoveFromList(PickedMedia());

        private void MediaMenu_Opened(object sender, RoutedEventArgs e)
        {
            var picked = PickedMedia();
            MiMediaAdd.IsEnabled = picked.Count > 0;
            MiMediaMusic.IsEnabled = picked.Any(m => m.HasAudio);
            MiMediaShow.IsEnabled = picked.Count == 1;
            MiMediaRemove.IsEnabled = picked.Count > 0;
        }

        private void ListMedia_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) => _dragFrom = e.GetPosition(ListMedia);

        /// <summary>Drags the picked files onto the timeline.</summary>
        private void ListMedia_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            var pos = e.GetPosition(ListMedia);
            if (Math.Abs(pos.X - _dragFrom.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(pos.Y - _dragFrom.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            if (ItemUnder(e.OriginalSource) is not MediaFileInfo under) return;
            var picked = PickedMedia();
            if (!picked.Contains(under)) picked = new List<MediaFileInfo> { under };
            var data = new DataObject(TimelineControl.MediaFormat, picked.Select(m => m.Path).ToArray());
            DragDrop.DoDragDrop(ListMedia, data, DragDropEffects.Copy);
        }

        private static MediaFileInfo? ItemUnder(object source)
        {
            for (var d = source as DependencyObject; d != null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is ListBoxItem item) return item.DataContext as MediaFileInfo;
            return null;
        }
    }
}
