namespace Smart_Tools.WPF.Controllers
{
    /// <summary>How Duplicate Finder and Find Similar order their result groups.</summary>
    public enum GroupSortOrder
    {
        /// <summary>The group that would free the most space first (how a scan has always listed them).</summary>
        Reclaimable,
        /// <summary>The group whose files take up the most space first.</summary>
        LargestFirst,
        SmallestFirst,
    }

    public static class GroupSorting
    {
        /// <summary>Reorders <paramref name="groups"/> in place; equal groups keep their order.</summary>
        public static void Sort<T>(List<T> groups, GroupSortOrder order, Func<T, long> totalBytes, Func<T, long> reclaimableBytes)
        {
            var sorted = order switch
            {
                GroupSortOrder.LargestFirst => groups.OrderByDescending(totalBytes).ThenByDescending(reclaimableBytes),
                GroupSortOrder.SmallestFirst => groups.OrderBy(totalBytes).ThenBy(reclaimableBytes),
                _ => groups.OrderByDescending(reclaimableBytes).ThenByDescending(totalBytes),
            };
            var list = sorted.ToList();
            groups.Clear();
            groups.AddRange(list);
        }
    }
}
