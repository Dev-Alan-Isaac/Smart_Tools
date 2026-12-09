namespace Smart_Tools.WPF.Models
{
    public enum TaskOp { Enable, Disable, Run, Stop, Delete }

    /// <summary>One Windows scheduled task. The first block is what Windows reports; the second is worked out for the page.</summary>
    public sealed class ScheduledTaskInfo
    {
        public string Name { get; init; } = "";
        /// <summary>The folder, always starting and ending with a backslash, e.g. "\Microsoft\Windows\Defrag\".</summary>
        public string Path { get; init; } = "\\";
        public string Author { get; init; } = "";
        public string Description { get; init; } = "";
        public string Command { get; init; } = "";
        /// <summary>0 unknown, 1 disabled, 2 queued, 3 ready, 4 running.</summary>
        public int StateCode { get; set; }

        public string FullName => Path + Name;
        public bool IsEnabled => StateCode != 1;
        public bool IsRunning => StateCode == 4;
        public bool IsWindowsTask => ScheduledTaskRules.IsWindowsTask(Path);

        public string StateText { get; set; } = "";
        /// <summary>Badge colour: "ok", "warn" or "off".</summary>
        public string StateTone => StateCode switch { 3 or 4 => "ok", 1 => "off", _ => "warn" };
        public string FolderText => Path.Length > 1 ? Path : "";
    }

    /// <summary>The rules of the Scheduled Tasks page: what counts as part of Windows, and the exact schtasks command lines (no shell, no string joining).</summary>
    public static class ScheduledTaskRules
    {
        /// <summary>Tasks Windows itself relies on live under \Microsoft\Windows\; they are shown on request and never removed from here.</summary>
        public static bool IsWindowsTask(string path) =>
            path.StartsWith("\\Microsoft\\Windows\\", StringComparison.OrdinalIgnoreCase);

        /// <summary>Folder paths from WMI ("\Folder\") are normalised so a missing slash cannot mix a path with a name.</summary>
        public static string NormalizePath(string? path)
        {
            string p = (path ?? "").Trim().Replace('/', '\\');
            if (!p.StartsWith('\\')) p = "\\" + p;
            if (!p.EndsWith('\\')) p += "\\";
            return p;
        }

        public static bool CanDelete(ScheduledTaskInfo task) => !task.IsWindowsTask && task.Name.Length > 0;

        public static bool IsValidFullName(string fullName) =>
            fullName.StartsWith('\\') && fullName.Length > 1 && !fullName.EndsWith('\\') && fullName.IndexOfAny(new[] { '"', '\r', '\n', '*', '?', '<', '>', '|' }) < 0;

        /// <summary>Arguments for schtasks.exe, or null when the name is not a plain task path.</summary>
        public static string[]? Arguments(TaskOp op, string fullName)
        {
            if (!IsValidFullName(fullName)) return null;
            return op switch
            {
                TaskOp.Enable => new[] { "/Change", "/TN", fullName, "/ENABLE" },
                TaskOp.Disable => new[] { "/Change", "/TN", fullName, "/DISABLE" },
                TaskOp.Run => new[] { "/Run", "/TN", fullName },
                TaskOp.Stop => new[] { "/End", "/TN", fullName },
                TaskOp.Delete => new[] { "/Delete", "/TN", fullName, "/F" },
                _ => null,
            };
        }
    }
}
