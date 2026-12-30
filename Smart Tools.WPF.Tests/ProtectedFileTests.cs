using System.IO;
using System.Security.Cryptography;
using System.Text;
using Smart_Tools.WPF.Controllers;

namespace Smart_Tools.WPF.Tests;

public sealed class ProtectedFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("protected").FullName;
    private string At(string name) => Path.Combine(_folder, name);
    public void Dispose() => Directory.Delete(_folder, true);

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(1 << 20)]
    [InlineData((2 << 20) + 17)]
    public void Comes_back_the_same_and_cannot_be_read_on_disk(int size)
    {
        byte[] content = RandomNumberGenerator.GetBytes(size);
        ProtectedFile.WriteAllBytes(At("a"), content);
        Assert.Equal(content, ProtectedFile.ReadAllBytes(At("a")));
        Assert.True(ProtectedFile.IsProtected(At("a")));
        if (size > 0) Assert.Equal(-1, File.ReadAllBytes(At("a")).AsSpan().IndexOf(content.AsSpan(0, Math.Min(size, 64))));
    }

    [Fact]
    public void A_plain_file_from_before_still_opens()
    {
        File.WriteAllText(At("old"), "áé plain", new UTF8Encoding(true));
        Assert.Equal("áé plain", ProtectedFile.ReadAllText(At("old")));
    }

    [Fact]
    public void Any_changed_byte_or_missing_end_is_noticed()
    {
        ProtectedFile.WriteAllText(At("a"), "some text");
        byte[] good = File.ReadAllBytes(At("a"));
        int content = 12 + BitConverter.ToInt32(good, 8);   // after the magic, the length of the locked key and the key itself
        var ignored = new List<int>();
        for (int i = 8; i < good.Length; i++)
        {
            byte[] bad = (byte[])good.Clone();
            bad[i] ^= 1;
            File.WriteAllBytes(At("b"), bad);
            try
            {
                Assert.Equal("some text", ProtectedFile.ReadAllText(At("b")));
                ignored.Add(i);
            }
            catch (ProtectedFileException) { }
        }
        // Windows skips a few bytes in the header of the key it locked. They change nothing; the content has no such bytes.
        Assert.DoesNotContain(ignored, i => i >= content);
        File.WriteAllBytes(At("b"), good[..^20]);   // the pieces are whole, only the end mark is gone
        Assert.Throws<ProtectedFileException>(() => ProtectedFile.ReadAllBytes(At("b")));
    }

    [Fact]
    public void What_was_flushed_can_be_read_when_the_end_never_came()
    {
        using var file = new MemoryStream();
        var writer = ProtectedFile.Writer(file);
        writer.Write("first"u8);
        writer.Flush();
        File.WriteAllBytes(At("a"), file.ToArray());

        using var reader = ProtectedFile.OpenRead(At("a"));
        byte[] got = new byte[5];
        reader.ReadExactly(got);
        Assert.Equal("first"u8.ToArray(), got);
        Assert.Throws<ProtectedFileException>(() => reader.ReadByte());
    }

    [Fact]
    public void Plain_files_are_encrypted_in_place_and_others_are_left_alone()
    {
        Directory.CreateDirectory(At("note-images"));
        string[] ours = ["notes.json", "notes.json.bak", "pdf-signature.png", "similar_cache.bin", @"note-images\x.png"];
        foreach (string name in ours) File.WriteAllText(At(name), "content of " + name);
        File.WriteAllText(At("settings.json"), "{}");

        ProtectedFile.ProtectExisting(_folder);
        ProtectedFile.ProtectExisting(_folder);   // a second start changes nothing

        foreach (string name in ours)
        {
            Assert.True(ProtectedFile.IsProtected(At(name)));
            Assert.Equal("content of " + name, ProtectedFile.ReadAllText(At(name)));
        }
        Assert.Equal("{}", File.ReadAllText(At("settings.json")));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Fact]
    public void A_file_in_use_stays_plain_and_whole()
    {
        File.WriteAllText(At("notes.json"), "[]");
        using (File.Open(At("notes.json"), FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.False(ProtectedFile.TryProtect(At("notes.json")));
        Assert.Equal("[]", File.ReadAllText(At("notes.json")));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Fact]
    public void A_copy_for_elsewhere_is_plain()
    {
        ProtectedFile.WriteAllText(At("a"), "mine");
        ProtectedFile.CopyReadable(At("a"), At("b"));
        Assert.Equal("mine", File.ReadAllText(At("b")));
    }

    [Fact]
    public void Saved_results_and_second_looks_are_encrypted()
    {
        var scan = new SavedScan { Groups = { new SavedScanGroup { Files = { new SavedScanFile { Path = @"C:\secret\one.txt" }, new SavedScanFile { Path = @"C:\secret\two.txt" } } } } };
        ScanSession.Save(At("results.json"), scan);
        Assert.True(ProtectedFile.IsProtected(At("results.json")));
        Assert.Equal(@"C:\secret\one.txt", ScanSession.Load(At("results.json"))!.Groups[0].Files[0].Path);

        using (var looks = new LookStore(At("looks.txt"))) looks.Put("AA", null);
        Assert.True(ProtectedFile.IsProtected(At("looks.txt")));
    }
}
