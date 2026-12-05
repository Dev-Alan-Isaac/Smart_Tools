using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>How an uninstall command is split into a program and its arguments.</summary>
    public sealed record UninstallCommand(string FileName, string Arguments, bool IsMsi);

    /// <summary>
    /// Installed Apps - pure rules (no registry, no files): reading the registry's text fields, splitting uninstall
    /// commands, and deciding which folder names may be leftovers of a removed program. Kept careful on purpose:
    /// a leftover is only proposed when its folder name matches the program's own name, never a shared vendor folder.
    /// </summary>
    public static partial class InstalledAppsMath
    {
        /// <summary>Folder names that are shared by many programs or belong to Windows: never offered as leftovers.</summary>
        private static readonly HashSet<string> NeverLeftover = new(StringComparer.OrdinalIgnoreCase)
        {
            "Microsoft", "Windows", "Microsoft Corporation", "Common Files", "Programs", "Packages", "Temp", "Tmp", "Cache",
            "Microsoft.NET", "dotnet", "Intel", "Intel Corporation", "NVIDIA", "NVIDIA Corporation", "AMD", "Advanced Micro Devices, Inc.",
            "Google", "Mozilla", "Adobe", "Apple", "Apple Inc.", "Oracle", "Java", "Steam", "Steam Library", "Epic Games", "Realtek",
            "Package Cache", "Installer", "Downloaded Installations", "Application Data", "Users", "Public", "Default", "WindowsApps",
            "Windows Defender", "Windows Kits", "Reference Assemblies", "Uninstall Information", "Internet Explorer", "Windows NT",
            "Microsoft Office", "Microsoft Visual Studio", "Microsoft SDKs", "IIS", "IIS Express", "Smart Tools", "Smart Tools (Dev)",
            "Setup", "Update", "Updater", "Data", "Logs", "Log", "Config", "Settings", "Bin", "Lib", "Tools", "Games", "Software",
        };

        /// <summary>Registry InstallDate "yyyyMMdd" (sometimes with dashes or slashes). Null when it is missing or unreadable.</summary>
        public static DateTime? ParseInstallDate(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string digits = new(text.Where(char.IsDigit).ToArray());
            if (digits.Length == 8 &&
                DateTime.TryParseExact(digits, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) &&
                date.Year is >= 1990 and <= 2100)
                return date;
            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var any) && any.Year is >= 1990 and <= 2100
                ? any.Date
                : null;
        }

        /// <summary>Registry EstimatedSize is in kilobytes. Zero, negative or absurd values mean "unknown".</summary>
        public static long? SizeFromEstimate(object? value)
        {
            long kb = value switch
            {
                int i => (uint)i,          // REG_DWORD comes back as a signed int
                long l => l,
                string s when long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long p) => p,
                _ => 0,
            };
            if (kb <= 0 || kb > 4L * 1024 * 1024 * 1024) return null;   // over 4 TB is a broken value
            return kb * 1024;
        }

        /// <summary>
        /// Splits an uninstall command line into the program and its arguments. An MSI product ("MsiExec.exe /I{GUID}")
        /// is turned into a remove ("/X{GUID}"), because many installers register the repair/change command instead.
        /// Null when there is nothing runnable.
        /// </summary>
        public static UninstallCommand? SplitCommand(string? command)
        {
            if (string.IsNullOrWhiteSpace(command)) return null;
            string text = Environment.ExpandEnvironmentVariables(command.Trim());

            var msi = MsiRegex().Match(text);
            if (msi.Success)
            {
                // Only the product code is kept: other switches (/I = install/repair, /qn = silent) are the installer's
                // choice, and the person should see the normal remove window.
                var guid = GuidRegex().Match(text);
                return guid.Success ? new UninstallCommand("msiexec.exe", "/X" + guid.Value, true) : null;
            }

            if (text.StartsWith('"'))
            {
                int end = text.IndexOf('"', 1);
                if (end <= 1) return null;
                return new UninstallCommand(text[1..end], text[(end + 1)..].Trim(), false);
            }

            // Unquoted: the program path may contain spaces. Take the shortest prefix ending in .exe (or similar).
            var exe = ExeRegex().Match(text);
            if (exe.Success) return new UninstallCommand(exe.Value.Trim(), text[exe.Length..].Trim(), false);

            int space = text.IndexOf(' ');
            return space < 0 ? new UninstallCommand(text, "", false) : new UninstallCommand(text[..space], text[(space + 1)..].Trim(), false);
        }

        /// <summary>
        /// The names a program's leftover folders could have: its name, its name without a version or bitness
        /// tail ("App 2.1 (x64)" -> "App"), and its install folder's own name. Only names that are specific enough.
        /// </summary>
        public static IReadOnlyList<string> LeftoverNames(string displayName, string? installLocation)
        {
            var names = new List<string>();
            void Add(string? n)
            {
                n = n?.Trim().TrimEnd('.', ' ');
                if (!IsSpecificName(n)) return;
                if (!names.Contains(n!, StringComparer.OrdinalIgnoreCase)) names.Add(n!);
            }

            Add(displayName);
            Add(StripTail(displayName));
            if (!string.IsNullOrWhiteSpace(installLocation))
            {
                string trimmed = installLocation.Trim().Trim('"').TrimEnd('\\', '/');
                Add(Path.GetFileName(trimmed));
            }
            return names;
        }

        /// <summary>"App 2.1.3 (x64) en-US" -> "App". Leaves the name alone when nothing would be left.</summary>
        public static string StripTail(string name)
        {
            string s = name.Trim();
            for (int i = 0; i < 4; i++)
            {
                string before = s;
                s = TailRegex().Replace(s, "").Trim();
                if (s == before) break;
            }
            return s.Length >= 2 ? s : name.Trim();
        }

        /// <summary>A name long and particular enough to be one program's own folder (not "Microsoft", "Data", "App").</summary>
        public static bool IsSpecificName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            string n = name.Trim();
            if (n.Length < 4 || NeverLeftover.Contains(n)) return false;
            if (n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            return n.Any(char.IsLetter);
        }

        /// <summary>
        /// True when <paramref name="folder"/> may be offered as a leftover: not a drive root or a known Windows folder,
        /// at least two levels deep, and not holding (or inside) a folder another installed program still uses.
        /// </summary>
        public static bool IsSafeLeftover(string folder, IEnumerable<string> protectedRoots, IEnumerable<string> stillInstalledFolders)
        {
            string full;
            try { full = Path.GetFullPath(folder).TrimEnd('\\'); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }

            if (!IsSpecificName(Path.GetFileName(full))) return false;
            string? root = Path.GetPathRoot(full);
            if (root == null || full.Length <= root.Length) return false;
            if (full.Count(c => c == '\\') < 2) return false;     // C:\Name is too close to the root

            foreach (string p in protectedRoots)
            {
                if (string.IsNullOrWhiteSpace(p)) continue;
                string prot = p.TrimEnd('\\');
                if (full.Equals(prot, StringComparison.OrdinalIgnoreCase)) return false;
                if (prot.StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase)) return false;   // would delete a parent of a protected folder
            }
            foreach (string other in stillInstalledFolders)
            {
                if (string.IsNullOrWhiteSpace(other)) continue;
                string o = other.Trim().Trim('"').TrimEnd('\\');
                if (o.Length == 0) continue;
                if (full.Equals(o, StringComparison.OrdinalIgnoreCase)) return false;
                if (o.StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase)) return false;
                if (full.StartsWith(o + "\\", StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }

        /// <summary>Text search over the visible fields, case-insensitive; every word must match somewhere.</summary>
        public static bool Matches(string query, params string?[] fields)
        {
            if (string.IsNullOrWhiteSpace(query)) return true;
            foreach (string word in query.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (!fields.Any(f => f != null && f.Contains(word, StringComparison.CurrentCultureIgnoreCase))) return false;
            return true;
        }

        [GeneratedRegex(@"^""?[^""]*msiexec(\.exe)?""?", RegexOptions.IgnoreCase)]
        private static partial Regex MsiRegex();

        [GeneratedRegex(@"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}")]
        private static partial Regex GuidRegex();

        [GeneratedRegex(@"^.+?\.(exe|cmd|bat|com)(?=\s|$)", RegexOptions.IgnoreCase)]
        private static partial Regex ExeRegex();

        [GeneratedRegex(@"(\s*[-–]?\s*(\(?\b(x64|x86|64-bit|32-bit|amd64|arm64)\b\)?|v?\d+(\.\d+)+[a-z]?|\b[a-z]{2}-[A-Z]{2}\b|\(\s*\)))$", RegexOptions.IgnoreCase)]
        private static partial Regex TailRegex();
    }
}
