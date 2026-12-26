using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ComboBox = System.Windows.Controls.ComboBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using Brushes = System.Windows.Media.Brushes;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// ASCII Video Maker - UI only. <see cref="AsciiVideoManager"/> runs FFmpeg and streams the frames; the maths, the text file and
    /// the command lines are the pure code in Core\ (tested). The page always says the user is responsible for what they convert.
    /// </summary>
    public partial class AsciiVideoView : UserControl, IHubPage
    {
        private readonly AsciiVideoSettings _settings = AsciiVideoManager.LoadSettings();
        private readonly ObservableCollection<string> _outputs = new();
        private CancellationTokenSource? _cts;
        private bool _busy;
        private bool _loadedOnce;
        private bool _loading = true;
        private string _file = "";

        /// <summary>Hub tab strip slot (see <see cref="IHubPage"/>).</summary>
        public void SetHubTabs(UIElement? strip) => HubTabsHost.Content = strip;

        /// <summary>Pictures and GIFs dropped or added here (true: nothing else was): they are made on the Pictures page.</summary>
        internal Action<IReadOnlyList<string>, bool>? PicturesAdded { get; set; }

        public AsciiVideoView()
        {
            InitializeComponent();
            ListOutputs.ItemsSource = _outputs;
            InputCard.ItemsSource = _groups;
            FilesPanel.Attach(_files, PickForPreview, RemoveFiles, () => InputCard_ClearRequested(this, EventArgs.Empty));
            InputCard.FileFilter = Loc.T("Str_AsciiVideo_VideoFilter", "Videos") + "|" + string.Join(";", AsciiVideoMath.VideoExtensions.Select(x => "*" + x)) + "|" + Loc.T("Str_AsciiVideo_AllFiles", "All files") + "|*.*";
            _sources.CollectionChanged += (_, _) => { InputCard.SetEmpty(_sources.Count == 0); RebuildGroups(); _listing = ListFilesAsync(); };
            InputCard.SetEmpty(true);
            // A file or folder dropped anywhere on the page goes into the Files list (the card takes its own drops).
            FileDrop.Attach(this, path =>
            {
                if (_busy) return;
                AddSources(new[] { path });
            });
        }

        private void Root_Loaded(object sender, RoutedEventArgs e)
        {
            if (_loadedOnce) return;
            _loadedOnce = true;
            SliderColumns.Value = Math.Clamp(_settings.Columns, AsciiVideoMath.MinColumns, AsciiVideoMath.MaxColumns);
            TxtColumns.Text = Loc.F("Str_AsciiVideo_Columns", "{0} characters", (int)SliderColumns.Value);
            Select(CmbFps, _settings.Fps.ToString());
            Select(CmbRamp, _settings.Ramp.ToString());
            RbWhiteOnBlack.IsChecked = _settings.WhiteOnBlack;
            RbBlackOnWhite.IsChecked = !_settings.WhiteOnBlack;
            Select(CmbOutput, _settings.Output.ToString());
            ChkSound.IsChecked = _settings.KeepSound;
            _loading = false;
            UpdateState();
            if (!AsciiVideoManager.IsAvailable)
                ShowStatus(Loc.T("Str_AsciiVideo_NoEngine", "FFmpeg, which ASCII Video Maker uses, is missing from this copy of Smart Tools (Engines\\FFMPEG)."), StatusKind.Error);
        }

        private static void Select(ComboBox box, string tag)
        {
            foreach (var item in box.Items.OfType<ComboBoxItem>())
                if (item.Tag as string == tag)
                {
                    box.SelectedItem = item;
                    return;
                }
            box.SelectedIndex = box.Items.Count - 1;
        }

        private static string? TagOf(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string;

        // =================================================================
        //  Options
        // =================================================================

        private void SliderColumns_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtColumns == null) return;
            TxtColumns.Text = Loc.F("Str_AsciiVideo_Columns", "{0} characters", (int)SliderColumns.Value);
            Option_Changed(sender, e);
        }

        private void Option_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading || !_loadedOnce) return;
            _settings.Columns = (int)SliderColumns.Value;
            _settings.Fps = int.TryParse(TagOf(CmbFps), out int fps) ? fps : 30;
            _settings.Ramp = Enum.TryParse(TagOf(CmbRamp), out AsciiRamp ramp) ? ramp : AsciiRamp.Smooth;
            _settings.WhiteOnBlack = RbWhiteOnBlack.IsChecked == true;
            _settings.Output = Enum.TryParse(TagOf(CmbOutput), out AsciiOutput output) ? output : AsciiOutput.Auto;
            _settings.KeepSound = ChkSound.IsChecked == true;
            AsciiVideoManager.SaveSettings(_settings);
            UpdateState();
        }

        private void Clip_Changed(object sender, RoutedEventArgs e)
        {
            if (PanelClip != null) PanelClip.Visibility = ChkClip.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateState()
        {
            if (!_loadedOnce) return;
            ChkSound.IsEnabled = _settings.Output != AsciiOutput.Gif;   // a GIF has no sound
            TxtOutputHint.SetResourceReference(TextBlock.TextProperty, "Str_AsciiVideo_Hint" + _settings.Output);
            BtnPreview.IsEnabled = !_busy && _file.Length > 0;
            InputCard.IsLocked = _busy;
            TxtFile.Text = _files.Count == 0
                ? Loc.T("Str_AsciiVideo_NoFiles", "Add video files or a folder to the Videos list")
                : Loc.N(_files.Count, "Str_AsciiVideo_FileCountOne", "{0} video ready", "Str_AsciiVideo_FileCountMany", "{0} videos ready", _files.Count);
            TxtStart.Text = _busy ? Loc.T("Str_AsciiVideo_Stop", "Stop") : Loc.T("Str_AsciiVideo_Make", "Make ASCII video");
            IconStart.Kind = _busy ? PackIconKind.Stop : PackIconKind.MovieFilterOutline;
            ProgressRow.Visibility = _busy || TxtProgress.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // =================================================================
        //  The source
        // =================================================================

        private bool ReadRange(out double? from, out double? to)
        {
            from = to = null;
            if (ChkClip.IsChecked != true) return true;
            if (TxtFrom.Text.Trim().Length > 0)
            {
                if (!WebAudioMath.TryParseTime(TxtFrom.Text, out double f)) return BadTime(TxtFrom);
                from = f;
            }
            if (TxtTo.Text.Trim().Length > 0)
            {
                if (!WebAudioMath.TryParseTime(TxtTo.Text, out double t)) return BadTime(TxtTo);
                to = t;
            }
            if (from != null && to != null && to <= from)
            {
                ShowStatus(Loc.T("Str_AsciiVideo_ClipOrder", "The end time must be after the start time."), StatusKind.Warning);
                TxtTo.Focus();
                return false;
            }
            return true;
        }

        private bool BadTime(System.Windows.Controls.TextBox box)
        {
            ShowStatus(Loc.T("Str_AsciiVideo_BadTime", "Write the time like 1:23 or 83 (seconds)."), StatusKind.Warning);
            box.Focus();
            return false;
        }

        // =================================================================
        //  Preview
        // =================================================================

        private async void BtnPreview_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _file.Length == 0 || !ReadRange(out double? from, out _)) return;
            _cts = new CancellationTokenSource();
            HideStatus();
            SetBusy(true);
            Bar.IsIndeterminate = true;
            TxtProgress.Text = Loc.T("Str_AsciiVideo_Previewing", "Making a preview frame...");
            try
            {
                string? text = await AsciiVideoManager.PreviewAsync(_file, from, _settings, _cts.Token);
                if (text == null) ShowStatus(Loc.T("Str_AsciiVideo_NotVideo", "That file has no video that FFmpeg can read."), StatusKind.Error);
                else ShowPreview(text);
            }
            catch (OperationCanceledException)
            {
                // stopped
            }
            catch (Exception ex)
            {
                Log.Warn("ASCII video: the preview failed", ex);
                ShowStatus(Loc.F("Str_AsciiVideo_Failed", "Something went wrong: {0}", ex.Message), StatusKind.Error);
            }
            finally
            {
                SetBusy(false);
                ResetProgress();
                TxtProgress.Text = "";
                UpdateState();   // hides the progress row again
            }
        }

        private void ShowPreview(string text)
        {
            bool white = _settings.WhiteOnBlack;
            PreviewHost.Background = white ? Brushes.Black : Brushes.White;   // the video's own colours, not the theme's
            TxtPreview.Foreground = white ? Brushes.White : Brushes.Black;
            TxtPreview.Text = text.TrimEnd('\n');
            EmptyState.Visibility = Visibility.Collapsed;
        }

        // =================================================================
        //  Run
        // =================================================================

        private async void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                _cts?.Cancel();
                return;
            }
            if (!AsciiVideoManager.IsAvailable)
            {
                ShowStatus(Loc.T("Str_AsciiVideo_NoEngine", "FFmpeg, which ASCII Video Maker uses, is missing from this copy of Smart Tools (Engines\\FFMPEG)."), StatusKind.Error);
                return;
            }
            Option_Changed(sender, e);
            if (!ReadRange(out double? from, out double? to)) return;
            if (OutputCard.Status.IsError)
            {
                ShowStatus(Loc.F("Str_AsciiVideo_CantSaveThere", "Can't save there: {0} Choose another folder.", OutputCard.Status.Text), StatusKind.Error);
                return;
            }
            string destination = OutputCard.EffectiveFolder ?? AsciiVideoManager.DefaultFolder();

            await RunFilesAsync(destination, from, to);
        }

        /// <summary>From files: every video in the list (folders opened up), one after another. One that fails is named and the rest go on.</summary>
        private async Task RunFilesAsync(string destination, double? from, double? to)
        {
            if (_sources.Count == 0)
            {
                ShowStatus(Loc.T("Str_AsciiVideo_NoFiles", "Add video files or a folder to the Videos list"), StatusKind.Warning);
                return;
            }

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            HideStatus();
            SetBusy(true);
            _outputs.Clear();
            var outputs = new List<string>();
            var failed = new List<string>();
            int made = 0;
            try
            {
                await _listing;   // a folder added a moment ago may still be being read
                var files = _files.Select(f => f.FullPath).ToList();   // in the order of the Files card
                if (files.Count == 0)
                {
                    ShowStatus(Loc.T("Str_AsciiVideo_NoVideosFound", "No video files were found in the list."), StatusKind.Warning);
                    return;
                }
                for (int i = 0; i < files.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    string file = files[i];
                    if (!File.Exists(file)) { failed.Add(Loc.F("Str_AsciiVideo_FailedItem", "{0}: {1}", Path.GetFileName(file), Loc.T("Str_AsciiVideo_Gone", "no longer there"))); continue; }
                    string label = Loc.F("Str_AsciiVideo_FileOf", "Video {0} of {1}: {2}", i + 1, files.Count, Path.GetFileName(file));
                    var progress = new Progress<AsciiVideoProgress>(p => ShowProgress(p, label));
                    var result = await ConvertOneAsync(file, destination, from, to, progress, token);
                    if (result.Cancelled) break;
                    if (result.Ok)
                    {
                        made++;
                        outputs.AddRange(result.Outputs);
                        foreach (string o in result.Outputs) _outputs.Add(o);
                    }
                    else failed.Add(Loc.F("Str_AsciiVideo_FailedItem", "{0}: {1}", Path.GetFileName(file), Describe(result)));
                }
                if (token.IsCancellationRequested)
                {
                    TxtProgress.Text = Loc.T("Str_AsciiVideo_StoppedBatch", "Stopped. The video being made was removed; the ones already finished are kept.");
                    return;
                }
                Finish(outputs, failed, made);
            }
            catch (OperationCanceledException)
            {
                TxtProgress.Text = Loc.T("Str_AsciiVideo_StoppedBatch", "Stopped. The video being made was removed; the ones already finished are kept.");
            }
            catch (Exception ex)
            {
                Log.Warn("ASCII video: the run failed", ex);
                ShowStatus(Loc.F("Str_AsciiVideo_Failed", "Something went wrong: {0}", ex.Message), StatusKind.Error);
            }
            finally
            {
                EndRun();
            }
        }

        private Task<AsciiVideoResult> ConvertOneAsync(string input, string destination, double? from, double? to, IProgress<AsciiVideoProgress> progress, CancellationToken token) =>
            AsciiVideoManager.ConvertAsync(input, Path.GetFileNameWithoutExtension(input), destination, _settings, from, to, progress,
                text => Dispatcher.BeginInvoke(() => ShowPreview(text)), token);

        private static string Describe(AsciiVideoResult result) => result.Problem switch
        {
            AsciiVideoProblem.NotVideo => Loc.T("Str_AsciiVideo_NotVideo", "That file has no video that FFmpeg can read."),
            AsciiVideoProblem.TooLong => Loc.F("Str_AsciiVideo_TooLong", "The video is longer than {0} minutes. Tick 'Only a part' and choose up to {0} minutes.", (int)(AsciiVideoMath.MaxSeconds / 60)),
            _ => Loc.F("Str_AsciiVideo_Failed", "Something went wrong: {0}", result.Detail),
        };

        private void Finish(List<string> outputs, List<string> failed, int made)
        {
            _outputs.Clear();
            foreach (string output in outputs) _outputs.Add(output);
            if (failed.Count == 0)
                ShowStatus(Loc.T("Str_AsciiVideo_Done", "Done. Nothing that was already there was replaced. For the text version, double-click play.cmd in its folder."), StatusKind.Success);
            else
                ShowStatus(Loc.F("Str_AsciiVideo_BatchSome", "{0} made, {1} could not be made:", made, failed.Count) + "\n" + string.Join("\n", failed),
                    made == 0 ? StatusKind.Error : StatusKind.Warning);
            TxtProgress.Text = Loc.T("Str_AsciiVideo_DoneShort", "Done.");
            if (outputs.Count > 0) ShellExplorer.Show(outputs[0]);
        }

        private void EndRun()
        {
            SetBusy(false);
            Bar.IsIndeterminate = false;
            if (Bar.Value < 100) ResetProgress();
        }

        private void ShowProgress(AsciiVideoProgress p, string? label)
        {
            Bar.IsIndeterminate = p.Stage is AsciiVideoStage.Reading or AsciiVideoStage.Gif or AsciiVideoStage.Sound;
            if (!Bar.IsIndeterminate)
            {
                Bar.Value = p.Percent;
                TxtPercent.Text = (int)p.Percent + "%";
            }
            TxtProgress.Text = p.Stage switch
            {
                AsciiVideoStage.Reading => Loc.T("Str_AsciiVideo_Reading", "Reading the video..."),
                AsciiVideoStage.Converting => Loc.F("Str_AsciiVideo_Converting", "Frame {0:N0} of about {1:N0}...", p.Frame, p.Frames),
                AsciiVideoStage.Gif => Loc.T("Str_AsciiVideo_MakingGif", "Making the GIF..."),
                _ => Loc.T("Str_AsciiVideo_MakingSound", "Saving the sound for the text player..."),
            };
            if (label != null) TxtProgress.Text = label + " · " + TxtProgress.Text;
        }

        // =================================================================
        //  Results
        // =================================================================

        private void BtnOpenOutput_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: string path } || !File.Exists(path)) return;
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? "" });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                ShowStatus(Loc.F("Str_AsciiVideo_CantOpen", "Windows could not open it: {0}", ex.Message), StatusKind.Warning);
            }
        }

        private void BtnShowOutput_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string path }) ShellExplorer.Show(path);
        }

        // =================================================================
        //  State and messages
        // =================================================================

        private void ResetProgress()
        {
            Bar.IsIndeterminate = false;
            Bar.Value = 0;
            TxtPercent.Text = "";
        }

        private Log.ActivityScope? _activity;

        private void SetBusy(bool busy)
        {
            Log.Track(ref _activity, busy, "ascii-video");
            _busy = busy;
            SidebarStack.IsEnabled = !busy;
            FilesPanel.IsLocked = busy;
            UpdateState();
        }

        private void ShowStatus(string text, StatusKind kind) =>
            StatusLook.Banner(StatusBanner, TxtStatus, StatusIcon, text, kind);

        private void HideStatus() => StatusBanner.Visibility = Visibility.Collapsed;

        /// <summary>Called when the window closes: stops FFmpeg. A stopped run removes what it had made.</summary>
        public void CancelActiveRun() => _cts?.Cancel();
    }
}
