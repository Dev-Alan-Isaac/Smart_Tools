using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using ComboBox = System.Windows.Controls.ComboBox;
using Button = System.Windows.Controls.Button;
using Clipboard = System.Windows.Clipboard;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// The Translation languages section of Settings - UI only. The pair list, downloads, and the check for a new
    /// pair are <see cref="TranslateManager"/>; the manager is shared with the Translate page.
    /// </summary>
    public partial class TranslateSettingsPanel : UserControl
    {
        /// <summary>A setting was saved; the host shows its "Saved" pill.</summary>
        public event Action? SettingChanged;

        private readonly ObservableCollection<TranslateModelItem> _items = new();
        private readonly Dictionary<string, CancellationTokenSource> _running = new();

        public TranslateSettingsPanel()
        {
            InitializeComponent();
            ListModels.ItemsSource = _items;
            TranslateManager.PairsChanged += Load;   // also raised by this panel when a pair is added or taken off
        }

        private string S(string name, string fallback) => TryFindResource("Str_Settings_Translate" + name) as string ?? fallback;

        private string LanguageName(string code)
        {
            if (TryFindResource($"Str_Translate_Lang_{code}") is string name) return name;
            try { return System.Globalization.CultureInfo.GetCultureInfo(code).DisplayName; }
            catch (System.Globalization.CultureNotFoundException) { return code.ToUpperInvariant(); }
        }

        /// <summary>The languages offered in the two lists; any other code can be typed. Japanese is "ja" (the add check also tries "jap").</summary>
        private static readonly string[] KnownCodes =
        {
            "en", "es", "fr", "de", "it", "pt", "nl", "ca", "ru", "zh", "ja", "ar",
            "af", "sq", "hy", "az", "eu", "be", "bn", "bg", "my", "hr", "cs", "da", "et", "fi", "gl", "ka", "el", "gu",
            "he", "hi", "hu", "is", "id", "ga", "kn", "kk", "km", "ko", "lo", "lv", "lt", "mk", "ms", "ml", "mt", "mr",
            "mn", "ne", "no", "fa", "pl", "pa", "ro", "sr", "si", "sk", "sl", "sw", "sv", "tl", "ta", "te", "th", "tr",
            "uk", "ur", "uz", "vi", "cy", "yo", "zu",
        };

        private sealed record LanguageChoice(string Name, string Code);

        private bool _adding, _filling;

        /// <summary>Fills both lists (again on every Load so the names follow the app language), keeping what was chosen.</summary>
        private void BuildLanguageLists()
        {
            string from = CodeIn(CmbAddFrom), to = CodeIn(CmbAddTo);
            var choices = KnownCodes.Select(c => new LanguageChoice(LanguageName(c), c))
                .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            _filling = true;
            try
            {
                CmbAddFrom.ItemsSource = choices;
                CmbAddTo.ItemsSource = choices.ToList();
                Choose(CmbAddFrom, from.Length > 0 ? from : "en");
                Choose(CmbAddTo, to.Length > 0 ? to : "fr");
            }
            finally
            {
                _filling = false;
            }
            UpdateAddState();
        }

        private static void Choose(ComboBox box, string code)
        {
            var match = box.Items.OfType<LanguageChoice>().FirstOrDefault(c => c.Code == code);
            box.SelectedItem = match;
            if (match == null) box.Text = code;
        }

        /// <summary>The code of the chosen language, or of what was typed (a code or a language name).</summary>
        private static string CodeIn(ComboBox box)
        {
            string text = box.Text.Trim();
            var match = box.Items.OfType<LanguageChoice>().FirstOrDefault(c => string.Equals(c.Name, text, StringComparison.CurrentCultureIgnoreCase));
            return match?.Code ?? (text.Length == 0 ? "" : TranslateManager.NormalizeLanguage(text));
        }

        /// <summary>Shows the pairs and which are downloaded. Click handlers only fire for the user, so nothing needs guarding.</summary>
        private void ChkIndirect_Click(object sender, RoutedEventArgs e)
        {
            TranslateManager.AllowIndirect = ChkIndirect.IsChecked == true;
            SettingChanged?.Invoke();
        }

        public void Load()
        {
            ChkIndirect.IsChecked = TranslateManager.AllowIndirect;
            BuildLanguageLists();
            TxtModelsRoot.Text = TranslateManager.ModelsRoot;

            var existing = _items.ToDictionary(i => i.Pair.Id);
            _items.Clear();
            foreach (var pair in TranslateManager.Pairs)
            {
                _items.Add(existing.TryGetValue(pair.Id, out var item)
                    ? item
                    : new TranslateModelItem(pair, $"{LanguageName(pair.FromCode)} → {LanguageName(pair.ToCode)}",
                                             TranslateManager.FolderOf(pair), TranslateManager.IsCustom(pair)));
            }

            foreach (var item in _items.Where(i => !i.IsBusy))
            {
                item.IsInstalled = TranslateManager.IsInstalled(item.Pair);
                item.Detail = DetailFor(item);
            }
            UpdateCount();
            UpdateAddState();
        }

        private string DetailFor(TranslateModelItem item) => item.IsInstalled
            ? string.Format(S("DiskSize", "{0} MB on disk"), (TranslateManager.SizeOf(item.Pair) / 1048576.0).ToString("N0"))
            : string.Format(S("DownloadSize", "About {0} MB to download"), item.Pair.ApproxMb);

        private void UpdateCount() =>
            TxtModelsCount.Text = string.Format(S("InstalledCount", "{0} installed"), _items.Count(i => i.IsInstalled));

        private static TranslateModelItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as TranslateModelItem;

        // ---- Location -------------------------------------------------------------------------

        private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            if (!TranslateManager.OpenInExplorer(TranslateManager.ModelsRoot))
                TxtLocationNote.Text = S("OpenFailed", "Couldn't open the folder.");
        }

        private void BtnCopyPath_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(TranslateManager.ModelsRoot);
                TxtLocationNote.Text = S("PathCopied", "Path copied.");
            }
            catch (COMException)
            {
                TxtLocationNote.Text = S("CopyFailed", "Couldn't copy. Another app is using the clipboard.");   // another app holds the clipboard
            }
        }

        // ---- Models ---------------------------------------------------------------------------

        private async void BtnInstall_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is { } item) await InstallAsync(item);
        }

        private async Task InstallAsync(TranslateModelItem item)
        {
            if (item.IsBusy) return;

            var cts = new CancellationTokenSource();
            _running[item.Pair.Id] = cts;
            using var activity = Log.Activity("translate-download");
            item.Progress = 0;
            item.IsBusy = true;
            item.Detail = string.Format(S("Downloading", "Downloading… {0}%"), 0);
            var progress = new Progress<double>(v =>
            {
                item.Progress = v * 100;
                item.Detail = string.Format(S("Downloading", "Downloading… {0}%"), (int)(v * 100));
            });

            string? error = null;
            try
            {
                error = await TranslateManager.Shared.InstallAsync(item.Pair, progress, cts.Token);
            }
            catch (OperationCanceledException)
            {
                // Cancelled: nothing was kept, and the row goes back to "not downloaded".
            }
            finally
            {
                _running.Remove(item.Pair.Id);
                cts.Dispose();
                item.IsBusy = false;
            }

            item.IsInstalled = TranslateManager.IsInstalled(item.Pair);
            item.Detail = error ?? DetailFor(item);
            UpdateCount();
            UpdateAddState();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is { } item && _running.TryGetValue(item.Pair.Id, out var cts)) cts.Cancel();
        }

        private void BtnRemove_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is not { } item) return;
            if (!TranslateManager.Shared.Remove(item.Pair))
            {
                item.Detail = S("RemoveFailed", "Couldn't delete the model files. Close anything using them (a translation may be running) and try again.");
                return;
            }
            item.IsInstalled = TranslateManager.IsInstalled(item.Pair);
            item.Detail = DetailFor(item);
            UpdateCount();
            UpdateAddState();
        }

        /// <summary>Takes a pair the user added off the list (and deletes its model).</summary>
        private void BtnForget_Click(object sender, RoutedEventArgs e)
        {
            if (ItemOf(sender) is not { IsCustom: true } item) return;
            if (!TranslateManager.Shared.RemoveCustomPair(item.Pair))
            {
                item.Detail = S("RemoveFailed", "Couldn't delete the model files. Close anything using them (a translation may be running) and try again.");
                return;
            }
            SettingChanged?.Invoke();   // the list reloads through PairsChanged
        }

        // ---- Add a pair -----------------------------------------------------------------------

        /// <summary>The directions asked for that still need adding or downloading.</summary>
        private List<(string From, string To)> Wanted()
        {
            string from = CodeIn(CmbAddFrom), to = CodeIn(CmbAddTo);
            if (from.Length == 0 || to.Length == 0 || from == to) return new();
            var directions = new List<(string From, string To)> { (from, to) };
            if (ChkBothWays.IsChecked == true) directions.Add((to, from));
            return directions.Where(d => TranslateManager.FindAnySpelling(d.From, d.To) is not { } p || !TranslateManager.IsInstalled(p)).ToList();
        }

        private string Arrow(string from, string to) => $"{LanguageName(from)} → {LanguageName(to)}";

        /// <summary>Says what the button would do, before it is pressed.</summary>
        private void UpdateAddState()
        {
            if (_adding || _filling) return;
            string from = CodeIn(CmbAddFrom), to = CodeIn(CmbAddTo);
            var wanted = Wanted();
            BtnAddPair.IsEnabled = wanted.Count > 0;
            Say(from.Length == 0 || to.Length == 0 ? S("PickBoth", "Pick the two languages.")
                : from == to ? S("Same", "Pick two different languages.")
                : wanted.Count == 0 ? S("AlreadyHave", "You already have this downloaded.")
                : string.Format(S("WillGet", "Will get: {0}"), string.Join(", ", wanted.Select(d => Arrow(d.From, d.To)))));
        }

        private void Say(string text, string colour = "TextSecondary")
        {
            TxtAddStatus.SetResourceReference(TextBlock.ForegroundProperty, colour);
            TxtAddStatus.Text = text;
        }

        private void AddChoice_Changed(object sender, RoutedEventArgs e) => UpdateAddState();

        private void BtnSwap_Click(object sender, RoutedEventArgs e)
        {
            if (_adding) return;
            string from = CodeIn(CmbAddFrom), to = CodeIn(CmbAddTo);
            _filling = true;
            try
            {
                Choose(CmbAddFrom, to);
                Choose(CmbAddTo, from);
            }
            finally
            {
                _filling = false;
            }
            UpdateAddState();
        }

        /// <summary>For each direction: check that a model exists, add the pair, download it.</summary>
        private async void BtnAddPair_Click(object sender, RoutedEventArgs e)
        {
            var wanted = Wanted();
            if (_adding || wanted.Count == 0) return;

            _adding = true;
            BtnAddPair.IsEnabled = PickRow.IsEnabled = ChkBothWays.IsEnabled = false;
            var ready = new List<string>();
            var problems = new List<string>();
            try
            {
                foreach (var (from, to) in wanted)
                {
                    var pair = TranslateManager.FindAnySpelling(from, to);
                    if (pair == null)
                    {
                        Say(S("Checking", "Checking Hugging Face…"));
                        var (added, error) = await TranslateManager.AddCustomPairAsync(from, to, CancellationToken.None);
                        if (added == null) { problems.Add(error ?? Arrow(from, to)); continue; }
                        pair = added;
                        SettingChanged?.Invoke();
                    }
                    if (_items.FirstOrDefault(i => i.Pair.Id == pair.Id) is not { } item) continue;
                    Say(string.Format(S("Getting", "Downloading {0}…"), Arrow(from, to)));
                    await InstallAsync(item);
                    if (item.IsInstalled) ready.Add(Arrow(from, to));
                }
            }
            finally
            {
                _adding = false;
                PickRow.IsEnabled = ChkBothWays.IsEnabled = true;
            }

            BtnAddPair.IsEnabled = Wanted().Count > 0;
            if (ready.Count > 0) problems.Insert(0, string.Format(S("Ready", "{0} is ready. Pick it in Translate."), string.Join(", ", ready)));
            if (problems.Count > 0) Say(string.Join(Environment.NewLine, problems), ready.Count > 0 ? "StatusSuccessFg" : "StatusErrorFg");
            else UpdateAddState();
        }

        /// <summary>Leaving Settings stops unfinished downloads; the manager deletes their half-done files.</summary>
        private void Root_Unloaded(object sender, RoutedEventArgs e)
        {
            foreach (var cts in _running.Values.ToList()) cts.Cancel();
        }
    }
}
