using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Scheduled Tasks - UI only. Reading is in <see cref="ScheduledTasksManager"/> (WMI); the rules and command lines are in <see cref="ScheduledTaskRules"/>.</summary>
    public partial class ScheduledTasksView : UserControl
    {
        private static string Title => Loc.T("Str_Tool_scheduled-tasks_Name", "Scheduled Tasks");
        private List<ScheduledTaskInfo> _all = new();
        private CancellationTokenSource? _cts;
        private bool _loaded;

        public ScheduledTasksView() => InitializeComponent();

        public void CancelActiveRun() => _cts?.Cancel();

        private async void Root_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!IsVisible || _loaded) return;
            _loaded = true;
            await LoadAsync();
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

        private async Task LoadAsync()
        {
            _cts?.Cancel();
            var cts = _cts = new CancellationTokenSource();
            TxtStatus.Text = Loc.T("Str_Tasks_Reading", "Reading the tasks...");
            try
            {
                var list = await ScheduledTasksManager.ReadAsync(cts.Token);
                if (cts.IsCancellationRequested) return;
                foreach (var t in list) t.StateText = StateName(t.StateCode);
                _all = list;
                TxtStatus.Text = string.Empty;
                Apply();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                TxtStatus.Text = Loc.F("Str_Tasks_Failed", "Couldn't read the tasks: {0}", ex.Message);
            }
        }

        private static string StateName(int code) => code switch
        {
            1 => Loc.T("Str_Tasks_StateDisabled", "Disabled"),
            2 => Loc.T("Str_Tasks_StateQueued", "Queued"),
            3 => Loc.T("Str_Tasks_StateReady", "Ready"),
            4 => Loc.T("Str_Tasks_StateRunning", "Running"),
            _ => Loc.T("Str_Tasks_StateUnknown", "Unknown"),
        };

        private void Tab_Checked(object sender, RoutedEventArgs e) { if (IsLoaded) Apply(); }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e) { if (IsLoaded) Apply(); }

        private void Apply()
        {
            IEnumerable<ScheduledTaskInfo> q = _all;
            if (TabOthers.IsChecked == true) q = q.Where(t => !t.IsWindowsTask);
            else if (TabWindows.IsChecked == true) q = q.Where(t => t.IsWindowsTask);
            string s = TxtSearch.Text.Trim();
            if (s.Length > 0)
                q = q.Where(t => t.Name.Contains(s, StringComparison.CurrentCultureIgnoreCase) || t.Path.Contains(s, StringComparison.CurrentCultureIgnoreCase)
                    || t.Author.Contains(s, StringComparison.CurrentCultureIgnoreCase) || t.Command.Contains(s, StringComparison.CurrentCultureIgnoreCase));
            var shown = q.ToList();
            GridTasks.ItemsSource = shown;
            TxtCount.Text = Loc.N(shown.Count, "Str_Tasks_CountOne", "{0} task", "Str_Tasks_CountMany", "{0} tasks", shown.Count);
            int running = shown.Count(t => t.IsRunning), disabled = shown.Count(t => !t.IsEnabled);
            PillRunning.Visibility = running > 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtRunning.Text = Loc.F("Str_Tasks_RunningCount", "{0} running", running);
            PillDisabled.Visibility = disabled > 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtDisabled.Text = Loc.F("Str_Tasks_DisabledCount", "{0} disabled", disabled);
            TxtEmpty.Text = shown.Count == 0 ? Loc.T("Str_Tasks_Empty", "No tasks match.") : string.Empty;
        }

        // ---- row actions ------------------------------------------------------------

        private ScheduledTaskInfo? Selected => GridTasks.SelectedItem as ScheduledTaskInfo;

        private void GridTasks_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            var row = FindParent<DataGridRow>(e.OriginalSource as DependencyObject);
            if (row != null) { row.IsSelected = true; row.Focus(); }
        }

        private static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
        {
            while (d != null && d is not T) d = VisualTreeHelper.GetParent(d);
            return d as T;
        }

        private void RowMenu_Opened(object sender, RoutedEventArgs e)
        {
            var t = Selected;
            bool has = t != null;
            MiToggle.IsEnabled = MiRun.IsEnabled = MiStop.IsEnabled = MiCopy.IsEnabled = has;
            MiToggle.Header = has && !t!.IsEnabled ? Loc.T("Str_Tasks_Enable", "Enable") : Loc.T("Str_Tasks_Disable", "Disable");
            MiStop.IsEnabled = has && t!.IsRunning;
            MiRun.IsEnabled = has && t!.IsEnabled;
            MiDelete.IsEnabled = has && ScheduledTaskRules.CanDelete(t!);
        }

        private async void RowToggle_Click(object sender, RoutedEventArgs e) { if (((FrameworkElement)sender).DataContext is ScheduledTaskInfo t) await ToggleAsync(t); }
        private async void RowRun_Click(object sender, RoutedEventArgs e) { if (((FrameworkElement)sender).DataContext is ScheduledTaskInfo t) await ChangeAsync(TaskOp.Run, t); }
        private async void MiToggle_Click(object sender, RoutedEventArgs e) { if (Selected is { } t) await ToggleAsync(t); }
        private async void MiRun_Click(object sender, RoutedEventArgs e) { if (Selected is { } t) await ChangeAsync(TaskOp.Run, t); }
        private async void MiStop_Click(object sender, RoutedEventArgs e) { if (Selected is { } t) await ChangeAsync(TaskOp.Stop, t); }

        private void MiCopy_Click(object sender, RoutedEventArgs e)
        {
            if (Selected is not { } t) return;
            try { System.Windows.Clipboard.SetText(t.Command); }
            catch (System.Runtime.InteropServices.ExternalException) { }
        }

        private async Task ToggleAsync(ScheduledTaskInfo t)
        {
            if (t.IsEnabled && t.IsWindowsTask)
            {
                var answer = AppModal.Show(Loc.F("Str_Tasks_ConfirmWindowsDisable", "\"{0}\" is a task Windows uses. Turning it off can stop updates, security checks or maintenance from running.\n\nTurn it off anyway?", t.Name),
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (answer != MessageBoxResult.Yes) return;
            }
            await ChangeAsync(t.IsEnabled ? TaskOp.Disable : TaskOp.Enable, t);
        }

        private async void MiDelete_Click(object sender, RoutedEventArgs e)
        {
            if (Selected is not { } t || !ScheduledTaskRules.CanDelete(t)) return;
            var answer = AppModal.Show(Loc.F("Str_Tasks_ConfirmRemove", "Remove the task \"{0}\"?\n\nIt will no longer run. The program it starts stays on the PC. To keep a way back, turn it off instead.", t.FullName),
                Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;
            await ChangeAsync(TaskOp.Delete, t);
        }

        private async Task ChangeAsync(TaskOp op, ScheduledTaskInfo t)
        {
            TxtStatus.Text = Loc.T("Str_Tasks_Working", "Working...");
            try
            {
                var (ok, message) = await ScheduledTasksManager.ChangeAsync(op, t, CancellationToken.None);
                if (ok) await LoadAsync();
                else
                {
                    if (message.Contains("denied", StringComparison.OrdinalIgnoreCase) || message.Contains("denegado", StringComparison.OrdinalIgnoreCase)) ElevationBanner.ShowIfNotElevated();
                    TxtStatus.Text = Loc.F("Str_Tasks_ChangeFailed", "Windows refused: {0}", message.Length > 0 ? message : op.ToString());
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                TxtStatus.Text = Loc.F("Str_Tasks_ChangeFailed", "Windows refused: {0}", ex.Message);
            }
        }
    }
}
