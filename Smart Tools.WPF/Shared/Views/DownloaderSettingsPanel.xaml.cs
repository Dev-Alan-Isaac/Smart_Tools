using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Modules;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>The yt-dlp program's version and update button (the Settings page both web savers share).</summary>
    public partial class DownloaderSettingsPanel : UserControl
    {
        private bool _updating;

        public DownloaderSettingsPanel() => InitializeComponent();

        /// <summary>Called each time the section opens.</summary>
        public async void Load()
        {
            if (_updating) return;
            BtnUpdate.IsEnabled = WebAudioManager.IsAvailable;
            if (!WebAudioManager.IsAvailable)
            {
                TxtVersion.Text = Loc.T("Str_Settings_DownloaderMissing", "The yt-dlp or FFmpeg program is missing from this copy of Smart Tools (Engines\\YTDLP, Engines\\FFMPEG).");
                return;
            }
            await ShowVersionAsync();
        }

        private async System.Threading.Tasks.Task ShowVersionAsync()
        {
            TxtVersion.Text = Loc.T("Str_WebAudio_VersionReading", "Reading the version...");
            try
            {
                string version = await WebAudioManager.VersionAsync(CancellationToken.None);
                TxtVersion.Text = version.Length > 0 ? Loc.F("Str_WebAudio_Version", "yt-dlp version {0}", version) : "\u2014";
            }
            catch (Exception ex)
            {
                Log.Warn("Settings: could not read the yt-dlp version", ex);
                TxtVersion.Text = "\u2014";
            }
        }

        private async void BtnUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_updating || !WebAudioManager.IsAvailable) return;
            _updating = true;
            BtnUpdate.IsEnabled = false;
            Bar.Visibility = Visibility.Visible;
            ShowStatus(Loc.T("Str_WebAudio_Updating", "Updating the yt-dlp program..."), "TextSecondary");
            try
            {
                var (ok, text) = await WebAudioManager.UpdateAsync(CancellationToken.None);
                await ShowVersionAsync();
                ShowStatus(ok ? Loc.F("Str_WebAudio_UpdateDone", "The yt-dlp program is up to date. {0}", text) : Loc.F("Str_WebAudio_UpdateFailed", "The update did not work: {0}", text),
                    ok ? "StatusSuccessFg" : "StatusWarningFg");
            }
            catch (Exception ex)
            {
                Log.Warn("Settings: could not update yt-dlp", ex);
                ShowStatus(Loc.F("Str_WebAudio_UpdateFailed", "The update did not work: {0}", ex.Message), "StatusWarningFg");
            }
            finally
            {
                _updating = false;
                BtnUpdate.IsEnabled = true;
                Bar.Visibility = Visibility.Collapsed;
            }
        }

        private void BtnOpen_Click(object sender, RoutedEventArgs e) => ShortcutManager.OpenToolRequested?.Invoke((string)((FrameworkElement)sender).Tag);

        private void ShowStatus(string text, string brush)
        {
            TxtStatus.Text = text;
            TxtStatus.SetResourceReference(TextBlock.ForegroundProperty, brush);
            TxtStatus.Visibility = Visibility.Visible;
        }
    }
}
