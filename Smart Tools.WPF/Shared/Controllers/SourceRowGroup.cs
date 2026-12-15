using System.IO;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// A row of an input card: an added folder (kept as its own row), or the loose files that share a parent folder
    /// (the folder's name and how many files). Used by the tools whose card lists added paths and then reads the files itself.
    /// </summary>
    public sealed class SourceRowGroup
    {
        public required string Name { get; init; }
        public required string Subtitle { get; init; }
        public required string ToolTip { get; init; }
        public required bool IsFolder { get; init; }

        /// <summary>The source rows this row stands for (removing the row removes them all).</summary>
        public required List<object> Members { get; init; }

        public static List<SourceRowGroup> Build<T>(IEnumerable<T> sources, Func<T, string> path, Func<T, bool> isFolder, Func<T, string> name, Func<T, string> subtitle)
            where T : class
        {
            var list = sources.ToList();
            var result = new List<SourceRowGroup>();
            foreach (var f in list.Where(isFolder))
                result.Add(new SourceRowGroup { Name = name(f), Subtitle = subtitle(f), ToolTip = path(f), IsFolder = true, Members = new() { f } });
            foreach (var g in list.Where(s => !isFolder(s)).GroupBy(s => Path.GetDirectoryName(path(s)) ?? "", StringComparer.OrdinalIgnoreCase))
            {
                var members = g.ToList();
                string parent = Path.GetFileName(g.Key.TrimEnd('\\', '/'));
                if (parent.Length == 0) parent = g.Key;
                result.Add(new SourceRowGroup
                {
                    Name = parent,
                    Subtitle = members.Count == 1 ? Path.GetFileName(path(members[0])) : Loc.F("Str_Validate_SrcNFiles", "{0} files", members.Count),
                    ToolTip = string.Join(Environment.NewLine, members.Take(15).Select(path)),
                    IsFolder = false,
                    Members = members.Cast<object>().ToList(),
                });
            }
            return result;
        }
    }
}
