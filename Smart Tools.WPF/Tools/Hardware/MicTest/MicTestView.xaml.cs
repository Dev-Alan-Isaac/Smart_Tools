using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Models;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Border = System.Windows.Controls.Border;
using Clipboard = System.Windows.Clipboard;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using RadioButton = System.Windows.Controls.RadioButton;
using UserControl = System.Windows.Controls.UserControl;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// Microphone test - UI only. Capture, takes and playback are in <see cref="MicTestManager"/>, the
    /// frequency maths in <see cref="MicAnalysis"/> and <see cref="MicEqualizer"/>. The tuning tab is in
    /// MicTestView.Tuning.cs.
    /// </summary>
    public partial class MicTestView : UserControl
    {
        /// <summary>What the take being collected is for.</summary>
        private enum TakeUse { None, Record, Noise, EvenVoice, EvenPink }

        /// <summary>If nothing louder than this (dB) is heard for this long, suggest checking Windows' privacy setting.</summary>
        private static readonly TimeSpan SilentHintAfter = TimeSpan.FromSeconds(4);

        private const double NoiseSeconds = 5;
        private const double EvenSeconds = 8;

        private readonly MicTestManager _manager = new();
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
        private readonly float[] _samples = new float[MicAnalysis.FftSize];
        private readonly double[] _plot = new double[MicFrequencyAxis.Points];
        private readonly double[] _plotShown = new double[MicFrequencyAxis.Points];
        private readonly double[] _plotTuned = new double[MicFrequencyAxis.Points];
        private readonly Border[] _rangeFills = new Border[MicAnalysis.BandCount];
        private readonly Border[] _rangeHolds = new Border[MicAnalysis.BandCount];
        private readonly TextBlock[] _rangeValues = new TextBlock[MicAnalysis.BandCount];
        private readonly double[] _rangeShown = new double[MicAnalysis.BandCount];
        private readonly double[] _rangePeak = new double[MicAnalysis.BandCount];
        private readonly bool _viewConstructed;

        private MicTestSettings _settings = new();
        private MicTestPage _page;
        private TakeUse _takeUse;
        private float[]? _recording;
        private double _shownMeter;
        private double _peakMeter;
        private bool _loadedOnce;
        private bool _applying;
        private bool _restartAfterStop;

        // The spectrum page draws in step with the screen: a timer's uneven ticks made the graphs stutter.
        private const double FrameSeconds = 1.0 / 30;
        private readonly System.Diagnostics.Stopwatch _frameClock = new();
        private bool _framesHooked;
        private double _shownAt;
        private double _headlineAge;

        public MicTestView()
        {
            InitializeComponent();
            _manager.Stopped += Manager_Stopped;
            _manager.PlaybackEnded += () => PlaybackStopped();
            _timer.Tick += Timer_Tick;
            BuildRanges();
            BuildSliders();
            Array.Fill(_plotShown, MicAnalysis.FloorDb);
            _viewConstructed = true;
        }

        /// <summary>Called from MainWindow.Window_Closing: stops the test and lets go of the microphone.</summary>
        public void CancelActiveRun()
        {
            _timer.Stop();
            SaveSettings();
            _manager.Dispose();
        }

        private string Str(string key) => TryFindResource(key) as string ?? key;

        private string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, Str(key), args);

        private static string Db(double db) => string.Format(CultureInfo.CurrentCulture, "{0:0} dB", db);

        private string RangeName(int band) => Str("Str_AudioOut_Band" + band);

        // =================================================================
        //  Lifetime
        // =================================================================

        private void Root_Loaded(object sender, RoutedEventArgs e)
        {
            if (_loadedOnce) return;
            _loadedOnce = true;
            _settings = MicTestManager.LoadSettings();
            _applying = true;
            ChkHear.IsChecked = _settings.HearYourself;
            RadioLen3.IsChecked = _settings.RecordSeconds == 3;
            RadioLen10.IsChecked = _settings.RecordSeconds == 10;
            RadioLen5.IsChecked = _settings.RecordSeconds != 3 && _settings.RecordSeconds != 10;
            ApplyTuningSettings();
            _applying = false;

            RadioButton[] tabs = { TabLevel, TabRecord, TabNoise, TabRanges, TabSpectrum, TabTuning };
            _page = Enum.IsDefined(_settings.Page) ? _settings.Page : MicTestPage.Level;
            tabs[(int)_page].IsChecked = true;
            ShowPage();
            LoadDevices();
        }

        /// <summary>Leaving the page ends the test, so the microphone is never left open behind your back.</summary>
        private void Root_Unloaded(object sender, RoutedEventArgs e)
        {
            _manager.StopPlayback();
            PlaybackStopped();
            if (_manager.IsRunning) _manager.Stop();
            _timer.Stop();
        }

        // =================================================================
        //  Top card
        // =================================================================

        private void BtnRefreshDevices_Click(object sender, RoutedEventArgs e)
        {
            UiMotion.Pop(IconRefresh, 0.6);
            LoadDevices();
        }

        private void LoadDevices()
        {
            IReadOnlyList<MicRecorderDevice> devices;
            try
            {
                devices = MicRecorderManager.Devices();
            }
            catch (Exception ex) when (ex is DllNotFoundException or InvalidOperationException)
            {
                devices = Array.Empty<MicRecorderDevice>();
            }

            _applying = true;
            try
            {
                DeviceCombo.ItemsSource = devices;
                DeviceCombo.SelectedItem = MicRecorderManager.PreferredDevice(devices, _settings.DeviceName);
            }
            finally
            {
                _applying = false;
            }

            bool any = devices.Count > 0;
            ShowStatus(any ? Str("Str_MicTest_NotSaved") : Str("Str_MicTest_NoDevice"), error: !any);
            BtnStart.IsEnabled = any || _manager.IsRunning;
        }

        private void ShowStatus(string text, bool error)
        {
            TxtStatus.Text = text;
            TxtStatus.SetResourceReference(TextBlock.ForegroundProperty, error ? "StatusErrorFg" : "TextSecondary");
        }

        private void DeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_viewConstructed || _applying) return;
            SaveSettings();
            // A different microphone mid-test: restart on the new one.
            if (_manager.IsRunning && DeviceCombo.SelectedItem is MicRecorderDevice)
            {
                _restartAfterStop = true;
                _manager.Stop();
            }
        }

        private void ChkHear_Changed(object sender, RoutedEventArgs e)
        {
            if (!_viewConstructed || _applying) return;
            if (_manager.IsRunning) _manager.SetHear(ChkHear.IsChecked == true);
            SaveSettings();
        }

        private void SaveSettings()
        {
            if (!_loadedOnce) return;
            _settings.HearYourself = ChkHear.IsChecked == true;
            _settings.Page = _page;
            if (DeviceCombo.SelectedItem is MicRecorderDevice device) _settings.DeviceName = device.Name;
            MicTestManager.SaveSettings(_settings);
        }

        // =================================================================
        //  Tabs
        // =================================================================

        private void Tab_Checked(object sender, RoutedEventArgs e)
        {
            if (!_viewConstructed || !Enum.TryParse((string)((RadioButton)sender).Tag, out MicTestPage page)) return;
            _page = page;
            ShowPage();
            SaveSettings();
        }

        private void ShowPage()
        {
            static Visibility When(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
            StageLevel.Visibility = When(_page == MicTestPage.Level);
            StageRecord.Visibility = When(_page == MicTestPage.Record);
            StageNoise.Visibility = When(_page == MicTestPage.Noise);
            StageRanges.Visibility = When(_page == MicTestPage.Ranges);
            StageSpectrum.Visibility = When(_page == MicTestPage.Spectrum);
            StageTuning.Visibility = When(_page == MicTestPage.Tuning);
            BtnResetPeak.Visibility = When(_page is MicTestPage.Level or MicTestPage.Ranges);
            PanelRecord.Visibility = When(_page == MicTestPage.Record);
            ChkFreeze.Visibility = When(_page == MicTestPage.Spectrum);
            PanelTuning.Visibility = When(_page == MicTestPage.Tuning);

            TxtGuideTitle.Text = Str($"Str_MicTest_Guide_{_page}_Title");
            ShowGuide();
            ShowHeadline();
        }

        /// <summary>The words above the stage while nothing more precise is known.</summary>
        private void ShowHeadline()
        {
            TxtNowSub.Text = "";
            if (_page == MicTestPage.Level)
                Headline(Str(_manager.IsRunning ? "Str_MicTest_V_Waiting" : "Str_MicTest_Ready"));
            else
                Headline(Str($"Str_MicTest_Head_{_page}"));
        }

        private void Headline(string text, bool error = false)
        {
            if (TxtNow.Text != text) TxtNow.Text = text;
            TxtNow.SetResourceReference(TextBlock.ForegroundProperty, error ? "StatusErrorFg" : "TextPrimary");
        }

        // =================================================================
        //  The test
        // =================================================================

        private void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            if (_manager.IsRunning)
            {
                _manager.Stop();
                return;
            }
            StartTest();
        }

        private bool StartTest()
        {
            if (DeviceCombo.SelectedItem is not MicRecorderDevice device) return false;
            try
            {
                _manager.SetEqualizer(CurrentGains());
                _manager.Start(device, ChkHear.IsChecked == true);
            }
            catch (Exception ex) when (ex is NAudio.MmException or InvalidOperationException)
            {
                ShowStatus(Format("Str_MicTest_OpenFailed", ex.Message), error: true);
                PanelPrivacy.Visibility = Visibility.Visible;
                return false;
            }
            _shownMeter = 0;
            _peakMeter = 0;
            Array.Fill(_plotShown, MicAnalysis.FloorDb);
            Array.Clear(_rangePeak);
            Spectrogram.Clear();
            PanelPrivacy.Visibility = Visibility.Collapsed;
            ShowRunning(true);
            ShowStatus(Str("Str_MicTest_NotSaved"), error: false);
            ShowHeadline();
            _timer.Start();
            return true;
        }

        private void ShowRunning(bool running)
        {
            TxtStart.Text = Str(running ? "Str_MicTest_Stop" : "Str_MicTest_Start");
            IconStart.Kind = running ? MaterialDesignThemes.Wpf.PackIconKind.Stop : MaterialDesignThemes.Wpf.PackIconKind.Play;
            BtnResetPeak.IsEnabled = running;
            LiveDot.Opacity = running ? 1 : 0.25;
        }

        private void Manager_Stopped(string? error)
        {
            _timer.Stop();
            _manager.CancelTake();
            EndTake();
            ShowRunning(false);
            SetMeter(0, 0);
            TxtLive.Text = "-∞ dB";
            Spectrum.Show(null);
            foreach (var fill in _rangeFills) fill.Height = 0;
            if (_restartAfterStop)
            {
                _restartAfterStop = false;
                StartTest();
                return;
            }
            ShowHeadline();
            if (error != null) ShowStatus(Format("Str_MicTest_Stopped", error), error: true);
        }

        private void BtnResetPeak_Click(object sender, RoutedEventArgs e)
        {
            _manager.ResetPeak();
            _peakMeter = 0;
            Array.Clear(_rangePeak);
            PanelPrivacy.Visibility = Visibility.Collapsed;
        }

        private void BtnOpenPrivacy_Click(object sender, RoutedEventArgs e) => OpenSettings("ms-settings:privacy-microphone");

        private static void OpenSettings(string address)
        {
            try
            {
                Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                // No Settings app to open; the guide text already says where to look.
            }
        }

        // =================================================================
        //  Drawing
        // =================================================================

        private void Timer_Tick(object? sender, EventArgs e)
        {
            var s = _manager.Snapshot();
            double db = MicTestManager.ToDb(s.CurrentPercent);
            TxtLive.Text = db <= MicTestManager.FloorDb ? "-∞ dB" : Db(db);

            double target = MicRecorderManager.MeterPercent(s.CurrentPercent);
            _shownMeter = target >= _shownMeter ? target : Math.Max(target, _shownMeter - 4);   // rise at once, fall smoothly
            _peakMeter = MicRecorderManager.MeterPercent(s.PeakPercent);

            var verdict = MicTestManager.Judge(s);
            if (verdict == MicTestVerdict.Silent && s.Elapsed >= SilentHintAfter) PanelPrivacy.Visibility = Visibility.Visible;
            else if (verdict is not (MicTestVerdict.Silent or MicTestVerdict.Waiting)) PanelPrivacy.Visibility = Visibility.Collapsed;

            switch (_page)
            {
                case MicTestPage.Level:
                    SetMeter(_shownMeter, _peakMeter);
                    TxtPeak.Text = s.PeakPercent <= 0 ? "—" : Db(MicTestManager.ToDb(s.PeakPercent));
                    TxtQuietest.Text = s.QuietestPercent <= 0 ? "—" : Db(MicTestManager.ToDb(s.QuietestPercent));
                    TxtClipped.Text = s.ClippedBuffers.ToString(CultureInfo.CurrentCulture);
                    TxtTime.Text = $"{(int)s.Elapsed.TotalMinutes}:{s.Elapsed.Seconds:00}";
                    Headline(Str("Str_MicTest_V_" + verdict), verdict is MicTestVerdict.Silent or MicTestVerdict.Clipping or MicTestVerdict.TooLoud);
                    break;
                case MicTestPage.Ranges:
                    DrawRanges();
                    break;
                case MicTestPage.Spectrum:
                    HookFrames();
                    break;
            }

            if (_takeUse != TakeUse.None) FollowTake();
            if (!double.IsNaN(_manager.PlaybackSeconds)) Wave.SetPlayhead(_manager.PlaybackSeconds);
        }

        private void SetMeter(double percent, double peakPercent)
        {
            double level = Math.Clamp(percent / 100, 0, 1);
            string brush = percent >= 95 ? "StatusErrorFg" : percent >= 80 ? "StatusWarningFg" : "StatusSuccessFg";
            LevelScale.ScaleX = level;
            LevelFill.SetResourceReference(Border.BackgroundProperty, brush);

            // The disc lights with the voice, like the ears of the output test.
            Halo.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brush);
            Disc.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, level > 0.35 ? brush : "CardBorder");
            Halo.Opacity = level * 0.35;
            var scale = (ScaleTransform)Halo.RenderTransform;
            scale.ScaleX = scale.ScaleY = 1 + level * 0.3;

            PlacePeakMarker(peakPercent);
        }

        private void PlacePeakMarker(double peakPercent)
        {
            if (peakPercent <= 0 || MeterTrack.ActualWidth <= 0)
            {
                PeakMarker.Visibility = Visibility.Collapsed;
                return;
            }
            double x = Math.Clamp(peakPercent / 100 * MeterTrack.ActualWidth - PeakMarker.Width, 0, MeterTrack.ActualWidth);
            PeakMarker.Margin = new Thickness(x, 0, 0, 0);
            PeakMarker.Visibility = Visibility.Visible;
        }

        private void MeterTrack_SizeChanged(object sender, SizeChangedEventArgs e) => PlacePeakMarker(_peakMeter);

        // ---------------- Voice ranges ----------------

        private void BuildRanges()
        {
            for (int i = 0; i < MicAnalysis.BandCount; i++)
            {
                var cell = new Grid { Margin = new Thickness(3, 0, 3, 0) };
                cell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                cell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var track = new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true };
                track.SetResourceReference(Border.BackgroundProperty, "RowBg");
                var bars = new Grid();
                _rangeFills[i] = new Border { Height = 0, VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(8) };
                _rangeFills[i].SetResourceReference(Border.BackgroundProperty, "AccentColor");
                _rangeHolds[i] = new Border { Height = 3, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed };
                _rangeHolds[i].SetResourceReference(Border.BackgroundProperty, "TextPrimary");
                bars.Children.Add(_rangeFills[i]);
                bars.Children.Add(_rangeHolds[i]);
                track.Child = bars;
                cell.Children.Add(track);

                var labels = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
                var name = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
                name.SetResourceReference(TextBlock.TextProperty, "Str_AudioOut_Band" + i);
                name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                double hz = MicAnalysis.BandCentreHz(i);
                var sub = new TextBlock { FontSize = 10, TextAlignment = TextAlignment.Center, Text = HzText(hz) };
                sub.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                _rangeValues[i] = new TextBlock { FontSize = 10, TextAlignment = TextAlignment.Center, Text = "—" };
                _rangeValues[i].SetResourceReference(TextBlock.ForegroundProperty, "AccentColor");
                labels.Children.Add(name);
                labels.Children.Add(sub);
                labels.Children.Add(_rangeValues[i]);
                Grid.SetRow(labels, 1);
                cell.Children.Add(labels);
                StageRanges.Children.Add(cell);
            }
        }

        private static string HzText(double hz) => hz < 1000
            ? string.Format(CultureInfo.CurrentCulture, "{0:0} Hz", hz)
            : string.Format(CultureInfo.CurrentCulture, "{0:0.#} kHz", hz / 1000);

        private void DrawRanges()
        {
            _manager.CopyRecent(_samples);
            var bands = MicAnalysis.BandsDb(MicAnalysis.SpectrumDb(_samples), MicTestManager.SampleRate);
            int loudest = 0;
            for (int i = 0; i < bands.Length; i++)
            {
                if (bands[i] > bands[loudest]) loudest = i;
                double level = Math.Clamp((bands[i] + 80) / 70, 0, 1);   // -80 dB empty, -10 dB full
                _rangeShown[i] = level >= _rangeShown[i] ? level : Math.Max(level, _rangeShown[i] - 0.03);
                _rangePeak[i] = Math.Max(_rangePeak[i], level);

                double height = ((FrameworkElement)_rangeFills[i].Parent).ActualHeight;
                _rangeFills[i].Height = _rangeShown[i] * height;
                _rangeHolds[i].Margin = new Thickness(0, 0, 0, Math.Max(0, _rangePeak[i] * height - 3));
                _rangeHolds[i].Visibility = _rangePeak[i] > 0 ? Visibility.Visible : Visibility.Collapsed;
                _rangeValues[i].Text = bands[i] <= -80 ? "—" : Db(bands[i]);
            }

            bool heard = bands[loudest] > -55;
            Headline(heard ? Format("Str_MicTest_Hearing", RangeName(loudest)) : Str("Str_MicTest_Head_Ranges"));
        }

        // ---------------- Spectrum ----------------

        private void HookFrames()
        {
            if (_framesHooked) return;
            _framesHooked = true;
            _frameClock.Restart();
            CompositionTarget.Rendering += Frame_Rendering;
        }

        private void UnhookFrames()
        {
            if (!_framesHooked) return;
            _framesHooked = false;
            CompositionTarget.Rendering -= Frame_Rendering;
        }

        private void Frame_Rendering(object? sender, EventArgs e)
        {
            // Let go as soon as there is nothing live to show: a hooked frame event keeps WPF drawing all the time.
            if (!_timer.IsEnabled || _page != MicTestPage.Spectrum || !IsVisible)
            {
                UnhookFrames();
                return;
            }
            double elapsed = _frameClock.Elapsed.TotalSeconds;
            if (elapsed < FrameSeconds * 0.9) return;
            _frameClock.Restart();
            DrawSpectrum(Math.Min(elapsed, 0.1));
        }

        private void DrawSpectrum(double elapsed)
        {
            if (ChkFreeze.IsChecked == true) return;

            // Move through the sound at its own speed, about 35 ms behind the microphone, drifting back if the two clocks part.
            double rate = MicTestManager.SampleRate;
            long written = _manager.Written;
            _shownAt += elapsed * rate;
            _shownAt += (written - 0.035 * rate - _shownAt) * 0.05;
            if (_shownAt > written || written - _shownAt > 0.09 * rate) _shownAt = written - 0.035 * rate;
            _manager.CopyRecent(_samples, (long)_shownAt);
            var db = MicAnalysis.SpectrumDb(_samples);
            MicFrequencyAxis.Sample(db, MicTestManager.SampleRate, _plot);
            for (int i = 0; i < _plot.Length; i++)
                _plotShown[i] = Math.Max(_plot[i], _plotShown[i] - 55 * elapsed);

            var gains = CurrentGains();
            bool tuned = gains.Any(g => g != 0);
            if (tuned)
            {
                // The equalizer is linear: what it makes of this sound is the spectrum plus its curve.
                double preamp = MicEqualizer.PreampDb(gains);
                for (int i = 0; i < _plotTuned.Length; i++)
                    _plotTuned[i] = _plotShown[i] + preamp + _response[i];
            }
            Spectrum.Show(_plotShown, tuned ? _plotTuned : null);
            // One column per frame's worth of time, so it scrolls at one speed even when a frame comes late.
            for (int i = Math.Max(1, (int)Math.Round(elapsed / FrameSeconds)); i > 0; i--)
                Spectrogram.Add(_plot);

            _headlineAge += elapsed;
            if (_headlineAge < 0.1) return;   // words that change 30 times a second can't be read
            _headlineAge = 0;

            int best = 0;
            for (int i = 1; i < _plot.Length; i++)
                if (_plot[i] > _plot[best]) best = i;
            Headline(_plot[best] > -60
                ? Format("Str_MicTest_Loudest", HzText(MicFrequencyAxis.HzAt(best / (_plot.Length - 1.0))))
                : Str("Str_MicTest_Head_Spectrum"));
            TxtNowSub.Text = tuned ? Str("Str_MicTest_TunedLine") : "";
        }

        // =================================================================
        //  Takes: record and play, noise, even out
        // =================================================================

        private void Length_Checked(object sender, RoutedEventArgs e)
        {
            if (!_viewConstructed || _applying) return;
            _settings.RecordSeconds = int.Parse((string)((RadioButton)sender).Tag, CultureInfo.InvariantCulture);
            SaveSettings();
        }

        private void BtnRecord_Click(object sender, RoutedEventArgs e) => BeginTake(TakeUse.Record, _settings.RecordSeconds);

        private void BtnNoise_Click(object sender, RoutedEventArgs e) => BeginTake(TakeUse.Noise, NoiseSeconds);

        private void BeginTake(TakeUse use, double seconds)
        {
            _manager.StopPlayback();
            PlaybackStopped();
            if (!_manager.IsRunning && !StartTest()) return;
            _takeUse = use;
            _manager.BeginTake(seconds);
            BtnRecord.IsEnabled = BtnNoise.IsEnabled = BtnEvenVoice.IsEnabled = BtnEvenPink.IsEnabled = false;
            BarEven.Visibility = use is TakeUse.EvenVoice or TakeUse.EvenPink ? Visibility.Visible : Visibility.Collapsed;
            Headline(Str(use switch
            {
                TakeUse.Record => "Str_MicTest_Recording",
                TakeUse.Noise => "Str_MicTest_StayQuiet",
                TakeUse.EvenVoice => "Str_MicTest_KeepTalking",
                _ => "Str_MicTest_PlayPink",
            }));
        }

        private void EndTake()
        {
            _takeUse = TakeUse.None;
            BtnRecord.IsEnabled = BtnNoise.IsEnabled = BtnEvenVoice.IsEnabled = BtnEvenPink.IsEnabled = true;
            BarRecord.Value = BarNoise.Value = BarEven.Value = 0;
            BarEven.Visibility = Visibility.Collapsed;
        }

        private void FollowTake()
        {
            double progress = _manager.TakeProgress ?? 1;
            switch (_takeUse)
            {
                case TakeUse.Record: BarRecord.Value = progress; break;
                case TakeUse.Noise: BarNoise.Value = progress; break;
                default: BarEven.Value = progress; break;
            }

            var take = _manager.CollectTake();
            if (take == null) return;
            var use = _takeUse;
            EndTake();
            switch (use)
            {
                case TakeUse.Record: FinishRecording(take); break;
                case TakeUse.Noise: FinishNoise(take); break;
                default: FinishEvenOut(take, use == TakeUse.EvenVoice ? MicEqTarget.Voice : MicEqTarget.PinkNoise); break;
            }
        }

        private void FinishRecording(float[] take)
        {
            _recording = take;
            const int perSecond = AudioTrimmerPeaks.PerSecond;
            int slice = MicTestManager.SampleRate / perSecond;
            var peaks = new byte[take.Length / slice];
            for (int i = 0; i < peaks.Length; i++)
            {
                float max = 0;
                for (int k = i * slice; k < (i + 1) * slice; k++) max = Math.Max(max, Math.Abs(take[k]));
                peaks[i] = (byte)Math.Min(255, max * 255);
            }
            Wave.Show(peaks, peaks.Length / (double)perSecond);
            BtnPlayOriginal.IsEnabled = BtnPlayTuned.IsEnabled = true;
            Headline(Str("Str_MicTest_Recorded"));
        }

        private void BtnPlayOriginal_Click(object sender, RoutedEventArgs e) => PlayRecording(tuned: false);

        private void BtnPlayTuned_Click(object sender, RoutedEventArgs e) => PlayRecording(tuned: true);

        private void PlayRecording(bool tuned)
        {
            if (_recording == null) return;
            var gains = CurrentGains();
            try
            {
                _manager.Play(_recording, tuned ? gains : null);
            }
            catch (Exception ex) when (ex is NAudio.MmException or InvalidOperationException)
            {
                ShowStatus(ex.Message, error: true);
                return;
            }
            BtnStopPlay.IsEnabled = true;
            _timer.Start();
            Headline(Str(tuned ? "Str_MicTest_PlayingTuned" : "Str_MicTest_PlayingOriginal"));
            TxtNowSub.Text = tuned && gains.All(g => g == 0) ? Str("Str_MicTest_TuningOff") : "";
        }

        private void BtnStopPlay_Click(object sender, RoutedEventArgs e)
        {
            _manager.StopPlayback();
            PlaybackStopped();
        }

        private void PlaybackStopped()
        {
            BtnStopPlay.IsEnabled = false;
            Wave.SetPlayhead(double.NaN);
            if (!_manager.IsRunning) _timer.Stop();
            if (_page == MicTestPage.Record) ShowHeadline();
        }

        private void FinishNoise(float[] take)
        {
            // The first moment holds the click that started it.
            var quiet = take.AsSpan(MicTestManager.SampleRate / 3);
            double db = MicAnalysis.RmsDb(quiet);
            var average = MicAnalysis.AverageSpectrumDb(quiet);
            int hum = average == null ? 0 : MicAnalysis.HumHz(average, MicTestManager.SampleRate);

            var rating = MicAnalysis.RateNoise(db);
            TxtNoiseDb.Text = db <= -100 ? "-∞ dB" : Db(db);
            TxtHum.Text = hum == 0 ? Str("Str_MicTest_NoHum") : Format("Str_MicTest_Hum", hum);
            TxtHum.SetResourceReference(TextBlock.ForegroundProperty, hum == 0 ? "TextSecondary" : "StatusWarningFg");
            Headline(Str("Str_MicTest_Noise_" + rating), rating == MicNoiseRating.VeryNoisy);
        }

        // =================================================================
        //  Guide
        // =================================================================

        private void ShowGuide()
        {
            string text = Str($"Str_MicTest_Guide_{_page}_Text");
            if (_page == MicTestPage.Tuning)
                text += "\n\n" + Str(RadioJack.IsChecked == true ? "Str_MicTest_Guide_Jack" : "Str_MicTest_Guide_Usb");
            TxtGuide.Text = text;
        }
    }
}
