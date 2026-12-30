using System.IO;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Modules;
using System.Windows.Data;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// Settings view - UI only. Data lives in <see cref="AppSettingsStore"/>;
    /// checks and clean-up in <see cref="SettingsManager"/>. Every change is
    /// saved straight away (the old view previewed a theme without saving it,
    /// so the app looked different from what it would start with).
    /// </summary>
    public partial class SettingsView : UserControl
    {
        private string DialogTitle => Str("Str_Tool_settings_Name", "Settings");

        private readonly DispatcherTimer _savedTimer;
        private bool _applying;
        private readonly bool _viewConstructed;

        public SettingsView()
        {
            InitializeComponent();

            _savedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
            _savedTimer.Tick += (_, _) =>
            {
                _savedTimer.Stop();
                UiMotion.FadeVisibility(SavedPill, false);
            };

            ShortcutManager.RefreshTitles();
            _shortcutsView = new ListCollectionView(ShortcutManager.Bindings) { Filter = ShortcutMatches };
            _shortcutsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Smart_Tools.WPF.Models.ShortcutBinding.GroupTitle)));
            _shortcutsView.SortDescriptions.Add(new SortDescription(nameof(Smart_Tools.WPF.Models.ShortcutBinding.SortKey), ListSortDirection.Ascending));
            _shortcutsView.SortDescriptions.Add(new SortDescription(nameof(Smart_Tools.WPF.Models.ShortcutBinding.Title), ListSortDirection.Ascending));
            ShortcutsList.ItemsSource = _shortcutsView;
            ShortcutsList.AddHandler(KeyRecorderBox.ChordChangedEvent, new RoutedEventHandler(ShortcutChordChanged));
            ShortcutsList.AddHandler(KeyRecorderBox.ChordRejectedEvent, new RoutedEventHandler(ShortcutChordRejected));

            BuildPages();
            _viewConstructed = true;
        }

        private readonly ListCollectionView _shortcutsView;

        private static bool Matches(TextBox? search, params string?[] fields)
        {
            string text = search?.Text.Trim() ?? "";
            if (text.Length == 0) return true;
            foreach (var f in fields)
                if (f != null && f.Contains(text, StringComparison.CurrentCultureIgnoreCase)) return true;
            return false;
        }

        /// <summary>Called from MainWindow.Window_Closing: stops timers and saves anything typed but not yet saved.</summary>
        public void CancelActiveRun()
        {
            _savedTimer.Stop();
            AppSettingsStore.Save();
        }

        // =================================================================
        //  Password vault (logic: PasswordVaultManager settings file)
        // =================================================================

        private void LoadVaultSettings()
        {
            _applying = true;
            try
            {
                // Filled again each time: the texts follow the language.
                CmbVaultAutoLock.Items.Clear();
                    foreach (int m in PasswordVaultManager.AutoLockChoices)
                        CmbVaultAutoLock.Items.Add(new ComboBoxItem { Tag = m, Content = m == 0 ? Str("Str_Vault_Never", "Never") : string.Format(Str("Str_Vault_Minutes", "{0} min"), m) });
                CmbVaultClipboard.Items.Clear();
                    foreach (int s in PasswordVaultManager.ClipboardChoices)
                        CmbVaultClipboard.Items.Add(new ComboBoxItem { Tag = s, Content = string.Format(Str("Str_Vault_Seconds", "{0} s"), s) });
                var settings = PasswordVaultManager.LoadSettings();
                CmbVaultAutoLock.SelectedIndex = Math.Max(0, Array.IndexOf(PasswordVaultManager.AutoLockChoices, settings.AutoLockMinutes));
                int clip = Array.IndexOf(PasswordVaultManager.ClipboardChoices, settings.ClipboardSeconds);
                CmbVaultClipboard.SelectedIndex = clip >= 0 ? clip : Array.IndexOf(PasswordVaultManager.ClipboardChoices, 30);
                ChkVaultLockMinimize.IsChecked = settings.LockOnMinimize;
                ChkVaultLockSession.IsChecked = settings.LockOnSessionLock;
            }
            finally
            {
                _applying = false;
            }
        }

        /// <summary>Reads the vault settings file, lets <paramref name="change"/> edit it, saves it. An open vault view picks it up through SettingsSaved.</summary>
        private void ChangeVaultSettings(Func<Smart_Tools.WPF.Models.VaultSettings, bool> change)
        {
            var settings = PasswordVaultManager.LoadSettings();
            if (!change(settings)) return;
            PasswordVaultManager.SaveSettings(settings);
            SaveAndConfirm();
        }

        private void CmbVaultAutoLock_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (Ignore || CmbVaultAutoLock.SelectedItem is not ComboBoxItem { Tag: int minutes }) return;
            ChangeVaultSettings(s => { bool differs = s.AutoLockMinutes != minutes; s.AutoLockMinutes = minutes; return differs; });
        }

        private void CmbVaultClipboard_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (Ignore || CmbVaultClipboard.SelectedItem is not ComboBoxItem { Tag: int seconds }) return;
            ChangeVaultSettings(s => { bool differs = s.ClipboardSeconds != seconds; s.ClipboardSeconds = seconds; return differs; });
        }

        private void ChkVaultLockMinimize_Click(object sender, RoutedEventArgs e)
        {
            bool on = ChkVaultLockMinimize.IsChecked == true;
            ChangeVaultSettings(s => { s.LockOnMinimize = on; return true; });
        }

        private void ChkVaultLockSession_Click(object sender, RoutedEventArgs e)
        {
            bool on = ChkVaultLockSession.IsChecked == true;
            ChangeVaultSettings(s => { s.LockOnSessionLock = on; return true; });
        }

        // =================================================================
        //  Media Viewer (logic: MediaViewerManager settings file)
        // =================================================================

        private void LoadMediaViewerSettings()
        {
            _applying = true;
            try
            {
                var s = MediaViewerManager.LoadSettings();
                ChkMvWidgetStartup.IsChecked = s.ShowWidgetAtStartup;
                ChkMvRemember.IsChecked = s.RememberPlaylist;
                ChkMvSkipFast.IsChecked = s.SkipFailedImmediately;
            }
            finally
            {
                _applying = false;
            }
        }

        /// <summary>Changes only the Settings page's fields of the Media Viewer file. An open Media Viewer picks it up through SettingsChanged.</summary>
        private void ChangeMediaViewerSettings(Action<Smart_Tools.WPF.Models.MediaViewerSettings> change)
        {
            MediaViewerManager.UpdateSettings(change);
            SaveAndConfirm();
        }

        private void ChkMvWidgetStartup_Click(object sender, RoutedEventArgs e)
        {
            bool on = ChkMvWidgetStartup.IsChecked == true;
            ChangeMediaViewerSettings(s => s.ShowWidgetAtStartup = on);
        }

        private void ChkMvSkipFast_Click(object sender, RoutedEventArgs e)
        {
            bool on = ChkMvSkipFast.IsChecked == true;
            ChangeMediaViewerSettings(s => s.SkipFailedImmediately = on);
        }

        /// <summary>Turning "remember" off also drops what was saved, so nothing old comes back if it's turned on later.</summary>
        private void ChkMvRemember_Click(object sender, RoutedEventArgs e)
        {
            bool on = ChkMvRemember.IsChecked == true;
            ChangeMediaViewerSettings(s =>
            {
                s.RememberPlaylist = on;
                if (!on)
                {
                    s.Sources = new();
                    s.LastItem = "";
                }
            });
        }

        private void BtnMvForget_Click(object sender, RoutedEventArgs e) =>
            ChangeMediaViewerSettings(s =>
            {
                s.Sources = new();
                s.LastItem = "";
            });

        private void BtnMvResetWidget_Click(object sender, RoutedEventArgs e) =>
            ChangeMediaViewerSettings(s =>
            {
                s.WidgetLeft = null;
                s.WidgetTop = null;
                s.WidgetWidth = null;
                s.WidgetHeight = null;
            });

        private void Root_Loaded(object sender, RoutedEventArgs e)
        {
            SortTools();   // the language may have changed since the page was built

            var requested = _pages.Find(p => p.Id == RequestedSection);
            RequestedSection = null;
            ShowPage(requested ?? _page);
        }

        private bool Ignore => !_viewConstructed || _applying;

        // =================================================================
        //  Keyboard shortcuts (logic: ShortcutManager)
        // =================================================================

        private string? _shortcutsLanguage;

        private void LoadShortcutSettings()
        {
            _applying = true;
            try
            {
                ChkGlobalHotkeys.IsChecked = AppSettingsStore.GlobalHotkeysEnabled;
            }
            finally
            {
                _applying = false;
            }

            // Drawing the long list again takes most of a second, so only when its texts changed language.
            if (_shortcutsLanguage == AppSettingsStore.Language) return;
            _shortcutsLanguage = AppSettingsStore.Language;
            ShortcutManager.RefreshTitles();
            _shortcutsView.Refresh();
            UpdateShortcutsEmpty();
        }

        private bool ShortcutMatches(object item)
        {
            string text = TxtShortcutSearch?.Text.Trim() ?? "";
            if (text.Length == 0 || item is not Smart_Tools.WPF.Models.ShortcutBinding b) return true;
            return b.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                   || b.GroupTitle.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                   || b.ChordText.Contains(text, StringComparison.OrdinalIgnoreCase);
        }

        private void UpdateShortcutsEmpty() =>
            ShortcutsEmpty.Visibility = _shortcutsView.IsEmpty ? Visibility.Visible : Visibility.Collapsed;

        private void TxtShortcutSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (Ignore) return;
            _shortcutsView.Refresh();
            UpdateShortcutsEmpty();
        }

        private void ChkGlobalHotkeys_Click(object sender, RoutedEventArgs e)
        {
            ShortcutManager.SetGlobalHotkeysEnabled(ChkGlobalHotkeys.IsChecked == true);
            SaveAndConfirm();
        }

        private void ChkCloseToTray_Click(object sender, RoutedEventArgs e)
        {
            AppSettingsStore.CloseToTray = ChkCloseToTray.IsChecked == true;
            SaveAndConfirm();
        }

        // =================================================================
        //  Installation: portable or installed (logic: AppMode, AppInstaller)
        // =================================================================

        private string InstallStr(string key, string fallback) => TryFindResource(key) as string ?? fallback;

        /// <summary>Installation, updates and the settings file.</summary>
        private void LoadInstallationPage()
        {
            LoadGeneralSettings();
            LoadInstallation();
            RowSettingsFile.Hint = AppSettingsStore.SettingsFilePath;
            TxtLoadProblem.Text = AppSettingsStore.LoadProblem ?? "";
            LoadProblemBanner.Visibility = AppSettingsStore.LoadProblem != null ? Visibility.Visible : Visibility.Collapsed;
        }

        private void LoadInstallation()
        {
            var mode = AppMode.Current;
            string version = AppMode.VersionText();

            (string title, string details) = mode switch
            {
                AppRunMode.Portable => (InstallStr("Str_Install_ModePortable", "Portable"),
                    string.Format(InstallStr("Str_Install_DetailsPortable", "Runs from {0}. Settings are in {1}."), AppMode.ExeFolder, AppPaths.DataRoot)),
                AppRunMode.Installed => (InstallStr("Str_Install_ModeInstalled", "Installed"),
                    string.Format(InstallStr("Str_Install_DetailsInstalled", "Installed in {0}. Settings are in {1}."), AppMode.ExeFolder, AppPaths.DataRoot)),
                AppRunMode.LegacyMsi => (InstallStr("Str_Install_ModeMsi", "Installed with Setup (Windows installer)"),
                    string.Format(InstallStr("Str_Install_DetailsMsi", "Installed in {0}. To remove it, use Windows Settings > Apps."), AppMode.ExeFolder)),
                AppRunMode.Development => (InstallStr("Str_Install_ModeDev", "Development build"),
                    string.Format(InstallStr("Str_Install_DetailsLoose", "Runs from {0}. Settings are in {1}."), AppMode.ExeFolder, AppPaths.DataRoot)),
                _ => (InstallStr("Str_Install_ModeLoose", "Not installed"),
                    string.Format(InstallStr("Str_Install_DetailsLoose", "Runs from {0}. Settings are in {1}."), AppMode.ExeFolder, AppPaths.DataRoot)),
            };
            RowInstallMode.Title = version.Length > 0 ? $"{title} - {InstallStr("Str_Install_Version", "version")} {version}" : title;
            RowInstallMode.Hint = details;

            bool dev = mode == AppRunMode.Development;
            RowInstallHere.Visibility = !dev && (mode is AppRunMode.Portable or AppRunMode.Loose) ? Visibility.Visible : Visibility.Collapsed;
            RowPortableCopy.Visibility = !dev && (mode is AppRunMode.Installed or AppRunMode.Loose or AppRunMode.LegacyMsi) ? Visibility.Visible : Visibility.Collapsed;
            RowUninstall.Visibility = mode == AppRunMode.Installed ? Visibility.Visible : Visibility.Collapsed;

            TxtInstallHint.Text = mode switch
            {
                AppRunMode.Portable => InstallStr("Str_Install_HintPortable", "Installing copies this app to your user folder and keeps a copy of your settings there. The portable folder stays as it is."),
                AppRunMode.Installed => InstallStr("Str_Install_HintInstalled", "A portable copy is a folder you can put on a USB drive. It starts with a copy of your current settings."),
                AppRunMode.Development => InstallStr("Str_Install_HintDev", "This is a build from Visual Studio, so installing is turned off."),
                _ => "",
            };
            TxtInstallHint.Visibility = TxtInstallHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BtnOpenAppFolder_Click(object sender, RoutedEventArgs e) => ShellExplorer.Show(Path.Combine(AppMode.ExeFolder, AppMode.ExeName));

        /// <summary>Portable (or running loose) to installed: copy the app, register it, copy the settings, then restart into it.</summary>
        private void BtnInstallHere_Click(object sender, RoutedEventArgs e)
        {
            bool fromPortable = AppMode.Current == AppRunMode.Portable;
            if (AppModal.Show(InstallStr("Str_Install_ConfirmInstall", "Install Smart Tools on this PC? It is copied to your user folder and a Start menu shortcut is added. No administrator rights are needed."),
                    DialogTitle, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            // The settings are saved first so the copy of them is the current one.
            AppSettingsStore.Save();
            var result = CopyProgressWindow.Run(Window.GetWindow(this), InstallStr("Str_Install_Installing", "Installing Smart Tools..."),
                (progress, token) => AppInstaller.InstallAsync(AppMode.ExeFolder, desktopShortcut: true, copyPortableData: fromPortable, checkRunning: false, progress, token));
            if (result.Cancelled) return;
            if (!result.Ok || result.ExePath == null)
            {
                AppModal.Show(InstallStr("Str_Install_Failed", "Could not install: ") + result.Message, DialogTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (AppModal.Show(InstallStr("Str_Install_DoneRestart", "Smart Tools is installed. Start the installed copy now? This window will close."),
                    DialogTitle, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            RestartInto(result.ExePath);
        }

        /// <summary>Installed to a portable copy: choose an empty folder; the installed copy and its settings stay untouched.</summary>
        private void BtnPortableCopy_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = InstallStr("Str_Install_ChooseFolder", "Choose an empty folder (or a USB drive) for the portable copy."),
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

            AppSettingsStore.Save();
            string target = dialog.FolderName;
            var result = CopyProgressWindow.Run(Window.GetWindow(this), InstallStr("Str_Install_Copying", "Making a portable copy..."),
                (progress, token) => AppInstaller.MakePortableCopyAsync(target, copyData: true, progress, token));
            if (result.Cancelled) return;
            if (!result.Ok)
            {
                AppModal.Show(InstallStr("Str_Install_PortableFailed", "Could not make the portable copy: ") + result.Message, DialogTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            AppModal.Show(string.Format(InstallStr("Str_Install_PortableDone", "Done. The portable copy is in {0}. Run SmartTools.exe there; it starts with a copy of your settings."), target),
                DialogTitle, MessageBoxButton.OK, MessageBoxImage.Information);
            ShellExplorer.Show(result.ExePath!);
        }

        private void BtnUninstall_Click(object sender, RoutedEventArgs e)
        {
            if (AppModal.Show(InstallStr("Str_Install_ConfirmUninstall", "Uninstall Smart Tools from this PC?"), DialogTitle, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            bool deleteData = AppModal.Show(string.Format(InstallStr("Str_Install_DeleteData", "Also delete your settings and downloaded models?\n\n{0}\n\nChoose No to keep them in case you install again."), AppMode.InstalledDataFolder),
                DialogTitle, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

            if (Window.GetWindow(this) is MainWindow main && !main.PrepareForRestart()) return;
            AppInstaller.Uninstall(deleteData);
            System.Windows.Application.Current.Shutdown();
        }

        /// <summary>Starts another copy that waits for this one to close (so the settings it reads are the ones just saved), then closes this one.</summary>
        private void RestartInto(string exe)
        {
            if (Window.GetWindow(this) is MainWindow main && !main.PrepareForRestart()) return;
            AppSettingsStore.Save();
            AppRestartManager.StartCopy(exe);
            System.Windows.Application.Current.Shutdown();
        }

        private void ChkStartWithWindows_Click(object sender, RoutedEventArgs e)
        {
            AppSettingsStore.StartWithWindows = ChkStartWithWindows.IsChecked == true;
            ShortcutManager.ApplyStartWithWindows(AppSettingsStore.StartWithWindows);
            SaveAndConfirm();
        }

        private void ShortcutChordChanged(object sender, RoutedEventArgs e)
        {
            TxtShortcutError.Visibility = Visibility.Collapsed;
            SaveAndConfirm();
        }

        private void ShortcutChordRejected(object sender, RoutedEventArgs e)
        {
            string? code = (e.OriginalSource as KeyRecorderBox)?.RejectCode;
            TxtShortcutError.Text = code == "needsModifier"
                ? Str("Str_Shortcuts_NeedsModifier", "A global shortcut needs Ctrl, Alt or Win as well.")
                : Str("Str_Shortcuts_Reserved", "Windows keeps this key for itself. Choose another one.");
            UiMotion.FadeVisibility(TxtShortcutError, true);
        }

        private void ShortcutEnabled_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not CheckBox { DataContext: Smart_Tools.WPF.Models.ShortcutBinding b } box) return;
            ShortcutManager.SetEnabled(b, box.IsChecked == true);
            SaveAndConfirm();
        }

        private void BtnResetShortcut_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { DataContext: Smart_Tools.WPF.Models.ShortcutBinding b }) return;
            ShortcutManager.Reset(b);
            TxtShortcutError.Visibility = Visibility.Collapsed;
            SaveAndConfirm();
        }

        private void BtnResetShortcuts_Click(object sender, RoutedEventArgs e)
        {
            if (!ConfirmRemove(Str("Str_Shortcuts_ResetAllTip", "Put every shortcut back to its default"))) return;
            ShortcutManager.ResetAll();
            TxtShortcutError.Visibility = Visibility.Collapsed;
            SaveAndConfirm();
        }

        private void BtnOpenSettingsFolder_Click(object sender, RoutedEventArgs e)
        {
            System.IO.Directory.CreateDirectory(AppSettingsStore.SettingsDirectory);
            string target = System.IO.File.Exists(AppSettingsStore.SettingsFilePath) ? AppSettingsStore.SettingsFilePath : AppSettingsStore.SettingsDirectory;
            if (ShellExplorer.Show(target) != ShellExplorer.ShowResult.Shown)
                AppModal.Show(string.Format(Str("Str_Settings_MsgCantOpenFolder", "Couldn't open {0}."), AppSettingsStore.SettingsDirectory), DialogTitle, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void SaveAndConfirm()
        {
            AppSettingsStore.Save();
            if (SavedPill.Visibility != Visibility.Visible)
            {
                UiMotion.FadeVisibility(SavedPill, true);
                UiMotion.Pop(SavedPill, 0.9);
            }
            _savedTimer.Stop();
            _savedTimer.Start();
        }

        private bool ConfirmRemove(string what)
        {
            if (!AppSettingsStore.ConfirmBeforeDeleting) return true;
            return AppModal.Show(what, DialogTitle, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        }

        // =================================================================
        //  General
        // =================================================================

        private void LoadGeneralSettings()
        {
            _applying = true;
            try
            {
                string theme = SettingsManager.NormalizeTheme(AppSettingsStore.Theme);
                foreach (var radio in ThemeChoices.Children.OfType<RadioButton>())
                    radio.IsChecked = (string)radio.Tag == theme;

                string language = SettingsManager.NormalizeLanguage(AppSettingsStore.Language);
                foreach (var radio in LanguageChoices.Children.OfType<RadioButton>())
                    radio.IsChecked = (string)radio.Tag == language;

                ChkConfirmDelete.IsChecked = AppSettingsStore.ConfirmBeforeDeleting;
                ChkShowNotifications.IsChecked = AppSettingsStore.ShowDesktopNotifications;
                ChkKeepAwake.IsChecked = AppSettingsStore.KeepAwakeWhileWorking;
                ChkShowToolTips.IsChecked = AppSettingsStore.ShowToolTips;
                ChkCheckUpdates.IsChecked = AppSettingsStore.CheckForUpdates;
                ChkCloseToTray.IsChecked = AppSettingsStore.CloseToTray;
                ChkStartWithWindows.IsChecked = AppSettingsStore.StartWithWindows;
            }
            finally
            {
                _applying = false;
            }
        }

        private void RadioTheme_Click(object sender, RoutedEventArgs e)
        {
            if (Ignore || sender is not RadioButton { Tag: string theme }) return;
            AppSettingsStore.Theme = SettingsManager.NormalizeTheme(theme);
            ThemeManager.Apply(AppSettingsStore.Theme);
            SaveAndConfirm();
        }

        private void RadioLanguage_Click(object sender, RoutedEventArgs e)
        {
            if (Ignore || sender is not RadioButton { Tag: string code }) return;
            AppSettingsStore.Language = SettingsManager.NormalizeLanguage(code);
            LanguageManager.Apply(AppSettingsStore.Language);
            SortTools();
            SaveAndConfirm();
        }

        private void Behaviour_Changed(object sender, RoutedEventArgs e)
        {
            if (Ignore) return;
            AppSettingsStore.ConfirmBeforeDeleting = ChkConfirmDelete.IsChecked == true;
            AppSettingsStore.ShowDesktopNotifications = ChkShowNotifications.IsChecked == true;
            AppSettingsStore.KeepAwakeWhileWorking = ChkKeepAwake.IsChecked == true;
            KeepAwake.Refresh();   // also for a run already going
            AppSettingsStore.ShowToolTips = ChkShowToolTips.IsChecked == true;
            AppSettingsStore.CheckForUpdates = ChkCheckUpdates.IsChecked == true;
            SaveAndConfirm();
        }

        /// <summary>Asks GitHub now (also shows a version that was skipped) and says what it found beside the button.</summary>
        private async void BtnCheckUpdatesNow_Click(object sender, RoutedEventArgs e)
        {
            BtnCheckUpdatesNow.IsEnabled = false;
            RowUpdateNow.Hint = Loc.T("Str_Settings_UpdateChecking", "Checking GitHub...");
            try
            {
                var result = await UpdateDialog.CheckAndAskAsync(userAsked: true);
                RowUpdateNow.Hint = result.Outcome switch
                {
                    UpdateCheckOutcome.UpToDate => Loc.F("Str_Settings_UpdateUpToDate", "You have the latest version ({0}).", AppMode.VersionText()),
                    UpdateCheckOutcome.NewVersion => Loc.F("Str_Settings_UpdateFound", "Version {0} is available.", result.Release?.Version ?? ""),
                    _ => Loc.T("Str_Settings_UpdateFailed", "Couldn't reach GitHub. Check the internet connection and try again."),
                };
            }
            finally
            {
                BtnCheckUpdatesNow.IsEnabled = true;
            }
        }

        /// <summary>Every tool shows its first-time card again (and the cards are turned on).</summary>
        private void BtnResetToolTips_Click(object sender, RoutedEventArgs e)
        {
            AppSettingsStore.ToolTipsSeen.Clear();
            AppSettingsStore.ShowToolTips = true;
            _applying = true;
            try { ChkShowToolTips.IsChecked = true; }
            finally { _applying = false; }
            SaveAndConfirm();
        }

        private string Str(string key, string fallback) => TryFindResource(key) as string ?? fallback;
    }
}
