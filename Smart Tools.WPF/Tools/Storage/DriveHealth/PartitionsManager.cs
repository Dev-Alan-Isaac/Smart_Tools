using Smart_Tools.WPF.Models;
using System.IO;
using System.Management;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Reads every disk with its partitions (WMI storage classes, read only) and builds the map shown in Drive Health.</summary>
    public static class PartitionsManager
    {
        private const string StorageNamespace = @"root\Microsoft\Windows\Storage";

        public static Task<List<DiskMap>> ReadAsync(CancellationToken token) => Task.Run(() => Read(token), token);

        public static List<DiskMap> Read(CancellationToken token)
        {
            var disks = new List<(int Number, string Name, long Size, string Style)>();
            using (var searcher = new ManagementObjectSearcher(StorageNamespace, "SELECT Number, FriendlyName, Size, PartitionStyle FROM MSFT_Disk"))
            {
                foreach (ManagementObject mo in searcher.Get())
                {
                    using (mo)
                    {
                        token.ThrowIfCancellationRequested();
                        string style = Convert.ToInt32(mo["PartitionStyle"] ?? 0) switch { 1 => "MBR", 2 => "GPT", _ => "RAW" };
                        disks.Add((Convert.ToInt32(mo["Number"]), (mo["FriendlyName"] as string ?? "").Trim(), Convert.ToInt64(mo["Size"] ?? 0L), style));
                    }
                }
            }

            var byDisk = new Dictionary<int, List<PartitionSlice>>();
            using (var searcher = new ManagementObjectSearcher(StorageNamespace,
                "SELECT DiskNumber, PartitionNumber, Offset, Size, DriveLetter, GptType, MbrType, IsSystem FROM MSFT_Partition"))
            {
                foreach (ManagementObject mo in searcher.Get())
                {
                    using (mo)
                    {
                        token.ThrowIfCancellationRequested();
                        char letter = mo["DriveLetter"] switch { char c => c, ushort u => (char)u, _ => '\0' };
                        bool hasLetter = char.IsLetter(letter);
                        string drive = hasLetter ? $"{char.ToUpperInvariant(letter)}:" : "";
                        var kind = PartitionMath.KindOf(mo["GptType"] as string ?? "", Convert.ToInt32(mo["MbrType"] ?? 0), mo["IsSystem"] is true, hasLetter);

                        string label = "", fs = "";
                        long total = 0, free = 0;
                        if (hasLetter) (label, fs, total, free) = ReadVolume(drive);

                        int disk = Convert.ToInt32(mo["DiskNumber"]);
                        if (!byDisk.TryGetValue(disk, out var list)) byDisk[disk] = list = new List<PartitionSlice>();
                        list.Add(new PartitionSlice(Convert.ToInt32(mo["PartitionNumber"] ?? 0), Convert.ToInt64(mo["Offset"] ?? 0L), Convert.ToInt64(mo["Size"] ?? 0L), kind, drive, label, fs, total, free));
                    }
                }
            }

            return disks.OrderBy(d => d.Number)
                .Select(d => new DiskMap(d.Number, d.Name, d.Size, d.Style,
                    PartitionMath.WithGaps(byDisk.TryGetValue(d.Number, out var l) ? l : new List<PartitionSlice>(), d.Size)))
                .ToList();
        }

        private static (string Label, string Format, long Total, long Free) ReadVolume(string drive)
        {
            try
            {
                var info = new DriveInfo(drive);
                if (!info.IsReady) return ("", "", 0, 0);
                return (info.VolumeLabel, info.DriveFormat, info.TotalSize, info.AvailableFreeSpace);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return ("", "", 0, 0);
            }
        }
    }
}
