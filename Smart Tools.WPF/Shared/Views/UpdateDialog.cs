using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Modules;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Control = System.Windows.Controls.Control;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace Smart_Tools.WPF.Views
{
    /// <summary>What the user answered to "a new version is out".</summary>
    public enum UpdateChoice
    {
        Later,
        OpenedGitHub,
        Skip,
    }

    /// <summary>
    /// "A new version is available": the version, its notes from GitHub, and Open on GitHub / Skip this version / Later. It only opens the
    /// release page in the browser; nothing is downloaded by the app.
    /// </summary>
    internal static class UpdateDialog
    {
        /// <summary>
        /// Asks GitHub and, when a newer version is out, shows the prompt. <paramref name="userAsked"/> (Settings > Check now) also shows a
        /// version the user skipped. The time of the check is only kept when it got an answer and any prompt could really be shown, so a
        /// check that fails or happens while the window is hidden is tried again at the next start.
        /// </summary>
        public static async Task<UpdateCheckResult> CheckAndAskAsync(bool userAsked)
        {
            string current = AppMode.VersionText();
            var result = await UpdateCheck.CheckAsync(current);
            if (result.Outcome == UpdateCheckOutcome.Failed)
            {
                Log.Info($"Update check failed: {result.Problem}");
                return result;
            }
            if (result is { Outcome: UpdateCheckOutcome.NewVersion, Release: { } release }
                && (userAsked || !string.Equals(AppSettingsStore.SkippedUpdateVersion, release.Version, StringComparison.OrdinalIgnoreCase)))
            {
                if (Show(release, current) is not { } choice) return result;   // no window to show it in: ask again next time
                if (choice == UpdateChoice.Skip) AppSettingsStore.SkippedUpdateVersion = release.Version;
            }
            AppSettingsStore.LastUpdateCheckUtc = DateTime.UtcNow;
            AppSettingsStore.Save();
            return result;
        }

        /// <summary>The prompt; null when no window could show it.</summary>
        public static UpdateChoice? Show(ReleaseInfo release, string currentVersion)
        {
            var choice = UpdateChoice.Later;
            bool shown = AppModal.Present(null, close =>
            {
                var root = new DockPanel();

                var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
                var icon = new PackIcon { Kind = PackIconKind.Github, Width = 30, Height = 30, VerticalAlignment = VerticalAlignment.Center };
                icon.SetResourceReference(Control.ForegroundProperty, "AccentColor");
                head.Children.Add(icon);
                var heading = AppModal.Heading(AppModal.Text("Str_Update_Heading", "A new version is available"), 0);
                heading.FontSize = 18;
                heading.Margin = new Thickness(12, 0, 0, 0);
                heading.VerticalAlignment = VerticalAlignment.Center;
                head.Children.Add(heading);
                DockPanel.SetDock(head, Dock.Top);
                root.Children.Add(head);

                var versions = new TextBlock
                {
                    Text = Loc.F("Str_Update_Versions", "Smart Tools {0} is out. You have {1}. Do you want to get it?", release.Version, currentVersion),
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 13,
                    Margin = new Thickness(0, 0, 0, 12),
                };
                versions.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                DockPanel.SetDock(versions, Dock.Top);
                root.Children.Add(versions);

                var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
                var skip = AppModal.MakeButton(AppModal.Text("Str_Update_Skip", "Skip this version"), primary: false);
                skip.Click += (_, _) => { choice = UpdateChoice.Skip; close(); };
                var later = AppModal.MakeButton(AppModal.Text("Str_Update_Later", "Later"), primary: false);
                later.Margin = new Thickness(8, 0, 0, 0);
                later.Click += (_, _) => { choice = UpdateChoice.Later; close(); };
                var open = AppModal.MakeButton(AppModal.Text("Str_Update_Open", "Open on GitHub"), primary: true, PackIconKind.OpenInNew);
                open.Margin = new Thickness(8, 0, 0, 0);
                open.Click += (_, _) =>
                {
                    choice = OpenPage(release.PageUrl) ? UpdateChoice.OpenedGitHub : UpdateChoice.Later;
                    close();
                };
                buttons.Children.Add(skip);
                buttons.Children.Add(later);
                buttons.Children.Add(open);
                DockPanel.SetDock(buttons, Dock.Bottom);
                root.Children.Add(buttons);

                if (release.Notes.Length > 0)
                {
                    var notesTitle = new TextBlock { Text = release.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6), TextTrimming = TextTrimming.CharacterEllipsis };
                    notesTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                    DockPanel.SetDock(notesTitle, Dock.Top);
                    root.Children.Add(notesTitle);
                    var notes = new TextBlock { Text = release.Notes, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
                    notes.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                    root.Children.Add(new ScrollViewer { Content = notes, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
                }

                AppModal.CancelOnEscape(root, close);
                return (root, open);
            }, 460, 580);
            return shown ? choice : null;
        }

        /// <summary>Opens a GitHub page in the default browser (nothing else is ever opened from here).</summary>
        private static bool OpenPage(string url)
        {
            if (!UpdateCheck.IsGitHubPage(url)) url = UpdateCheck.ReleasesPage;
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
                return true;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Log.Info($"Couldn't open the release page: {ex.Message}");
                return false;
            }
        }
    }
}
