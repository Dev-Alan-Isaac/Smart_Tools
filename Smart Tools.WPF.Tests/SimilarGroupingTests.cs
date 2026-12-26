using Smart_Tools.WPF.Controllers;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    public sealed class SimilarGroupingTests
    {
        private static SimilarEdge Edge(int a, int b, double similarity) => new(a, b, similarity, SimilarTag.None);

        private static int Lowest(IReadOnlyList<int> files) => files.Min();

        [Fact]
        public void FileThatOnlyMatchesThroughAnotherIsLeftOut()
        {
            var group = Assert.Single(SimilarGrouping.Group(3, new[] { Edge(0, 1, 90), Edge(1, 2, 88) }, Lowest, (_, _) => null));

            Assert.Equal(new[] { 0, 1 }, group.Members);
            Assert.Equal(90, group.MeanSimilarity);
        }

        [Fact]
        public void FilesLeftOverFormTheirOwnGroup()
        {
            var edges = new[] { Edge(0, 1, 90), Edge(1, 2, 88), Edge(2, 3, 95) };

            var groups = SimilarGrouping.Group(4, edges, Lowest, (_, _) => null);

            Assert.Equal(new[] { new[] { 0, 1 }, new[] { 2, 3 } }, groups.Select(g => g.Members.ToArray()));
        }

        [Fact]
        public void PairTheSearchSkippedIsAskedForAndTwoCopiesThatDifferAreNoted()
        {
            // 2 was linked through 1 only; compared with the keeper it does match.
            double? Compare(int a, int b) => (Math.Min(a, b), Math.Max(a, b)) == (0, 2) ? 86 : null;

            var linked = Assert.Single(SimilarGrouping.Group(3, new[] { Edge(0, 1, 90), Edge(1, 2, 88) }, Lowest, Compare));
            Assert.Equal(new[] { 0, 1, 2 }, linked.Members);
            Assert.Empty(linked.Unlike);
            Assert.Equal(88, linked.MeanSimilarity);

            var clips = Assert.Single(SimilarGrouping.Group(3, new[] { Edge(0, 1, 90), Edge(0, 2, 90) }, Lowest, (_, _) => null));
            Assert.Equal((1, 2), Assert.Single(clips.Unlike));
        }
    }
}
