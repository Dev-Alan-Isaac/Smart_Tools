using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Application = System.Windows.Application;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using RadioButton = System.Windows.Controls.RadioButton;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using ScrollEventArgs = System.Windows.Controls.Primitives.ScrollEventArgs;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using ComboBox = System.Windows.Controls.ComboBox;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Small text helpers for the Video Editor's XAML.</summary>
    public static class VideoEditorText
    {
        /// <summary>"1:23.40 · 1920 x 1080" for a video, "1:23.40 · sound" for a sound file.</summary>
        public static readonly IValueConverter MediaLine = new MediaLineConverter();

        private sealed class MediaLineConverter : IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is MediaFileInfo m
                ? TimeText.Format(m.Seconds) + " · " + (m.HasVideo ? $"{m.Width} x {m.Height}" + (m.HasAudio ? "" : " · " + Loc.T("Str_VideoEditor_NoSound", "no sound")) : Loc.T("Str_VideoEditor_Sound", "sound"))
                : "";

            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
        }
    }
}

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// Video Editor - UI only. The project is immutable: every change goes through <see cref="Change"/> (undo step,
    /// timeline, properties, preview, autosave). Partials: .Preview.cs (still frame and playback), .Media.cs (media
    /// list, drops), .Inspector.cs (the picked item's properties).
    /// </summary>
    public partial class VideoEditorView : UserControl
    {
        private static string DialogTitle => Loc.T("Str_Tool_video-editor_Name", "Video Editor");

        private readonly VideoEditorSettings _settings = VideoEditorManager.LoadSettings();
        private readonly ProjectHistory _history = new();
        private readonly ObservableCollection<MediaFileInfo> _media = new();
        private readonly Dictionary<string, MediaFileInfo> _mediaByPath = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _missing = new(StringComparer.OrdinalIgnoreCase);
        private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
        private VideoProject _project = VideoProject.Empty("");
        private CancellationTokenSource? _export;
        private bool _loadedOnce, _ready;

        public VideoEditorView()
        {
            InitializeComponent();
            InitMedia();
            _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveNow(); };

            Timeline.IsMissing = path => _missing.Contains(path);
            Timeline.PlayheadMoved += Timeline_PlayheadMoved;
            Timeline.SelectionChanged += (_, _) => ShowInspector();
            Timeline.ProjectEdited += (_, p) => Change(p);
            Timeline.ViewChanged += (_, _) => UpdateScrollBar();
            Timeline.MediaDropped += Timeline_MediaDropped;
            Timeline.MenuRequested += Timeline_MenuRequested;
            Timeline.ItemDoubleClicked += Timeline_ItemDoubleClicked;
            Timeline.SizeChanged += (_, _) => UpdateScrollBar();

            Drop += Root_Drop;
            DragOver += Root_DragOver;

            InitInspector();
            InitSettings();
            InitPreview();
        }

        /// <summary>Called from MainWindow when the app closes: stops an export (its half file is removed) and the preview.</summary>
        public void CancelActiveRun()
        {
            _export?.Cancel();
            StopPlayback();
            CancelFrame();
            SaveNow();
            VideoEditorManager.CleanTemp(thisRunToo: true);
        }

        private async void View_Loaded(object sender, RoutedEventArgs e)
        {
            if (_loadedOnce) return;
            _loadedOnce = true;
            Timeline.TrackNames = new[]
            {
                Loc.T("Str_VideoEditor_TrackVideo", "Video"), Loc.T("Str_VideoEditor_TrackTitles", "Titles"),
                Loc.T("Str_VideoEditor_TrackAudio1", "Audio 1"), Loc.T("Str_VideoEditor_TrackAudio2", "Audio 2"),
            };
            VideoEditorManager.CleanTemp(thisRunToo: false);

            if (VideoEditorManager.Ffmpeg == null)
                SetStatus(Loc.T("Str_VideoEditor_NoFfmpeg", "FFmpeg was not found, so videos can't be read or made. It belongs in the app's Engines\\FFMPEG folder."), "StatusErrorFg");

            if (_settings.ProjectJson is { Length: > 0 } json && ProjectFiles.TryRead(json, out var saved, out _))
            {
                _project = saved;
                await LoadProjectMediaAsync(saved);
            }
            _ready = true;
            Refresh(keepSelection: false);
            Dispatcher.BeginInvoke(() => { if (!_project.IsEmpty) Timeline.ZoomToFit(); else Timeline.PixelsPerSecond = _settings.Zoom; }, DispatcherPriority.Loaded);
            RequestFrame();
        }

        private void View_Unloaded(object sender, RoutedEventArgs e)
        {
            StopPlayback();
            SaveNow();
        }

        // =================================================================
        //  The one way the project changes
        // =================================================================

        /// <summary>Replaces the project with <paramref name="next"/> as one undo step.</summary>
        private void Change(VideoProject next)
        {
            if (ReferenceEquals(next, _project)) return;
            StopPlayback();
            _history.Push(_project);
            _project = next;
            Refresh(keepSelection: true);
            ScheduleSave();
            RequestFrame();
        }

        private void Refresh(bool keepSelection)
        {
            Timeline.Project = _project;
            var ids = new HashSet<string>(_project.Video.Select(v => v.Id).Concat(_project.Titles.Select(t => t.Id)).Concat(_project.Audio.Select(a => a.Id)));
            if (keepSelection) Timeline.Selection.RemoveWhere(id => !ids.Contains(id));
            else Timeline.Selection.Clear();

            double length = TimelineMath.Length(_project);
            TxtLength.Text = TimeText.Format(length);
            var frame = Frame;
            TxtFrame.Text = $"{frame.Width} x {frame.Height} · {frame.Fps.ToString("0.##", CultureInfo.CurrentCulture)} fps";
            PanelStageEmpty.Visibility = _project.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
            BtnUndo.IsEnabled = _history.CanUndo;
            BtnRedo.IsEnabled = _history.CanRedo;
            BtnExport.IsEnabled = !_project.IsEmpty && _export == null;
            if (Timeline.Playhead > length) Timeline.Playhead = length;
            UpdateTime();
            UpdateScrollBar();
            ShowInspector();
            ShowFrameChoices();
            Timeline.InvalidateVisual();
        }

        /// <summary>The picture size and rate of the result.</summary>
        private VideoProjectFrame Frame => TimelineMath.FrameFor(_project, _mediaByPath);

        private void ScheduleSave()
        {
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        private void SaveNow()
        {
            _saveTimer.Stop();
            if (!_ready) return;
            _settings.ProjectJson = _project.IsEmpty && _project.Name.Length == 0 ? null : ProjectFiles.ToJson(_project);
            _settings.Zoom = Timeline.PixelsPerSecond;
            VideoEditorManager.SaveSettings(_settings);
        }

        private void SetStatus(string? text, string colorKey = "TextSecondary")
        {
            TxtStatus.Text = text ?? "";
            TxtStatus.ToolTip = text;
            TxtStatus.SetResourceReference(TextBlock.ForegroundProperty, colorKey);
            TxtStatus.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        // =================================================================
        //  Toolbar
        // =================================================================

        private void BtnUndo_Click(object sender, RoutedEventArgs e) => Undo();
        private void BtnRedo_Click(object sender, RoutedEventArgs e) => Redo();

        private void Undo()
        {
            if (_history.Undo(_project) is not { } p) return;
            StopPlayback();
            _project = p;
            Refresh(keepSelection: true);
            ScheduleSave();
            RequestFrame();
        }

        private void Redo()
        {
            if (_history.Redo(_project) is not { } p) return;
            StopPlayback();
            _project = p;
            Refresh(keepSelection: true);
            ScheduleSave();
            RequestFrame();
        }

        private void BtnSplit_Click(object sender, RoutedEventArgs e) => SplitAtPlayhead();

        private void SplitAtPlayhead()
        {
            double t = Timeline.Playhead;
            // Picked items under the playhead; none picked = the video clip under it.
            var ids = Timeline.Selection.Where(id => TimelineEdit.Find(_project, id) switch
            {
                TimelineTitle ti => t > ti.Start && t < ti.End,
                TimelineAudio a => t > a.Start && t < a.End,
                TimelineVideoClip => true,
                _ => false,
            }).ToList();
            var next = TimelineEdit.SplitAt(_project, t, ids, out var made);
            if (made.Count == 0)
            {
                SetStatus(Loc.T("Str_VideoEditor_NothingToSplit", "Nothing to cut here: put the playhead inside a clip (not right at its edge)."));
                return;
            }
            Change(next);
            SetStatus(null);
        }

        private void BtnDelete_Click(object sender, RoutedEventArgs e) => DeletePicked();

        private void DeletePicked()
        {
            if (Timeline.Selection.Count == 0) return;
            Change(TimelineEdit.Delete(_project, Timeline.Selection.ToList()));
        }

        private void BtnAddTitle_Click(object sender, RoutedEventArgs e) => AddTitleAt(Timeline.Playhead);

        private void AddTitleAt(double time)
        {
            var next = TimelineEdit.AddTitle(_project, Loc.T("Str_VideoEditor_NewTitle", "Your title"), time, 3, out string id);
            if (id.Length == 0) return;
            Change(next);
            Timeline.Selection.Clear();
            Timeline.Selection.Add(id);
            ShowInspector();
            Timeline.InvalidateVisual();
            Dispatcher.BeginInvoke(() => { TxtTitleText.Focus(); TxtTitleText.SelectAll(); }, DispatcherPriority.Input);
        }

        /// <summary>Gives the picked video clip (or the one under the playhead) a one-second fade from the clip before it.</summary>
        private void BtnTransition_Click(object sender, RoutedEventArgs e)
        {
            var clip = _project.Video.FirstOrDefault(v => Timeline.Selection.Contains(v.Id));
            if (clip == null && TimelineMath.VideoIndexAt(_project.Video, Timeline.Playhead) is int i and >= 0) clip = _project.Video[i];
            int index = clip == null ? -1 : _project.Video.ToList().IndexOf(clip);
            if (index <= 0)
            {
                SetStatus(Loc.T("Str_VideoEditor_TransitionNeedsTwo", "Pick a clip that has another clip before it: the transition blends from that one."));
                return;
            }
            var kind = clip!.Into?.Kind is TransitionKind k and not TransitionKind.None ? k : TransitionKind.Fade;
            Change(TimelineEdit.SetTransition(_project, clip.Id, kind, clip.Into?.Seconds ?? 1));
            Timeline.Selection.Clear();
            Timeline.Selection.Add(clip.Id);
            ShowInspector();
        }

        private void ChkSnap_Click(object sender, RoutedEventArgs e)
        {
            _settings.Snap = ChkSnap.IsChecked == true;
            Timeline.SnapOn = _settings.Snap;
            ScheduleSave();
        }

        private void BtnZoomIn_Click(object sender, RoutedEventArgs e) => Timeline.Zoom(1.5);
        private void BtnZoomOut_Click(object sender, RoutedEventArgs e) => Timeline.Zoom(1 / 1.5);
        private void BtnZoomFit_Click(object sender, RoutedEventArgs e) => Timeline.ZoomToFit();

        private void UpdateScrollBar()
        {
            double content = Timeline.ContentSeconds, visible = Timeline.VisibleSeconds;
            TimelineScroll.Minimum = 0;
            TimelineScroll.Maximum = Math.Max(0, content - visible);
            TimelineScroll.ViewportSize = visible;
            TimelineScroll.LargeChange = visible * 0.8;
            TimelineScroll.SmallChange = visible * 0.1;
            TimelineScroll.Value = Timeline.ScrollSeconds;
            TimelineScroll.Visibility = TimelineScroll.Maximum > 0 ? Visibility.Visible : Visibility.Hidden;
        }

        private void TimelineScroll_Scroll(object sender, ScrollEventArgs e) => Timeline.ScrollSeconds = e.NewValue;

        // =================================================================
        //  Timeline events
        // =================================================================

        private void Timeline_PlayheadMoved(object? sender, (double Time, bool Final) e)
        {
            StopPlayback();
            UpdateTime();
            RequestFrame();
        }

        private void Timeline_ItemDoubleClicked(object? sender, string id)
        {
            switch (TimelineEdit.Find(_project, id))
            {
                case TimelineTitle:
                    Dispatcher.BeginInvoke(() => { TxtTitleText.Focus(); TxtTitleText.SelectAll(); }, DispatcherPriority.Input);
                    break;
                case TimelineVideoClip v:
                    int i = _project.Video.ToList().IndexOf(v);
                    MovePlayhead(TimelineMath.VideoStarts(_project.Video)[i]);
                    break;
                case TimelineAudio a:
                    MovePlayhead(a.Start);
                    break;
            }
        }

        private void Timeline_MenuRequested(object? sender, (string? Id, double Time) e)
        {
            var menu = new ContextMenu();
            MenuItem Item(string key, string fallback, Action act, bool enabled = true)
            {
                var mi = new MenuItem { Header = Loc.T(key, fallback), IsEnabled = enabled };
                mi.Click += (_, _) => act();
                menu.Items.Add(mi);
                return mi;
            }

            if (e.Id != null)
            {
                Item("Str_VideoEditor_MenuSplit", "Cut at the playhead", SplitAtPlayhead);
                if (TimelineEdit.Find(_project, e.Id) is TimelineVideoClip v)
                {
                    int index = _project.Video.ToList().IndexOf(v);
                    Item("Str_VideoEditor_MenuTransition", "Fade in from the clip before", () => { Timeline.Selection.Clear(); Timeline.Selection.Add(v.Id); BtnTransition_Click(this, new RoutedEventArgs()); }, index > 0);
                    Item(v.Muted ? "Str_VideoEditor_MenuUnmute" : "Str_VideoEditor_MenuMute", v.Muted ? "Turn its sound on" : "Turn its sound off",
                         () => Change(TimelineEdit.Replace(_project, v with { Muted = !v.Muted })), v.HasAudio);
                    Item("Str_VideoEditor_MenuDetachSound", "Put its sound on an audio track", () => DetachSound(v), v.HasAudio && !v.Muted);
                }
                Item("Str_VideoEditor_MenuShowFile", "Show the file in its folder", () =>
                {
                    string? path = TimelineEdit.Find(_project, e.Id) switch { TimelineVideoClip c => c.Path, TimelineAudio a => a.Path, _ => null };
                    if (path != null) ShellOpen.Reveal(path);
                }, TimelineEdit.Find(_project, e.Id) is not TimelineTitle);
                menu.Items.Add(new Separator());
                Item("Str_VideoEditor_MenuDelete", "Delete", DeletePicked);
            }
            else
            {
                Item("Str_VideoEditor_MenuAddTitle", "Add a title here", () => AddTitleAt(e.Time));
                Item("Str_VideoEditor_MenuSplit", "Cut at the playhead", SplitAtPlayhead);
                Item("Str_VideoEditor_MenuFit", "Fit the whole project", Timeline.ZoomToFit);
            }
            menu.PlacementTarget = Timeline;
            menu.IsOpen = true;
        }

        /// <summary>Moves a clip's sound to a free audio track at the same time, and mutes the clip (like "detach audio").</summary>
        private void DetachSound(TimelineVideoClip v)
        {
            int index = _project.Video.ToList().IndexOf(v);
            double start = TimelineMath.VideoStarts(_project.Video)[index];
            var info = new MediaFileInfo(v.Path, v.SourceSeconds, true, true, 0, 0, 0);
            int track = _project.Audio.Any(a => a.Track == 0 && a.Start < start + v.Length && a.End > start) ? 1 : 0;
            var p = TimelineEdit.AddAudio(_project, info, track, start, out string id);
            if (id.Length == 0) return;
            var added = p.Audio.First(a => a.Id == id);
            p = TimelineEdit.Replace(p, added with { In = v.In, Out = v.Out, Volume = v.Volume });
            p = TimelineEdit.Replace(p, v with { Muted = true });
            Change(p);
        }

        // =================================================================
        //  Keys
        // =================================================================

        private void Root_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.OriginalSource is TextBox or ComboBox or ComboBoxItem) return;
            bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            switch (e.Key)
            {
                case Key.Z when ctrl && shift:
                case Key.Y when ctrl:
                    Redo(); break;
                case Key.Z when ctrl:
                    Undo(); break;
                case Key.S when ctrl:
                    BtnSave_Click(this, new RoutedEventArgs()); break;
                case Key.O when ctrl:
                    BtnOpen_Click(this, new RoutedEventArgs()); break;
                case Key.S:
                    SplitAtPlayhead(); break;
                case Key.T:
                    AddTitleAt(Timeline.Playhead); break;
                case Key.Delete:
                case Key.Back:
                    DeletePicked(); break;
                case Key.Space:
                    TogglePlay(); break;
                case Key.Left:
                    StepFrames(shift ? -10 : -1); break;
                case Key.Right:
                    StepFrames(shift ? 10 : 1); break;
                case Key.Up:
                    JumpEdit(-1); break;
                case Key.Down:
                    JumpEdit(1); break;
                case Key.Home:
                    MovePlayhead(0); break;
                case Key.End:
                    MovePlayhead(TimelineMath.Length(_project)); break;
                case Key.OemPlus when ctrl:
                case Key.Add when ctrl:
                    Timeline.Zoom(1.5); break;
                case Key.OemMinus when ctrl:
                case Key.Subtract when ctrl:
                    Timeline.Zoom(1 / 1.5); break;
                case Key.A when ctrl:
                    foreach (var id in _project.Video.Select(v => v.Id).Concat(_project.Titles.Select(t => t.Id)).Concat(_project.Audio.Select(a => a.Id))) Timeline.Selection.Add(id);
                    ShowInspector(); Timeline.InvalidateVisual(); break;
                case Key.Escape when Timeline.Selection.Count > 0:
                    Timeline.Selection.Clear(); ShowInspector(); Timeline.InvalidateVisual(); break;
                default:
                    return;
            }
            e.Handled = true;
        }

        // =================================================================
        //  Project file
        // =================================================================

        /// <summary>The name asked for when saving or exporting is offered again next time. Not an undo step.</summary>
        private void RememberName(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (name == _project.Name) return;
            _project = _project with { Name = name };
            ScheduleSave();
        }

        private string SuggestedName => string.IsNullOrWhiteSpace(_project.Name) ? Loc.T("Str_VideoEditor_DefaultName", "My video") : CleanName(_project.Name);

        private void BtnNew_Click(object sender, RoutedEventArgs e)
        {
            if (!_project.IsEmpty &&
                AppModal.Show(Loc.T("Str_VideoEditor_NewConfirm", "Start a new project? The open one is cleared (save it first if you want to keep it)."), DialogTitle,
                              MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            StopPlayback();
            _history.Clear();
            _project = VideoProject.Empty("");
            Timeline.Playhead = 0;
            Refresh(keepSelection: false);
            ScheduleSave();
            RequestFrame();
        }

        private async void BtnOpen_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = DialogTitle,
                Filter = $"{Loc.T("Str_VideoEditor_ProjectFilter", "Video Editor project")} (*{ProjectFiles.Extension})|*{ProjectFiles.Extension}",
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            string json;
            try { json = await File.ReadAllTextAsync(dialog.FileName); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppModal.Show(Loc.F("Str_VideoEditor_OpenFailed", "Couldn't open the project: {0}", ex.Message), DialogTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!ProjectFiles.TryRead(json, out var p, out string reason))
            {
                AppModal.Show(reason == "newer version"
                    ? Loc.T("Str_VideoEditor_OpenNewer", "This project was made by a newer version of Smart Tools.")
                    : Loc.T("Str_VideoEditor_OpenNotProject", "That file is not a Video Editor project."), DialogTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!_project.IsEmpty &&
                AppModal.Show(Loc.T("Str_VideoEditor_OpenConfirm", "Open it in place of the project you have open now?"), DialogTitle,
                              MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            StopPlayback();
            _history.Clear();
            _project = p;
            Timeline.Playhead = 0;
            await LoadProjectMediaAsync(p);
            Refresh(keepSelection: false);
            Timeline.ZoomToFit();
            ScheduleSave();
            RequestFrame();
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog
            {
                Title = DialogTitle,
                FileName = SuggestedName + ProjectFiles.Extension,
                Filter = $"{Loc.T("Str_VideoEditor_ProjectFilter", "Video Editor project")} (*{ProjectFiles.Extension})|*{ProjectFiles.Extension}",
                InitialDirectory = Directory.Exists(VideoEditorManager.DefaultFolder) ? VideoEditorManager.DefaultFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                OverwritePrompt = false,
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            RememberName(dialog.FileName);
            string path = SafeFileOps.UniquePath(dialog.FileName);
            try
            {
                AtomicFile.WriteAllText(path, ProjectFiles.ToJson(_project));
                SavedFileDialog.Show(DialogTitle, path, path == dialog.FileName ? "" : Loc.T("Str_VideoEditor_SavedOtherName", "A file with that name was there already, so this one got its own name."));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppModal.Show(Loc.F("Str_VideoEditor_SaveFailed", "Couldn't save: {0}", ex.Message), DialogTitle, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static string CleanName(string name)
        {
            var bad = Path.GetInvalidFileNameChars();
            string clean = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
            return clean.Length == 0 ? "video" : clean.Length > 120 ? clean[..120] : clean;
        }

        // =================================================================
        //  Export
        // =================================================================

        private void InitSettings()
        {
            ChkSnap.IsChecked = _settings.Snap;
            Timeline.SnapOn = _settings.Snap;
            SliderVolume.Value = Math.Clamp(_settings.PreviewVolume, 0, 1);

            foreach (RadioButton rb in GridFormat.Children) rb.IsChecked = (string)rb.Tag == _settings.Format.ToString();
            foreach (RadioButton rb in GridQuality.Children.OfType<RadioButton>()) rb.IsChecked = (string)rb.Tag == _settings.Quality.ToString();

            ComboExportSize.Items.Add(new ComboBoxItem { Content = Loc.T("Str_VideoEditor_SizeProject", "Same as the project"), Tag = ExportSize.Project });
            ComboExportSize.Items.Add(new ComboBoxItem { Content = "2160p (4K)", Tag = ExportSize.P2160 });
            ComboExportSize.Items.Add(new ComboBoxItem { Content = "1080p", Tag = ExportSize.P1080 });
            ComboExportSize.Items.Add(new ComboBoxItem { Content = "720p", Tag = ExportSize.P720 });
            ComboExportSize.Items.Add(new ComboBoxItem { Content = "480p", Tag = ExportSize.P480 });
            ComboExportSize.SelectedItem = ComboExportSize.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (ExportSize)i.Tag == _settings.Size) ?? ComboExportSize.Items[0];

            InitFrameChoices();
        }

        private void ExportSetting_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized || ComboExportSize == null) return;
            if (GridFormat.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag is string f && Enum.TryParse(f, out ExportFormat format)) _settings.Format = format;
            if (GridQuality.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag is string q && Enum.TryParse(q, out ExportQuality quality)) _settings.Quality = quality;
            if (ComboExportSize.SelectedItem is ComboBoxItem { Tag: ExportSize size }) _settings.Size = size;
            ScheduleSave();
        }

        private async void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            if (_export != null || _project.IsEmpty) return;
            var missing = _project.Files.Where(f => !File.Exists(f)).ToList();
            if (missing.Count > 0)
            {
                AppModal.Show(Loc.T("Str_VideoEditor_MissingFiles", "These files are no longer where they were, so the video can't be made. Put them back, or delete their clips:") +
                              "\n\n" + string.Join("\n", missing.Take(12)), DialogTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                foreach (var f in missing) _missing.Add(f);
                Timeline.InvalidateVisual();
                return;
            }

            string ext = ProjectFiles.FileExtension(_settings.Format);
            Directory.CreateDirectory(VideoEditorManager.DefaultFolder);
            var dialog = new SaveFileDialog
            {
                Title = Loc.T("Str_VideoEditor_ExportTitle", "Save the video as"),
                FileName = SuggestedName + ext,
                Filter = $"{_settings.Format.ToString().ToUpperInvariant()} (*{ext})|*{ext}",
                InitialDirectory = VideoEditorManager.DefaultFolder,
                OverwritePrompt = false,
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            RememberName(dialog.FileName);

            StopPlayback();
            var frame = ProjectFiles.ExportFrame(Frame, _settings.Size);
            _export = new CancellationTokenSource();
            SetBusy(true);
            SetStatus(Loc.T("Str_VideoEditor_Exporting", "Making the video..."));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double last = 0;
            var progress = new Progress<double>(v =>
            {
                if (_export == null) return;   // a late report after the end
                if (v < last) clock.Restart(); // the first encoder failed and the next one starts over
                last = v;
                ShowExportProgress(v, clock.Elapsed);
            });
            try
            {
                ExportResult result;
                using (Log.Activity("video-editor"))
                    result = await Task.Run(() => VideoEditorManager.ExportAsync(_project, frame, _settings.Format, _settings.Quality, dialog.FileName, progress, _export.Token));
                if (result.Ok)
                {
                    SetStatus(Loc.F("Str_VideoEditor_Exported", "Done in {0:0} s.", result.Elapsed.TotalSeconds), "StatusSuccessFg");
                    SavedFileDialog.Show(DialogTitle, result.Path, result.Path == dialog.FileName ? "" : Loc.T("Str_VideoEditor_SavedOtherName", "A file with that name was there already, so this one got its own name."));
                }
                else
                {
                    string why = result.Error switch
                    {
                        "damaged" => Loc.T("Str_VideoEditor_ErrDamaged", "A clip is damaged or not a video FFmpeg can read."),
                        "missing" => Loc.T("Str_VideoEditor_ErrMissing", "A file is no longer there."),
                        "denied" => Loc.T("Str_VideoEditor_ErrDenied", "Windows did not allow a file to be read or written."),
                        "full" => Loc.T("Str_VideoEditor_ErrFull", "The disk is full."),
                        "no ffmpeg" => Loc.T("Str_VideoEditor_NoFfmpeg", "FFmpeg was not found."),
                        _ => result.Error,
                    };
                    SetStatus(Loc.T("Str_VideoEditor_ExportFailed", "The video could not be made."), "StatusErrorFg");
                    AppModal.Show(Loc.T("Str_VideoEditor_ExportFailed", "The video could not be made.") + "\n\n" + why, DialogTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (OperationCanceledException)
            {
                SetStatus(Loc.T("Str_VideoEditor_ExportStopped", "Stopped. Nothing was saved."));
            }
            finally
            {
                _export.Dispose();
                _export = null;
                SetBusy(false);
            }
        }

        private void ShowExportProgress(double done, TimeSpan elapsed)
        {
            ExportProgress.Value = done;
            TxtExportPercent.Text = Math.Floor(done * 100).ToString("0", CultureInfo.CurrentCulture) + " %";
            TxtExportLeft.Text = TimelineMath.TimeLeft(done, elapsed) is { } left
                ? Loc.F("Str_VideoEditor_TimeLeft", "about {0} left", left.ToString(left.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture))
                : Loc.T("Str_VideoEditor_Estimating", "estimating the time...");
        }

        private void BtnStopExport_Click(object sender, RoutedEventArgs e) => _export?.Cancel();

        private void SetBusy(bool busy)
        {
            BtnExport.IsEnabled = !busy && !_project.IsEmpty;
            BtnStopExport.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            PanelExporting.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            if (busy) ShowExportProgress(0, TimeSpan.Zero);
            PanelExportSettings.IsEnabled = !busy;
            BtnOpen.IsEnabled = BtnNew.IsEnabled = !busy;
        }
    }
}
