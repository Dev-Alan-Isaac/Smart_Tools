using System.Numerics;
using Smart_Tools.WPF.Controllers;

namespace Smart_Tools.WPF.Tests;

public class FrameHashIndexTests
{
    private static ulong[] Film(int frames, int seed)
    {
        var random = new Random(seed);
        return Enumerable.Range(0, frames).Select(_ => (ulong)random.NextInt64()).ToArray();
    }

    private static List<int> Find(FrameHashIndex index, ulong hash, bool wide = false, int tolerance = 12)
    {
        var files = new List<int>();
        index.Find(hash, tolerance, wide, files);
        return files.Distinct().Order().ToList();
    }

    [Fact]
    public void A_frame_leads_to_every_file_that_has_it_however_many()
    {
        var shared = Film(1, 1)[0];
        var index = new FrameHashIndex(Enumerable.Range(0, 500).Select(i => (ulong[]?)[.. Film(20, i + 10), shared]).ToList(), _ => false);
        Assert.Equal(500, Find(index, shared).Count);
    }

    [Fact]
    public void Wrong_bits_are_forgiven_up_to_the_tolerance()
    {
        ulong hash = Film(1, 2)[0];
        var index = new FrameHashIndex([[hash]], _ => false);
        Assert.Single(Find(index, hash ^ 0xFFFUL << 16));      // 12 bits, all in one part
        Assert.Empty(Find(index, hash ^ 0x1FFFUL << 16));      // 13
    }

    [Fact]
    public void One_wrong_bit_in_every_part_needs_the_wide_search()
    {
        ulong hash = Film(1, 3)[0], other = hash ^ 0x0001_0010_0100_1000UL;
        Assert.Equal(4, BitOperations.PopCount(hash ^ other));
        var index = new FrameHashIndex([[hash]], _ => false);
        Assert.Empty(Find(index, other));
        Assert.Single(Find(index, other, wide: true));
    }

    [Fact]
    public void The_wide_search_misses_nothing_that_is_close()
    {
        // Up to 7 wrong bits: one of the four parts has at most one of them.
        var random = new Random(4);
        var hashes = Film(300, 5);
        var index = new FrameHashIndex(hashes.Select(h => (ulong[]?)[h]).ToList(), _ => false);
        for (int i = 0; i < hashes.Length; i++)
        {
            ulong other = hashes[i];
            foreach (int bit in Enumerable.Range(0, 64).OrderBy(_ => random.Next()).Take(7)) other ^= 1UL << bit;
            Assert.Contains(i, Find(index, other, wide: true));
        }
    }

    [Fact]
    public void Blank_frames_and_files_without_frames_are_left_out()
    {
        var index = new FrameHashIndex([[0UL, 5UL << 40], null, [0UL]], h => h == 0);
        Assert.Empty(Find(index, 0UL, tolerance: 1));
        Assert.Equal([0], Find(index, 5UL << 40, tolerance: 0));
    }
}
