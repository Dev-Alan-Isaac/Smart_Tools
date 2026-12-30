using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using Smart_Tools.WPF.Modules;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>The "Game parts" section of Settings (UI only): the part list's address and update, and the processors and cards the user adds by hand.</summary>
    public partial class GamePartsSettingsPanel : UserControl
    {
        /// <summary>One line of "My parts".</summary>
        public sealed record MineRow(string Name, int Score, bool IsGpu)
        {
            public string ScoreText => Score.ToString("N0", CultureInfo.CurrentCulture);
            public PackIconKind Icon => IsGpu ? PackIconKind.ExpansionCard : PackIconKind.Chip;
        }

        private const int MaxMine = 200;
        private GameBottleneckSettings _settings = new();
        private CancellationTokenSource? _cts;
        private bool _loading;

        /// <summary>A setting was saved; the host shows its "Saved" pill.</summary>
        public event Action? SettingChanged;

        public GamePartsSettingsPanel() => InitializeComponent();

        /// <summary>Called each time the section opens.</summary>
        public void Load()
        {
            _loading = true;
            _settings = GameBottleneckManager.LoadSettings();
            GameBottleneckManager.LoadAll();
            TxtListUrl.Text = _settings.ListUrl;
            ShowListInfo();
            FillSimilar();
            ShowMine();
            _loading = false;
        }

        private bool IsGpu => RadioGpu.IsChecked == true;

        private void ShowListInfo() =>
            TxtListInfo.Text = Loc.F(GameBottleneckManager.UsingDownloadedList ? "Str_Bottleneck_ListInfoDownloaded" : "Str_Bottleneck_ListInfoBuiltIn",
                GameBottleneckManager.UsingDownloadedList ? "Downloaded list {0} · {1} processors · {2} cards" : "Built-in list {0} · {1} processors · {2} cards",
                HardwareScores.ActiveVersion, HardwareScores.CpuCount, HardwareScores.GpuCount);

        // ---- the list and its address

        private void TxtListUrl_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            string text = TxtListUrl.Text.Trim();
            _settings.ListUrl = text.Length > 0 ? text : GameBottleneckManager.DefaultListUrl;
            if (text.Length == 0) TxtListUrl.Text = _settings.ListUrl;
            if (GameBottleneckManager.LoadSettings().ListUrl == _settings.ListUrl) return;
            GameBottleneckManager.SaveSettings(_settings);
            SettingChanged?.Invoke();
        }

        private void BtnResetUrl_Click(object sender, RoutedEventArgs e)
        {
            TxtListUrl.Text = GameBottleneckManager.DefaultListUrl;
            TxtListUrl_LostFocus(sender, e);
        }

        private async void BtnUpdate_Click(object sender, RoutedEventArgs e)
        {
            TxtListUrl_LostFocus(sender, e);
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            BtnUpdate.IsEnabled = false;
            Bar.Visibility = Visibility.Visible;
            ShowStatus(Loc.T("Str_Bottleneck_ListUpdating", "Downloading the part list..."), "TextSecondary");
            try
            {
                var result = await GameBottleneckManager.UpdateListAsync(_settings.ListUrl, _cts.Token);
                GameBottleneckManager.ApplyMyParts(_settings);   // the update rebuilt the table: put the user's parts back on top
                string text = result.Ok
                    ? Loc.F("Str_Bottleneck_ListUpdated", "Part list updated to {0}: {1} processors and {2} cards.", result.Version, result.Cpus, result.Gpus)
                    : result.Error switch
                    {
                        ListUpdateError.Address => Loc.T("Str_Bottleneck_ListBadAddress", "The address must be a web address starting with https://."),
                        ListUpdateError.TooBig => Loc.T("Str_Bottleneck_ListTooBig", "That file is too big to be a part list."),
                        ListUpdateError.Invalid => Loc.T("Str_Bottleneck_ListInvalid", "The file at that address is not a valid part list, so nothing was changed."),
                        _ => Loc.T("Str_Bottleneck_ListNetwork", "The part list could not be downloaded. Check the internet connection and the address."),
                    } + " " + Loc.T("Str_Settings_PartsAddYourself", "You can still add a part yourself below.");
                ShowListInfo();
                FillSimilar();
                ShowStatus(text, result.Ok ? "StatusSuccessFg" : "StatusWarningFg");
            }
            catch (OperationCanceledException) { }
            finally
            {
                BtnUpdate.IsEnabled = true;
                Bar.Visibility = Visibility.Collapsed;
            }
        }

        private void ShowStatus(string text, string brush)
        {
            TxtStatus.Text = text;
            TxtStatus.SetResourceReference(TextBlock.ForegroundProperty, brush);
            TxtStatus.Visibility = Visibility.Visible;
        }

        // ---- my own parts

        private void FillSimilar()
        {
            _loading = true;
            CmbSimilar.ItemsSource = IsGpu ? HardwareScores.AllGpus : HardwareScores.AllCpus;
            CmbSimilar.SelectedIndex = -1;
            _loading = false;
        }

        private void Kind_Click(object sender, RoutedEventArgs e) => FillSimilar();

        private void CmbSimilar_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || CmbSimilar.SelectedItem is not HardwarePart part) return;
            TxtScore.Text = part.Score.ToString(CultureInfo.InvariantCulture);
        }

        private void ShowMine()
        {
            var rows = _settings.MyCpus.Select(p => new MineRow(p.Name, p.Score, false))
                .Concat(_settings.MyGpus.Select(p => new MineRow(p.Name, p.Score, true))).ToList();
            MineList.ItemsSource = rows;
            TxtMineEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtMineTitle.Visibility = Visibility.Visible;
        }

        private void BtnAdd_Click(object sender, RoutedEventArgs e)
        {
            string name = TxtName.Text.Trim();
            if (name.Length < 2)
            {
                ShowAddStatus(Loc.T("Str_Settings_PartsNeedName", "Type the part's name (at least 2 letters)."), "StatusWarningFg");
                return;
            }
            if (!int.TryParse(TxtScore.Text.Trim().Replace(",", "").Replace(".", ""), NumberStyles.None, CultureInfo.InvariantCulture, out int score) || score is < 1 or > 250000)
            {
                ShowAddStatus(Loc.T("Str_Settings_PartsNeedScore", "Type a score from 1 to 250,000, or pick a similar part to copy its score."), "StatusWarningFg");
                return;
            }
            var list = IsGpu ? _settings.MyGpus : _settings.MyCpus;
            list.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));   // the same name is replaced
            if (_settings.MyCpus.Count + _settings.MyGpus.Count >= MaxMine)
            {
                ShowAddStatus(Loc.F("Str_Settings_PartsTooMany", "You can keep up to {0} parts of your own.", MaxMine), "StatusWarningFg");
                return;
            }
            list.Add(new MyPart { Name = name, Score = score });
            Persist();
            TxtName.Text = "";
            TxtScore.Text = "";
            CmbSimilar.SelectedIndex = -1;
            ShowAddStatus(Loc.F("Str_Settings_PartsAdded", "{0} added. The Game Bottleneck Checker can use it now.", name), "StatusSuccessFg");
        }

        private void BtnRemoveMine_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not MineRow row) return;
            (row.IsGpu ? _settings.MyGpus : _settings.MyCpus).RemoveAll(p => p.Name == row.Name && p.Score == row.Score);
            Persist();
        }

        private void Persist()
        {
            GameBottleneckManager.SaveSettings(_settings);
            GameBottleneckManager.ApplyMyParts(_settings);
            ShowListInfo();
            FillSimilar();
            ShowMine();
            SettingChanged?.Invoke();
        }

        private void ShowAddStatus(string text, string brush)
        {
            TxtAddStatus.Text = text;
            TxtAddStatus.SetResourceReference(TextBlock.ForegroundProperty, brush);
            TxtAddStatus.Visibility = Visibility.Visible;
        }
    }
}