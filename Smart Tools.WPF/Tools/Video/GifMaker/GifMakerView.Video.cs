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
    /// <summary>GIF Maker, Video mode: the stage, trim bar and looping preview of the video picked in the list.</summary>
    public partial class GifMakerView
    {
        /// <summary>Puts the picked video on the stage and the trim bar (or empties them).</summary>
        private void ShowVideo()
        {
            _frameCts?.Cancel();
            _stillFrame = null;
            StopLoop();
            ImgFrame.Source = null;
            TxtFrameLabel.Text = "";
            UpdateClipUi();
            var job = CurrentVideoJob;
            if (job?.Info == null) return;

            double length = job.Info.Duration.TotalSeconds;
            _settingSliders = true;
            TrimTimeline.Maximum = length;
            TrimTimeline.SetSelection(job.Start, job.End);
            double step = length > 600 ? 1 : 0.1;
            TrimTimeline.SmallStep = step;
            TrimTimeline.LargeStep = Math.Max(step, length / 20);
            _settingSliders = false;

            UpdateTrimTexts();
            UiMotion.FadeIn(ClipStage);
            ScheduleFrame(job.Start, isEnd: false, immediate: true);
        }

        private void UpdateClipUi()
        {
            bool has = CurrentVideo != null;
            ClipStage.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            ClipEmptyState.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
            TrimPanel.IsEnabled = has && !_isRunning;
            TrimPanel.Opacity = has ? 1 : 0.5;
        }

        // =================================================================
        //  Video mode: the trim bar and frame previews
        // =================================================================

        /// <summary>The timeline keeps the handles at least a tenth of a second apart (pushing the other one), so this only reacts.</summary>
        private void Timeline_SelectionChanged(bool endMoved)
        {
            if (!_viewConstructed || _settingSliders || CurrentVideoJob is not { Info: not null } job) return;
            job.Start = TrimTimeline.Start;
            job.End = TrimTimeline.End;
            job.Describe();
            UpdateTrimTexts();
            ScheduleFrame(endMoved ? TrimTimeline.End : TrimTimeline.Start, isEnd: endMoved);
            AfterPlanChanged();
        }

        private void BtnZoomIn_Click(object sender, RoutedEventArgs e) => TrimTimeline.ZoomIn();

        private void BtnZoomOut_Click(object sender, RoutedEventArgs e) => TrimTimeline.ZoomOut();

        private void BtnZoomSelection_Click(object sender, RoutedEventArgs e) => TrimTimeline.ZoomToSelection();

        private void BtnZoomReset_Click(object sender, RoutedEventArgs e) => TrimTimeline.ZoomReset();

        private void UpdateZoomText() =>
            TxtZoom.Text = string.Create(CultureInfo.InvariantCulture, $"{TrimTimeline.ZoomFactor:0.#}×");

        private void UpdateTrimTexts()
        {
            TxtStartTime.Text = GifText.FormatPrecise(TrimTimeline.Start);
            TxtEndTime.Text = GifText.FormatPrecise(TrimTimeline.End);
            TxtTrimLength.Text = string.Format(CultureInfo.CurrentCulture, TryFindResource("Str_GifMaker_TrimLength") as string ?? "Length {0}", GifText.FormatPrecise(TrimTimeline.End - TrimTimeline.Start));
        }

        /// <summary>Shows the frame under the slider that moved, ~140 ms after it stops (a newer move replaces an older grab).</summary>
        private void ScheduleFrame(double seconds, bool isEnd, bool immediate = false)
        {
            _frameAt = seconds;
            _frameIsEnd = isEnd;
            _frameTimer.Stop();
            if (immediate) _ = GrabFrameAsync();
            else _frameTimer.Start();
        }

        private async Task GrabFrameAsync()
        {
            if (CurrentVideo == null) return;
            _frameCts?.Cancel();
            var cts = _frameCts = new CancellationTokenSource();
            var video = CurrentVideo;
            // The very last frame of a file often can't be decoded: step back a little at the end.
            double at = _frameIsEnd ? Math.Max(0, _frameAt - 0.05) : _frameAt;
            bool isEnd = _frameIsEnd;
            FrameLoading.Visibility = Visibility.Visible;
            try
            {
                var png = await GifMakerManager.GrabFrameAsync(video.FullPath, at, 640, cts.Token);
                if (cts.IsCancellationRequested || !ReferenceEquals(video, CurrentVideo)) return;
                var image = GifMakerManager.ToBitmap(png);
                if (image != null) _stillFrame = image;
                _stillLabel = (isEnd ? "End · " : "Start · ") + GifText.FormatPrecise(_frameAt);
                if (_loopAnimator == null)   // a playing loop keeps the stage
                {
                    if (image != null) ImgFrame.Source = image;
                    TxtFrameLabel.Text = _stillLabel;
                }
            }
            catch (OperationCanceledException)
            {
                // a newer grab took over
            }
            catch (Exception ex)
            {
                Log.Info($"GIF Maker: frame grab failed: {ex.Message}");
            }
            finally
            {
                if (ReferenceEquals(_frameCts, cts) && _loopCts == null) FrameLoading.Visibility = Visibility.Collapsed;
            }
        }

        // ---- the selection, looping ----

        /// <summary>The loop depends on the video, the selection, the speed, the frame rate and the width - nothing else.</summary>
        private string LoopKey(GifOptions o)
        {
            var p = GifMakerManager.LoopPreviewOptions(o);
            return FormattableString.Invariant($"{CurrentVideo?.FullPath}|{p.StartSeconds:0.###}|{p.EndSeconds:0.###}|{p.Fps}|{p.MaxWidth}|{p.Speed:0.###}");
        }

        /// <summary>
        /// Called whenever something the loop may depend on changes. The old loop gives way to the still frame at
        /// once (the sliders move that), and a new loop is made when things have been still for a moment.
        /// </summary>
        private void ScheduleLoop()
        {
            _loopRenderTimer.Stop();
            if (!_loopEnabled || CurrentVideo == null || Mode != GifSourceMode.Video || GifMakerManager.MissingEngine() != null)
            {
                StopLoop();
                return;
            }
            if (_isRunning) return;

            var o = BuildOptions();
            if (GifMakerManager.Problem(o, CurrentVideo, 0) != null)
            {
                StopLoop();
                return;
            }
            if (LoopKey(o) == _loopKey && (_loopAnimator != null || _loopCts != null)) return;   // that loop is showing, or on its way

            StopLoop();
            _loopRenderTimer.Start();
        }

        private async Task RenderLoopAsync()
        {
            var video = CurrentVideo;
            if (video == null || _isRunning || !_loopEnabled) return;
            var o = BuildOptions();
            _loopCts?.Cancel();
            var cts = _loopCts = new CancellationTokenSource();
            _loopKey = LoopKey(o);
            FrameLoading.Visibility = Visibility.Visible;
            try
            {
                byte[]? bytes = await GifMakerManager.RenderLoopPreviewAsync(video, o, cts.Token);
                if (cts.IsCancellationRequested || !ReferenceEquals(video, CurrentVideo)) return;
                var animator = bytes == null ? null : GifAnimator.FromBytes(bytes);
                if (animator == null)
                {
                    _loopKey = null;
                    return;
                }

                var p = GifMakerManager.LoopPreviewOptions(o);
                _loopAnimator = animator;
                ImgFrame.Source = animator.Bitmap;
                TxtFrameLabel.Text = Loc.F("Str_GifMaker_MsgLoop", "Loop · {0} – {1}", GifText.FormatPrecise(p.StartSeconds), GifText.FormatPrecise(p.EndSeconds))
                                     + (p.EndSeconds < o.EndSeconds - 0.001 ? " " + Loc.F("Str_GifMaker_MsgLoopFirst", "(first {0:0} s)", GifMakerManager.LoopPreviewMaxSeconds) : "");
                _loopTimer.Interval = TimeSpan.FromMilliseconds(animator.CurrentDelay);
                _loopTimer.Start();
            }
            catch (OperationCanceledException)
            {
                // a newer selection took over
            }
            catch (Exception ex)
            {
                Log.Info($"GIF Maker: loop preview failed: {ex.Message}");
                if (ReferenceEquals(_loopCts, cts)) _loopKey = null;
            }
            finally
            {
                if (ReferenceEquals(_loopCts, cts))
                {
                    _loopCts = null;
                    FrameLoading.Visibility = Visibility.Collapsed;
                }
                cts.Dispose();
            }
        }

        /// <summary>Stops the loop (and one being made) and gives the stage back to the still frame.</summary>
        private void StopLoop()
        {
            _loopRenderTimer.Stop();
            _loopTimer.Stop();
            bool wasShowing = _loopAnimator != null;
            if (_loopCts != null)
            {
                _loopCts.Cancel();
                _loopCts = null;
                FrameLoading.Visibility = Visibility.Collapsed;
            }
            _loopAnimator = null;
            _loopKey = null;
            if (wasShowing)
            {
                ImgFrame.Source = _stillFrame;
                TxtFrameLabel.Text = _stillLabel;
            }
        }

        private void LoopTimer_Tick(object? sender, EventArgs e)
        {
            if (_loopAnimator == null)
            {
                _loopTimer.Stop();
                return;
            }
            _loopTimer.Interval = TimeSpan.FromMilliseconds(_loopAnimator.Advance());
        }

        private void BtnLoop_Click(object sender, RoutedEventArgs e)
        {
            _loopEnabled = !_loopEnabled;
            UpdateLoopButton();
            if (_loopEnabled) ScheduleLoop();
            else StopLoop();
        }

        private void UpdateLoopButton()
        {
            IconLoop.Kind = _loopEnabled ? PackIconKind.Repeat : PackIconKind.RepeatOff;
            BtnLoop.ToolTip = _loopEnabled
                ? "Looping the selected part. Click to show just the start and end frames."
                : "Loop the selected part of the video, as it will play in the GIF.";
        }
    }
}
