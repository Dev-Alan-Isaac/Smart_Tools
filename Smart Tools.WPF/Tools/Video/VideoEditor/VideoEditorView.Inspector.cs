using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Border = System.Windows.Controls.Border;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Cursors = System.Windows.Input.Cursors;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;

namespace Smart_Tools.WPF.Views
{
    // The sidebar's "Picked" group: the properties of the one item picked on the timeline, written back on Enter /
    // leaving a box / letting go of a slider (one undo step each). Also the project's picture size and frame rate.
    public partial class VideoEditorView
    {
        /// <summary>Title colours offered (text colours of the video itself, not of the app).</summary>
        private static readonly string[] TitleColors = { "#FFFFFF", "#000000", "#FFD54F", "#FF5252", "#40C4FF", "#69F0AE", "#E040FB" };

        private static readonly (TitlePlace Place, PackIconKind Icon)[] Places =
        {
            (TitlePlace.TopLeft, PackIconKind.ArrowTopLeft), (TitlePlace.Top, PackIconKind.ArrowUp), (TitlePlace.TopRight, PackIconKind.ArrowTopRight),
            (TitlePlace.Left, PackIconKind.ArrowLeft), (TitlePlace.Center, PackIconKind.CircleSmall), (TitlePlace.Right, PackIconKind.ArrowRight),
            (TitlePlace.BottomLeft, PackIconKind.ArrowBottomLeft), (TitlePlace.Bottom, PackIconKind.ArrowDown), (TitlePlace.BottomRight, PackIconKind.ArrowBottomRight),
        };

        private bool _showing;
        private string? _shownId;

