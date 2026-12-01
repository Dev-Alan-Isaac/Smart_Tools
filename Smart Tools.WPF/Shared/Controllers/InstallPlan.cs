namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// The pure rules behind installing over an older copy (no files, no registry, so they are tested):
    /// <list type="bullet">
    /// <item>the install folder keeps a list of the files it was given (<see cref="ManifestFileName"/>); the next install removes the files
    /// that were on the OLD list and are not in the new version. Nothing that was not put there by an install is ever touched.</item>
    /// <item>a copy started from somewhere else offers to update the installed one only when it is a newer version.</item>
    /// </list>
    /// </summary>
    public static class InstallPlan
    {
        /// <summary>Written in the install folder: one relative path per line, the files that install copied.</summary>
        public const string ManifestFileName = "install-files.txt";

        /// <summary>Top-level names an install never copies and never removes (a portable copy's data and its marker).</summary>
        private static readonly string[] Protected = { "UserData", "portable.txt", ManifestFileName };

        /// <summary>The manifest text for a list of relative paths (sorted, one per line).</summary>
        public static string WriteManifest(IEnumerable<string> relativePaths) =>
            string.Join("\n", relativePaths.Select(Normalize).Where(IsSafe).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)) + "\n";

        /// <summary>The paths in a manifest; lines that are empty, rooted or climb out of the folder are dropped.</summary>
        public static IReadOnlyList<string> ReadManifest(string? text) =>
            string.IsNullOrEmpty(text)
                ? Array.Empty<string>()
                : text.Split('\n').Select(l => Normalize(l.Trim())).Where(IsSafe).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>Files the old version installed that the new version does not have: these are removed after the new files are in.</summary>
        public static IReadOnlyList<string> Leftovers(IEnumerable<string> oldManifest, IEnumerable<string> newFiles)
        {
            var keep = new HashSet<string>(newFiles.Select(Normalize), StringComparer.OrdinalIgnoreCase);
            return oldManifest.Select(Normalize).Where(p => IsSafe(p) && !keep.Contains(p))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// A path inside the install folder that an install may write or remove: relative, no "..", not a drive or share, and not one of
        /// the protected names (data, portable marker, the manifest itself).
        /// </summary>
        public static bool IsSafe(string relative)
        {
            if (string.IsNullOrWhiteSpace(relative)) return false;
            if (relative.StartsWith('\\') || relative.Contains(':')) return false;
            var parts = relative.Split('\\');
            if (parts.Any(p => p.Length == 0 || p == "." || p == "..")) return false;
            return !Protected.Contains(parts[0], StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Offer to update the installed copy: it exists, it is not this copy, and this copy is a newer version.</summary>
        public static bool ShouldOfferUpdate(string? installedVersion, string runningVersion, bool sameFolder) =>
            !sameFolder && installedVersion != null && UpdateCheck.IsNewer(runningVersion, installedVersion);

        /// <summary>The value remembered when the user says "just run this copy", so the same pair is not asked again.</summary>
        public static string DeclineKey(string installedVersion, string runningVersion) => installedVersion.Trim() + ">" + runningVersion.Trim();

        private static string Normalize(string path) => path.Replace('/', '\\').Trim().TrimEnd('\r');
    }
}
