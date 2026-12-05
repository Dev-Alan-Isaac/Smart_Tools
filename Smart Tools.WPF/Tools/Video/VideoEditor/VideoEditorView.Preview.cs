using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MaterialDesignThemes.Wpf;

namespace Smart_Tools.WPF.Views
{
    // The preview: when paused, one still picture of the real result at the playhead (titles and transitions
    // included), made by ffmpeg; when playing, short low-resolution clips of the result, the next one made while
    // the current one plays.
    public partial class VideoEditorView
    {
        private const double ChunkSeconds = 6;

        private readonly DispatcherTimer _frameDelay = new() { Interval = TimeSpan.FromMilliseconds(110) };
        private readonly DispatcherTimer _busyDelay = new() { Interval = TimeSpan.FromMilliseconds(300) };
        private readonly DispatcherTimer _playClock = new() { Interval = TimeSpan.FromMilliseconds(40) };
        private CancellationTokenSource? _frameCts, _playCts;
        private int _frameRequest;

        private bool _playing;
        private double _chunkStart;
        private string? _chunkFile;
        private Task<string?>? _nextChunk;
        private double _nextChunkStart;
        private bool _waitingForNext;

        private void InitPreview()
        {
            _frameDelay.Tick += async (_, _) => { _frameDelay.Stop(); await RenderFrameNowAsync(); };
            _busyDelay.Tick += (_, _) => { _busyDelay.Stop(); StageBusy.Visibility = Visibility.Visible; };
            _playClock.Tick += PlayClock_Tick;
        }

        // =================================================================
        //  Still frame
        // =================================================================

        /// <summary>Asks for a new still picture at the playhead (a short delay so dragging does not start a render per pixel).</summary>
        private void RequestFrame()
        {
            if (!_ready || _playing) return;
            _frameDelay.Stop();
            _frameDelay.Start();
        }

        private void CancelFrame()
        {
            _frameDelay.Stop();
            _frameCts?.Cancel();
        }

        private async Task RenderFrameNowAsync()
        {
            _frameCts?.Cancel();
            int request = ++_frameRequest;
            if (_project.IsEmpty)
            {
                ImgFrame.Source = null;
                return;
            }
            var cts = new CancellationTokenSource();
            _frameCts = cts;
            var project = _project;
            var frame = Frame;
            double time = Math.Min(Timeline.Playhead, Math.Max(0, TimelineMath.Length(project) - 0.5 / Math.Max(1, frame.Fps)));
            _busyDelay.Start();
            string? file = null;
            try
            {
                file = await Task.Run(() => VideoEditorManager.RenderFrameAsync(project, frame, time, cts.Token), cts.Token);
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (request == _frameRequest) { _busyDelay.Stop(); StageBusy.Visibility = Visibility.Collapsed; }
            }
            if (file == null || request != _frameRequest || _playing)
            {
                VideoEditorManager.DeleteWork(file);
                return;
            }
            ImgFrame.Source = LoadImage(file);
            VideoEditorManager.DeleteWork(file);
        }

