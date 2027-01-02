using System.IO;
using System.Text.Json;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>One file of a saved result list.</summary>
    public sealed class SavedScanFile
    {
        public string Path { get; set; } = "";
        public long Size { get; set; }
        public DateTime Modified { get; set; }
        public bool Selected { get; set; }
        public bool Keep { get; set; }
        public string Hash { get; set; } = "";
        public string Why { get; set; } = "";
        public double Duration { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public long Pixels { get; set; }
        /// <summary>Find Similar: words or rows of a document.</summary>
        public int Units { get; set; }
        /// <summary>Find Similar: not in the scanned folders, known from an earlier scan.</summary>
        public bool Earlier { get; set; }
        /// <summary>Find Similar: files of the group this one does not match itself.</summary>
        public List<string>? Unlike { get; set; }
    }

    public sealed class SavedScanGroup
    {
        /// <summary>The tool's own kind (media kind or duplicate kind) as a number.</summary>
        public int Kind { get; set; }
        public int Percent { get; set; }
        public string Hash { get; set; } = "";
        public bool Verified { get; set; }
        public bool Expanded { get; set; } = true;
        /// <summary>Find Similar: a long file and parts of it.</summary>
        public bool Clips { get; set; }
        public List<SavedScanFile> Files { get; set; } = new();
    }

    /// <summary>The last results of Duplicate Finder or Find Similar, kept so they can be continued after closing the app.</summary>
    public sealed class SavedScan
    {
        public DateTime SavedAt { get; set; }
        public int ResultKind { get; set; }
        public bool Verified { get; set; }
        public List<SavedScanGroup> Groups { get; set; } = new();
    }

    /// <summary>What <see cref="ScanSession.Check"/> found.</summary>
    public sealed class ScanCheck
    {
        /// <summary>Files left out because they are gone or were changed since the save.</summary>
        public int LeftOut { get; set; }

        /// <summary>Drives or shares that aren't there right now. Nothing is checked or removed when there are any.</summary>
        public List<string> MissingDrives { get; } = new();
    }

    /// <summary>
    /// Saves and checks result lists. This holds file paths, unlike the tools' settings: it is the user's own
    /// choice to keep results, and Discard deletes the file.
    /// </summary>
    public static class ScanSession
    {
        private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };
        private static readonly object Gate = new();

        public static string PathFor(string name) => System.IO.Path.Combine(AppPaths.DataRoot, name + ".json");

        /// <summary>Writes the list, or removes the file when nothing is left.</summary>
        public static void Save(string file, SavedScan scan)
        {
            lock (Gate)
            {
                if (scan.Groups.Count == 0) { SafeFileOps.TryDelete(file); return; }
                JsonSettings.SaveFile(file, scan, Options, secret: true);
            }
        }

        public static void Discard(string file)
        {
            lock (Gate) SafeFileOps.TryDelete(file);
        }

        /// <summary>Null when there is nothing (readable) to continue.</summary>
        public static SavedScan? Load(string file)
        {
            try
            {
                lock (Gate)
                {
                    if (!File.Exists(file)) return null;
                    var scan = JsonSerializer.Deserialize<SavedScan>(ProtectedFile.ReadAllText(file), Options);
                    return scan?.Groups is { Count: > 0 } ? scan : null;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                return null;
            }
        }

        /// <summary>
        /// Drops files that are gone or changed (size or date), then groups with fewer than two files.
        /// A group that lost its kept copy, or would have every file ticked, is unticked: nothing gets
        /// deleted on the strength of a choice made about a file that is no longer there.
        /// </summary>
        public static ScanCheck Check(SavedScan scan)
        {
            var result = new ScanCheck();
            foreach (string root in scan.Groups.SelectMany(g => g.Files).Select(f => System.IO.Path.GetPathRoot(f.Path) ?? "")
                         .Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
                if (!Directory.Exists(root)) result.MissingDrives.Add(root);
            if (result.MissingDrives.Count > 0) return result;

            foreach (var group in scan.Groups)
            {
                bool hadKeeper = group.Files.Any(f => f.Keep);
                int before = group.Files.Count;
                group.Files.RemoveAll(f => !Unchanged(f));
                int lost = before - group.Files.Count;
                if (lost == 0) continue;
                result.LeftOut += lost;
                bool keeperGone = hadKeeper && !group.Files.Any(f => f.Keep);
                if (keeperGone || group.Files.All(f => f.Selected))
                    foreach (var f in group.Files) f.Selected = false;
            }
            scan.Groups.RemoveAll(g => g.Files.Count < 2);
            return result;
        }

        private static bool Unchanged(SavedScanFile file) => IsUnchanged(file.Path, file.Size, file.Modified);

        /// <summary>The file is still there with the size and date the scan saw.</summary>
        public static bool IsUnchanged(string path, long size, DateTime modified)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length != size) return false;
                // FAT and network drives round times to 2 s. A default date means it couldn't be read at scan time.
                return modified == default || Math.Abs((info.LastWriteTime - modified).TotalSeconds) <= 2;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return false;
            }
        }
    }
}
