using Microsoft.Win32.SafeHandles;
using Smart_Tools.WPF.Models;
using System.IO;
using System.Runtime.InteropServices;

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
                return same.Any() && (FileId(f.FullName) is not { } id || same.Any(c => FileId(c.FullName) is not { } other || other == id));
            });
            return earlier;
        }

        /// <summary>The same for every path to one file; null when it can't be told.</summary>
        internal static (uint Volume, ulong File)? FileId(string path)
        {
            try
            {
                using var handle = File.OpenHandle(path, share: FileShare.ReadWrite | FileShare.Delete);
                if (!GetFileInformationByHandle(handle, out var info)) return null;
                ulong file = (ulong)info.IndexHigh << 32 | info.IndexLow;
                return file == 0 ? null : (info.Volume, file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HandleInfo
        {
            public uint Attributes;
            public long Created, Accessed, Written;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle file, out HandleInfo info);
    }
}
