namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Changing the values of a list the user keeps in Settings. Values are the same whatever their capitals. Pure.</summary>
    public static class NamedValues
    {
        /// <summary>The list with the typed values at its end, and how many of them were new.</summary>
        public static (List<string> Values, int Added) Add(IReadOnlyList<string> values, IEnumerable<string> typed)
        {
            var seen = new HashSet<string>(values, StringComparer.OrdinalIgnoreCase);
            var result = values.Concat(typed.Where(seen.Add)).ToList();
            return (result, result.Count - values.Count);
        }

        /// <summary>
        /// The list with what was typed in the place of one value (several take its place). Values that are elsewhere in
        /// the list are left out; if that leaves nothing, the list stays as it was.
        /// </summary>
        public static List<string> Replace(IReadOnlyList<string> values, int index, IEnumerable<string> typed)
        {
            var result = values.ToList();
            if (index < 0 || index >= result.Count) return result;
            var seen = new HashSet<string>(values.Where((_, i) => i != index), StringComparer.OrdinalIgnoreCase);
            var fresh = typed.Where(seen.Add).ToList();
            if (fresh.Count == 0) return result;
            result.RemoveAt(index);
            result.InsertRange(index, fresh);
            return result;
        }
    }
}
