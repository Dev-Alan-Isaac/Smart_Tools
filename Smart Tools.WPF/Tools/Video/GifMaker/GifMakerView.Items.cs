using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Button = System.Windows.Controls.Button;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// GIF Maker, the list in the sidebar: videos (one GIF each) or picture groups (one GIF each), taken from files and
    /// folders. A click on a row puts it on the stage. The list is not remembered between sessions.
    /// </summary>
    public partial class GifMakerView
    {
        private const int MaxVideos = 500;

        private object? _groupButton;   // the card's "New group" button, shown for pictures only
        private int _groupNumber;

        private static string ImageFilter => $"Images|{Pattern(GifMakerManager.ImageExtensions)}|All files (*.*)|*.*";
        private static string Pattern(string[] extensions) => string.Join(";", extensions.Select(x => "*" + x));

        /// <summary>Shows the current mode's list in the card and its picked row on the stage.</summary>
        private void ApplyListMode()
        {
            bool video = Mode == GifSourceMode.Video;
            InputCard.ItemsSource = video ? _videoFolders : _groups;
            InputCard.ItemTemplate = (DataTemplate)FindResource(video ? "FolderGroupTemplate" : "JobTemplate");
            ClipsPanel.SetResourceReference(FileListPanel.HeaderProperty, video ? "Str_DuplicateFinder_Videos" : "Str_GifMaker_GroupsPanel");
            ClipsPanel.CountFormat = video ? null : n => Loc.N(n, "Str_GifMaker_GroupOne", "{0:N0} group", "Str_GifMaker_GroupMany", "{0:N0} groups", n);
            if (video) ClipsPanel.Attach(_videos, PickRow, RemoveJobs, () => InputCard_ClearRequested(this, EventArgs.Empty));
            else ClipsPanel.Attach(_groups, PickRow, RemoveJobs, () => InputCard_ClearRequested(this, EventArgs.Empty));
            InputCard.FileFilter = video
                ? Loc.F("Str_GifMaker_MsgVideoFilter", "Videos|{0}|All files (*.*)|*.*", Pattern(GifMakerManager.VideoExtensions))
                : ImageFilter;
            InputCard.Options = video ? null : _groupButton;
            UpdateListEmpty();
            Pick(video ? _videoJob : _group);
        }

        private readonly ObservableCollection<GifVideoFolder> _videoFolders = new();

        /// <summary>The card shows the videos by parent folder and count; the list on the right shows each one.</summary>
        private void RebuildVideoFolders()
        {
            _videoFolders.Clear();
            foreach (var g in GifVideoFolder.Build(_videos)) _videoFolders.Add(g);
        }

        private void BtnRemoveFolderGroup_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (_isRunning || sender is not Button { Tag: GifVideoFolder folder }) return;
            RemoveJobs(folder.Members);
        }

        private void RemoveJobs(IReadOnlyList<GifJob> gone)
        {
            if (_isRunning) return;
            int at = CurrentJobs.TakeWhile(j => !gone.Contains(j)).Count();
            if (Mode == GifSourceMode.Video) _videos.RemoveWhere(gone.Contains);
            else _groups.RemoveWhere(gone.Contains);
            UpdateListEmpty();
            var left = CurrentJobs;
            if (left.Any(j => j.IsCurrent)) AfterPlanChanged();
            else Pick(left.Count == 0 ? null : left[Math.Min(at, left.Count - 1)]);
        }

        private IReadOnlyList<GifJob> CurrentJobs => Mode == GifSourceMode.Video ? _videos.Cast<GifJob>().ToList() : _groups.Cast<GifJob>().ToList();

        private void BtnPrevClip_Click(object sender, RoutedEventArgs e) => StepClip(-1);

        private void BtnNextClip_Click(object sender, RoutedEventArgs e) => StepClip(1);

        private void StepClip(int by)
        {
            if (_isRunning) return;
            var jobs = CurrentJobs;
            int at = jobs.ToList().FindIndex(j => j.IsCurrent);
            if (jobs.Count == 0 || at < 0) return;
            Pick(jobs[(at + by + jobs.Count) % jobs.Count]);
        }

        /// <summary>Shows "2 / 5 · name" and the back and next buttons when there is more than one to choose from.</summary>
        private void UpdateClipNav()
        {
            var jobs = CurrentJobs;
            int at = jobs.ToList().FindIndex(j => j.IsCurrent);
            ClipNav.Visibility = jobs.Count > 1 && at >= 0 ? Visibility.Visible : Visibility.Collapsed;
            if (at >= 0) TxtClipNav.Text = $"{at + 1} / {jobs.Count} · {jobs[at].Name}";
            GroupNav.Visibility = ClipNav.Visibility;
            BtnPrevClip.IsEnabled = BtnNextClip.IsEnabled = GroupNav.IsEnabled = !_isRunning;
            if (_group != null) FramesPanel.Header = _group.Name;
            else FramesPanel.SetResourceReference(FileListPanel.HeaderProperty, "Str_GifMaker_FramesHeader");
        }

        private bool _clipsCollapsed;

        private void BtnToggleClips_Click(object sender, RoutedEventArgs e)
        {
            _clipsCollapsed = !_clipsCollapsed;
            ApplyClipsPanel();
            SaveSettings();
        }

        private void ApplyClipsPanel()
        {
            bool any = CurrentJobs.Count > 0, show = any && !_clipsCollapsed;
            BtnToggleClips.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            ClipsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            ClipsColumn.Width = new GridLength(show ? 300 : 0);
            IconToggleClips.Kind = _clipsCollapsed ? MaterialDesignThemes.Wpf.PackIconKind.ChevronLeft : MaterialDesignThemes.Wpf.PackIconKind.ChevronRight;
        }

        private void UpdateListEmpty()
        {
            UpdateClipNav();
            ApplyClipsPanel();
            InputCard.SetEmpty(Mode == GifSourceMode.Video ? _videos.Count == 0 : _groups.Count == 0);
        }

        /// <summary>Puts a row on the stage (null = nothing) and refreshes everything that depends on it.</summary>
        private void Pick(GifJob? job)
        {
            if (Mode == GifSourceMode.Video)
            {
                _videoJob = job as GifVideoJob;
                foreach (var v in _videos) v.IsCurrent = ReferenceEquals(v, _videoJob);
                ShowVideo();
            }
            else
            {
                _group = job as GifImageGroup;
                foreach (var g in _groups) g.IsCurrent = ReferenceEquals(g, _group);
                FramesPanel.Attach(Images, _ => { }, RemoveFrames, () => RemoveFrames(Images.ToList()));
                UpdateFramesUi();
            }
            UpdateClipNav();
            AfterPlanChanged();
        }

        private void JobRow_Click(object sender, MouseButtonEventArgs e)
        {
            if (!_isRunning && (sender as FrameworkElement)?.Tag is GifJob job) PickRow(job);
        }

        private void PickRow(GifJob job)
        {
            if (!_isRunning && !job.IsCurrent) Pick(job);
        }

        private void BtnRemoveJob_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is Button { Tag: GifJob job }) RemoveJobs(new[] { job });
        }

        private void InputCard_ClearRequested(object? sender, EventArgs e)
        {
            if (_isRunning) return;
            _listCts.Cancel();
            _listCts = new CancellationTokenSource();
            if (Mode == GifSourceMode.Video)
            {
                _videos.Clear();
            }
            else
            {
                _groups.Clear();
                _groupNumber = 0;
            }
            _fileNameEdited = false;
            UpdateListEmpty();
            Pick(null);
        }

        // =================================================================
        //  Adding
        // =================================================================

        private void InputCard_PathsAdded(object? sender, InputPathsEventArgs e)
        {
            DropOverlay.Visibility = Visibility.Collapsed;
            _ = AddPathsAsync(e.Paths);
        }

        private void Root_DragOver(object sender, DragEventArgs e)
        {
            bool ok = !_isRunning && e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            if (ok && DropOverlay.Visibility != Visibility.Visible) UiMotion.FadeVisibility(DropOverlay, true);
            e.Handled = true;
        }

        /// <summary>DragLeave also fires when moving between child elements - only hide once the pointer is really outside.</summary>
        private void Root_DragLeave(object sender, DragEventArgs e)
        {
            var p = e.GetPosition(this);
            if (p.X <= 0 || p.Y <= 0 || p.X >= ActualWidth || p.Y >= ActualHeight) DropOverlay.Visibility = Visibility.Collapsed;
        }

        /// <summary>Video files switch to Video mode and pictures to Images mode; folders (and lone GIFs) stay in the current one.</summary>
        private void Root_Drop(object sender, DragEventArgs e)
        {
            DropOverlay.Visibility = Visibility.Collapsed;
            e.Handled = true;
            if (_isRunning || e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;

            var files = paths.Where(File.Exists).ToList();
            if (files.Count > 0 && files.All(f => GifMakerManager.IsVideo(f) && !GifMakerManager.IsImage(f))) SetMode(GifSourceMode.Video);
            else if (files.Any(f => GifMakerManager.IsImage(f) && !GifMakerManager.IsVideo(f))) SetMode(GifSourceMode.Images);
            _ = AddPathsAsync(paths);
        }

        private Task AddPathsAsync(IReadOnlyList<string> paths)
        {
            if (_isRunning) return Task.CompletedTask;
            _holdStatus = false;
            InputCard.PopDropArea();
            return Mode == GifSourceMode.Video ? AddVideosAsync(paths) : AddPicturesAsync(paths);
        }

        // ---- videos ----

        private async Task AddVideosAsync(IReadOnlyList<string> paths)
        {
            var token = _listCts.Token;
            bool subfolders = InputCard.IncludeSubfolders;
            TxtProgress.Text = Loc.T("Str_GifMaker_MsgReadingFolders", "Reading folders...");

            // A folder's GIFs are left out: they are usually the ones made earlier.
            var found = await Task.Run(() =>
            {
                var list = new List<(string File, string? Folder)>();
                foreach (string path in paths)
                {
                    if (Directory.Exists(path))
                        list.AddRange(BatchFiles.Find(new[] { path }, subfolders,
                            x => GifMakerManager.IsVideo(x) && !GifMakerManager.IsImage(x), MaxVideos).Files.Select(f => (f, (string?)path)));
                    else if (File.Exists(path) && GifMakerManager.IsVideo(path))
                        list.Add((path, null));
                }
                return list;
            });
            if (token.IsCancellationRequested) return;

            var have = new HashSet<string>(_videos.Select(v => v.FullPath), StringComparer.OrdinalIgnoreCase);
            var fresh = new List<GifVideoJob>();
            foreach (var (file, folder) in found)
            {
                if (_videos.Count >= MaxVideos || !have.Add(file)) continue;
                var job = new GifVideoJob { FullPath = file, FromFolder = folder };
                _videos.Add(job);
                fresh.Add(job);
            }
            UpdateListEmpty();
            if (fresh.Count == 0)
            {
                _holdStatus = true;
                TxtProgress.Text = Loc.T("Str_GifMaker_MsgNoVideos", "No new videos in what was added.");
                return;
            }
            if (_videoJob == null && Mode == GifSourceMode.Video) Pick(fresh[0]);
            await ProbeVideosAsync(fresh);
        }

        /// <summary>Reads each new video's length and size (four at a time) and gives it the first seconds as its cut.</summary>
        private async Task ProbeVideosAsync(IReadOnlyList<GifVideoJob> jobs)
        {
            var token = _listCts.Token;
            _probing++;
            TxtProgress.Text = Loc.T("Str_GifMaker_MsgReadingVideo", "Reading the video...");
            using var gate = new SemaphoreSlim(4);
            try
            {
                await Task.WhenAll(jobs.Select(async job =>
                {
                    await gate.WaitAsync(CancellationToken.None);
                    try
                    {
                        if (token.IsCancellationRequested) return;
                        var (info, error) = await GifMakerManager.ProbeVideoAsync(job.FullPath, token);
                        job.Info = info;
                        job.Problem = info == null ? error : null;
                        if (info != null) job.End = Math.Min(info.Duration.TotalSeconds, DefaultSelectionSeconds);
                    }
                    catch (OperationCanceledException)
                    {
                        return;   // cleared while reading
                    }
                    catch (Exception ex)
                    {
                        job.Problem = ex.Message;
                    }
                    finally
                    {
                        gate.Release();
                    }
                    job.Describe();
                    if (ReferenceEquals(job, _videoJob) && Mode == GifSourceMode.Video) ShowVideo();
                }));
            }
            finally
            {
                _probing--;
            }
            if (!token.IsCancellationRequested) AfterPlanChanged();
        }

        // ---- pictures ----

        /// <summary>
        /// Each folder becomes its own group. Loose files join the picked group when it was made by hand, else they
        /// make a new group named after their folder.
        /// </summary>
        private async Task AddPicturesAsync(IReadOnlyList<string> paths)
        {
            GifImageGroup? first = null;
            var folders = new List<GifImageGroup>();
            foreach (string folder in paths.Where(Directory.Exists))
            {
                var group = _groups.FirstOrDefault(g => string.Equals(g.FolderPath, folder, StringComparison.OrdinalIgnoreCase));
                if (group == null)
                {
                    group = new GifImageGroup { FullPath = folder };
                    group.Rename(FolderName(folder));
                    _groups.Add(group);
                }
                folders.Add(group);
                first ??= group;
            }

            var files = paths.Where(p => File.Exists(p) && GifMakerManager.IsImage(p)).ToList();
            GifImageGroup? loose = null;
            if (files.Count > 0)
            {
                loose = first == null && _group is { FolderPath: null } ? _group : null;
                if (loose == null)
                {
                    loose = new GifImageGroup();
                    loose.Rename(FolderName(Path.GetDirectoryName(files[0]) ?? ""));
                    _groups.Add(loose);
                }
                first ??= loose;
            }

            UpdateListEmpty();
            if (first == null)
            {
                _holdStatus = true;
                TxtProgress.Text = Loc.T("Str_GifMaker_MsgNoImages", "No images found in what was added.");
                return;
            }
            Pick(first);
            if (loose != null) await FillGroupAsync(loose, files);
            foreach (var group in folders) await FillGroupAsync(group, null);
        }

        private static string FolderName(string folder)
        {
            string name = Path.GetFileName(folder.TrimEnd('\\', '/'));
            return string.IsNullOrEmpty(name) ? "animation" : name;
        }

        /// <summary>
        /// Puts pictures into a group: the given files, or (null) what its folder holds now. Frames already there keep
        /// their place, new ones go at the end.
        /// </summary>
        private async Task FillGroupAsync(GifImageGroup group, IReadOnlyList<string>? files)
        {
            var token = _listCts.Token;
            bool subfolders = InputCard.IncludeSubfolders;
            var sources = files?.Select(f => new GifImageSource { FullPath = f }).ToList()
                          ?? new List<GifImageSource> { new() { FullPath = group.FolderPath!, IsFolder = true } };
            TxtProgress.Text = Loc.T("Str_GifMaker_MsgReadingFolders", "Reading folders...");

            List<(string Path, long Size, DateTime Modified)> found;
            try
            {
                found = await Task.Run(() => GifMakerManager.ListImages(sources, subfolders, token), token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                TxtProgress.Text = Loc.F("Str_GifMaker_MsgCouldntReadFolders", "Couldn't read the folders: {0}", ex.Message);
                return;
            }
            if (token.IsCancellationRequested || !_groups.Contains(group)) return;

            if (files == null)
            {
                // The folder's list again: its frames that are no longer in it go (hand-added ones from elsewhere stay).
                string root = group.FolderPath!.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                var listed = new HashSet<string>(found.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
                foreach (var gone in group.Frames.Where(i => i.FullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase) && !listed.Contains(i.FullPath)).ToList())
                    group.Frames.Remove(gone);
                found = found.Where(f => !group.Removed.Contains(f.Path)).ToList();
            }

            var have = new HashSet<string>(group.Frames.Select(i => i.FullPath), StringComparer.OrdinalIgnoreCase);
            var fresh = new List<GifImageItem>();
            foreach (var (path, size, modified) in found)
            {
                group.Removed.Remove(path);
                if (!have.Add(path)) continue;
                var item = new GifImageItem { FullPath = path, SizeBytes = size };
                fresh.Add(item);
            }
            group.Frames.AddRange(fresh);
            GifMakerManager.Renumber(group.Frames);
            group.Describe();
            if (ReferenceEquals(group, _group)) UpdateFramesUi();
            if (fresh.Count > 0) await ProbeImagesAsync(fresh);
            if (!token.IsCancellationRequested) AfterPlanChanged();
        }

        /// <summary>Reads each new image's size (four at a time). Images that can't be read are marked and left out of the GIF.</summary>
        private async Task ProbeImagesAsync(IReadOnlyList<GifImageItem> items)
        {
            var token = _listCts.Token;
            _probing++;
            TxtProgress.Text = Loc.N(items.Count, "Str_GifMaker_MsgReadingImage1", "Reading {0:N0} image...", "Str_GifMaker_MsgReadingImageN", "Reading {0:N0} images...", items.Count);
            using var gate = new SemaphoreSlim(4);
            try
            {
                await Task.WhenAll(items.Select(async item =>
                {
                    await gate.WaitAsync(CancellationToken.None);
                    try
                    {
                        if (token.IsCancellationRequested) return;
                        var (w, h, error) = await GifMakerManager.ProbeImageAsync(item.FullPath, token);
                        item.Width = w;
                        item.Height = h;
                        item.Problem = error;
                    }
                    catch (OperationCanceledException)
                    {
                        // cleared while reading
                    }
                    catch (Exception ex)
                    {
                        item.Problem = ex.Message;
                    }
                    finally
                    {
                        gate.Release();
                    }
                }));
            }
            finally
            {
                _probing--;
            }
        }

        private void InputCard_IncludeSubfoldersChanged(object? sender, EventArgs e)
        {
            if (Ignore) return;
            SaveSettings();
            if (!_isRunning) _ = ListFoldersAgainAsync();
        }

        /// <summary>The subfolders box changed: the added folders are listed again.</summary>
        private async Task ListFoldersAgainAsync()
        {
            if (Mode == GifSourceMode.Images)
            {
                foreach (var group in _groups.Where(g => g.FolderPath != null).ToList()) await FillGroupAsync(group, null);
                return;
            }
            var folders = _videos.Select(v => v.FromFolder).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (folders.Count == 0) return;
            if (InputCard.IncludeSubfolders)
            {
                await AddVideosAsync(folders);
                return;
            }
            foreach (var nested in _videos.Where(v => v.FromFolder != null
                         && !string.Equals(Path.GetDirectoryName(v.FullPath), v.FromFolder.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)).ToList())
                _videos.Remove(nested);
            UpdateListEmpty();
            Pick(_videoJob != null && _videos.Contains(_videoJob) ? _videoJob : _videos.FirstOrDefault());
        }

        // =================================================================
        //  Groups made by hand
        // =================================================================

        private void BtnNewGroup_Click(object sender, RoutedEventArgs e)
        {
            if (_isRunning) return;
            var group = new GifImageGroup();
            group.Rename(Loc.F("Str_GifMaker_MsgGroupName", "Group {0}", ++_groupNumber));
            _groups.Add(group);
            UpdateListEmpty();
            Pick(group);
        }

        private void BtnRenameGroup_Click(object sender, RoutedEventArgs e)
        {
            if (_isRunning || _group is not { } group) return;
            string? name = TextPromptDialog.Ask(Loc.T("Str_GifMaker_MsgRenameTitle", "Rename group"),
                Loc.T("Str_GifMaker_MsgRenamePrompt", "The GIF made from this group takes its name."), group.Name, 80);
            if (name == null) return;
            group.Rename(name);
            UpdateClipNav();
            AfterPlanChanged();
        }

        private void BtnAddToGroup_Click(object sender, RoutedEventArgs e)
        {
            if (_isRunning || _group is not { } group) return;
            var dialog = new OpenFileDialog { Multiselect = true, Filter = ImageFilter };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true)
                _ = FillGroupAsync(group, dialog.FileNames.Where(GifMakerManager.IsImage).ToList());
        }
    }
}
