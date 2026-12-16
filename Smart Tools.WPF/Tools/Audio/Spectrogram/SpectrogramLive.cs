using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using Smart_Tools.WPF.Views;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;

namespace Smart_Tools.WPF.Controls
{
    /// <summary>
    /// Plays an audio or video file inside the tool while its spectrogram scrolls in real time, drawn by the same engine as the
    /// microphone test and in the colours chosen for the tool. The sound is read once into a temporary file (mono, 44.1 kHz);
    /// each frame looks at the part of it that is being played now.
    /// </summary>
    public static class SpectrogramLive
    {
        private const int SampleRate = 44100;
        private const double FrameSeconds = 1 / 30.0;

        public static void Show(Window? owner, string path, SpectrogramColorScheme scheme)
        {
            string folder = Path.Combine(Path.GetTempPath(), "Smart Tools", "spectrogram-live");
            string raw = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".f32");
            var cts = new CancellationTokenSource();
            FileStream? samples = null;
            Action? stopFrames = null;

            AppModal.Present(owner, close =>
            {
                var stack = new StackPanel();

                var head = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                head.ColumnDefinitions.Add(new ColumnDefinition());
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var title = AppModal.Heading(Path.GetFileName(path), 0);
                head.Children.Add(title);
                var x = new Button { Width = 30, Height = 30, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Top, ToolTip = AppModal.Text("Str_Common_Close", "Close"), Content = new PackIcon { Kind = PackIconKind.Close, Width = 16, Height = 16 } };
                x.SetResourceReference(FrameworkElement.StyleProperty, "IconButtonStyle");
                x.Click += (_, _) => close();
                Grid.SetColumn(x, 1);
                head.Children.Add(x);
                stack.Children.Add(head);

                var status = new TextBlock { FontSize = 12, Margin = new Thickness(0, 0, 0, 10), Text = AppModal.Text("Str_Spectrogram_LivePreparing", "Getting the sound ready...") };
                status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                stack.Children.Add(status);

                // The picture of a video (hidden for sound only).
                var media = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual, Volume = 1, Stretch = Stretch.Uniform };
                var videoFrame = new Border { Background = System.Windows.Media.Brushes.Black, CornerRadius = new CornerRadius(10), Height = 230, Margin = new Thickness(0, 0, 0, 10), ClipToBounds = true, Visibility = Visibility.Collapsed, Child = media };
                stack.Children.Add(videoFrame);

                var spectrogram = new LiveSpectrogram { Scheme = scheme };
                stack.Children.Add(new Border { CornerRadius = new CornerRadius(10), Height = 260, ClipToBounds = true, Child = spectrogram });

                var bar = new Grid { Margin = new Thickness(0, 12, 0, 0) };
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                bar.ColumnDefinitions.Add(new ColumnDefinition());
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var play = new Button { Width = 36, Height = 36, Padding = new Thickness(0), IsEnabled = false, Content = new PackIcon { Kind = PackIconKind.Play, Width = 20, Height = 20 } };
                play.SetResourceReference(FrameworkElement.StyleProperty, "AccentPrimaryButtonStyle");
                var seek = new Slider { Minimum = 0, Maximum = 1, Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, IsEnabled = false };
                Grid.SetColumn(seek, 1);
                var time = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, FontWeight = FontWeights.SemiBold, MinWidth = 90, TextAlignment = TextAlignment.Right };
                time.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                Grid.SetColumn(time, 2);
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var volIcon = new PackIcon { Kind = PackIconKind.VolumeHigh, Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 6, 0) };
                volIcon.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextSecondary");
                var volume = new Slider { Minimum = 0, Maximum = 1, Value = 1, Width = 100, VerticalAlignment = VerticalAlignment.Center, ToolTip = AppModal.Text("Str_Spectrogram_Volume", "Volume"), LargeChange = 0.1, SmallChange = 0.05 };
                volume.ValueChanged += (_, e) =>
                {
                    media.Volume = e.NewValue;
                    volIcon.Kind = e.NewValue <= 0 ? PackIconKind.VolumeOff : e.NewValue < 0.4 ? PackIconKind.VolumeLow : e.NewValue < 0.75 ? PackIconKind.VolumeMedium : PackIconKind.VolumeHigh;
                };
                var volPanel = new StackPanel { Orientation = Orientation.Horizontal };
                volPanel.Children.Add(volIcon);
                volPanel.Children.Add(volume);
                Grid.SetColumn(volPanel, 3);
                bar.Children.Add(play);
                bar.Children.Add(seek);
                bar.Children.Add(time);
                bar.Children.Add(volPanel);
                stack.Children.Add(bar);

