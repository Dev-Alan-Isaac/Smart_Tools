using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Models;
using System.Diagnostics;
using System.IO;
using System.Windows;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Smart_Tools.WPF.Views
{
    /// <summary>GIF Maker: making one GIF per video or group, and playing the last one made.</summary>
    public partial class GifMakerView
    {
        private const string GifFilter = "GIF image (*.gif)|*.gif";

        private Log.ActivityScope? _activity;

        private async void BtnCreate_Click(object sender, RoutedEventArgs e)
        {
            if (_isRunning)
            {
                _runCts?.Cancel();
                TxtProgress.Text = Loc.T("Str_GifMaker_MsgCancelling", "Cancelling...");
                return;
            }
            await CreateAsync();
        }

        private void SetCreateLabel(int count)
        {
            if (count > 1) TxtCreateLabel.Text = Loc.F("Str_GifMaker_MsgCreateN", "Create {0} GIFs", count);
            else TxtCreateLabel.SetResourceReference(TextBlock.TextProperty, "Str_GifMaker_CreateGif");
        }

        private async Task CreateAsync()
        {
            UpdateEngineWarning();
            if (GifMakerManager.MissingEngine() is string missing)
            {
                TxtProgress.Text = missing;
                UiMotion.Pop(FfmpegWarning, 0.9);
                return;
            }
            if (_probing > 0)
            {
                TxtProgress.Text = Loc.T("Str_GifMaker_MsgStillReading", "Still reading the files - try again in a moment.");
                return;
            }
            var o = BuildOptions();
            var batch = Batch();
            if (batch.Count == 0)
            {
                TxtProgress.Text = GifMakerManager.Problem(o, null, 0) ?? "";
                InputCard.PopDropArea();
                return;
            }

            // One GIF goes to the card's file name (or the Save dialog); several go into the folder, each under its own name.
            string? single = null, folder = null;
            bool overwrite = false;
            if (batch.Count == 1)
            {
                single = OutputCard.GetSavePath(GifFilter, out overwrite, out string? problem);
                if (single == null)
                {
                    if (problem != null) TxtProgress.Text = Loc.F("Str_GifMaker_MsgCantSave", "Can't save there: {0}", problem);
                    return;
                }
            }
            else
            {
                try
                {
                    folder = OutputCard.EnsureFolder();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    TxtProgress.Text = Loc.F("Str_GifMaker_MsgCantSave", "Can't save there: {0}", ex.Message);
                    return;
                }
                if (folder == null) return;
            }

            var cts = _runCts = new CancellationTokenSource();
            var frames = batch.ToDictionary(j => j, j => (j as GifImageGroup)?.Frames.ToList());
            SetRunning(true);

            var failed = new List<string>();
            GifResult? last = null;
            string? lastTarget = null;
            int made = 0;
            bool stopped = false;
            try
            {
                for (int i = 0; i < batch.Count; i++)
                {
                    var job = batch[i];
                    int at = i;
                    string prefix = batch.Count > 1 ? Loc.F("Str_GifMaker_MsgOfN", "GIF {0} of {1}: {2} - ", i + 1, batch.Count, job.Name) : "";
                    var progress = new Progress<GifProgress>(p =>
                    {
                        if (!_isRunning) return;
                        double percent = (at * 100 + p.Percent) / batch.Count;
                        ProgressRun.Value = percent;
                        TxtProgressPercent.Text = $"{percent:0}%";
                        TxtProgress.Text = prefix + p.Stage + "...";
                    });
                    try
                    {
                        var video = job as GifVideoJob;
                        var options = video == null ? o : o with { StartSeconds = video.Start, EndSeconds = video.End };
                        var images = frames[job];
                        if (GifMakerManager.Problem(options, video?.Info, images?.Count(Usable) ?? 0) is string why)
                            throw new InvalidOperationException(why);
                        string target = single ?? Path.Combine(folder!, OutputFolderManager.CleanFileName(job.OutputName, ".gif", "animation"));
                        last = video != null
                            ? await GifMakerManager.CreateFromVideoAsync(video.Info!, options, target, overwrite, progress, cts.Token)
                            : await GifMakerManager.CreateFromImagesAsync(images!, options, target, overwrite, progress, cts.Token);
                        lastTarget = target;
                        made++;
                    }
                    catch (OperationCanceledException)
                    {
                        stopped = true;
                        break;
                    }
                    catch (Exception ex)
                    {
                        failed.Add($"{job.Name}: {ex.Message}");
                    }
                }
            }
            finally
            {
                _holdStatus = true;   // the card's refresh after the run mustn't replace the message
                SetRunning(false);
                _runCts = null;
                cts.Dispose();
            }

            ProgressRun.Value = made > 0 && !stopped ? 100 : 0;
            TxtProgressPercent.Text = made > 0 && !stopped ? "100%" : "";
            TxtProgress.ToolTip = failed.Count > 0 ? string.Join(Environment.NewLine, failed) : null;
            TxtProgress.Text = RunSummary(batch.Count, made, failed, stopped, last, lastTarget);
            if (last != null) ShowResult(last);
        }

        private static string RunSummary(int asked, int made, IReadOnlyList<string> failed, bool stopped, GifResult? last, string? lastTarget)
        {
            if (stopped)
                return made == 0
                    ? Loc.T("Str_GifMaker_MsgCancelled", "Cancelled - nothing was saved.")
                    : Loc.F("Str_GifMaker_MsgStopped", "Stopped - {0} of {1} GIFs were saved.", made, asked);
            if (last == null)
                return Loc.F("Str_GifMaker_MsgFailed", "The GIF couldn't be made: {0}", string.Join("; ", failed));
            if (asked > 1)
                return failed.Count == 0
                    ? Loc.F("Str_GifMaker_MsgSavedN", "Saved {0} GIFs in {1}", made, Path.GetDirectoryName(last.Path))
                    : Loc.F("Str_GifMaker_MsgSavedSome", "Saved {0} of {1} GIFs. Not made: {2}", made, asked, string.Join("; ", failed));
            string renamed = !string.Equals(Path.GetFullPath(last.Path), Path.GetFullPath(lastTarget!), StringComparison.OrdinalIgnoreCase)
                ? " " + Loc.T("Str_GifMaker_MsgRenamed", "(the name was taken, so a number was added)")
                : "";
            return Loc.F("Str_GifMaker_MsgSaved", "Saved {0} · {1}{2}", Path.GetFileName(last.Path), GifText.FormatBytes(last.Bytes), renamed);
        }

        private void SetRunning(bool running)
        {
            _isRunning = running;
            if (running) _activity ??= Log.Activity("gif-maker");
            else { _activity?.Dispose(); _activity = null; }
            IconCreate.Kind = running ? PackIconKind.StopCircleOutline : PackIconKind.FileGifBox;
            if (running) TxtCreateLabel.Text = TryFindResource("Str_Common_Cancel") as string ?? "Cancel";
            else SetCreateLabel(Batch().Count);
            UiMotion.Pop(BtnCreate, 0.96);

            OptionsScrollViewer.IsEnabled = !running;
            OutputCard.IsLocked = running;
            if (!running) OutputCard.Refresh();
            TrimPanel.IsEnabled = !running && CurrentVideo != null;
            FrameTools.IsEnabled = !running;
            DataGridFrames.IsEnabled = !running;
            UpdateFrameButtons();

            if (!running) ScheduleLoop();   // the loop was put aside while the GIF was made
            if (running)
            {
                StopLoop();   // the real GIF gets the processor
                _estimateCts?.Cancel();
                _estimateTimer.Stop();
                ProgressRun.IsIndeterminate = false;
                ProgressRun.Value = 0;
                TxtProgressPercent.Text = "0%";
                TxtProgress.ToolTip = null;
                TxtProgress.Text = Loc.T("Str_GifMaker_MsgStarting", "Starting...");
            }
        }

        // =================================================================
        //  The result: animated preview
        // =================================================================

        private void ShowResult(GifResult result)
        {
            _result = result;
            _playTimer.Stop();
            _animator = GifAnimator.Load(result.Path);

            ResultEmptyState.Visibility = Visibility.Collapsed;
            ResultStage.Visibility = Visibility.Visible;
            ResultBar.Visibility = Visibility.Visible;
            TxtResultName.Text = Path.GetFileName(result.Path);
            TxtResultName.ToolTip = result.Path;
            TxtResultInfo.Text = $"{GifText.FormatBytes(result.Bytes)} · {result.Width}×{result.Height} · " +
                                 $"{GifText.Plural(result.Frames, "frame", "frames")} · {result.Length.TotalSeconds:0.0} s";

            if (_animator != null)
            {
                ImgResult.Source = _animator.Bitmap;
                ImgResult.MaxWidth = _animator.Width;
                ImgResult.MaxHeight = _animator.Height;
                SetPlaying(true);
            }
            else
            {
                ImgResult.Source = null;
                SetPlaying(false);
                TxtResultInfo.Text += " · the preview couldn't be shown";
            }
            UiMotion.FadeIn(ResultStage);
            UiMotion.Pop(ResultBar, 0.95);
        }

        private void SetPlaying(bool playing)
        {
            _playing = playing && _animator != null;
            IconPlayPause.Kind = _playing ? PackIconKind.Pause : PackIconKind.Play;
            if (_playing)
            {
                _playTimer.Interval = TimeSpan.FromMilliseconds(_animator!.CurrentDelay);
                _playTimer.Start();
            }
            else
            {
                _playTimer.Stop();
            }
        }

        private void PlayTimer_Tick(object? sender, EventArgs e)
        {
            if (_animator == null)
            {
                _playTimer.Stop();
                return;
            }
            int delay = _animator.Advance();
            _playTimer.Interval = TimeSpan.FromMilliseconds(delay);
        }

        private void BtnPlayPause_Click(object sender, RoutedEventArgs e) => SetPlaying(!_playing);

        private void BtnOpenResult_Click(object sender, RoutedEventArgs e)
        {
            if (_result != null && File.Exists(_result.Path)) OpenWithShell(_result.Path);
            else TxtProgress.Text = Loc.T("Str_GifMaker_MsgGone", "The GIF isn't there any more.");
        }

        private void BtnShowResult_Click(object sender, RoutedEventArgs e)
        {
            if (_result == null || ShellExplorer.Show(_result.Path) != ShellExplorer.ShowResult.Shown)
                TxtProgress.Text = Loc.T("Str_GifMaker_MsgGone", "The GIF isn't there any more.");
        }

        private static void OpenWithShell(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AppModal.Show(Loc.F("Str_Err_OpenFile", "Couldn't open {0}: {1}", Path.GetFileName(path), ex.Message), DialogTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
