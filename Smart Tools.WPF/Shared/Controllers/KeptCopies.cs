namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Checked right before a duplicate is deleted or moved: the results can be hours old, and the copy the user
    /// keeps may have been deleted, changed or unplugged since. Then the "duplicate" is the last good copy.
    /// </summary>
    public static class KeptCopies
    {
        /// <summary>
        /// Returns a test for one file about to go: true while at least one file of its group that stays behind is
        /// still on disk, unchanged since the scan. A group with nothing staying behind passes: the user was asked.
        /// </summary>
        public static Func<T, bool> Guard<T>(IEnumerable<IReadOnlyCollection<T>> groups, IEnumerable<T> going, Func<T, (string Path, long Size, DateTime Modified)> read) where T : class
        {
            var leaving = new HashSet<T>(going);
            var staying = new Dictionary<T, List<T>>();
            foreach (var group in groups)
            {
                var kept = group.Where(f => !leaving.Contains(f)).ToList();
                foreach (var file in group.Where(leaving.Contains)) staying[file] = kept;
            }
            return file => !staying.TryGetValue(file, out var kept) || kept.Count == 0 || kept.Any(k =>
            {
                var (path, size, modified) = read(k);
                return ScanSession.IsUnchanged(path, size, modified);
            });
        }
    }
}
