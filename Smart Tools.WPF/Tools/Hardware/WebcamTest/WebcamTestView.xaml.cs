using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Models;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// Webcam test - UI only. Listing cameras and sizes and running the preview are in <see cref="WebcamTestManager"/>
    /// (the bundled FFmpeg); list parsing, brightness and settings are in WebcamTestManager.Logic.cs.
    /// </summary>
    public partial class WebcamTestView : UserControl
    {
        /// <summary>No picture after this long means the camera is on but blocked or busy.</summary>
        private static readonly TimeSpan NoPictureAfter = TimeSpan.FromSeconds(5);

        private readonly WebcamTestManager _manager = new();
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
        private readonly bool _viewConstructed;

        private WebcamTestSettings _settings = new();
        private WriteableBitmap? _bitmap;
        private byte[] _frame = Array.Empty<byte>();
        private long _lastFrame;
        private DateTime _startedAt;
        private int _listVersion;
        private bool _loadedOnce;
        private bool _applying;
        private int _askedFps = 30;
        private readonly FreezeWatch _freeze = new();
        private WebcamFrameMetrics? _lastMetrics;
        private double _stillSeconds;
        private readonly List<CheckRow> _rows = new();
        private readonly List<Border> _bars = new();

        public WebcamTestView()
        {
            InitializeComponent();
            _manager.Stopped += Manager_Stopped;
            _timer.Tick += Timer_Tick;
            BuildChecks();
            _viewConstructed = true;
        }

        /// <summary>Called from MainWindow.Window_Closing: stops the preview so the camera light goes off.</summary>
        public void CancelActiveRun()
        {
            _timer.Stop();
            SaveSettings();
            _manager.Dispose();
        }

        private string Str(string key) => TryFindResource(key) as string ?? key;

        // =================================================================
        //  Lifetime
        // =================================================================

        private async void Root_Loaded(object sender, RoutedEventArgs e)
        {
            if (_loadedOnce) return;
            _loadedOnce = true;
            _settings = WebcamTestManager.LoadSettings();
            _applying = true;
            ChkMirror.IsChecked = _settings.Mirror;
            MirrorTransform.ScaleX = _settings.Mirror ? -1 : 1;
            (_settings.Tab == "Checks" ? RadioTabChecks : RadioTabLive).IsChecked = true;
            _applying = false;
            ApplyTab();
            await LoadDevicesAsync();
        }

        /// <summary>Leaving the page turns the camera off, so it is never left on behind your back.</summary>
        private void Root_Unloaded(object sender, RoutedEventArgs e)
        {
            if (_manager.IsRunning) StopTest();
        }

        private async void BtnRefreshDevices_Click(object sender, RoutedEventArgs e)
        {
            UiMotion.Pop(IconRefresh, 0.6);
            if (_manager.IsRunning) StopTest();
            await LoadDevicesAsync();
        }

        private async Task LoadDevicesAsync()
        {
            if (!FfmpegLocator.IsAvailable)
            {
                ShowHint(Str("Str_WebcamTest_NoFfmpeg"), error: true);
                BtnStart.IsEnabled = false;
                return;
            }

            int version = ++_listVersion;
            ShowHint(Str("Str_WebcamTest_Looking"), error: false);
            var devices = await WebcamTestManager.ListDevicesAsync();
            if (version != _listVersion) return;   // a newer look is under way

            _applying = true;
            try
            {
                DeviceCombo.ItemsSource = devices;
                DeviceCombo.SelectedItem = WebcamTestManager.PreferredDevice(devices, _settings.DeviceName);
            }
            finally
            {
                _applying = false;
            }

            ShowHint(devices.Count == 0 ? Str("Str_WebcamTest_NoDevice") : "", error: true);
            BtnStart.IsEnabled = devices.Count > 0;
            await LoadModesAsync();
        }

        private async Task LoadModesAsync()
        {
            if (DeviceCombo.SelectedItem is not WebcamDevice device)
            {
                ModeCombo.ItemsSource = null;
                return;
            }

            int version = ++_listVersion;
            var modes = await WebcamTestManager.ListModesAsync(device);
            if (version != _listVersion) return;
            if (modes.Count == 0) modes.Add(WebcamTestManager.DefaultMode);

            _applying = true;
            try
            {
                ModeCombo.ItemsSource = modes;
                ModeCombo.SelectedItem = WebcamTestManager.PreferredMode(modes, _settings.ModeKey);
            }
            finally
            {
                _applying = false;
            }
            var top = modes[0];
            ShowHint(string.Format(CultureInfo.CurrentCulture, Str("Str_WebcamTest_Offers"), modes.Count, top.Width, top.Height, top.Fps), error: false);
        }

        private async void DeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_viewConstructed || _applying) return;
            SaveSettings();
            bool wasRunning = _manager.IsRunning;
            if (wasRunning) StopTest();
            await LoadModesAsync();
            if (wasRunning) StartTest();
        }

        private void ModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_viewConstructed || _applying) return;
            SaveSettings();
            if (_manager.IsRunning)
            {
                StopTest();
                StartTest();
            }
        }

        private void ChkMirror_Changed(object sender, RoutedEventArgs e)
        {
            if (!_viewConstructed || _applying) return;
            MirrorTransform.ScaleX = ChkMirror.IsChecked == true ? -1 : 1;
            SaveSettings();
        }

        private void SaveSettings()
        {
            if (!_loadedOnce) return;
            _settings.Mirror = ChkMirror.IsChecked == true;
            _settings.Tab = RadioTabChecks.IsChecked == true ? "Checks" : "Live";
            if (DeviceCombo.SelectedItem is WebcamDevice device) _settings.DeviceName = device.Name;
            if (ModeCombo.SelectedItem is WebcamMode mode) _settings.ModeKey = mode.Key;
            WebcamTestManager.SaveSettings(_settings);
        }

        private void ShowHint(string text, bool error)
        {
            TxtDeviceHint.Text = text;
            TxtDeviceHint.SetResourceReference(TextBlock.ForegroundProperty, error ? "StatusErrorFg" : "TextSecondary");
        }

        // =================================================================
        //  The preview
        // =================================================================

        private void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            if (_manager.IsRunning) StopTest();
            else StartTest();
        }

        private void StartTest()
        {
            if (DeviceCombo.SelectedItem is not WebcamDevice device) return;
            var mode = ModeCombo.SelectedItem as WebcamMode ?? WebcamTestManager.DefaultMode;
            try
            {
                _manager.Start(device, mode);
            }
            catch (Exception ex) when (ex is InvalidOperationException or FileNotFoundException)
            {
                ShowVerdict(string.Format(CultureInfo.CurrentCulture, Str("Str_WebcamTest_StartFailed"), ex.Message), error: true);
                return;
            }

            _bitmap = new WriteableBitmap(_manager.Width, _manager.Height, 96, 96, PixelFormats.Bgr24, null);
            _frame = new byte[_manager.Width * _manager.Height * 3];
            _lastFrame = 0;
            _startedAt = DateTime.Now;
            Preview.Source = _bitmap;
            EmptyPanel.Visibility = Visibility.Collapsed;
            PanelPrivacy.Visibility = Visibility.Collapsed;
            LiveDot.Opacity = 1;
            TxtStart.Text = Str("Str_WebcamTest_Stop");
            IconStart.Kind = MaterialDesignThemes.Wpf.PackIconKind.Stop;
            _askedFps = mode.Fps;
            _freeze.Reset();
            _lastMetrics = null;
            _stillSeconds = 0;
            TxtResolution.Text = $"{_manager.Width} × {_manager.Height}";
            ShowVerdict(Str("Str_WebcamTest_Starting"), error: false);
            _timer.Start();
        }

        private void StopTest()
        {
            _timer.Stop();
            _manager.Stop();
            ResetUi();
            ShowVerdict(Str("Str_WebcamTest_Ready"), error: false);
        }

        private void ResetUi()
        {
            Preview.Source = null;
            _bitmap = null;
            EmptyPanel.Visibility = Visibility.Visible;
            LiveDot.Opacity = 0.25;
            TxtStart.Text = Str("Str_WebcamTest_Start");
            IconStart.Kind = MaterialDesignThemes.Wpf.PackIconKind.Webcam;
            BtnSnapshot.IsEnabled = false;
            TxtResolution.Text = TxtFps.Text = TxtBrightness.Text = TxtSharp.Text = "—";
            ResetChecks();
        }

        private void Manager_Stopped(string reason)
        {
            _timer.Stop();
            ResetUi();
            ShowVerdict(string.Format(CultureInfo.CurrentCulture, Str("Str_WebcamTest_Stopped"), reason), error: true);
        }

        private void Timer_Tick(object? sender, EventArgs e)
        {
            if (_bitmap == null) return;
            if (_manager.TryGetFrame(_frame, ref _lastFrame))
                _bitmap.WritePixels(new Int32Rect(0, 0, _bitmap.PixelWidth, _bitmap.PixelHeight), _frame, _bitmap.PixelWidth * 3, 0);

            var stats = _manager.Stats();
            if (stats.Frames == 0)
            {
                if (DateTime.Now - _startedAt >= NoPictureAfter)
                {
                    ShowVerdict(Str("Str_WebcamTest_V_NoPicture"), error: true);
                    PanelPrivacy.Visibility = Visibility.Visible;
                }
                return;
            }

            PanelPrivacy.Visibility = Visibility.Collapsed;
            BtnSnapshot.IsEnabled = true;
            TxtFps.Text = stats.Fps <= 0 ? "—" : stats.Fps.ToString("0", CultureInfo.CurrentCulture);
            TxtBrightness.Text = string.Format(CultureInfo.CurrentCulture, "{0:0}%", stats.BrightnessPercent);
            var brightness = WebcamTestManager.JudgeBrightness(stats.BrightnessPercent);
            ShowVerdict(Str("Str_WebcamTest_V_" + brightness), error: brightness != WebcamBrightness.Good);
            UpdateChecks(stats);
        }

        // =================================================================
        //  Tabs
        // =================================================================

        private void Tab_Checked(object sender, RoutedEventArgs e)
        {
            if (!_viewConstructed || _applying) return;
            ApplyTab();
            SaveSettings();
        }

        private void ApplyTab()
        {
            bool checks = RadioTabChecks.IsChecked == true;
            PanelLive.Visibility = checks ? Visibility.Collapsed : Visibility.Visible;
            PanelChecks.Visibility = checks ? Visibility.Visible : Visibility.Collapsed;
            TxtGuide.Text = Str(checks ? "Str_WebcamTest_GuideChecks" : "Str_WebcamTest_GuideLive");
            UiMotion.FadeIn(checks ? PanelChecks : PanelLive);
        }

        // =================================================================
        //  Checks: one row per thing that can be wrong
        // =================================================================

        private sealed class CheckRow
        {
            public required string Key;
            public required Border Badge;
            public required MaterialDesignThemes.Wpf.PackIcon Icon, Status;
            public required TextBlock Value, Detail;
            public WebcamTone Tone;
        }

        private void BuildChecks()
        {
            foreach (var (key, icon) in new[]
            {
                ("Picture", MaterialDesignThemes.Wpf.PackIconKind.ImageOutline),
                ("Rate", MaterialDesignThemes.Wpf.PackIconKind.Speedometer),
                ("Steady", MaterialDesignThemes.Wpf.PackIconKind.Pulse),
                ("Exposure", MaterialDesignThemes.Wpf.PackIconKind.BrightnessMedium),
                ("Focus", MaterialDesignThemes.Wpf.PackIconKind.ImageFilterCenterFocus),
                ("Colors", MaterialDesignThemes.Wpf.PackIconKind.PaletteOutline),
                ("Alive", MaterialDesignThemes.Wpf.PackIconKind.MotionPlayOutline),
            })
            {
                var iconControl = new MaterialDesignThemes.Wpf.PackIcon { Kind = icon, Width = 16, Height = 16, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var badge = new Border { Width = 30, Height = 30, Margin = new Thickness(0, 0, 12, 0), CornerRadius = new CornerRadius(9), VerticalAlignment = VerticalAlignment.Top, Child = iconControl };
                var title = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold };
                title.SetResourceReference(TextBlock.TextProperty, "Str_WebcamTest_Chk" + key);
                title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                var detail = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
                detail.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                var value = new TextBlock { FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                value.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                var status = new MaterialDesignThemes.Wpf.PackIcon { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };

                var left = new StackPanel();
                left.Children.Add(title);
                left.Children.Add(detail);
                var right = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 4, 0, 0) };
                right.Children.Add(value);
                right.Children.Add(status);

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(left, 1);
                Grid.SetColumn(right, 2);
                grid.Children.Add(badge);
                grid.Children.Add(left);
                grid.Children.Add(right);

                var card = new Border { Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(10), Child = grid };
                card.SetResourceReference(Border.BackgroundProperty, "RowBg");
                CheckRows.Children.Add(card);
                _rows.Add(new CheckRow { Key = key, Badge = badge, Icon = iconControl, Status = status, Value = value, Detail = detail });
            }

            for (int i = 0; i < WebcamChecks.HistogramBins; i++)
            {
                var bar = new Border { Margin = new Thickness(1, 0, 1, 0), VerticalAlignment = VerticalAlignment.Bottom, Height = 1, CornerRadius = new CornerRadius(2) };
                bar.SetResourceReference(Border.BackgroundProperty, "AccentColor");
                _bars.Add(bar);
                HistogramBars.Children.Add(bar);
            }
            ResetChecks();
        }

        private void SetRow(string key, WebcamTone tone, string value, string detail)
        {
            var row = _rows.First(r => r.Key == key);
            row.Value.Text = value;
            row.Detail.Text = detail;
            if (row.Tone == tone && row.Status.Kind != 0) return;
            row.Tone = tone;
            (string bg, string fg, MaterialDesignThemes.Wpf.PackIconKind icon) = tone switch
            {
                WebcamTone.Good => ("StatusSuccessBg", "StatusSuccessFg", MaterialDesignThemes.Wpf.PackIconKind.CheckCircleOutline),
                WebcamTone.Warn => ("StatusWarningBg", "StatusWarningFg", MaterialDesignThemes.Wpf.PackIconKind.AlertOutline),
                WebcamTone.Bad => ("StatusErrorBg", "StatusErrorFg", MaterialDesignThemes.Wpf.PackIconKind.CloseCircleOutline),
                _ => ("AccentColorSubtle", "TextSecondary", MaterialDesignThemes.Wpf.PackIconKind.MinusCircleOutline),
            };
            row.Badge.SetResourceReference(Border.BackgroundProperty, bg);
            row.Icon.SetResourceReference(MaterialDesignThemes.Wpf.PackIcon.ForegroundProperty, fg);
            row.Status.SetResourceReference(MaterialDesignThemes.Wpf.PackIcon.ForegroundProperty, fg);
            row.Status.Kind = icon;
        }

        private void ResetChecks()
        {
            foreach (var row in _rows) SetRow(row.Key, WebcamTone.None, "—", Str("Str_WebcamTest_D_" + row.Key + "None"));
            foreach (var bar in _bars) bar.Height = 1;
            TxtScore.Text = Str("Str_WebcamTest_ScoreNone");
            TxtSharp.Text = "—";
        }

        private void UpdateChecks(WebcamStats stats)
        {
            var (metrics, arrivals, now) = _manager.Checks();
            if (metrics == null) return;

            if (!ReferenceEquals(metrics, _lastMetrics))
            {
                _lastMetrics = metrics;
                _stillSeconds = _freeze.Update(now, metrics.Motion);
            }
            var culture = CultureInfo.CurrentCulture;

            // Live tab: the sharpness tile (the other numbers come from Timer_Tick)
            TxtSharp.Text = metrics.Sharpness.ToString("0", culture);

            if (PanelChecks.Visibility != Visibility.Visible) return;

            SetRow("Picture", WebcamTone.Good, string.Format(culture, Str("Str_WebcamTest_FramesValue"), stats.Frames), Str("Str_WebcamTest_D_PictureGood"));

            double fps = WebcamChecks.AnalyzeTiming(arrivals)?.AverageFps ?? stats.Fps;
            var rate = WebcamChecks.JudgeRate(fps, _askedFps);
            SetRow("Rate", rate, fps <= 0 ? "—" : fps.ToString("0.#", culture) + " fps",
                rate == WebcamTone.None ? Str("Str_WebcamTest_D_RateNone") : string.Format(culture, Str("Str_WebcamTest_D_Rate" + rate), _askedFps));

            var timing = WebcamChecks.AnalyzeTiming(arrivals);
            var steady = WebcamChecks.JudgeSteadiness(timing);
            SetRow("Steady", steady, timing == null ? "—" : string.Format(culture, Str("Str_WebcamTest_SteadyValue"), timing.Dropped, timing.JitterMs),
                steady == WebcamTone.None ? Str("Str_WebcamTest_D_SteadyNone") : Str("Str_WebcamTest_D_Steady" + steady));

            var (exposure, exposureTone) = WebcamChecks.JudgeExposure(metrics);
            SetRow("Exposure", exposureTone, metrics.Brightness.ToString("0", culture) + "%", Str("Str_WebcamTest_D_Exposure" + exposure));

            var focus = WebcamChecks.JudgeSharpness(metrics.Sharpness);
            SetRow("Focus", focus, metrics.Sharpness.ToString("0", culture), Str("Str_WebcamTest_D_Focus" + focus));

            var (colorKey, colorTone) = WebcamChecks.JudgeColor(metrics.Red, metrics.Green, metrics.Blue);
            SetRow("Colors", colorTone, colorTone == WebcamTone.None ? "—" : Str("Str_WebcamTest_Color" + colorKey),
                colorTone == WebcamTone.None ? Str("Str_WebcamTest_D_ColorsNone")
                : colorTone == WebcamTone.Good ? Str("Str_WebcamTest_D_ColorsGood")
                : string.Format(culture, Str("Str_WebcamTest_D_ColorsWarn"), Str("Str_WebcamTest_Color" + colorKey).ToLower(culture)));

            bool still = _stillSeconds >= 5;
            SetRow("Alive", still ? WebcamTone.Warn : WebcamTone.Good,
                still ? string.Format(culture, Str("Str_WebcamTest_StillValue"), _stillSeconds) : Str("Str_WebcamTest_Changing"),
                still ? string.Format(culture, Str("Str_WebcamTest_D_AliveWarn"), _stillSeconds) : Str("Str_WebcamTest_D_AliveGood"));

            int good = _rows.Count(r => r.Tone == WebcamTone.Good), judged = _rows.Count(r => r.Tone != WebcamTone.None);
            TxtScore.Text = string.Format(culture, Str("Str_WebcamTest_Score"), good, judged);
            bool allGood = good == judged;
            PillScore.SetResourceReference(Border.BackgroundProperty, allGood ? "StatusSuccessBg" : "StatusWarningBg");
            TxtScore.SetResourceReference(TextBlock.ForegroundProperty, allGood ? "StatusSuccessFg" : "StatusWarningFg");
            IconScore.SetResourceReference(MaterialDesignThemes.Wpf.PackIcon.ForegroundProperty, allGood ? "StatusSuccessFg" : "StatusWarningFg");

            int max = Math.Max(1, metrics.Histogram.Max());
            for (int i = 0; i < _bars.Count; i++) _bars[i].Height = Math.Max(1, metrics.Histogram[i] * 66.0 / max);
        }

        private void ShowVerdict(string text, bool error)
        {
            if (TxtVerdict.Text != text) TxtVerdict.Text = text;
            TxtVerdict.SetResourceReference(TextBlock.ForegroundProperty, error ? "StatusErrorFg" : "TextSecondary");
        }

        private void BtnOpenPrivacy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("ms-settings:privacy-webcam") { UseShellExecute = true });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                // No Settings app to open; the hint text already says where to look.
            }
        }

        // =================================================================
        //  Snapshot
        // =================================================================

        private void BtnSnapshot_Click(object sender, RoutedEventArgs e)
        {
            if (_bitmap == null) return;
            var dialog = new SaveFileDialog
            {
                Title = Str("Str_WebcamTest_Snapshot"),
                Filter = "PNG (*.png)|*.png|JPEG (*.jpg)|*.jpg",
                FileName = $"Webcam {DateTime.Now:yyyy-MM-dd HH-mm-ss}",
                AddExtension = true,
                DefaultExt = ".png",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            };
            if (dialog.ShowDialog() != true) return;

            BitmapEncoder encoder = Path.GetExtension(dialog.FileName).ToLowerInvariant() is ".jpg" or ".jpeg"
                ? new JpegBitmapEncoder { QualityLevel = 92 }
                : new PngBitmapEncoder();
            try
            {
                // The picture as the camera sees it, not mirrored.
                encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(
                    _bitmap.PixelWidth, _bitmap.PixelHeight, 96, 96, PixelFormats.Bgr24, null, _frame, _bitmap.PixelWidth * 3)));
                using var stream = new FileStream(dialog.FileName, FileMode.Create, FileAccess.Write);
                encoder.Save(stream);
                ShowVerdict(string.Format(CultureInfo.CurrentCulture, Str("Str_WebcamTest_SnapshotSaved"), Path.GetFileName(dialog.FileName)), error: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowVerdict(string.Format(CultureInfo.CurrentCulture, Str("Str_WebcamTest_SnapshotFailed"), ex.Message), error: true);
            }
        }
    }
}