        /// <summary>Reads a picture fully into memory (so its file can be deleted at once).</summary>
        private static BitmapImage? LoadImage(string file)
        {
            try
            {
                var image = new BitmapImage();
                using (var stream = File.OpenRead(file))
                {
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = stream;
                    image.EndInit();
                }
                image.Freeze();
                return image;
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        // =================================================================
        //  Playback
        // =================================================================

        private void BtnPlay_Click(object sender, RoutedEventArgs e) => TogglePlay();

        private void TogglePlay()
        {
            if (_playing) { StopPlayback(); RequestFrame(); }
            else _ = StartPlaybackAsync();
        }

        private async Task StartPlaybackAsync()
        {
            if (_project.IsEmpty || _export != null) return;
            double length = TimelineMath.Length(_project);
            double start = Timeline.Playhead >= length - 0.05 ? 0 : Timeline.Playhead;
            Timeline.Playhead = start;
            CancelFrame();
            _playing = true;
            IconPlay.Kind = PackIconKind.Pause;
            _playCts = new CancellationTokenSource();
            var token = _playCts.Token;
            ShowBusy(true);
            string? first = await RenderChunkAsync(start, token);
            if (token.IsCancellationRequested) { VideoEditorManager.DeleteWork(first); return; }
            if (first == null)
            {
                StopPlayback();
                SetStatus(Loc.T("Str_VideoEditor_PreviewFailed", "The preview could not be made here. The export may still work; see the log for details."), "StatusWarningFg");
                return;
            }
            ShowBusy(false);
            PlayChunk(first, start);
        }

        private Task<string?> RenderChunkAsync(double start, CancellationToken token)
        {
            var project = _project;
            var frame = Frame;
            double seconds = Math.Min(ChunkSeconds, Math.Max(0.1, TimelineMath.Length(project) - start));
            return Task.Run(async () =>
            {
                try { return await VideoEditorManager.RenderChunkAsync(project, frame, start, seconds, token); }
                catch (OperationCanceledException) { return null; }
            });
        }

        private void PlayChunk(string file, double start)
        {
            string? old = _chunkFile;
            _chunkFile = file;
            _chunkStart = start;
            _waitingForNext = false;
            Player.Volume = SliderVolume.Value;
            Player.Source = new Uri(file);
            Player.Visibility = Visibility.Visible;
            Player.Play();
            _playClock.Start();

            // Start making the next piece right away (it is usually ready long before this one ends).
            double next = start + ChunkSeconds;
            if (next < TimelineMath.Length(_project) - 0.05 && _playCts != null)
            {
                _nextChunkStart = next;
                _nextChunk = RenderChunkAsync(next, _playCts.Token);
            }
            else
            {
                _nextChunk = null;
            }
            if (old != null) Dispatcher.BeginInvoke(() => VideoEditorManager.DeleteWork(old), DispatcherPriority.Background);
        }

        private void PlayClock_Tick(object? sender, EventArgs e)
        {
            if (!_playing || _waitingForNext) return;
            double t = _chunkStart + Player.Position.TotalSeconds;
            Timeline.Playhead = t;
            Timeline.Reveal(t);
            UpdateTime();
        }

        private void Player_MediaOpened(object sender, RoutedEventArgs e) => ImgFrame.Visibility = Visibility.Hidden;

        private async void Player_MediaEnded(object sender, RoutedEventArgs e)
        {
            if (!_playing) return;
            if (_nextChunk == null)
            {
                // The end of the project.
                StopPlayback();
                Timeline.Playhead = TimelineMath.Length(_project);
                UpdateTime();
                RequestFrame();
                return;
            }
            _waitingForNext = true;
            var task = _nextChunk;
            double start = _nextChunkStart;
            if (!task.IsCompleted) ShowBusy(true);
            string? file = await task;
            ShowBusy(false);
            if (!_playing) { VideoEditorManager.DeleteWork(file); return; }
            if (file == null) { StopPlayback(); RequestFrame(); return; }
            PlayChunk(file, start);
        }

        private void Player_MediaFailed(object sender, ExceptionRoutedEventArgs e)
        {
            Log.Info("Video Editor preview could not play: " + e.ErrorException?.Message);
            StopPlayback();
            SetStatus(Loc.T("Str_VideoEditor_PreviewFailed", "The preview could not be made here. The export may still work; see the log for details."), "StatusWarningFg");
        }

        private void StopPlayback()
        {
            if (!_playing && _chunkFile == null) return;
            _playing = false;
            _playClock.Stop();
            _playCts?.Cancel();
            _playCts = null;
            _nextChunk = null;
            _waitingForNext = false;
            Player.Stop();
            Player.Source = null;
            Player.Visibility = Visibility.Collapsed;
            ImgFrame.Visibility = Visibility.Visible;
            IconPlay.Kind = PackIconKind.Play;
            ShowBusy(false);
            if (_chunkFile is { } f)
            {
                _chunkFile = null;
                Dispatcher.BeginInvoke(() => VideoEditorManager.DeleteWork(f), DispatcherPriority.Background);
            }
        }

        private void ShowBusy(bool on)
        {
            _busyDelay.Stop();
            if (on) _busyDelay.Start();
            else StageBusy.Visibility = Visibility.Collapsed;
        }

        private void SliderVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (Player == null) return;
            Player.Volume = e.NewValue;
            _settings.PreviewVolume = e.NewValue;
            if (_ready) ScheduleSave();
        }

        // =================================================================
        //  Moving the playhead
        // =================================================================

        private void MovePlayhead(double t)
        {
            StopPlayback();
            Timeline.Playhead = Math.Clamp(t, 0, Math.Max(0, TimelineMath.Length(_project)));
            Timeline.Reveal(Timeline.Playhead);
            UpdateTime();
            RequestFrame();
        }

        private void StepFrames(int frames) => MovePlayhead(Timeline.Playhead + frames / Math.Max(1, Frame.Fps));

        /// <summary>Jumps to the previous (-1) or next (+1) clip edge.</summary>
        private void JumpEdit(int direction)
        {
            double t = Timeline.Playhead;
            var edges = TimelineMath.Edges(_project).Append(TimelineMath.Length(_project)).Distinct().OrderBy(x => x).ToList();
            double? target = direction > 0 ? edges.FirstOrDefault(x => x > t + 0.01, double.NaN) : edges.LastOrDefault(x => x < t - 0.01, double.NaN);
            if (target is double d && !double.IsNaN(d)) MovePlayhead(d);
        }

        private void BtnPrevEdit_Click(object sender, RoutedEventArgs e) => JumpEdit(-1);
        private void BtnNextEdit_Click(object sender, RoutedEventArgs e) => JumpEdit(1);
        private void BtnFrameBack_Click(object sender, RoutedEventArgs e) => StepFrames(-1);
        private void BtnFrameNext_Click(object sender, RoutedEventArgs e) => StepFrames(1);

        private void UpdateTime() => TxtTime.Text = $"{TimeText.Format(Timeline.Playhead)} / {TimeText.Format(TimelineMath.Length(_project))}";
    }
}
