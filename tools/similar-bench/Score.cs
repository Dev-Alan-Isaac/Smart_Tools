using Smart_Tools.WPF.Models;
using Smart_Tools.WPF.Controllers;

internal static class Score
{
    private static string Id(string path) => Path.GetFileName(path).Split('~')[0];
    private static string What(string path) => Path.GetFileNameWithoutExtension(path).Split('~')[1];

    // Wallpapers Windows ships more than once: recoloured, or as a part of each other. 28 is a collage with a piece of 03.
    private static readonly string[][] SamePicture = [["picture01", "picture09", "picture10", "picture11", "picture12"], ["picture03", "picture15", "picture28"], ["picture07", "picture25"]];
    private static string Content(string path) => SamePicture.FirstOrDefault(s => s.Contains(Id(path)))?[0] ?? Id(path);

    public static void Run(string folder, string kind, bool fast, bool keep, bool strict)
    {
        // Every run reads the files again: the time is part of the result. With "keep" it is a second scan, which knows what the last one saved.
        string data = Path.Combine(AppContext.BaseDirectory, "UserData");
        if (!keep && Directory.Exists(data)) Directory.Delete(data, true);

        // The test videos are small enough to be read in full straight away. Strict = as if they were large: a quick look first.
        if (strict) typeof(SimilarManager).GetField("s_cheapRead", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.SetValue(null, 0.0);

        var options = new SimilarScanOptions
        {
            Folders = { folder }, FastVideo = fast, FindShortClips = kind != "library",
            Method = kind switch { "audio" => SimilarDetectionMethod.AudioFingerprint, "video" or "library" => SimilarDetectionMethod.VideoOpenCv, _ => SimilarDetectionMethod.ImageOpenCv },
        };
        var result = new SimilarManager().ScanAsync(options, SimilarKeepRule.BestQuality, null).GetAwaiter().GetResult();

        var files = Directory.GetFiles(folder);
        var together = result.Groups.SelectMany(g => g.Items.Select(i => (i.FullPath, Group: g))).ToLookup(x => x.FullPath, x => x.Group);
        var missed = new List<string>();
        int found = 0;
        foreach (string copy in files.Where(f => !What(f).StartsWith("original")))
        {
            string original = files.First(f => Id(f) == Id(copy) && What(f).StartsWith("original"));
            var group = together[copy].FirstOrDefault(g => g.Items.Any(i => i.FullPath == original));
            bool ok = group != null;
            // A clip must also be placed at the right moment.
            int at = What(copy).IndexOf("-at-", StringComparison.Ordinal);
            if (ok && at >= 0)
            {
                double expected = double.Parse(What(copy)[(at + 4)..]);
                var moment = result.ClipMoments.Where(m => m.Pair.Left == original && m.Pair.Right == copy).Select(m => (double?)m.Moment.LeftSeconds).FirstOrDefault();
                if (moment is not { } start || Math.Abs(start - expected) > 1.5) { ok = false; missed.Add($"{Path.GetFileName(copy)} (placed at {moment:0.0})"); continue; }
            }
            if (ok) found++; else missed.Add(Path.GetFileName(copy));
        }
        var wrong = result.Groups.SelectMany(g => g.Items.Select(i => Content(i.FullPath)).Distinct().Order().ToArray() is { Length: > 1 } ids ? new[] { string.Join(" + ", ids) } : []).ToList();

        Console.WriteLine($"== {kind}{(fast ? " (fast)" : "")}{(strict ? " (strict)" : "")}: found {found} of {found + missed.Count}, wrong groups {wrong.Count}, {result.Elapsed.TotalSeconds:0.0} s, {result.UnreadableFiles} unreadable");
        foreach (var g in missed.GroupBy(m => m.Split('~')[1]).OrderBy(g => g.Key)) Console.WriteLine($"   missed {g.Key}: {string.Join(", ", g.Select(m => m.Split('~')[0]))}");
        foreach (string w in wrong) Console.WriteLine($"   WRONG {w}");
        // What the later work is compared with.
        File.AppendAllText(Path.Combine(folder, "..", "scores.txt"), $"{DateTime.Now:s} {kind}{(fast ? " fast" : "")} {found}/{found + missed.Count} wrong {wrong.Count} {result.Elapsed.TotalSeconds:0.0}s\n");
    }
}
