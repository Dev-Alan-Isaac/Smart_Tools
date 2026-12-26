using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.Windows;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>The Speech to text section of Settings - UI only: install and remove the speech models.</summary>
    public partial class SpeechModelSettingsPanel : UserControl
    {
        private readonly ObservableCollection<SttModelItem> _models = new();
        private readonly Dictionary<string, CancellationTokenSource> _downloads = new();

        public SpeechModelSettingsPanel()
        {
            InitializeComponent();
            foreach (var info in SpeechToTextManager.Models) _models.Add(new SttModelItem(info));
            ListModels.ItemsSource = _models;
        }

        private string S(string name, string fallback) => TryFindResource("Str_Stt_" + name) as string ?? fallback;

        /// <summary>Reads which models are on disk (a model being downloaded keeps its progress line).</summary>
        public void Load()
        {
            var installed = WhisperModelManager.InstalledIds();
            foreach (var item in _models.Where(m => !m.IsBusy))
            {
                item.IsInstalled = installed.Contains(item.Id);
                item.Detail = ModelDetail(item);
            }
        }

        private static string ModelDetail(SttModelItem item) => item.IsInstalled
            ? $"{item.Info.Hint} · {WhisperModelManager.SizeOf(item.Id) / 1048576.0:0} MB"
            : $"{item.Info.Hint} · about {item.Info.ApproxMb:N0} MB";

        private async void BtnInstallModel_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not SttModelItem item || item.IsBusy) return;

            using var cts = new CancellationTokenSource();
            _downloads[item.Id] = cts;
            using var activity = Log.Activity("speech-model-download");
            item.IsBusy = true;
            item.Progress = 0;
            item.Detail = S("Downloading", "Downloading...");
            var progress = new Progress<double>(p =>
            {
                item.Progress = p * 100;
                item.Detail = string.Format(S("DownloadingPercent", "Downloading... {0}%"), (int)(p * 100));
            });

            string? problem;
            try
            {
                problem = await WhisperModelManager.InstallAsync(item.Id, progress, cts.Token);
            }
            catch (OperationCanceledException)
            {
                problem = S("Canceled", "Canceled");
            }
            finally
            {
                _downloads.Remove(item.Id);
                item.IsBusy = false;
            }

            item.IsInstalled = problem == null && WhisperModelManager.IsInstalled(item.Id);
            item.Detail = problem ?? ModelDetail(item);
        }

        private void BtnCancelModel_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is SttModelItem item && _downloads.TryGetValue(item.Id, out var cts)) cts.Cancel();
        }

        private void BtnRemoveModel_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not SttModelItem item) return;
            if (!WhisperModelManager.Remove(item.Id))
            {
                item.Detail = S("RemoveFailed", "Couldn't remove this model.");
                return;
            }
            item.IsInstalled = false;
            item.Detail = ModelDetail(item);
        }
    }
}