        private void InitInspector()
        {
            foreach (var (kind, key, fallback) in new[]
            {
                (TransitionKind.None, "Str_VideoEditor_TrNone", "None (cut)"),
                (TransitionKind.Fade, "Str_VideoEditor_TrFade", "Cross-fade"),
                (TransitionKind.FadeBlack, "Str_VideoEditor_TrFadeBlack", "Fade through black"),
                (TransitionKind.FadeWhite, "Str_VideoEditor_TrFadeWhite", "Fade through white"),
                (TransitionKind.Dissolve, "Str_VideoEditor_TrDissolve", "Dissolve"),
                (TransitionKind.WipeLeft, "Str_VideoEditor_TrWipeLeft", "Wipe to the left"),
                (TransitionKind.WipeRight, "Str_VideoEditor_TrWipeRight", "Wipe to the right"),
                (TransitionKind.SlideLeft, "Str_VideoEditor_TrSlideLeft", "Slide to the left"),
                (TransitionKind.SlideRight, "Str_VideoEditor_TrSlideRight", "Slide to the right"),
                (TransitionKind.CircleOpen, "Str_VideoEditor_TrCircle", "Circle opening"),
            })
                ComboTransition.Items.Add(new ComboBoxItem { Content = Loc.T(key, fallback), Tag = kind });

            foreach (string hex in TitleColors)
            {
                var swatch = new Border
                {
                    Width = 24, Height = 24, Margin = new Thickness(0, 0, 6, 6), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2),
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)), Cursor = Cursors.Hand, Tag = hex, ToolTip = hex,
                };
                swatch.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
                swatch.MouseLeftButtonUp += (_, _) => EditTitle(t => t with { Color = hex });
                PanelTitleColors.Children.Add(swatch);
            }

            foreach (var (place, icon) in Places)
            {
                var b = new Button { Height = 30, Margin = new Thickness(0, 0, 4, 4), Padding = new Thickness(0), Tag = place, Content = new PackIcon { Kind = icon, Width = 15, Height = 15 } };
                b.SetResourceReference(StyleProperty, "NeutralIconButtonStyle");
                b.Click += (_, _) => EditTitle(t => t with { Place = place });
                GridTitlePlace.Children.Add(b);
            }
        }

        /// <summary>Fills the panel for the picked item (or the "nothing picked" hint).</summary>
        private void ShowInspector()
        {
            _showing = true;
            try
            {
                var picked = Timeline.Selection.Select(id => TimelineEdit.Find(_project, id)).Where(x => x != null).ToList();
                object? item = picked.Count == 1 ? picked[0] : null;
                _shownId = item switch { TimelineVideoClip v => v.Id, TimelineTitle t => t.Id, TimelineAudio a => a.Id, _ => null };

                PanelVideo.Visibility = item is TimelineVideoClip ? Visibility.Visible : Visibility.Collapsed;
                PanelTitle.Visibility = item is TimelineTitle ? Visibility.Visible : Visibility.Collapsed;
                PanelAudio.Visibility = item is TimelineAudio ? Visibility.Visible : Visibility.Collapsed;
                TxtNothingPicked.Visibility = item == null ? Visibility.Visible : Visibility.Collapsed;
                TxtNothingPicked.Text = picked.Count > 1
                    ? Loc.F("Str_VideoEditor_ManyPicked", "{0} items picked. Delete removes them all; pick one to change it.", picked.Count)
                    : Loc.T("Str_VideoEditor_NothingPicked", "Pick a clip, title or sound on the timeline to change it here.");
                BtnDelete.IsEnabled = picked.Count > 0;

                switch (item)
                {
                    case TimelineVideoClip v: ShowVideo(v); break;
                    case TimelineTitle t: ShowTitle(t); break;
                    case TimelineAudio a: ShowAudio(a); break;
                }
            }
            finally
            {
                _showing = false;
            }
        }

        private void ShowVideo(TimelineVideoClip v)
        {
            TxtVideoName.Text = System.IO.Path.GetFileName(v.Path);
            TxtVideoName.ToolTip = v.Path;
            TxtVideoIn.Text = TimeText.Format(v.In);
            TxtVideoOut.Text = TimeText.Format(v.Out);
            SliderVideoVolume.Value = v.Volume;
            TxtVideoVolume.Text = Percent(v.Volume);
            SliderVideoVolume.IsEnabled = ChkVideoMute.IsEnabled = v.HasAudio;
            ChkVideoMute.IsChecked = v.Muted;

            int index = _project.Video.ToList().IndexOf(v);
            bool canBlend = index > 0;
            ComboTransition.IsEnabled = TxtTransitionSeconds.IsEnabled = canBlend;
            var kind = v.Into?.Kind ?? TransitionKind.None;
            ComboTransition.SelectedItem = ComboTransition.Items.Cast<ComboBoxItem>().First(i => (TransitionKind)i.Tag == kind);
            TxtTransitionSeconds.Text = (v.Into?.Seconds ?? 1).ToString("0.##", CultureInfo.CurrentCulture);
            if (!canBlend) TxtTransitionNote.Text = Loc.T("Str_VideoEditor_FirstClipNote", "The first clip has nothing before it to blend from.");
            else if (v.Into != null && TimelineMath.TransitionSeconds(_project.Video[index - 1], v) is double used && used < v.Into.Seconds - 0.001)
                TxtTransitionNote.Text = Loc.F("Str_VideoEditor_TransitionShortened", "Shortened to {0:0.##} s: a transition can be at most half of the shorter clip.", used);
            else TxtTransitionNote.Text = "";
            TxtTransitionNote.Visibility = TxtTransitionNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowTitle(TimelineTitle t)
        {
            if (!TxtTitleText.IsKeyboardFocusWithin) TxtTitleText.Text = t.Text;
            TxtTitleStart.Text = TimeText.Format(t.Start);
            TxtTitleLength.Text = TimeText.Format(t.Length);
            SliderTitleSize.Value = t.Size;
            SliderTitleFade.Value = t.Fade;
            ChkTitleBox.IsChecked = t.Box;
            foreach (Border s in PanelTitleColors.Children)
                s.SetResourceReference(Border.BorderBrushProperty, string.Equals((string)s.Tag, t.Color, StringComparison.OrdinalIgnoreCase) ? "AccentColor" : "CardBorder");
            foreach (Button b in GridTitlePlace.Children)
            {
                if ((TitlePlace)b.Tag == t.Place) b.SetResourceReference(BackgroundProperty, "AccentColorSubtle");
                else b.ClearValue(BackgroundProperty);
            }
        }

        private void ShowAudio(TimelineAudio a)
        {
            TxtAudioName.Text = System.IO.Path.GetFileName(a.Path);
            TxtAudioName.ToolTip = a.Path;
            TxtAudioStart.Text = TimeText.Format(a.Start);
            TxtAudioLength.Text = TimeText.Format(a.Length);
            SliderAudioVolume.Value = a.Volume;
            TxtAudioVolume.Text = Percent(a.Volume);
            SliderAudioFadeIn.Maximum = SliderAudioFadeOut.Maximum = Math.Max(0.5, Math.Min(10, a.Length / 2));
            SliderAudioFadeIn.Value = a.FadeIn;
            SliderAudioFadeOut.Value = a.FadeOut;
        }

        private static string Percent(double v) => (v * 100).ToString("0", CultureInfo.CurrentCulture) + " %";

        // =================================================================
        //  Writing back
        // =================================================================

        private T? Picked<T>() where T : class => _shownId == null ? null : TimelineEdit.Find(_project, _shownId) as T;

        private void EditTitle(Func<TimelineTitle, TimelineTitle> edit)
        {
            if (_showing || Picked<TimelineTitle>() is not { } t) return;
            var changed = edit(t);
            if (changed != t) Change(TimelineEdit.Replace(_project, changed));
        }

        private void EditAudio(Func<TimelineAudio, TimelineAudio> edit)
        {
            if (_showing || Picked<TimelineAudio>() is not { } a) return;
            var changed = edit(a);
            if (changed != a) Change(TimelineEdit.Replace(_project, changed));
        }

        /// <summary>Enter commits a box (by leaving it), Esc puts the shown value back.</summary>
        private void PropBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && sender is TextBox)
            {
                Timeline.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                ShowInspector();
                Timeline.Focus();
                e.Handled = true;
            }
        }

        private bool ReadTime(TextBox box, out double seconds)
        {
            if (TimeText.TryParse(box.Text, out seconds)) return true;
            ShowInspector();   // a typo goes back to the value it had
            return false;
        }

        private void VideoTimes_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_showing || Picked<TimelineVideoClip>() is not { } v) return;
            if (!ReadTime(TxtVideoIn, out double inn) || !ReadTime(TxtVideoOut, out double outt)) return;
            if (Math.Abs(inn - v.In) < 0.005 && Math.Abs(outt - v.Out) < 0.005) return;
            Change(TimelineEdit.TrimVideo(_project, v.Id, inn, outt));
        }

        private void SliderVideoVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtVideoVolume != null) TxtVideoVolume.Text = Percent(e.NewValue);
        }

        private void SliderVideoVolume_Commit(object sender, RoutedEventArgs e)
        {
            if (_showing || Picked<TimelineVideoClip>() is not { } v) return;
            double vol = Math.Round(SliderVideoVolume.Value, 2);
            if (Math.Abs(vol - v.Volume) > 0.004) Change(TimelineEdit.Replace(_project, v with { Volume = vol }));
        }

        private void ChkVideoMute_Click(object sender, RoutedEventArgs e)
        {
            if (Picked<TimelineVideoClip>() is { } v) Change(TimelineEdit.Replace(_project, v with { Muted = ChkVideoMute.IsChecked == true }));
        }

        private void ComboTransition_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_showing || Picked<TimelineVideoClip>() is not { } v || ComboTransition.SelectedItem is not ComboBoxItem { Tag: TransitionKind kind }) return;
            double seconds = double.TryParse(TxtTransitionSeconds.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double s) && s > 0 ? s : 1;
            Change(TimelineEdit.SetTransition(_project, v.Id, kind, seconds));
        }

        private void TxtTransitionSeconds_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_showing || Picked<TimelineVideoClip>() is not { Into: { } into } v) { ShowInspector(); return; }
            if (!double.TryParse(TxtTransitionSeconds.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double s) || s <= 0) { ShowInspector(); return; }
            if (Math.Abs(s - into.Seconds) > 0.004) Change(TimelineEdit.SetTransition(_project, v.Id, into.Kind, s));
        }

        private void TxtTitleText_LostFocus(object sender, RoutedEventArgs e)
        {
            string text = TxtTitleText.Text.Replace("\r\n", "\n");
            EditTitle(t => t.Text == text ? t : t with { Text = text });
        }

        private void TitleTimes_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_showing || Picked<TimelineTitle>() is not { } t) return;
            if (!ReadTime(TxtTitleStart, out double start) || !ReadTime(TxtTitleLength, out double length)) return;
            if (Math.Abs(start - t.Start) < 0.005 && Math.Abs(length - t.Length) < 0.005) return;
            Change(TimelineEdit.TrimTitle(_project, t.Id, start, start + length));
        }

        private void TitleSlider_Commit(object sender, RoutedEventArgs e) =>
            EditTitle(t => t with { Size = Math.Round(SliderTitleSize.Value, 3), Fade = Math.Round(SliderTitleFade.Value, 2) });

        private void ChkTitleBox_Click(object sender, RoutedEventArgs e) => EditTitle(t => t with { Box = ChkTitleBox.IsChecked == true });

        private void AudioTimes_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_showing || Picked<TimelineAudio>() is not { } a) return;
            if (!ReadTime(TxtAudioStart, out double start) || !ReadTime(TxtAudioLength, out double length)) return;
            if (Math.Abs(start - a.Start) < 0.005 && Math.Abs(length - a.Length) < 0.005) return;
            var p = Math.Abs(start - a.Start) >= 0.005 ? TimelineEdit.MoveAudio(_project, a.Id, a.Track, start) : _project;
            var moved = p.Audio.First(x => x.Id == a.Id);
            p = TimelineEdit.TrimAudio(p, a.Id, moved.Start, moved.Start + length);
            Change(p);
        }

        private void SliderAudioVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtAudioVolume != null) TxtAudioVolume.Text = Percent(e.NewValue);
        }

        private void AudioSlider_Commit(object sender, RoutedEventArgs e) =>
            EditAudio(a => a with
            {
                Volume = Math.Round(SliderAudioVolume.Value, 2),
                FadeIn = Math.Round(SliderAudioFadeIn.Value, 2),
                FadeOut = Math.Round(SliderAudioFadeOut.Value, 2),
            });

        // =================================================================
        //  Project picture size and frame rate
        // =================================================================

        private static readonly (int W, int H, string Key, string Fallback)[] FrameChoices =
        {
            (0, 0, "Str_VideoEditor_FrameAuto", "Like the first clip"),
            (1920, 1080, "Str_VideoEditor_Frame1080", "1920 x 1080 (wide)"),
            (1280, 720, "Str_VideoEditor_Frame720", "1280 x 720 (wide)"),
            (3840, 2160, "Str_VideoEditor_Frame2160", "3840 x 2160 (4K)"),
            (1080, 1920, "Str_VideoEditor_FrameVertical", "1080 x 1920 (phone, tall)"),
            (1080, 1080, "Str_VideoEditor_FrameSquare", "1080 x 1080 (square)"),
        };

        private static readonly double[] FpsChoices = { 0, 24, 25, 30, 50, 60 };

        private void InitFrameChoices()
        {
            foreach (var c in FrameChoices) ComboFrame.Items.Add(new ComboBoxItem { Content = Loc.T(c.Key, c.Fallback), Tag = (c.W, c.H) });
            foreach (double f in FpsChoices) ComboFps.Items.Add(new ComboBoxItem { Content = f == 0 ? Loc.T("Str_VideoEditor_FpsAuto", "Like the first clip") : f.ToString(CultureInfo.CurrentCulture), Tag = f });
            ShowFrameChoices();
        }

        private void ShowFrameChoices()
        {
            _showing = true;
            try
            {
                var f = _project.Frame;
                ComboFrame.SelectedItem = ComboFrame.Items.Cast<ComboBoxItem>().FirstOrDefault(i => f != null && ((int, int))i.Tag == (f.Width, f.Height)) ?? ComboFrame.Items[0];
                ComboFps.SelectedItem = ComboFps.Items.Cast<ComboBoxItem>().FirstOrDefault(i => f != null && Math.Abs((double)i.Tag - f.Fps) < 0.01) ?? ComboFps.Items[0];
            }
            finally
            {
                _showing = false;
            }
        }

        private void ComboFrame_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_showing || !_ready || ComboFrame.SelectedItem is not ComboBoxItem { Tag: (int w, int h) } || ComboFps.SelectedItem is not ComboBoxItem { Tag: double fps }) return;
            var auto = TimelineMath.FrameFor(_project with { Frame = null }, _mediaByPath);
            VideoProjectFrame? frame = w == 0 && fps == 0 ? null : new VideoProjectFrame(w == 0 ? auto.Width : w, h == 0 ? auto.Height : h, fps == 0 ? auto.Fps : fps);
            if (frame != _project.Frame) Change(_project with { Frame = frame });
        }
    }
}
