using MaterialDesignThemes.Wpf;
using Microsoft.Win32;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Border = System.Windows.Controls.Border;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using Panel = System.Windows.Controls.Panel;
using RadioButton = System.Windows.Controls.RadioButton;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// GIF Maker - UI only. One GIF per video, or per group of pictures. This file: setup, mode, settings and the
    /// plan; GifMakerView.Items.cs the list of videos and groups; .Video.cs the trim bar; .Frames.cs a group's
    /// pictures; .Run.cs making the GIFs and showing them. Sizes, filter graphs and checks are in
    /// <see cref="GifMakerManager"/>; ffmpeg/ffprobe in GifMakerManager.Run.cs.
    /// </summary>
    public partial class GifMakerView : UserControl
    {
        private const double SidebarExpandedWidth = 280;
        private const double SidebarCollapsedWidth = 56;
        private static string DialogTitle => Loc.T("Str_Tool_gif-maker_Name", "GIF Maker");

        /// <summary>A new video starts with this much selected.</summary>
        private const double DefaultSelectionSeconds = 5;

        // The list: videos and picture groups are kept apart; the card shows the current mode's.
        private readonly ObservableCollection<GifVideoJob> _videos = new();
        private readonly ObservableCollection<GifImageGroup> _groups = new();
        private GifVideoJob? _videoJob;
        private GifImageGroup? _group;
        private CancellationTokenSource _listCts = new();   // cancelled when a list is cleared
        private CancellationTokenSource? _frameCts;
        private double _frameAt;
        private bool _frameIsEnd;
        private bool _settingSliders;
        private int _probing;

        private GifVideoJob? CurrentVideoJob => _videoJob;
        private GifVideoInfo? CurrentVideo => _videoJob?.Info;

        // Estimate, run, result
        private CancellationTokenSource? _estimateCts;
        private CancellationTokenSource? _runCts;
        private GifAnimator? _animator;
        private GifResult? _result;
        private bool _playing;

        private readonly DispatcherTimer _frameTimer = new() { Interval = TimeSpan.FromMilliseconds(140) };
        private readonly DispatcherTimer _estimateTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
        private readonly DispatcherTimer _playTimer = new(DispatcherPriority.Render);

        // Video mode: the selected part loops in the stage as a small GIF
        private bool _loopEnabled = true;
        private GifAnimator? _loopAnimator;
        private CancellationTokenSource? _loopCts;      // set only while a loop is being made
        private string? _loopKey;                       // what the shown (or being made) loop depends on
        private System.Windows.Media.ImageSource? _stillFrame;   // the trim bar's last frame grab, shown when no loop plays
        private string _stillLabel = "";
        private readonly DispatcherTimer _loopRenderTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
        private readonly DispatcherTimer _loopTimer = new(DispatcherPriority.Render);

        private bool _isRunning;
        private bool _optionsCollapsed;
        private bool _loadedOnce;
        private bool _applyingSettings;
        private bool _fileNameEdited;

        /// <summary>The run bar shows a result ("Saved…", "Cancelled…"): keep it until the user changes something.</summary>
        private bool _holdStatus;
        private readonly bool _viewConstructed;

        public GifMakerView()
        {
            InitializeComponent();
            _videos.CollectionChanged += (_, _) => RebuildVideoFolders();
            TrimTimeline.SelectionChanged += Timeline_SelectionChanged;
            TrimTimeline.ViewChanged += UpdateZoomText;
            _groupButton = InputCard.Options;
            OutputCard.DefaultFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Smart Tools", "GIF Maker");
            OutputCard.FileNameEdited += (_, _) => _fileNameEdited = !string.IsNullOrWhiteSpace(OutputCard.FileName);
            _frameTimer.Tick += (_, _) =>
            {
                _frameTimer.Stop();
                _ = GrabFrameAsync();
            };
            _estimateTimer.Tick += (_, _) =>
            {
                _estimateTimer.Stop();
                _ = EstimateAsync();
            };
            _playTimer.Tick += PlayTimer_Tick;
            _loopRenderTimer.Tick += (_, _) =>
            {
                _loopRenderTimer.Stop();
                _ = RenderLoopAsync();
            };
            _loopTimer.Tick += LoopTimer_Tick;
            UpdateLoopButton();
            _viewConstructed = true;
        }

        /// <summary>Called from MainWindow.Window_Closing: stops ffmpeg/ffprobe and the preview.</summary>
        public void CancelActiveRun()
        {
            _runCts?.Cancel();
            _listCts.Cancel();
            _frameCts?.Cancel();
            _estimateCts?.Cancel();
            _frameTimer.Stop();
            _estimateTimer.Stop();
            _playTimer.Stop();
            _loopRenderTimer.Stop();
            _loopTimer.Stop();
            _loopCts?.Cancel();
        }

        private void Root_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_loadedOnce)
            {
                _loadedOnce = true;
                ApplySettings(GifMakerManager.LoadSettings());
                _ = Task.Run(GifMakerManager.SweepWorkFolders);   // leftovers from a crash
            }
            UpdateEngineWarning();
            ApplyMode(animate: false);
            if (_animator != null && _playing) _playTimer.Start();
            if (_loopAnimator != null) _loopTimer.Start();
        }

        /// <summary>The page was left: the previews stop ticking (they start again on return).</summary>
        private void Root_Unloaded(object sender, RoutedEventArgs e)
        {
            _playTimer.Stop();
            _loopTimer.Stop();
        }

        private void BtnCollapseOptions_Click(object sender, RoutedEventArgs e)
        {
            _optionsCollapsed = !_optionsCollapsed;
            var visibility = _optionsCollapsed ? Visibility.Collapsed : Visibility.Visible;
            TxtOptionsHeaderLabel.Visibility = visibility;
            SepHeader.Visibility = visibility;
            OptionsScrollViewer.Visibility = visibility;
            OptionsColumn.Width = new GridLength(_optionsCollapsed ? SidebarCollapsedWidth : SidebarExpandedWidth);
        }

        private void UpdateEngineWarning()
        {
            string? missing = GifMakerManager.MissingEngine();
            TxtFfmpegWarning.Text = missing ?? "";
            FfmpegWarning.Visibility = missing == null ? Visibility.Collapsed : Visibility.Visible;
        }

        // =================================================================
        //  Mode
        // =================================================================

        private GifSourceMode Mode => CheckedTag(ModeChips, GifSourceMode.Video);

        private void Mode_Click(object sender, RoutedEventArgs e)
        {
            if (Ignore) return;
            ApplyMode(animate: true);
            SaveSettings();
        }

        private void SetMode(GifSourceMode mode)
        {
            if (Mode == mode) return;
            CheckTag(ModeChips, mode.ToString());
            ApplyMode(animate: true);
            SaveSettings();
        }

        private void ApplyMode(bool animate)
        {
            bool video = Mode == GifSourceMode.Video;
            PanelVideoSettings.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
            PanelImageSettings.Visibility = video ? Visibility.Collapsed : Visibility.Visible;
            PanelClip.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
            PanelFrames.Visibility = video ? Visibility.Collapsed : Visibility.Visible;
            SourceHeader.SetResourceReference(ContentProperty, video ? "Str_GifMaker_ClipHeader" : "Str_GifMaker_FramesHeader");
            SourceHeader.Tag = video ? PackIconKind.MovieOpenOutline : PackIconKind.ImageMultipleOutline;
            if (animate) UiMotion.FadeIn(video ? PanelClip : PanelFrames);

            ApplyListMode();
            UpdateQualityNote();
        }

        // =================================================================
        //  Settings
        // =================================================================

        private static T CheckedTag<T>(Panel panel, T fallback) where T : struct, Enum =>
            panel.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag is string s && Enum.TryParse(s, out T v) ? v : fallback;

        private static double CheckedNumber(Panel panel, double fallback) =>
            panel.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag is string s
            && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;

        private static double ComboNumber(ComboBox combo, double fallback) =>
            (combo.SelectedItem as ComboBoxItem)?.Tag is string s
            && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;

        private static void CheckTag(Panel panel, string tag)
        {
            var radio = panel.Children.OfType<RadioButton>().FirstOrDefault(r => (string)r.Tag == tag);
            if (radio != null) radio.IsChecked = true;
        }

        private static void CheckNumber(Panel panel, double value)
        {
            var radio = panel.Children.OfType<RadioButton>().FirstOrDefault(r =>
                double.TryParse((string)r.Tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && Math.Abs(v - value) < 0.001);
            if (radio != null) radio.IsChecked = true;
        }

        private static void SelectNumber(ComboBox combo, double value)
        {
            var item = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i =>
                double.TryParse((string)i.Tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && Math.Abs(v - value) < 0.001);
            if (item != null) combo.SelectedItem = item;
        }

        private GifOptions BuildOptions() => new()
        {
            Mode = Mode,
            Fps = (int)CheckedNumber(FpsChips, 15),
            MaxWidth = (int)ComboNumber(CmbWidth, 480),
            Quality = CheckedTag(QualityChips, GifQuality.Balanced),
            Plays = (int)ComboNumber(CmbPlays, 0),
            Speed = CheckedNumber(SpeedChips, 1),
            StartSeconds = CurrentVideo != null ? TrimTimeline.Start : 0,
            EndSeconds = CurrentVideo != null ? TrimTimeline.End : 0,
            SecondsPerImage = ComboNumber(CmbImageDuration, 0.5),
            Fill = CheckedTag(FillChips, GifFill.Transparent),
        };

        private bool Ignore => !_viewConstructed || _applyingSettings;

        private void Setting_Click(object sender, RoutedEventArgs e)
        {
            if (Ignore) return;
            UpdateQualityNote();
            AfterPlanChanged();
            SaveSettings();
        }

        private void Setting_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (Ignore) return;
            AfterPlanChanged();
            SaveSettings();
        }

        private void UpdateQualityNote()
        {
            TxtQualityNote.Text = CheckedTag(QualityChips, GifQuality.Balanced) switch
            {
                GifQuality.Small => "64 colours: the smallest files. Fine for screen recordings and cartoons.",
                GifQuality.Best => "256 colours with smooth dithering: best for photos and video, but the biggest files.",
                _ => "128 colours: a good balance for most clips.",
            };
        }

        private void OutputCard_FolderChanged(object? sender, EventArgs e)
        {
            if (!_isRunning) UpdatePlan();
        }

        private void OutputCard_AskEachTimeChanged(object? sender, EventArgs e) => SaveSettings();

        private void ApplySettings(GifSettings s)
        {
            _applyingSettings = true;
            try
            {
                CheckTag(ModeChips, s.Mode.ToString());
                CheckNumber(FpsChips, s.Fps);
                SelectNumber(CmbWidth, s.MaxWidth);
                CheckTag(QualityChips, s.Quality.ToString());
                SelectNumber(CmbPlays, s.Plays);
                CheckNumber(SpeedChips, s.Speed);
                SelectNumber(CmbImageDuration, s.SecondsPerImage);
                CheckTag(FillChips, s.Fill.ToString());
                InputCard.IncludeSubfolders = s.IncludeSubfolders;
                OutputCard.AskEachTime = s.AskEachTime;
                _clipsCollapsed = s.ClipsCollapsed;
                ApplyClipsPanel();
            }
            finally
            {
                _applyingSettings = false;
            }
        }

        private void SaveSettings()
        {
            if (!_loadedOnce || _applyingSettings) return;
            var o = BuildOptions();
            GifMakerManager.SaveSettings(new GifSettings
            {
                Mode = o.Mode,
                Fps = o.Fps,
                MaxWidth = o.MaxWidth,
                Quality = o.Quality,
                Plays = o.Plays,
                Speed = o.Speed,
                SecondsPerImage = o.SecondsPerImage,
                Fill = o.Fill,
                IncludeSubfolders = InputCard.IncludeSubfolders,
                AskEachTime = OutputCard.AskEachTime,
                ClipsCollapsed = _clipsCollapsed,
            });
        }

        // =================================================================
        //  The plan and the size estimate (of the picked video or group)
        // =================================================================

        private static int UsableImages(GifImageGroup? group) => group?.Frames.Count(Usable) ?? 0;

        private static bool Usable(GifImageItem i) => !i.HasProblem && i.Width > 0 && i.Height > 0;

        /// <summary>Everything Create would make now: the readable videos, or the groups with pictures.</summary>
        private List<GifJob> Batch() => Mode == GifSourceMode.Video
            ? _videos.Where(v => v.Info != null).Cast<GifJob>().ToList()
            : _groups.Where(g => g.Frames.Any(Usable)).Cast<GifJob>().ToList();

        private bool HasSource => Mode == GifSourceMode.Video ? CurrentVideo != null : _group?.Frames.Count > 0;

        /// <summary>The output size for the current source, or 0×0 when unknown.</summary>
        private (int Width, int Height) PlannedSize(GifOptions o)
        {
            if (o.Mode == GifSourceMode.Video)
                return CurrentVideo == null ? (0, 0) : GifMakerManager.OutputSize(CurrentVideo.Width, CurrentVideo.Height, o.MaxWidth);
            var first = _group?.Frames.FirstOrDefault(Usable);
            return first == null ? (0, 0) : GifMakerManager.OutputSize(first.Width, first.Height, o.MaxWidth);
        }

        private void AfterPlanChanged()
        {
            _holdStatus = false;
            UpdatePlan();
            ScheduleLoop();
            _estimateCts?.Cancel();
            _estimateTimer.Stop();
            if (!_isRunning && HasSource && GifMakerManager.MissingEngine() == null)
            {
                TxtEstimate.Text = Loc.T("Str_GifMaker_MsgEstimating", "Estimating...");
                IconEstimate.Kind = PackIconKind.Harddisk;
                PillEstimate.Visibility = Visibility.Visible;
                _estimateTimer.Start();
            }
            else
            {
                PillEstimate.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>The plan pill ("4.3 s · 65 frames · 480×270"), the Create button's count and, while idle, the run bar.</summary>
        private void UpdatePlan()
        {
            var o = BuildOptions();
            var (w, h) = PlannedSize(o);
            int images = UsableImages(_group);
            PillPlan.Visibility = HasSource ? Visibility.Visible : Visibility.Collapsed;
            if (HasSource) TxtPlan.Text = GifMakerManager.DescribePlan(o, w, h, images);

            var batch = Batch();
            UpdateOutputCard(batch);
            if (!_isRunning) SetCreateLabel(batch.Count);

            if (_isRunning || _holdStatus) return;
            if (batch.Count == 0 && !HasSource)
            {
                TxtProgress.SetResourceReference(TextBlock.TextProperty, "Str_GifMaker_NoSourceHint");
                return;
            }
            if (_probing > 0) return;   // "Reading..." stays until they're read
            string? problem = HasSource ? GifMakerManager.Problem(o, CurrentVideo, images) : null;
            string? warning = HasSource && problem == null ? GifMakerManager.Warning(o, w, h, images) : null;
            string where = OutputCard.AskEachTime && batch.Count <= 1
                ? Loc.T("Str_GifMaker_MsgWillAsk", "you'll choose where to save it")
                : Loc.F("Str_GifMaker_MsgSavesTo", "saves to {0}", ((batch.Count <= 1 ? OutputCard.ResolvedFilePath : null) ?? OutputCard.EffectiveFolder ?? "the output folder"));
            TxtProgress.Text = problem ?? warning ?? Loc.F("Str_GifMaker_MsgReady", "Ready · {0}", where);
        }

        /// <summary>One GIF: its file name can be typed. Several: each takes its video's or group's name.</summary>
        private void UpdateOutputCard(IReadOnlyList<GifJob> batch)
        {
            bool one = batch.Count <= 1;
            OutputCard.ShowFileName = one;
            OutputCard.AllowAskEachTime = one;
            OutputCard.ExampleFileName = one ? "" : batch[0].OutputName + ".gif";
            if (one && !_fileNameEdited) OutputCard.FileName = batch.Count == 1 ? batch[0].OutputName : "animation";
        }

        private async Task EstimateAsync()
        {
            if (_isRunning) return;
            var o = BuildOptions();
            var frames = _group?.Frames.ToList() ?? new List<GifImageItem>();
            if (GifMakerManager.Problem(o, CurrentVideo, frames.Count(Usable)) != null || _probing > 0)
            {
                PillEstimate.Visibility = Visibility.Collapsed;
                if (_probing > 0) _estimateTimer.Start();   // try again once they're read
                return;
            }
            _estimateCts?.Cancel();
            var cts = _estimateCts = new CancellationTokenSource();
            try
            {
                long? bytes = await GifMakerManager.EstimateAsync(o, CurrentVideo, frames, cts.Token);
                if (cts.IsCancellationRequested) return;
                if (bytes is long b)
                {
                    TxtEstimate.Text = "≈ " + GifText.FormatBytes(b);
                    PillEstimate.Visibility = Visibility.Visible;
                    UiMotion.Pop(PillEstimate, 0.92);
                }
                else
                {
                    PillEstimate.Visibility = Visibility.Collapsed;
                }
            }
            catch (OperationCanceledException)
            {
                // a newer setting took over
            }
            catch (Exception ex)
            {
                Log.Info($"GIF Maker: estimate failed: {ex.Message}");
                if (ReferenceEquals(_estimateCts, cts)) PillEstimate.Visibility = Visibility.Collapsed;
            }
        }

        // =================================================================
        //  Helpers
        // =================================================================

        private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
        {
            while (d != null && d is not T)
                d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return d as T;
        }

    }
}
