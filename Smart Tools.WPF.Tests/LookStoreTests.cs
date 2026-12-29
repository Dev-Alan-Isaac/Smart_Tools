using System.IO;
using Smart_Tools.WPF.Controllers;

namespace Smart_Tools.WPF.Tests;

public sealed class LookStoreTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("looks").FullName;
    private string Store => Path.Combine(_folder, "looks.txt");
    public void Dispose() => Directory.Delete(_folder, true);

    private FileInfo Video(string name, string text)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return new FileInfo(path);
    }

    [Fact]
    public void Answers_come_back_in_the_next_scan_also_the_ones_that_found_nothing()
    {
        using (var store = new LookStore(Store))
        {
            store.Put("AA", new LookResult(0.875, (SimilarTag)3));
            store.Put("BB", null);
        }
        using var next = new LookStore(Store);
        Assert.True(next.TryGet("AA", out var found));
        Assert.Equal(new LookResult(0.875, (SimilarTag)3), found);
        Assert.True(next.TryGet("BB", out var nothing));
        Assert.Null(nothing);
        Assert.False(next.TryGet("CC", out _));
    }

    [Fact]
    public void A_changed_file_or_another_placement_is_a_new_question()
    {
        FileInfo a = Video("a.mp4", "one"), b = Video("b.mp4", "two");
        TimeLine[] line = [new TimeLine(1, 10, 0, 30, 0)];
        string key = LookStore.Key(a, b, line);
        Assert.Equal(key, LookStore.Key(new FileInfo(a.FullName), new FileInfo(b.FullName), line));
        Assert.NotEqual(key, LookStore.Key(a, b, [line[0] with { Offset = 11 }]));
        Assert.NotEqual(key, LookStore.Key(Video("a.mp4", "longer now"), b, line));
    }

    [Fact]
    public void No_path_is_written_down()
    {
        FileInfo a = Video("holiday.mp4", "one"), b = Video("b.mp4", "two");
        using (var store = new LookStore(Store)) store.Put(LookStore.Key(a, b, []), null);
        Assert.DoesNotContain("holiday", File.ReadAllText(Store), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("an older version\nAA 1 0\n")]
    [InlineData("")]
    public void A_file_of_another_version_is_ignored(string text)
    {
        File.WriteAllText(Store, text);
        using var store = new LookStore(Store);
        Assert.False(store.TryGet("AA", out _));
    }
}
