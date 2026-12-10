using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ComboBox = System.Windows.Controls.ComboBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// Web Video Saver - UI only. yt-dlp and FFmpeg run in <see cref="WebVideoManager"/> (with Web Audio Saver's runner); the command
    /// lines and the reading of errors are the pure code in Core\WebVideo.cs and WebAudio's Core (tested). The network is used only when a
    /// button is pressed. The sign-in dialog opens only when a site asks for an account or Sign in is pressed; what is typed there is kept in memory for this
    /// visit of the page only (cleared when you leave the tool) and never saved.
    /// </summary>
    public partial class WebVideoView : UserControl
    {
        private readonly WebVideoSettings _settings = WebVideoManager.LoadSettings();
        private readonly ObservableCollection<WebAudioRow> _rows = new();
        private CancellationTokenSource? _cts;
        private bool _busy;
        private bool _loadedOnce;
        private bool _loading;
        private readonly WebSignInCard _signIn = new();   // shown as a dialog; holds what was typed

        public WebVideoView()
        {
            InitializeComponent();
            GridFiles.ItemsSource = _rows;
        }

        private async void Root_Loaded(object sender, RoutedEventArgs e)
        {
            if (_loadedOnce) return;
            _loadedOnce = true;
            _loading = true;
            Select(CmbQuality, _settings.Quality.ToString());
            (_settings.Container == WebVideoContainer.Mkv ? RadioMkv : RadioMp4).IsChecked = true;
            _loading = false;
            UpdateTypeNote();
            UpdateRunButton();
            UpdateEmpty();
            if (!WebVideoManager.IsAvailable)
            {
                ShowStatus(Loc.T("Str_WebVideo_NoEngine", "The yt-dlp or FFmpeg program that Web Video Saver uses is missing from this copy of Smart Tools (Engines\\YTDLP, Engines\\FFMPEG)."), StatusKind.Error);
                TxtVersion.Text = "—";
                return;
            }
            TxtVersion.Text = Loc.T("Str_WebAudio_VersionReading", "Reading the version...");
            string version = await WebAudioManager.VersionAsync(CancellationToken.None);
            TxtVersion.Text = version.Length > 0 ? Loc.F("Str_WebAudio_Version", "yt-dlp version {0}", version) : "—";
        }

        /// <summary>Leaving the tool forgets the sign-in typed here (a run already started keeps its own copy until it ends).</summary>
        private void Root_Unloaded(object sender, RoutedEventArgs e) => ForgetSignIn();

        private static void Select(ComboBox box, string tag)
        {
            foreach (var item in box.Items.OfType<ComboBoxItem>())
                if (item.Tag as string == tag)
                {
                    box.SelectedItem = item;
                    return;
                }
            box.SelectedIndex = 0;
        }

        private static string? TagOf(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string;

        // =================================================================
        //  Options
        // =================================================================

        private void Option_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading || !_loadedOnce) return;
            _settings.Quality = Enum.TryParse(TagOf(CmbQuality), out WebVideoQuality q) ? q : WebVideoQuality.P1080;
            _settings.Container = RadioMkv.IsChecked == true ? WebVideoContainer.Mkv : WebVideoContainer.Mp4;
            WebVideoManager.SaveSettings(_settings);
            UpdateTypeNote();
        }

        private void UpdateTypeNote() =>
            TxtTypeNote.Text = RadioMkv.IsChecked == true
                ? Loc.T("Str_WebVideo_MkvNote", "MKV keeps the very best the site has (4K, VP9, AV1) as it is. Some TVs and phones can't play it.")
                : Loc.T("Str_WebVideo_Mp4Note", "MP4 plays everywhere. It prefers H.264, so some sites give at most 1080p; choose MKV for 4K.");

        private void Clip_Changed(object sender, RoutedEventArgs e)
        {
            if (!_loadedOnce) return;
            PanelClip.Visibility = ChkClip.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        // =================================================================
        //  The link
        // =================================================================

        private void BtnPaste_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (System.Windows.Clipboard.ContainsText()) TxtUrl.Text = System.Windows.Clipboard.GetText().Trim();
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                ShowStatus(Loc.T("Str_WebAudio_ClipboardBusy", "The clipboard is busy. Try again."), StatusKind.Warning);
            }
        }

        private void TxtUrl_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            BtnCheck_Click(sender, e);
        }

        private bool ReadUrl(out string url)
        {
            if (WebAudioMath.TryNormalizeUrl(TxtUrl.Text, out url)) return true;
            ShowStatus(Loc.T("Str_WebVideo_BadLink", "That is not a web link. Paste the address of the video page (https://...)."), StatusKind.Warning);
            TxtUrl.Focus();
            return false;
        }

        private async void BtnCheck_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || !ReadUrl(out string url) || !WebVideoManager.IsAvailable) return;
            if (!TryReadSignIn(out var signIn)) return;
            _cts = new CancellationTokenSource();
            HideStatus();
            SetBusy(true);
            Bar.IsIndeterminate = true;
            TxtProgress.Text = Loc.T("Str_WebAudio_Checking", "Asking the site about this link...");
            try
            {
                var result = await WebVideoManager.GetInfoAsync(url, signIn, _cts.Token);
                SetBusy(false);
                ResetProgress();
                if (result.Info == null) ShowError(result.Error, result.Problem, result.Text, signIn);
                else ShowInfo(result.Info);
            }
            catch (OperationCanceledException)
            {
                SetBusy(false);
                ResetProgress();
            }
            catch (Exception ex)
            {
                Log.Warn("Web video: could not check the link", ex);
                SetBusy(false);
                ResetProgress();
                ShowStatus(Loc.F("Str_WebAudio_Failed", "Something went wrong: {0}", ex.Message), StatusKind.Error);
            }
        }

        private void ShowInfo(WebAudioInfo info)
        {
            TxtInfoTitle.Text = info.Title;
            var parts = new List<string>();
            if (info.Uploader.Length > 0) parts.Add(info.Uploader);
            if (info.DurationSeconds is { } d) parts.Add(WebAudioMath.FormatTime(d));
            if (info.Site.Length > 0) parts.Add(info.Site);
            TxtInfoLine.Text = string.Join(" · ", parts);
            InfoPanel.Visibility = Visibility.Visible;
            if (info.IsLive) ShowStatus(Loc.T("Str_WebAudio_LiveNote", "This is a live stream. It has no end to save; wait until it is over."), StatusKind.Warning);
        }

        // =================================================================
        //  Sign-in (the shared WebSignInCard, as a dialog)
        // =================================================================

        private void BtnSignIn_Click(object sender, RoutedEventArgs e)
        {
            _signIn.ShowDialog(null, retry: false);
            ShowSignInState();
        }

        /// <summary>After a refused download: asks, and tries again when the sign-in was filled in.</summary>
        private void AskSignInAndRetry(string why)
        {
            bool accepted = _signIn.ShowDialog(why, retry: true);
            ShowSignInState();
            if (accepted && !_busy) BtnStart_Click(this, new RoutedEventArgs());
        }

        private void ForgetSignIn()
        {
            _signIn.Forget();
            ShowSignInState();
        }

        /// <summary>The Sign in button says when a sign-in is being used.</summary>
        private void ShowSignInState()
        {
            IconSignIn.Kind = _signIn.IsOpen ? PackIconKind.AccountCheckOutline : PackIconKind.AccountKeyOutline;
            TxtSignIn.SetResourceReference(TextBlock.TextProperty, _signIn.IsOpen ? "Str_WebVideo_SignInReady" : "Str_WebVideo_SignInButton");
        }

        /// <summary>The sign-in to use; false (with the card's message shown) when a sign-in is held but can't be used (its cookies file is gone).</summary>
        private bool TryReadSignIn(out WebSignIn signIn)
        {
            if (_signIn.TryRead(out signIn, out string? problem)) return true;
            ShowStatus(problem ?? "", StatusKind.Warning);
            return false;
        }

        // =================================================================
        //  Run
        // =================================================================

        private async void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                _cts?.Cancel();   // the same button stops what runs
                return;
            }
            if (!WebVideoManager.IsAvailable)
            {
                ShowStatus(Loc.T("Str_WebVideo_NoEngine", "The yt-dlp or FFmpeg program that Web Video Saver uses is missing from this copy of Smart Tools (Engines\\YTDLP, Engines\\FFMPEG)."), StatusKind.Error);
                return;
            }
            if (!ReadUrl(out string url) || !TryReadSignIn(out var signIn)) return;

            double? from = null, to = null;
            if (ChkClip.IsChecked == true)
            {
                if (TxtFrom.Text.Trim().Length > 0)
                {
                    if (!WebAudioMath.TryParseTime(TxtFrom.Text, out double f)) { BadTime(TxtFrom); return; }
                    from = f;
                }
                if (TxtTo.Text.Trim().Length > 0)
                {
                    if (!WebAudioMath.TryParseTime(TxtTo.Text, out double t)) { BadTime(TxtTo); return; }
                    to = t;
                }
                if (from != null && to != null && to <= from)
                {
                    ShowStatus(Loc.T("Str_WebAudio_ClipOrder", "The end time must be after the start time."), StatusKind.Warning);
                    TxtTo.Focus();
                    return;
                }
            }

            string destination = OutputCard.EffectiveFolder ?? WebVideoManager.DefaultFolder();
            if (OutputCard.Status.IsError)
            {
                ShowStatus(Loc.F("Str_WebAudio_CantSaveThere", "Can't save there: {0} Choose another folder.", OutputCard.Status.Text), StatusKind.Error);
                return;
            }

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            HideStatus();
            SetBusy(true);
            Bar.IsIndeterminate = true;
            TxtProgress.Text = Loc.T("Str_WebAudio_Checking", "Asking the site about this link...");
            try
            {
                var infoResult = await WebVideoManager.GetInfoAsync(url, signIn, token);
                if (infoResult.Info == null)
                {
                    SetBusy(false);
                    ResetProgress();
                    ShowError(infoResult.Error, infoResult.Problem, infoResult.Text, signIn);
                    return;
                }
                ShowInfo(infoResult.Info);
                if (infoResult.Info.IsLive)
                {
                    SetBusy(false);
                    ResetProgress();
                    return;
                }
                if (from != null && infoResult.Info.DurationSeconds is { } length && from >= length)
                {
                    SetBusy(false);
                    ResetProgress();
                    ShowStatus(Loc.F("Str_WebVideo_ClipPastEnd", "The start time is after the end of the video ({0}).", WebAudioMath.FormatTime(length)), StatusKind.Warning);
                    return;
                }

                Bar.IsIndeterminate = false;
                string downloading = Loc.T("Str_WebVideo_Downloading", "Downloading the video...");
                TxtProgress.Text = downloading;
                var progress = new Progress<WebAudioProgress>(p =>
                {
                    ShowPercent((int)p.Percent);
                    string extra = string.Join(" · ", new[] { p.Speed, p.Eta.Length > 0 ? Loc.F("Str_WebAudio_Eta", "{0} left", p.Eta) : "" }.Where(s => s.Length > 0));
                    TxtProgress.Text = downloading + (extra.Length > 0 ? "  " + extra : "");
                });
                var result = await WebVideoManager.DownloadAsync(url, destination, _settings, from, to, signIn, progress, token);
                SetBusy(false);
                if (result.Cancelled)
                {
                    ResetProgress();
                    TxtProgress.Text = Loc.T("Str_WebAudio_Stopped", "Stopped. Nothing was left behind.");
                    return;
                }
                if (!result.Ok)
                {
                    ResetProgress();
                    ShowError(result.Error, result.Problem, result.Text, signIn);
                    return;
                }

                ShowPercent(100);
                foreach (string file in result.Files) _rows.Insert(0, new WebAudioRow(file));
                UpdateEmpty();
                GridFiles.SelectedIndex = 0;
                ShowStatus(Loc.F("Str_WebVideo_Saved", "Saved {0}. A file that was already there was not replaced.", Path.GetFileName(result.Files[0])), StatusKind.Success);
                TxtProgress.Text = Loc.T("Str_WebAudio_Done", "Done.");
                if (_settings.OpenFolderWhenDone) ShellExplorer.Show(result.Files[0]);
            }
            catch (OperationCanceledException)
            {
                SetBusy(false);
                ResetProgress();
                TxtProgress.Text = Loc.T("Str_WebAudio_Stopped", "Stopped. Nothing was left behind.");
            }
            catch (Exception ex)
            {
                Log.Warn("Web video: the download failed", ex);
                SetBusy(false);
                ResetProgress();
                ShowStatus(Loc.F("Str_WebAudio_Failed", "Something went wrong: {0}", ex.Message), StatusKind.Error);
            }
        }

        private void BadTime(TextBox box)
        {
            ShowStatus(Loc.T("Str_WebAudio_BadTime", "Write the time like 1:23 or 83 (seconds)."), StatusKind.Warning);
            box.Focus();
        }

        /// <summary>
        /// Says what went wrong in plain words, then yt-dlp's own line. When the site wants an account, the sign-in dialog opens
        /// (or says the sign-in was refused) instead of only showing an error.
        /// </summary>
        private void ShowError(WebAudioError error, WebVideoProblem problem, string detail, WebSignIn tried)
        {
            if (problem == WebVideoProblem.Drm)
            {
                ShowStatus(Loc.T("Str_WebVideo_ErrDrm", "This video is protected with DRM (as on Netflix, Disney+ or Prime Video). It can't be saved by this tool."), StatusKind.Error);
                return;
            }
            if (problem == WebVideoProblem.WrongSignIn)
            {
                Dispatcher.BeginInvoke(() => AskSignInAndRetry(WebSignInCard.Describe(WebVideoProblem.WrongSignIn, tried.Kind)));
                ShowStatus(detail.Length > 0 ? detail : Loc.T("Str_WebVideo_SignInRefusedShort", "The sign-in was refused."), StatusKind.Error);
                return;
            }
            if (problem == WebVideoProblem.NeedsSignIn || error is WebAudioError.SignIn or WebAudioError.Private)
            {
                Dispatcher.BeginInvoke(() => AskSignInAndRetry(WebSignInCard.Describe(WebVideoProblem.NeedsSignIn, tried.Kind)));
                ShowStatus(detail.Length > 0 ? detail : Loc.T("Str_WebVideo_SignInNeededShort", "This video needs a signed-in account."), StatusKind.Warning);
                return;
            }

            string message = error switch
            {
                WebAudioError.Unsupported => Loc.T("Str_WebVideo_ErrUnsupported", "No video was found at this address. Open the page in a browser and copy the address of the video itself."),
                WebAudioError.Unavailable => Loc.T("Str_WebAudio_ErrUnavailable", "The video is unavailable: it was removed, or it is not offered in your country."),
                WebAudioError.Blocked => Loc.T("Str_WebAudio_ErrBlocked", "The site refused the download. Try again later, or update the yt-dlp program in the sidebar."),
                WebAudioError.Live => Loc.T("Str_WebAudio_ErrLive", "This is a live stream. Wait until it is over."),
                WebAudioError.Network => Loc.T("Str_WebAudio_ErrNetwork", "The site could not be reached. Check the internet connection."),
                WebAudioError.NoFfmpeg => Loc.T("Str_WebVideo_ErrFfmpeg", "FFmpeg, which joins the picture and the sound, was not found."),
                _ => Loc.T("Str_WebVideo_ErrOther", "The video could not be saved. If the link is right, the site may have changed: update the yt-dlp program in the sidebar and try again."),
            };
            ShowStatus(detail.Length > 0 ? message + "\n" + detail : message, StatusKind.Error);
        }

        // =================================================================
        //  The saved files
        // =================================================================

        private void UpdateEmpty()
        {
            EmptyState.Visibility = _rows.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            if (!_busy) TxtProgress.Text = Loc.T("Str_WebVideo_Ready", "Paste a link and press Save the video.");
        }

        private void GridFiles_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (GridFiles.SelectedItem is WebAudioRow row) Play(row);
        }

        private void BtnPlay_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: WebAudioRow row }) Play(row);
        }

        private void BtnShow_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: WebAudioRow row }) ShellExplorer.Show(row.Path);
        }

        private void Play(WebAudioRow row)
        {
            try
            {
                if (File.Exists(row.Path)) Process.Start(new ProcessStartInfo(row.Path) { UseShellExecute = true });   // the user's own player
                else ShowStatus(Loc.T("Str_WebAudio_FileGone", "That file is no longer there."), StatusKind.Warning);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                ShowStatus(Loc.F("Str_WebAudio_CantPlay", "Windows could not open the file: {0}", ex.Message), StatusKind.Warning);
            }
        }

        // =================================================================
        //  The yt-dlp program (shared with Web Audio Saver)
        // =================================================================

        private async void BtnUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || !WebVideoManager.IsAvailable) return;
            _cts = new CancellationTokenSource();
            HideStatus();
            SetBusy(true);
            Bar.IsIndeterminate = true;
            TxtProgress.Text = Loc.T("Str_WebAudio_Updating", "Updating the yt-dlp program...");
            try
            {
                var (ok, text) = await WebAudioManager.UpdateAsync(_cts.Token);
                SetBusy(false);
                ResetProgress();
                string version = await WebAudioManager.VersionAsync(CancellationToken.None);
                TxtVersion.Text = version.Length > 0 ? Loc.F("Str_WebAudio_Version", "yt-dlp version {0}", version) : "—";
                ShowStatus(ok ? Loc.F("Str_WebAudio_UpdateDone", "The yt-dlp program is up to date. {0}", text) : Loc.F("Str_WebAudio_UpdateFailed", "The update did not work: {0}", text), ok ? StatusKind.Success : StatusKind.Warning);
            }
            catch (OperationCanceledException)
            {
                SetBusy(false);
                ResetProgress();
            }
            catch (Exception ex)
            {
                Log.Warn("Web video: could not update yt-dlp", ex);
                SetBusy(false);
                ResetProgress();
                ShowStatus(Loc.F("Str_WebAudio_UpdateFailed", "The update did not work: {0}", ex.Message), StatusKind.Warning);
            }
        }

        // =================================================================
        //  State and messages
        // =================================================================

        private void ShowPercent(int percent)
        {
            Bar.IsIndeterminate = false;
            Bar.Value = percent;
            TxtPercent.Text = percent + "%";
        }

        private void ResetProgress()
        {
            Bar.IsIndeterminate = false;
            Bar.Value = 0;
            TxtPercent.Text = "";
            UpdateEmpty();
        }

        private void UpdateRunButton()
        {
            TxtStart.Text = _busy ? Loc.T("Str_WebAudio_Stop", "Stop") : Loc.T("Str_WebVideo_Save", "Save the video");
            IconStart.Kind = _busy ? PackIconKind.Stop : PackIconKind.DownloadOutline;
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            SidebarStack.IsEnabled = !busy;
            TxtUrl.IsEnabled = BtnPaste.IsEnabled = BtnSignIn.IsEnabled = !busy;
            BtnCheck.IsEnabled = !busy;
            UpdateRunButton();
            if (!busy) Bar.IsIndeterminate = false;
        }

        private enum StatusKind { Success, Warning, Error }

        private void ShowStatus(string text, StatusKind kind)
        {
            (string bg, string fg, PackIconKind icon) = kind switch
            {
                StatusKind.Error => ("StatusErrorBg", "StatusErrorFg", PackIconKind.AlertCircleOutline),
                StatusKind.Warning => ("StatusWarningBg", "StatusWarningFg", PackIconKind.AlertOutline),
                _ => ("StatusSuccessBg", "StatusSuccessFg", PackIconKind.CheckCircleOutline),
            };
            StatusBanner.SetResourceReference(Border.BackgroundProperty, bg);
            TxtStatus.SetResourceReference(TextBlock.ForegroundProperty, fg);
            StatusIcon.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, fg);
            StatusIcon.Kind = icon;
            TxtStatus.Text = text;
            StatusBanner.Visibility = Visibility.Visible;
        }

        private void HideStatus() => StatusBanner.Visibility = Visibility.Collapsed;

        /// <summary>Called when the window closes: stops yt-dlp (a stopped run removes its own temp files, the sign-in file with them).</summary>
        public void CancelActiveRun()
        {
            _cts?.Cancel();
            ForgetSignIn();
        }
    }
}
