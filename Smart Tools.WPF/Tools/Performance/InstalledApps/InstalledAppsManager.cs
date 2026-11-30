using Microsoft.Win32;
using Smart_Tools.WPF.Models;
using System.Diagnostics;
using System.IO;
using System.Security;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Installed Apps - reads the programs Windows lists under "Apps" (the registry's Uninstall keys for this user and all
    /// users) plus this user's Store apps, starts their own uninstaller, and looks for folders they left behind.
    /// Nothing is changed without the person asking; leftovers only go to the Recycle Bin.
    /// </summary>
    public sealed partial class InstalledAppsManager
    {
        private const string SettingsName = "installed_apps";
        private const string UninstallPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        private const string Uninstall32Path = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

        public static InstalledAppsSettings LoadSettings() => JsonSettings.Load<InstalledAppsSettings>(SettingsName);
        public static void SaveSettings(InstalledAppsSettings settings) => JsonSettings.Save(SettingsName, settings);

        // =================================================================
        //  Reading the list
        // =================================================================

        /// <summary>Every desktop program and Store app. Safe off the UI thread; a part that can't be read is skipped.</summary>
        public static List<InstalledApp> Scan()
        {
            var apps = new List<InstalledApp>();
            ScanUninstallKey(apps, Registry.CurrentUser, UninstallPath, InstalledAppScope.CurrentUser);
            ScanUninstallKey(apps, Registry.LocalMachine, UninstallPath, InstalledAppScope.AllUsers);
            ScanUninstallKey(apps, Registry.LocalMachine, Uninstall32Path, InstalledAppScope.AllUsers32);
            try { apps.AddRange(ScanStoreApps()); }
            catch (Exception ex) { Log.Info($"Installed Apps: Store apps could not be read: {ex.Message}"); }

            // The same program is sometimes registered twice (32- and 64-bit keys, or per-user and machine).
            return apps
                .GroupBy(a => (a.Kind, Name: a.Name.ToUpperInvariant(), Version: a.Version))
                .Select(g => g.OrderByDescending(a => a.UninstallCommand.Length).First())
                .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private static void ScanUninstallKey(List<InstalledApp> apps, RegistryKey hive, string path, InstalledAppScope scope)
        {
            try
            {
                using var root = hive.OpenSubKey(path);
                if (root == null) return;
                foreach (string sub in root.GetSubKeyNames())
                {
                    try
                    {
                        using var key = root.OpenSubKey(sub);
                        if (key?.GetValue("DisplayName") is not string name || name.Trim().Length == 0) continue;

                        bool systemPart = key.GetValue("SystemComponent") is int sc && sc == 1
                            || key.GetValue("ParentKeyName") is string { Length: > 0 }
                            || key.GetValue("ReleaseType") is string rt && (rt.Contains("Update", StringComparison.OrdinalIgnoreCase) || rt.Contains("Hotfix", StringComparison.OrdinalIgnoreCase));

                        string uninstall = key.GetValue("UninstallString") as string ?? "";
                        if (uninstall.Trim().Length == 0) uninstall = key.GetValue("QuietUninstallString") as string ?? "";

                        apps.Add(new InstalledApp
                        {
                            Kind = InstalledAppKind.Program,
                            Scope = scope,
                            Key = $@"{path}\{sub}",
                            Name = name.Trim(),
                            Publisher = (key.GetValue("Publisher") as string ?? "").Trim(),
                            Version = (key.GetValue("DisplayVersion") as string ?? "").Trim(),
                            InstallDate = InstalledAppsMath.ParseInstallDate(key.GetValue("InstallDate")?.ToString()),
                            InstallLocation = (key.GetValue("InstallLocation") as string ?? "").Trim().Trim('"'),
                            UninstallCommand = uninstall.Trim(),
                            Website = FirstUrl(key.GetValue("URLInfoAbout") as string, key.GetValue("HelpLink") as string),
                            SizeBytes = InstalledAppsMath.SizeFromEstimate(key.GetValue("EstimatedSize")),
                            CannotRemove = key.GetValue("NoRemove") is int nr && nr == 1,
                            IsSystemPart = systemPart,
                        });
                    }
                    catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
                    {
                        // One unreadable entry does not hide the rest.
                    }
                }
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
            {
            }
        }

        private static string FirstUrl(params string?[] values) =>
            values.Select(v => v?.Trim() ?? "")
                  .FirstOrDefault(v => v.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || v.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) ?? "";

        private static IEnumerable<InstalledApp> ScanStoreApps()
        {
            var manager = new Windows.Management.Deployment.PackageManager();
            foreach (var package in manager.FindPackagesForUser(string.Empty))
            {
                InstalledApp? app = null;
                try
                {
                    if (package.IsFramework || package.IsResourcePackage) continue;
                    string name = package.DisplayName;
                    if (string.IsNullOrWhiteSpace(name) || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) name = package.Id.Name;
                    var v = package.Id.Version;
                    string location = "";
                    try { location = package.InstalledLocation?.Path ?? ""; } catch (Exception) { /* a broken package has no folder */ }
                    DateTime? date = null;
                    try { date = package.InstalledDate.LocalDateTime.Date; } catch (Exception) { }
                    bool system = package.SignatureKind == Windows.ApplicationModel.PackageSignatureKind.System;

                    app = new InstalledApp
                    {
                        Kind = InstalledAppKind.StoreApp,
                        Scope = InstalledAppScope.CurrentUser,
                        Key = package.Id.FullName,
                        FamilyName = package.Id.FamilyName,
                        Name = name.Trim(),
                        Publisher = SafeString(() => package.PublisherDisplayName),
                        Version = $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}",
                        InstallDate = date is { Year: > 1990 } ? date : null,
                        InstallLocation = location,
                        CannotRemove = system,
                        IsSystemPart = system,
                    };
                }
                catch (Exception)
                {
                    // A package Windows can't describe is left out.
                }
                if (app != null) yield return app;
            }
        }

        private static string SafeString(Func<string> read)
        {
            try { return read()?.Trim() ?? ""; }
            catch (Exception) { return ""; }
        }

        /// <summary>Total size of a folder (skips what can't be read; stops at <paramref name="token"/>).</summary>
        public static long FolderSize(string folder, CancellationToken token)
        {
            long total = 0;
            try
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", options))
                {
                    if (token.IsCancellationRequested) break;
                    try { total += file.Length; } catch (IOException) { }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
            {
            }
            return total;
        }

        /// <summary>The install folder if it is a real folder (not a drive root or a file).</summary>
        public static string? UsableFolder(string location)
        {
            if (string.IsNullOrWhiteSpace(location)) return null;
            try
            {
                string full = Path.GetFullPath(location.Trim().Trim('"'));
                if (Path.GetPathRoot(full)?.TrimEnd('\\').Equals(full.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) == true) return null;
                return Directory.Exists(full) ? full : null;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
            {
                return null;
            }
        }

        // =================================================================
        //  Is it still installed?
        // =================================================================

        /// <summary>True while Windows still lists the app (its Uninstall key or its package is still there).</summary>
        public static bool StillInstalled(InstalledApp app)
        {
            try
            {
                if (app.Kind == InstalledAppKind.StoreApp)
                    return new Windows.Management.Deployment.PackageManager().FindPackageForUser(string.Empty, app.Key) != null;
                var hive = app.Scope == InstalledAppScope.CurrentUser ? Registry.CurrentUser : Registry.LocalMachine;
                using var key = hive.OpenSubKey(app.Key);
                return key != null;
            }
            catch (Exception)
            {
                return true;   // unknown: don't claim it was removed
            }
        }

        /// <summary>Opens Windows' own Settings > Apps page (for apps whose uninstaller can't be started here).</summary>
        public static void OpenWindowsAppsSettings()
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { Log.Info($"Installed Apps: could not open Settings: {ex.Message}"); }
        }
    }
}
