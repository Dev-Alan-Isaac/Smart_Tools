using Microsoft.Win32.SafeHandles;
using System.IO;
using System.Runtime.InteropServices;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Tells when two paths lead to one file (a mapped drive and its share, a chosen folder that is a link to another).
    /// Taken for two copies, deleting "one of them" would delete the only one.
    /// </summary>
    public static class SameFile
    {
        /// <summary>
        /// Leaves each file in the list once, under the path found first. Only files with the same size and date are
        /// opened to check. Where Windows can't tell, a second file of the same name is left out too.
        /// </summary>
        public static List<FileInfo> OnePathEach(List<FileInfo> files, CancellationToken token)
        {
            var repeats = new HashSet<FileInfo>();
            foreach (var alike in files.GroupBy(f => (f.Length, f.LastWriteTimeUtc)).Where(g => g.Skip(1).Any()))
            {
                var ids = new HashSet<(uint, ulong)>();
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in alike)
                {
                    token.ThrowIfCancellationRequested();
                    var id = Id(file.FullName);
                    if (id is { } known ? unknown.Contains(file.Name) || !ids.Add(known) : names.Contains(file.Name))
                    {
                        repeats.Add(file);
                        continue;
                    }
                    names.Add(file.Name);
                    if (id == null) unknown.Add(file.Name);
                }
            }
            return repeats.Count == 0 ? files : files.Where(f => !repeats.Contains(f)).ToList();
        }

        /// <summary>The same for every path to one file; null when it can't be told.</summary>
        public static (uint Volume, ulong File)? Id(string path)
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
