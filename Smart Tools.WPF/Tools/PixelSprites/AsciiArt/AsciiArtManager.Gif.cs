using ImageMagick;
using Smart_Tools.WPF.Models;
using System.IO;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Animations: every frame of a GIF (or animated WebP) turned into characters and saved as an animated GIF with the same timing.</summary>
    public static partial class AsciiArtManager
    {
        private const int MaxGifWidth = 1000;
        private const long MaxGifPixels = 60_000_000;   // all frames together, about 500 MB while they are drawn

        public static readonly string[] PictureExtensions = ImageToPixelManager.PictureExtensions.Concat(new[] { ".jfif", ".heic", ".heif", ".avif" }).ToArray();

        public static bool IsPicture(string path) => PictureExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

        /// <summary>1 for a still picture.</summary>
        private static int FrameCount(string path) =>
            Path.GetExtension(path).ToLowerInvariant() is ".gif" or ".webp" ? Math.Max(1, MagickImageInfo.ReadCollection(path).Count()) : 1;

        /// <summary>Makes the whole animation. Returns the file written (a free name, never one that exists).</summary>
        public static async Task<string> SaveGifAsync(string source, string path, AsciiSettings s, AsciiGlyphs glyphs, IProgress<(int Frame, int Frames)>? progress, CancellationToken ct)
        {
            var stats = await MeasureAsync(glyphs, BuildCharList(s, glyphs, out _));
            ct.ThrowIfCancellationRequested();
            // The characters are drawn with WPF, which needs an STA thread: the whole run stays on one.
            byte[] gif = await ZxingImageHelpers.RunOnStaThread(() => MakeGif(source, s, glyphs, stats, progress, ct));
            string target = SafeFileOps.UniquePath(path);
            AtomicFile.WriteAllBytes(target, gif);
            return target;
        }

        private static byte[] MakeGif(string source, AsciiSettings s, AsciiGlyphs glyphs, AsciiCharStat[] stats, IProgress<(int, int)>? progress, CancellationToken ct)
        {
            var headers = MagickImageInfo.ReadCollection(source).ToList();
            using var lease = MemoryBudget.Acquire(headers.Count * ImageLoad.EstimateBytes(headers.Max(h => h.Width), headers.Max(h => h.Height)), ct);
            using var frames = new MagickImageCollection(source);
            frames.Coalesce();   // a GIF frame may hold only what changed
            int width = (int)frames[0].Width, count = frames.Count;
            var (cols, rows) = PlanSize(s, width, (int)frames[0].Height, glyphs.CellAspect);

            // First every frame small, so the tones of all of them are known before the first is turned into characters.
            var samples = new List<byte[]>(count);
            var tones = new int[256];
            foreach (var frame in frames)
            {
                ct.ThrowIfCancellationRequested();
                samples.Add(Samples(frame, cols, rows, s));
                AddTones(Luminance(samples[^1], cols * rows * 4), tones);
            }

            // As wide as the original, but at least 6 px a character so it can be read.
            double cellW = Math.Min(Math.Max(6, width / (double)cols), MaxGifWidth / (double)cols);
            double pixels = cols * cellW * rows * (cellW / glyphs.CellAspect) * count;
            if (pixels > MaxGifPixels) cellW *= Math.Sqrt(MaxGifPixels / pixels);

            using var output = new MagickImageCollection();
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var grid = Build(samples[i], cols * 2, rows * 2, cols, rows, s, stats, tones, ct);
                output.Add(new MagickImage(AsciiRender.RenderPng(grid, glyphs, cellW / glyphs.CellAspect, s.DarkBackground).Png)
                {
                    AnimationDelay = frames[i].AnimationDelay,
                    AnimationTicksPerSecond = frames[i].AnimationTicksPerSecond,
                    AnimationIterations = frames[0].AnimationIterations,
                });
                progress?.Report((i + 1, count));
            }
            return output.ToByteArray(MagickFormat.Gif);
        }
    }
}
