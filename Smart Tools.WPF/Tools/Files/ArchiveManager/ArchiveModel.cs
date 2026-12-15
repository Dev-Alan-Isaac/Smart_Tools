using System.Globalization;
using Smart_Tools.WPF.Controllers;

namespace Smart_Tools.WPF.Models
{
    /// <summary>One line of the contents grid: a file or folder inside the archive, ready to show.</summary>
    public sealed class ArchiveRow
    {
        public ArchiveRow(ArchiveEntry entry, string archive = "")
        {
            Archive = archive;
            ArchiveName = System.IO.Path.GetFileName(archive);
            Path = entry.Path;
            IsFolder = entry.IsFolder;
            Encrypted = entry.Encrypted;
            Size = entry.IsFolder ? 0 : entry.Size;
            Packed = entry.Packed ?? 0;
            Modified = entry.Modified ?? DateTime.MinValue;
            Name = entry.Name;
            string slashed = entry.Path.Replace('\\', '/').TrimEnd('/');
            int cut = slashed.LastIndexOf('/');
            Folder = cut < 0 ? "" : slashed[..cut];
            SizeText = IsFolder ? "" : OutputFolderManager.FormatBytes(Size);
            PackedText = entry.Packed is { } p && !IsFolder ? OutputFolderManager.FormatBytes(p) : "";
            ModifiedText = entry.Modified is { } m ? m.ToString("g", CultureInfo.CurrentCulture) : "";
        }

        /// <summary>The archive file this line belongs to (several can be open at once).</summary>
        public string Archive { get; }

        public string ArchiveName { get; }

        /// <summary>The path exactly as 7-Zip lists it (used to pick files for a partial extract).</summary>
        public string Path { get; }

        public string Name { get; }

        /// <summary>The folder it sits in, inside the archive.</summary>
        public string Folder { get; }

        public bool IsFolder { get; }

        public bool Encrypted { get; }

        public long Size { get; }

        public long Packed { get; }

        public DateTime Modified { get; }

        public string SizeText { get; }

        public string PackedText { get; }

        public string ModifiedText { get; }
    }

    /// <summary>One row of an input card: an added folder, or the files added on their own that share a parent folder.</summary>
    public sealed class ArchiveSourceGroup
    {
        public required string Name { get; init; }
        public required string Subtitle { get; init; }
        public required string ToolTip { get; init; }
        public bool IsFolder { get; init; }
        public required List<string> Paths { get; init; }

        public static List<ArchiveSourceGroup> Build(IEnumerable<FolderListEntry> entries)
        {
            var list = entries.ToList();
            var groups = list.Where(e => e.IsFolder)
                .Select(e => new ArchiveSourceGroup { Name = e.Name, Subtitle = e.FullPath, ToolTip = e.FullPath, IsFolder = true, Paths = new() { e.FullPath } })
                .ToList();
            foreach (var g in list.Where(e => !e.IsFolder).GroupBy(e => System.IO.Path.GetDirectoryName(e.FullPath) ?? "", StringComparer.OrdinalIgnoreCase))
            {
                var paths = g.Select(e => e.FullPath).ToList();
                string name = System.IO.Path.GetFileName(g.Key.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : g.Key;      // a drive root has no name
                groups.Add(new ArchiveSourceGroup
                {
                    Name = name,
                    Subtitle = paths.Count == 1 ? System.IO.Path.GetFileName(paths[0]) : Loc.F("Str_Validate_SrcNFiles", "{0} files", paths.Count),
                    ToolTip = string.Join(Environment.NewLine, paths.Take(15)) + (paths.Count > 15 ? $"{Environment.NewLine}+{paths.Count - 15} more" : ""),
                    Paths = paths,
                });
            }
            return groups;
        }
    }
}
