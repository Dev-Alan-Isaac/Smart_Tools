using Smart_Tools.WPF.Models;
using System.IO;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Files outside the chosen folders, known from earlier scans, that a scan also compares with.</summary>
    public sealed partial class SimilarManager
    {
        /// <summary>
        /// Those still there and unchanged, whose saved signature can be used as it is: a library of thousands must not be
        /// read again for a few new files.
        /// </summary>
        private List<FileInfo> EarlierFiles(SimilarScanOptions options, MediaKind kind, IReadOnlyList<FileInfo> chosen, SimilarFingerprintCache cache, CancellationToken token)
        {
            var paths = chosen.Select(f => f.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var earlier = cache.KnownFiles(path => FileTypeDetector.IsKind(path, kind) && !paths.Contains(path), token);
            earlier.RemoveAll(f => f.Length < options.MinFileSizeBytes || options.IgnoreSystemFiles && f.Attributes.HasFlag(FileAttributes.System)
                || !CacheUsable(cache.TryGet(f), kind) && !(kind == MediaKind.Video && _fastVideo && cache.TryGet(f, KeysPart) != null));

            // One file can have two paths (a mapped drive and its share, a linked folder). Taken for two copies, deleting
            // "one of them" would delete the only one. Where Windows can't tell, the file is left out.
            var alike = chosen.ToLookup(f => (f.Length, f.LastWriteTimeUtc));
            earlier.RemoveAll(f =>
            {
                token.ThrowIfCancellationRequested();
                var same = alike[(f.Length, f.LastWriteTimeUtc)];
                return same.Any() && (SameFile.Id(f.FullName) is not { } id || same.Any(c => SameFile.Id(c.FullName) is not { } other || other == id));
            });
            return earlier;
        }
    }
}
