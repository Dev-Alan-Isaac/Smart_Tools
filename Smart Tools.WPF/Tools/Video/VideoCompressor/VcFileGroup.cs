using Smart_Tools.WPF.Controllers;

namespace Smart_Tools.WPF.Models
{
    /// <summary>One row of the input card: the videos that share a parent folder.</summary>
    public sealed class VcFileGroup
    {
        public required string Name { get; init; }
        public required string Subtitle { get; init; }
        public required string ToolTipText { get; init; }
        public required List<VcFileItem> Members { get; init; }

        public static List<VcFileGroup> Build(IEnumerable<VcFileItem> files) =>
            files.GroupBy(f => f.Folder, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var members = g.ToList();
                    string name = System.IO.Path.GetFileName(g.Key.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : g.Key;
                    return new VcFileGroup
                    {
                        Name = name,
                        Subtitle = members.Count == 1 ? members[0].Name : Loc.F("Str_Validate_SrcNFiles", "{0} files", members.Count),
                        ToolTipText = string.Join(Environment.NewLine, members.Take(15).Select(m => m.FullPath)) + (members.Count > 15 ? $"{Environment.NewLine}+{members.Count - 15} more" : ""),
                        Members = members,
                    };
                }).ToList();
    }
}
