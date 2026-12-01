using Microsoft.Win32;
using Smart_Tools.WPF.Controllers;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using Button = System.Windows.Controls.Button;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// Start-up checks that run before the main window, in the Windows colours and the Windows language (the app's own theme and language
    /// files are not loaded yet; see <see cref="StartupChoiceWindow"/>):
    /// <list type="number">
    /// <item>an old copy installed with the .msi Setup is found: offer to remove it (<see cref="OldSetupCleanup"/>).</item>
    /// <item>this copy (from a zip, with settings already on the PC) is newer than the installed one: offer to update the installed copy
    /// in place and open it.</item>
    /// </list>
    /// A "no" is remembered in HKCU\Software\Smart Tools\Startup (not in the data folder: that folder is not chosen yet at this point),
    /// so the same question is not asked at every start.
    /// </summary>
    public static class StartupMaintenance
    {
        private const string MemoryKey = @"Software\Smart Tools\Startup";
        private const string KeptSetupsValue = "KeptSetups";
        private const string DeclinedUpdateValue = "DeclinedUpdate";

        /// <summary>Runs the checks. False = this copy should stop now (it updated the installed copy and started it).</summary>
        public static bool Run(AppRunMode mode)
        {
            if (mode is AppRunMode.Development or AppRunMode.LegacyMsi) return true;   // a Setup copy cannot remove itself; a dev copy is left alone
            try
            {
                OfferToRemoveOldSetups();
                if (mode == AppRunMode.Loose) return !OfferToUpdateInstalledCopy();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.WriteLine($"Start-up checks skipped: {ex.Message}");
            }
            return true;
        }

        // =================================================================
        //  Old .msi Setup copies
        // =================================================================

        private static void OfferToRemoveOldSetups()
        {
            var kept = ReadMemory(KeptSetupsValue).Split(';', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var setups = OldSetupCleanup.Find().Where(s => !kept.Contains(s.ProductCode)).ToList();
            if (setups.Count == 0) return;

            string versions = string.Join(", ", setups.Select(s => string.IsNullOrEmpty(s.Version) ? "?" : s.Version));
            var window = new QuestionWindow(
                WindowsPalette.T("Remove the old Smart Tools?", "¿Quitar el Smart Tools antiguo?"),
                WindowsPalette.T(
                    $"This PC still has an older Smart Tools installed with the old Setup (version {versions}). It is a separate copy that does not update. Remove it? Windows will ask for administrator permission. Your settings are not touched.",
                    $"Este equipo todavía tiene un Smart Tools antiguo instalado con el Setup anterior (versión {versions}). Es una copia aparte que no se actualiza. ¿Quitarla? Windows pedirá permiso de administrador. Tu configuración no se toca."),
                WindowsPalette.T("Remove it", "Quitarlo"),
                WindowsPalette.T("Keep it", "Conservarlo"));
            window.Primary += () =>
            {
                var failed = new List<string>();
                foreach (var setup in setups)
                {
                    var result = OldSetupCleanup.Remove(setup);
                    if (result == OldSetupCleanup.RemoveResult.Cancelled) { window.ShowMessage(WindowsPalette.T("Not removed: the administrator permission was not given.", "No se quitó: no se dio el permiso de administrador."), error: true); return false; }
                    if (result == OldSetupCleanup.RemoveResult.Failed) failed.Add(setup.Version);
                }
                if (failed.Count > 0)
                {
                    window.ShowMessage(WindowsPalette.T("Windows could not remove it. You can remove it in Settings > Apps > Installed apps.", "Windows no pudo quitarlo. Puedes quitarlo en Configuración > Aplicaciones > Aplicaciones instaladas."), error: true);
                    return false;
                }
                return true;
            };
            window.ShowDialog();
            if (window.Answer == QuestionWindow.Choice.Secondary)
                WriteMemory(KeptSetupsValue, string.Join(";", kept.Concat(setups.Select(s => s.ProductCode))));
        }

        // =================================================================
        //  Update the installed copy from a newer one
        // =================================================================

        /// <summary>True when the installed copy was updated and started (this copy should exit).</summary>
        private static bool OfferToUpdateInstalledCopy()
        {
            string? folder = AppMode.InstalledFolder();
            string? installed = AppInstaller.InstalledVersion();
            string running = AppMode.VersionText();
            bool same = folder != null && string.Equals(System.IO.Path.GetFullPath(folder).TrimEnd('\\'), AppMode.ExeFolder, StringComparison.OrdinalIgnoreCase);
            if (folder == null || !InstallPlan.ShouldOfferUpdate(installed, running, same)) return false;
            string declineKey = InstallPlan.DeclineKey(installed!, running);
            if (string.Equals(ReadMemory(DeclinedUpdateValue), declineKey, StringComparison.OrdinalIgnoreCase)) return false;

            var window = new QuestionWindow(
                WindowsPalette.T("Update Smart Tools?", "¿Actualizar Smart Tools?"),
                WindowsPalette.T(
                    $"Smart Tools {installed} is installed on this PC, and this copy is {running}. Update the installed copy to {running}? Your settings, shortcuts and Apps & features entry are kept; the old version's files are replaced.",
                    $"En este equipo está instalado Smart Tools {installed} y esta copia es la {running}. ¿Actualizar la copia instalada a la {running}? Se conservan tu configuración, los accesos directos y la entrada en Aplicaciones; los archivos de la versión anterior se reemplazan."),
                WindowsPalette.T("Update", "Actualizar"),
                WindowsPalette.T("Just run this copy", "Solo ejecutar esta copia"));
            string? exe = null;
            window.Primary += () =>
            {
                if (AppInstaller.IsAnotherCopyRunning())
                {
                    window.ShowMessage(WindowsPalette.T("Close the installed Smart Tools first (check the tray icon), then press Update again.", "Cierra primero el Smart Tools instalado (revisa el ícono de la bandeja) y vuelve a pulsar Actualizar."), error: true);
                    return false;
                }
                bool desktop = AppInstaller.HasDesktopShortcut;
                var outcome = CopyProgressWindow.Run(window, WindowsPalette.T("Updating Smart Tools...", "Actualizando Smart Tools..."),
                    (progress, token) => AppInstaller.InstallAsync(AppMode.ExeFolder, desktop, false, true, progress, token));
                if (outcome.Ok && outcome.ExePath != null) { exe = outcome.ExePath; return true; }
                if (!outcome.Cancelled) window.ShowMessage(WindowsPalette.T("Could not update: ", "No se pudo actualizar: ") + outcome.Message, error: true);
                return false;
            };
            window.ShowDialog();

            if (window.Answer == QuestionWindow.Choice.Secondary) WriteMemory(DeclinedUpdateValue, declineKey);
            if (exe == null) return false;
            AppInstaller.Launch(exe);
            return true;
        }

        // =================================================================
        //  Remembered answers
        // =================================================================

        private static string ReadMemory(string name)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(MemoryKey);
                return key?.GetValue(name) as string ?? "";
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
            {
                return "";
            }
        }

        private static void WriteMemory(string name, string value)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(MemoryKey);
                key.SetValue(name, value);
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
            {
                Trace.WriteLine($"Start-up answer not remembered: {ex.Message}");
            }
        }

        /// <summary>A small question window in the Windows colours: heading, text, a main and a second button, and a message line.</summary>
        private sealed class QuestionWindow : Window
        {
            public enum Choice { None, Primary, Secondary }

            public Choice Answer { get; private set; } = Choice.None;

            /// <summary>Runs when the main button is pressed; true closes the window (done), false keeps it open (the message says why).</summary>
            public event Func<bool>? Primary;

            private readonly TextBlock _message = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };

            public QuestionWindow(string heading, string body, string primary, string secondary)
            {
                Title = AppMode.ProductName;
                Width = 520;
                SizeToContent = SizeToContent.Height;
                ResizeMode = ResizeMode.NoResize;
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
                FontFamily = new FontFamily("Segoe UI");
                Background = WindowsPalette.Brush(WindowsPalette.Background);

                var panel = new StackPanel { Margin = new Thickness(28, 24, 28, 22) };
                panel.Children.Add(new TextBlock { Text = heading, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = WindowsPalette.Brush(WindowsPalette.Text) });
                panel.Children.Add(new TextBlock { Text = body, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Foreground = WindowsPalette.Brush(WindowsPalette.Muted) });
                panel.Children.Add(_message);

                var second = MakeButton(secondary, main: false);
                second.Click += (_, _) => { Answer = Choice.Secondary; Close(); };
                var first = MakeButton(primary, main: true);
                first.Margin = new Thickness(10, 0, 0, 0);
                first.IsDefault = true;
                first.Click += (_, _) =>
                {
                    _message.Visibility = Visibility.Collapsed;
                    IsEnabled = false;
                    bool done = Primary?.Invoke() ?? true;
                    IsEnabled = true;
                    if (!done) return;
                    Answer = Choice.Primary;
                    Close();
                };
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
                buttons.Children.Add(second);
                buttons.Children.Add(first);
                panel.Children.Add(buttons);
                Content = panel;
            }

            public void ShowMessage(string text, bool error)
            {
                _message.Text = text;
                _message.Foreground = WindowsPalette.Brush(error ? WindowsPalette.Error : WindowsPalette.Muted);
                _message.Visibility = Visibility.Visible;
            }

            private static Button MakeButton(string text, bool main)
            {
                string fill = main ? WindowsPalette.Accent : WindowsPalette.Card;
                string ink = main ? "#FFFFFF" : WindowsPalette.Text;
                var template = (ControlTemplate)XamlReader.Parse(
                    $@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                                        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>
                         <Border x:Name='B' Background='{fill}' BorderBrush='{(main ? fill : WindowsPalette.Line)}' BorderThickness='1' CornerRadius='8' Padding='18,8'>
                           <ContentPresenter HorizontalAlignment='Center' />
                         </Border>
                         <ControlTemplate.Triggers>
                           <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='B' Property='Opacity' Value='0.88' /></Trigger>
                           <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='B' Property='BorderBrush' Value='{WindowsPalette.Text}' /></Trigger>
                           <Trigger Property='IsEnabled' Value='False'><Setter TargetName='B' Property='Opacity' Value='0.5' /></Trigger>
                         </ControlTemplate.Triggers>
                       </ControlTemplate>");
                return new Button
                {
                    Template = template,
                    Content = new TextBlock { Text = text, FontSize = 13, FontWeight = main ? FontWeights.SemiBold : FontWeights.Normal, Foreground = WindowsPalette.Brush(ink) },
                    Cursor = System.Windows.Input.Cursors.Hand,
                    MinWidth = 110,
                };
            }
        }
    }
}
