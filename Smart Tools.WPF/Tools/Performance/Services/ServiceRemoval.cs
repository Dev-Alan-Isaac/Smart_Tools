using System.IO;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Why a service may not be removed (None = it may, after the warning).</summary>
    public enum ServiceRemovalBlock
    {
        None,

        /// <summary>One of the services Windows (or this tool) relies on.</summary>
        Core,

        /// <summary>
        /// Its program is part of Windows: inside the Windows folder, a "Windows Defender" folder, or a "Windows ..." folder in Program
        /// Files (Windows Media Player, Windows NT, ...). Disable it instead.
        /// </summary>
        PartOfWindows,

        /// <summary>Windows does not say which program it runs (protected Windows services hide it), so it cannot be checked.</summary>
        UnknownProgram,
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
            if (program.Length == 0) return ServiceRemovalBlock.UnknownProgram;
            string windows = windowsFolder.TrimEnd('\\') + "\\";
            if (program.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) return ServiceRemovalBlock.PartOfWindows;

            // Windows parts outside the Windows folder: Defender (in ProgramData or Program Files), Program Files\Windows Media Player, ...
            var parts = program.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (parts[i].Equals("Windows Defender", StringComparison.OrdinalIgnoreCase)) return ServiceRemovalBlock.PartOfWindows;
                bool programFiles = parts[i].Equals("Program Files", StringComparison.OrdinalIgnoreCase)
                                    || parts[i].Equals("Program Files (x86)", StringComparison.OrdinalIgnoreCase);
                if (programFiles && parts[i + 1].StartsWith("Windows", StringComparison.OrdinalIgnoreCase)) return ServiceRemovalBlock.PartOfWindows;
            }
            return ServiceRemovalBlock.None;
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
