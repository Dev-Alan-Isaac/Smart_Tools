using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using RadioButton = System.Windows.Controls.RadioButton;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// The pages of Settings: the menu, the page header and the menu's search. To add a tool's page, put its panel in
    /// SettingsView.xaml and one line in <see cref="BuildPages"/>.
    /// </summary>
    public partial class SettingsView
    {
        /// <summary>One settings page. A tool's page has the tool's id and takes its name, description and icon from the catalog.</summary>
        private sealed record SettingsPage(string Id, string Icon, string NameKey, string HintKey, FrameworkElement Panel, Action? Load, bool IsTool)
        {
            public RadioButton Nav { get; set; } = null!;
        }

        private readonly List<SettingsPage> _pages = new();
        private SettingsPage _page = null!;

        /// <summary>Set by another page before opening Settings, to land on one page (a tool's id). Cleared once used.</summary>
        public static string? RequestedSection { get; set; }

        private void BuildPages()
        {
            PageHogs.Use(ResourceHogRecorder.Instance);
            PageBandwidth.Use(BandwidthRecorder.Instance);

            AddApp("appearance", "PaletteOutline", "Str_Settings_NavAppearance", "Str_Settings_HintAppearance", PageAppearance, LoadGeneralSettings);
            AddApp("behavior", "TuneVariant", "Str_CodeToolkit_Behaviour", "Str_Settings_HintBehavior", PageBehavior, LoadGeneralSettings);
            AddApp("installation", "PackageVariantClosed", "Str_Settings_NavInstallation", "Str_Settings_HintInstallation", PageInstallation, LoadInstallationPage);
            AddApp("shortcuts", "KeyboardOutline", "Str_Settings_NavShortcuts", "Str_Settings_HintShortcuts", PageShortcuts, LoadShortcutSettings);
            AddApp("event-days", "CalendarStar", "Str_Settings_NavEventDays", "Str_Settings_HintEventDays", PageEventDays, PageEventDays.Load);
            AddApp("diagnostics", "HeartPulse", "Str_Settings_NavDiagnostics", "Str_Settings_HintDiagnostics", PageDiagnostics, null);

            AddTool("organize-files", PageOrganize, PageOrganize.Load);
            AddTool("search-files", PageSearch, PageSearch.Load);
            AddTool("mock-data", PageMockData, PageMockData.Load);
            AddTool("password-vault", PageVault, LoadVaultSettings);
            AddTool("media-viewer", PageMedia, LoadMediaViewerSettings);
            AddTool("clipboard-history", PageClipboard, PageClipboard.Load);
            AddTool("screen-ocr", PageOcr, PageOcr.Load);
            AddTool("translate", PageTranslate, PageTranslate.Load);
            AddTool("speech-studio", PageSpeech, PageSpeech.Load);
            AddTool("texture-pack", PageTexturePack, PageTexturePack.Load);
            AddTool("resource-hogs", PageHogs, PageHogs.Load);
            AddTool("bandwidth-per-app", PageBandwidth, PageBandwidth.Load);
            AddTool("drive-health", PageDriveHealth, PageDriveHealth.Load);
            // One page for two tools: they run the same yt-dlp program.
            Add(new SettingsPage("web-download", "CloudDownloadOutline", "Str_Settings_NavWebDownload", "Str_Settings_HintWebDownload", PageWebDownload, PageWebDownload.Load, true), NavTools);
            AddTool("game-bottleneck", PageGameParts, PageGameParts.Load);
            AddTool("system-monitor", PageSystemMonitor, () => RowSystemMonitor.Select(SystemMonitorManager.LoadSettings().RefreshMs.ToString()));
            AddTool("hardware-sensors", PageSensors, PageSensors.Load);
            AddTool("process-killer", PageProcessKiller, () => RowProcessKiller.Select(ProcessKillerManager.LoadSettings().RefreshSeconds.ToString()));
            AddTool("event-log-explorer", PageEventExplorer, () => RowEventExplorer.Select(EventExplorerManager.LoadSettings().LiveSeconds.ToString()));

            PageClipboard.SettingChanged += SaveAndConfirm;
            PageOcr.SettingChanged += SaveAndConfirm;
            PageTranslate.SettingChanged += SaveAndConfirm;
            PageTexturePack.SettingChanged += SaveAndConfirm;
            PageHogs.SettingChanged += SaveAndConfirm;
            PageBandwidth.SettingChanged += SaveAndConfirm;
            PageDriveHealth.SettingChanged += SaveAndConfirm;
            PageEventDays.SettingChanged += SaveAndConfirm;
            PageOrganize.SettingChanged += SaveAndConfirm;
            PageSearch.SettingChanged += SaveAndConfirm;
            PageMockData.SettingChanged += SaveAndConfirm;
            PageGameParts.SettingChanged += SaveAndConfirm;
            PageSensors.SettingChanged += SaveAndConfirm;

            SortTools();
            ShowPage(_pages[0]);
        }

        private void AddApp(string id, string icon, string nameKey, string hintKey, FrameworkElement panel, Action? load) =>
            Add(new SettingsPage(id, icon, nameKey, hintKey, panel, load, false), NavApp);

        private void AddTool(string id, FrameworkElement panel, Action? load) =>
            Add(new SettingsPage(id, ToolCatalogManager.Find(id)!.Icon, $"Str_Tool_{id}_Name", $"Str_Tool_{id}_Description", panel, load, true), NavTools);

        private void Add(SettingsPage page, Panel nav)
        {
            var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            text.SetResourceReference(TextBlock.TextProperty, page.NameKey);
            var icon = new PackIcon { Kind = KindOf(page.Icon), Width = 17, Height = 17, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            var content = new DockPanel();
            content.Children.Add(icon);
            content.Children.Add(text);

            page.Nav = new RadioButton { Content = content, GroupName = "SettingsNav", Tag = page };
            page.Nav.SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty, page.NameKey);
            page.Nav.SetResourceReference(StyleProperty, "NavButtonStyle");
            page.Nav.Click += (_, _) => ShowPage(page);
            _pages.Add(page);
            nav.Children.Add(page.Nav);
        }

        private static PackIconKind KindOf(string name) => Enum.TryParse(name, out PackIconKind kind) ? kind : PackIconKind.CogOutline;

        /// <summary>Tools are listed by name, so the order depends on the language.</summary>
        private void SortTools()
        {
            NavTools.Children.Clear();
            foreach (var page in _pages.Where(p => p.IsTool).OrderBy(p => Str(p.NameKey, p.Id), StringComparer.CurrentCultureIgnoreCase))
                NavTools.Children.Add(page.Nav);
        }

        private void ShowPage(SettingsPage page)
        {
            bool same = ReferenceEquals(_page, page);
            _page = page;
            page.Nav.IsChecked = true;
            page.Nav.BringIntoView();
            foreach (var p in _pages) p.Panel.Visibility = ReferenceEquals(p, page) ? Visibility.Visible : Visibility.Collapsed;

            IconPage.Kind = KindOf(page.Icon);
            TxtPageName.SetResourceReference(TextBlock.TextProperty, page.NameKey);
            TxtPageHint.SetResourceReference(TextBlock.TextProperty, page.HintKey);
            BtnOpenTool.Visibility = ToolCatalogManager.Find(page.Id) != null ? Visibility.Visible : Visibility.Collapsed;

            // Read again each time: the tool may have changed its settings since the page was last shown.
            page.Load?.Invoke();
            if (same) return;
            _savedTimer.Stop();
            SavedPill.Visibility = Visibility.Collapsed;   // it belonged to the page before
            UiMotion.FadeIn(page.Panel, 6);
            ContentScroller.ScrollToTop();
        }

        private void BtnOpenTool_Click(object sender, RoutedEventArgs e) => ShortcutManager.OpenToolRequested?.Invoke(_page.Id);

        // ---- finding a page

        private void TxtFindPage_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_viewConstructed) return;
            string text = TxtFindPage.Text.Trim();
            foreach (var page in _pages) page.Nav.Visibility = text.Length == 0 || PageMatches(page, text) ? Visibility.Visible : Visibility.Collapsed;
            CapApp.Visibility = AnyShown(false);
            CapTools.Visibility = AnyShown(true);
            TxtNoPages.Visibility = _pages.All(p => p.Nav.Visibility != Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
        }

        private Visibility AnyShown(bool tools) =>
            _pages.Any(p => p.IsTool == tools && p.Nav.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>Enter opens the first page found, Esc clears the search.</summary>
        private void TxtFindPage_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) TxtFindPage.Text = "";
            else if (e.Key == Key.Enter && NavApp.Children.OfType<RadioButton>().Concat(NavTools.Children.OfType<RadioButton>())
                         .FirstOrDefault(n => n.Visibility == Visibility.Visible)?.Tag is SettingsPage first) ShowPage(first);
            else return;
            e.Handled = true;
        }

        /// <summary>Looks in the page's name, its description and the names and explanations of its options.</summary>
        private bool PageMatches(SettingsPage page, string text) =>
            Str(page.NameKey, "").Contains(text, StringComparison.CurrentCultureIgnoreCase)
            || Str(page.HintKey, "").Contains(text, StringComparison.CurrentCultureIgnoreCase)
            || TextsOf(page.Panel).Any(t => t.Contains(text, StringComparison.CurrentCultureIgnoreCase));

        private static IEnumerable<string> TextsOf(DependencyObject root)
        {
            if (root is SettingRow row)
            {
                yield return row.Title ?? "";
                yield return row.Hint ?? "";
            }
            else if (root is TextBlock block) yield return block.Text;
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach (string text in TextsOf(child)) yield return text;
        }

        // ---- pages with only a refresh rate

        private void SystemMonitor_Chosen(string value)
        {
            var settings = SystemMonitorManager.LoadSettings();
            settings.RefreshMs = int.Parse(value);
            SystemMonitorManager.SaveSettings(settings);
            SaveAndConfirm();
        }

        private void ProcessKiller_Chosen(string value)
        {
            var settings = ProcessKillerManager.LoadSettings();
            settings.RefreshSeconds = int.Parse(value);
            ProcessKillerManager.SaveSettings(settings);
            SaveAndConfirm();
        }

        private void EventExplorer_Chosen(string value)
        {
            var settings = EventExplorerManager.LoadSettings();
            settings.LiveSeconds = int.Parse(value);
            EventExplorerManager.SaveSettings(settings);
            SaveAndConfirm();
        }
    }
}
