namespace Smart_Tools.WPF.Models
{
    public enum PartitionKind { Data, System, Reserved, Recovery, Other, Free }

    /// <summary>One slice of a disk: a partition, or the gap between partitions (Kind = Free).</summary>
    public sealed record PartitionSlice(
        int Number, long Offset, long Size, PartitionKind Kind, string DriveLetter, string Label, string FileSystem, long TotalBytes, long FreeBytes)
    {
        public bool HasUsage => TotalBytes > 0;
        public double UsedFraction => TotalBytes <= 0 ? 0 : Math.Clamp(1.0 - (double)FreeBytes / TotalBytes, 0, 1);
    }

    public sealed record DiskMap(int Number, string Name, long Size, string Style, IReadOnlyList<PartitionSlice> Slices);

    /// <summary>The rules for turning partitions into a map: what kind each is, and where the unallocated gaps are.</summary>
    public static class PartitionMath
    {
        // GPT partition type GUIDs.
        public const string GptEfi = "{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}";
        public const string GptMicrosoftReserved = "{e3c9e316-0b5c-4db8-817d-f92df00215ae}";
        public const string GptRecovery = "{de94bba4-06d1-4d40-a16a-bfd50179d6ac}";
        public const string GptBasicData = "{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}";

        /// <summary>Gaps smaller than this are alignment padding, not space worth showing (1 MiB alignment leaves up to 1 MiB).</summary>
        public const long MinGapBytes = 8L * 1024 * 1024;

        public static PartitionKind KindOf(string gptType, int mbrType, bool isSystem, bool hasLetter)
        {
            string g = (gptType ?? "").Trim().ToLowerInvariant();
            if (g == GptEfi) return PartitionKind.System;
            if (g == GptMicrosoftReserved) return PartitionKind.Reserved;
            if (g == GptRecovery) return PartitionKind.Recovery;
            if (g == GptBasicData) return PartitionKind.Data;
            if (g.Length == 0)
            {
                if (mbrType == 0x27) return PartitionKind.Recovery;
                if (isSystem && !hasLetter) return PartitionKind.System;
                if (mbrType != 0) return PartitionKind.Data;
            }
            return hasLetter ? PartitionKind.Data : PartitionKind.Other;
        }

        /// <summary>Partitions in disk order with unallocated gaps (Kind = Free) put between them and after the last one.</summary>
        public static List<PartitionSlice> WithGaps(IEnumerable<PartitionSlice> partitions, long diskSize)
        {
            var result = new List<PartitionSlice>();
            long cursor = 0;
            foreach (var p in partitions.OrderBy(p => p.Offset))
            {
                if (p.Offset - cursor >= MinGapBytes) result.Add(Gap(cursor, p.Offset - cursor));
                result.Add(p);
                cursor = Math.Max(cursor, p.Offset + p.Size);
            }
            if (diskSize - cursor >= MinGapBytes) result.Add(Gap(cursor, diskSize - cursor));
            return result;
        }

        private static PartitionSlice Gap(long offset, long size) => new(0, offset, size, PartitionKind.Free, "", "", "", 0, 0);

        /// <summary>Share of the bar each slice gets (0..1, sum = 1); tiny slices still get a visible share so nothing disappears.</summary>
        public static double[] BarShares(IReadOnlyList<PartitionSlice> slices, double minShare = 0.02)
        {
            long total = slices.Sum(s => s.Size);
            if (total <= 0 || slices.Count == 0) return new double[slices.Count];
            var raw = slices.Select(s => (double)s.Size / total).ToArray();
            var shares = raw.Select(r => Math.Max(r, minShare)).ToArray();
            double sum = shares.Sum();
            return shares.Select(s => s / sum).ToArray();
        }
    }
}