                double total = 0;
                bool playing = false, dragging = false, ready = false;
                var plot = new double[MicFrequencyAxis.Points];
                var window = new float[MicAnalysis.FftSize];
                var bytes = new byte[MicAnalysis.FftSize * 4];
                var clock = Stopwatch.StartNew();

                string Clock(double s) => TimeSpan.FromSeconds(Math.Max(0, s)).ToString(s >= 3600 ? @"h\:mm\:ss" : @"m\:ss");
                void ShowTime() => time.Text = $"{Clock(media.Position.TotalSeconds)} / {Clock(total)}";

                void Frame(object? s, EventArgs e)
                {
                    if (!ready) return;
                    double elapsed = clock.Elapsed.TotalSeconds;
                    if (elapsed < FrameSeconds * 0.9) return;
                    clock.Restart();
                    if (!dragging) { seek.Value = Math.Min(media.Position.TotalSeconds, seek.Maximum); }
                    ShowTime();
                    if (!playing) return;
                    long end = (long)(media.Position.TotalSeconds * SampleRate);
                    long start = Math.Max(0, end - MicAnalysis.FftSize);
                    if (samples == null || start * 4 >= samples.Length) return;
                    samples.Position = start * 4;
                    int got = samples.Read(bytes, 0, bytes.Length);
                    Array.Clear(window);
                    Buffer.BlockCopy(bytes, 0, window, 0, got);
                    var db = MicAnalysis.SpectrumDb(window);
                    MicFrequencyAxis.Sample(db, SampleRate, plot);
                    for (int i = Math.Max(1, (int)Math.Round(Math.Min(elapsed, 0.1) / FrameSeconds)); i > 0; i--) spectrogram.Add(plot);
                }
                CompositionTarget.Rendering += Frame;
                stopFrames = () =>
                {
                    CompositionTarget.Rendering -= Frame;
                    media.Stop();
                    media.Close();
                };

                void SetPlaying(bool on)
                {
                    playing = on;
                    ((PackIcon)play.Content).Kind = on ? PackIconKind.Pause : PackIconKind.Play;
                    if (on) media.Play(); else media.Pause();
                }
                play.Click += (_, _) =>
                {
                    if (media.NaturalDuration.HasTimeSpan && media.Position >= media.NaturalDuration.TimeSpan - TimeSpan.FromMilliseconds(100)) media.Position = TimeSpan.Zero;
                    SetPlaying(!playing);
                };
                media.MediaEnded += (_, _) => SetPlaying(false);
                media.MediaOpened += (_, _) =>
                {
                    if (media.NaturalVideoHeight > 0) videoFrame.Visibility = Visibility.Visible;
                };
                seek.PreviewMouseLeftButtonDown += (_, _) => dragging = true;
                seek.PreviewMouseLeftButtonUp += (_, _) =>
                {
                    dragging = false;
                    media.Position = TimeSpan.FromSeconds(seek.Value);
                    spectrogram.Clear();
                };

                // Read the sound, then let it play.
                _ = Task.Run(async () =>
                {
                    try
                    {
                        Directory.CreateDirectory(folder);
                        total = Ffmpeg.ProbeDuration(path);
                        var args = new List<string> { "-nostdin", "-y", "-progress", "pipe:1", "-nostats", "-i", path, "-vn", "-ac", "1", "-ar", SampleRate.ToString(), "-f", "f32le", raw };
                        await Ffmpeg.RunAsync(args, total, p => { }, cts.Token);
                        string? play2 = MediaViewerManager.MakeSafeAlias(path) ?? path;
                        await stack.Dispatcher.InvokeAsync(() =>
                        {
                            samples = new FileStream(raw, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                            if (total <= 0) total = samples.Length / 4.0 / SampleRate;
                            seek.Maximum = Math.Max(1, total);
                            media.Source = new Uri(play2);
                            media.Position = TimeSpan.Zero;
                            status.Text = AppModal.Text("Str_Spectrogram_LiveReady", "The spectrogram is drawn as the sound goes.");
                            play.IsEnabled = seek.IsEnabled = true;
                            ready = true;
                            ShowTime();
                            SetPlaying(true);   // starts by itself as soon as the sound is ready
                        });
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex)
                    {
                        await stack.Dispatcher.InvokeAsync(() => status.Text = ex.Message);
                    }
                });

                AppModal.CancelOnEscape(stack, close);
                return (stack, play);
            }, 760, 1000, dismissOnOutsideClick: false);

            // The window was closed: stop the sound and clean up.
            cts.Cancel();
            stopFrames?.Invoke();
            samples?.Dispose();
            try { File.Delete(raw); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
