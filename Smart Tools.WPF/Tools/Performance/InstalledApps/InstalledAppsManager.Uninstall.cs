using Microsoft.VisualBasic.FileIO;
using Smart_Tools.WPF.Models;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace Smart_Tools.WPF.Controllers
{
    public enum UninstallOutcome
    {
        /// <summary>Windows no longer lists the app.</summary>
        Removed,

        /// <summary>The uninstaller closed but the app is still listed (cancelled, or it needs a restart).</summary>
        StillThere,

        /// <summary>The person said no to the administrator prompt.</summary>
        Declined,

        /// <summary>The uninstaller could not be started or Windows refused to remove the package.</summary>
        Failed,

        /// <summary>We stopped waiting (page closed). The uninstaller may still be open.</summary>
        StoppedWaiting,
    }

    public sealed record UninstallResult(UninstallOutcome Outcome, string Detail = "");

    public sealed partial class InstalledAppsManager
    {
        /// <summary>How long to keep checking after the uninstaller's own window closed (many start a copy of themselves and exit).</summary>
        private static readonly TimeSpan WaitAfterExit = TimeSpan.FromMinutes(10);

        /// <summary>
        /// Runs the app's own uninstaller (desktop program) or asks Windows to remove the package (Store app), then waits
        /// until Windows no longer lists it. <paramref name="onWaiting"/> is called once the uninstaller started.
        /// </summary>
        public static async Task<UninstallResult> UninstallAsync(InstalledApp app, Action? onWaiting, CancellationToken token)
        {
            if (app.Kind == InstalledAppKind.StoreApp) return await RemovePackageAsync(app, token).ConfigureAwait(false);

            var command = InstalledAppsMath.SplitCommand(app.UninstallCommand);
            if (command == null) return new UninstallResult(UninstallOutcome.Failed, "no uninstall command");

            Process? process;
            try
            {
                process = Process.Start(new ProcessStartInfo(command.FileName, command.Arguments)
                {
                    UseShellExecute = true,   // lets the uninstaller ask for administrator rights itself
                    WorkingDirectory = SafeDirectoryOf(command.FileName),
                });
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)   // ERROR_CANCELLED: UAC was declined
            {
                return new UninstallResult(UninstallOutcome.Declined);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
            {
                Log.Info($"Installed Apps: uninstaller for {app.Name} did not start: {ex.Message}");
                return new UninstallResult(UninstallOutcome.Failed, ex.Message);
            }

            onWaiting?.Invoke();
            try
            {
                if (process != null)
                {
                    using (process)
                        await process.WaitForExitAsync(token).ConfigureAwait(false);
                }

                // The uninstaller's first window may be gone while a copy of it (in %TEMP%) still works: keep looking.
                var until = DateTime.UtcNow + WaitAfterExit;
                while (DateTime.UtcNow < until)
                {
                    if (!StillInstalled(app)) return new UninstallResult(UninstallOutcome.Removed);
                    if (!AnyUninstallerRunning()) break;
                    await Task.Delay(1500, token).ConfigureAwait(false);
                }
                await Task.Delay(800, token).ConfigureAwait(false);
                return StillInstalled(app) ? new UninstallResult(UninstallOutcome.StillThere) : new UninstallResult(UninstallOutcome.Removed);
            }
            catch (OperationCanceledException)
            {
                return new UninstallResult(UninstallOutcome.StoppedWaiting);
            }
        }

        private static string SafeDirectoryOf(string file)
        {
            try { return Path.GetDirectoryName(file) is { Length: > 0 } dir && Directory.Exists(dir) ? dir : Environment.SystemDirectory; }
            catch (ArgumentException) { return Environment.SystemDirectory; }
        }

        /// <summary>A rough check that some uninstaller is still busy (Windows Installer, or a program named like one).</summary>
        private static bool AnyUninstallerRunning()
        {
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    string name;
                    try { name = p.ProcessName; } catch (InvalidOperationException) { continue; }
                    if (name.Contains("unins", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Au_", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Un_A", StringComparison.OrdinalIgnoreCase) || name.Contains("uninst", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        private static async Task<UninstallResult> RemovePackageAsync(InstalledApp app, CancellationToken token)
        {
            try
            {
                var manager = new Windows.Management.Deployment.PackageManager();
                var result = await manager.RemovePackageAsync(app.Key).AsTask(token).ConfigureAwait(false);
                if (!StillInstalled(app)) return new UninstallResult(UninstallOutcome.Removed);
                return new UninstallResult(UninstallOutcome.Failed, result?.ErrorText ?? "");
            }
            catch (OperationCanceledException)
            {
                return new UninstallResult(UninstallOutcome.StoppedWaiting);
            }
            catch (Exception ex)
            {
                Log.Info($"Installed Apps: removing package {app.Key} failed: {ex.Message}");
                return new UninstallResult(UninstallOutcome.Failed, ex.Message);
            }
        }

        // =================================================================
        //  Leftovers
        // =================================================================

        /// <summary>
        /// Folders a removed desktop program may have left: its install folder, and folders with its own name in
        /// Program Files, ProgramData, AppData (also under its publisher's folder). Never a folder another installed
        /// app still uses, never a shared vendor folder. Sizes are measured. Safe off the UI thread.
        /// </summary>
        public static List<LeftoverFolder> FindLeftovers(InstalledApp app, IReadOnlyList<InstalledApp> stillInstalled, CancellationToken token)
        {
            var found = new List<LeftoverFolder>();
            if (app.Kind != InstalledAppKind.Program) return found;

            var bases = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            }.Where(b => b.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var protectedRoots = bases.Concat(new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                AppPaths.DataRoot,
                AppContext.BaseDirectory,
            }).Where(p => p.Length > 0).ToList();

            var otherFolders = stillInstalled.Where(a => !ReferenceEquals(a, app)).SelectMany(OwnFolders).ToList();
            var names = InstalledAppsMath.LeftoverNames(app.Name, app.InstallLocation);
            string publisher = InstalledAppsMath.StripTail(app.Publisher);

            var candidates = new List<string>();
            if (UsableFolder(app.InstallLocation) is { } install) candidates.Add(install);
            foreach (string b in bases)
            {
                foreach (string n in names)
                {
                    candidates.Add(Path.Combine(b, n));
                    if (publisher.Length > 0 && !publisher.Equals(n, StringComparison.OrdinalIgnoreCase))
                        candidates.Add(Path.Combine(b, publisher, n));
                }
            }

            foreach (string folder in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (token.IsCancellationRequested) break;
                if (!Directory.Exists(folder)) continue;
                if (!InstalledAppsMath.IsSafeLeftover(folder, protectedRoots, otherFolders)) continue;
                if (found.Any(f => folder.StartsWith(f.Path + "\\", StringComparison.OrdinalIgnoreCase))) continue;   // already inside one we list
                found.RemoveAll(f => f.Path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase));
                found.Add(new LeftoverFolder { Path = folder, SizeBytes = FolderSize(folder, token) });
            }
            return found;
        }

        /// <summary>
        /// The folders an app itself lives in: its install folder and the folder of its own uninstaller (many programs
        /// do not record an install folder, but their uninstaller sits in it). Never Windows' own folders.
        /// </summary>
        public static IEnumerable<string> OwnFolders(InstalledApp app)
        {
            if (app.InstallLocation.Length > 0) yield return app.InstallLocation.Trim().Trim('"').TrimEnd('\\');
            if (app.Kind != InstalledAppKind.Program || InstalledAppsMath.SplitCommand(app.UninstallCommand) is not { IsMsi: false } command) yield break;
            string? folder;
            try { folder = Path.GetDirectoryName(command.FileName); }
            catch (ArgumentException) { yield break; }
            if (string.IsNullOrWhiteSpace(folder)) yield break;
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (windows.Length > 0 && folder.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) yield break;
            yield return folder.TrimEnd('\\');
        }

        /// <summary>Sends the folders to the Recycle Bin. Returns how many went; a folder that is gone already counts as done.</summary>
        public static (int Moved, List<string> Failed) RecycleFolders(IEnumerable<string> folders)
        {
            int moved = 0;
            var failed = new List<string>();
            foreach (string folder in folders)
            {
                try
                {
                    if (!Directory.Exists(folder)) { moved++; continue; }
                    FileSystem.DeleteDirectory(folder, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.DoNothing);
                    if (!Directory.Exists(folder)) moved++;
                    else failed.Add(folder);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or OperationCanceledException)
                {
                    Log.Info($"Installed Apps: could not recycle {folder}: {ex.Message}");
                    failed.Add(folder);
                }
            }
            return (moved, failed);
        }
    }
}
