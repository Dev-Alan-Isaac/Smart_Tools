using Smart_Tools.WPF.Controllers;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    public class GroupSortingTests
    {
        private sealed record Group(string Name, long Total, long Reclaimable);

        private static string Order(GroupSortOrder order)
        {
            var groups = new List<Group> { new("a", 100, 50), new("b", 300, 10), new("c", 200, 150) };
            GroupSorting.Sort(groups, order, g => g.Total, g => g.Reclaimable);
            return string.Concat(groups.Select(g => g.Name));
        }

        [Theory]
        [InlineData(GroupSortOrder.Reclaimable, "cab")]
        [InlineData(GroupSortOrder.LargestFirst, "bca")]
        [InlineData(GroupSortOrder.SmallestFirst, "acb")]
        public void SortsByTheChosenSize(GroupSortOrder order, string expected) => Assert.Equal(expected, Order(order));
    }
}
