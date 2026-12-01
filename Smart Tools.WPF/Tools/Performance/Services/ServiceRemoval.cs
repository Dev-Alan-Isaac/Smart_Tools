using System.IO;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Why a service may not be removed (None = it may, after the warning).</summary>
    public enum ServiceRemovalBlock
    {
        None,

        /// <summary>One of the services Windows (or this tool) relies on.</summary>
        Core,

        /// <summary>Its program is inside the Windows folder: a built-in Windows service. Disable it instead.</summary>
        PartOfWindows,
    }

    /// <summary>
    /// The rules for removing (deleting) a service, kept apart from the Windows calls so they are tested. Removal is meant for services
    /// that programs or your own test projects installed. A built-in Windows service is never removed (deleting one can break Windows for
    /// good, and Disabled already stops it); everything else may be, after a warning and a .reg backup of its settings.
    /// </summary>
    public static class ServiceRemoval
    {
        public static ServiceRemovalBlock Check(string name, string binaryPath, bool isCore, string windowsFolder)
        {
            if (isCore) return ServiceRemovalBlock.Core;
            string program = ProgramPath(binaryPath, windowsFolder);
            string windows = windowsFolder.TrimEnd('\\') + "\\";
            return program.StartsWith(windows, StringComparison.OrdinalIgnoreCase) ? ServiceRemovalBlock.PartOfWindows : ServiceRemovalBlock.None;
        }

        /// <summary>
        /// The program file of a service's command line: the quoted part, else everything up to ".exe", with %SystemRoot% / %windir%,
        /// \SystemRoot\, \??\ and a bare "system32\..." turned into full paths.
        /// </summary>
        public static string ProgramPath(string binaryPath, string windowsFolder)
        {
            string s = (binaryPath ?? "").Trim();
            if (s.Length == 0) return "";
            if (s.StartsWith('"'))
            {
                int close = s.IndexOf('"', 1);
                s = close > 0 ? s[1..close] : s[1..];
            }
            else
            {
                int exe = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (exe >= 0) s = s[..(exe + 4)];
            }

            string windows = windowsFolder.TrimEnd('\\');
            if (s.StartsWith(@"\??\", StringComparison.Ordinal)) s = s[4..];
            s = Replace(s, "%SystemRoot%", windows);
            s = Replace(s, "%windir%", windows);
            if (s.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) s = windows + s[11..];
            if (s.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase) || s.StartsWith(@"syswow64\", StringComparison.OrdinalIgnoreCase)) s = windows + "\\" + s;
            return s;
        }

        /// <summary>A file name for the backup of a service's settings ("MyService.reg"), with characters Windows refuses replaced.</summary>
        public static string BackupFileName(string name)
        {
            var bad = Path.GetInvalidFileNameChars();
            string safe = new string((name ?? "").Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
            return (safe.Length == 0 ? "service" : safe) + ".reg";
        }

        private static string Replace(string s, string token, string value) =>
            s.Replace(token, value, StringComparison.OrdinalIgnoreCase);
    }
}
