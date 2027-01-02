namespace Smart_Tools.WPF.Controllers
{
    /// <summary>One shipped version: its number and the language keys of its bullet points.</summary>
    internal sealed record ReleaseEntry(string Version, string[] ItemKeys);

    /// <summary>
    /// The patch notes shown once in the "What's new" window after the app is updated.
    /// TO ADD NOTES FOR A NEW VERSION: bump &lt;Version&gt; in the csproj, add a <see cref="ReleaseEntry"/> at the TOP of
    /// <see cref="All"/>, and add its <c>Str_Rel_*</c> keys to en.xaml AND es.xaml. Nothing else.
    /// </summary>
    internal static class ReleaseNotes
    {
        /// <summary>Newest first. Item keys are language keys (text lives in en.xaml / es.xaml).</summary>
        public static readonly ReleaseEntry[] All =
        {
            new("3.12.2", new[]
            {
                "Str_Rel_3_12_2_a", "Str_Rel_3_12_2_b", "Str_Rel_3_12_2_c", "Str_Rel_3_12_2_d", "Str_Rel_3_12_2_e", "Str_Rel_3_12_2_f", "Str_Rel_3_12_2_g",
            }),
            new("3.12.1", new[]
            {
                "Str_Rel_3_12_1_a", "Str_Rel_3_12_1_b", "Str_Rel_3_12_1_c", "Str_Rel_3_12_1_d", "Str_Rel_3_12_1_e",
            }),
            new("3.12.0", new[]
            {
                "Str_Rel_3_12_0_a", "Str_Rel_3_12_0_b", "Str_Rel_3_12_0_c", "Str_Rel_3_12_0_d", "Str_Rel_3_12_0_e", "Str_Rel_3_12_0_f", "Str_Rel_3_12_0_g", "Str_Rel_3_12_0_h",
            }),
            new("3.11.28", new[]
            {
                "Str_Rel_3_11_28_a", "Str_Rel_3_11_28_b", "Str_Rel_3_11_28_c", "Str_Rel_3_11_28_d",
            }),
            new("3.11.27", new[]
            {
                "Str_Rel_3_11_27_a", "Str_Rel_3_11_27_b", "Str_Rel_3_11_27_c",
            }),
            new("3.11.26", new[]
            {
                "Str_Rel_3_11_26_a", "Str_Rel_3_11_26_b", "Str_Rel_3_11_26_c", "Str_Rel_3_11_26_d", "Str_Rel_3_11_26_e",
            }),
            new("3.11.25", new[]
            {
                "Str_Rel_3_11_25_a", "Str_Rel_3_11_25_b", "Str_Rel_3_11_25_c", "Str_Rel_3_11_25_d", "Str_Rel_3_11_25_e", "Str_Rel_3_11_25_f", "Str_Rel_3_11_25_g", "Str_Rel_3_11_25_h",
            }),
            new("3.11.22", new[]
            {
                "Str_Rel_3_11_22_a", "Str_Rel_3_11_22_b", "Str_Rel_3_11_22_c", "Str_Rel_3_11_22_d",
            }),
            new("3.11.21", new[]
            {
                "Str_Rel_3_11_21_a", "Str_Rel_3_11_21_b",
            }),
            new("3.11.20", new[]
            {
                "Str_Rel_3_11_20_a", "Str_Rel_3_11_20_b", "Str_Rel_3_11_20_c", "Str_Rel_3_11_20_d", "Str_Rel_3_11_20_e", "Str_Rel_3_11_20_f", "Str_Rel_3_11_20_g", "Str_Rel_3_11_20_h", "Str_Rel_3_11_20_i", "Str_Rel_3_11_20_j", "Str_Rel_3_11_20_k",
            }),
            new("3.10.15", new[]
            {
                "Str_Rel_3_10_15_a", "Str_Rel_3_10_15_b", "Str_Rel_3_10_15_c", "Str_Rel_3_10_15_d",
            }),
            new("3.10.14", new[]
            {
                "Str_Rel_3_10_14_a", "Str_Rel_3_10_14_b", "Str_Rel_3_10_14_c", "Str_Rel_3_10_14_d", "Str_Rel_3_10_14_e", "Str_Rel_3_10_14_f", "Str_Rel_3_10_14_g",
            }),
            new("3.10.12", new[]
            {
                "Str_Rel_3_10_12_a", "Str_Rel_3_10_12_b", "Str_Rel_3_10_12_c", "Str_Rel_3_10_12_d", "Str_Rel_3_10_12_e", "Str_Rel_3_10_12_f", "Str_Rel_3_10_12_g", "Str_Rel_3_10_12_h",
            }),
            new("3.9.6", new[]
            {
                "Str_Rel_3_9_6_a", "Str_Rel_3_9_6_b", "Str_Rel_3_9_6_c", "Str_Rel_3_9_6_d", "Str_Rel_3_9_6_e",
            }),
            new("3.8.6", new[]
            {
                "Str_Rel_3_8_6_a", "Str_Rel_3_8_6_b", "Str_Rel_3_8_6_c", "Str_Rel_3_8_6_d", "Str_Rel_3_8_6_e", "Str_Rel_3_8_6_f",
            }),
            new("3.7.5", new[]
            {
                "Str_Rel_3_7_5_a", "Str_Rel_3_7_5_b",
            }),
            new("3.7.4", new[]
            {
                "Str_Rel_3_7_4_a", "Str_Rel_3_7_4_b", "Str_Rel_3_7_4_c",
            }),
            new("3.7.0", new[]
            {
                "Str_Rel_3_7_0_a", "Str_Rel_3_7_0_b", "Str_Rel_3_7_0_c", "Str_Rel_3_7_0_d",
            }),
            new("3.6.3", new[]
            {
                "Str_Rel_3_6_3_a",
            }),
            new("3.6.0", new[]
            {
                "Str_Rel_3_6_0_f", "Str_Rel_3_6_0_a", "Str_Rel_3_6_0_b", "Str_Rel_3_6_0_c", "Str_Rel_3_6_0_d", "Str_Rel_3_6_0_e",
            }),
            new("3.5.1", new[]
            {
                "Str_Rel_3_5_1_a", "Str_Rel_3_5_1_b", "Str_Rel_3_5_1_c", "Str_Rel_3_5_1_d",
                "Str_Rel_3_5_1_e", "Str_Rel_3_5_1_f", "Str_Rel_3_5_1_g", "Str_Rel_3_5_1_h",
            }),
            new("3.2.1", new[]
            {
                "Str_Rel_3_2_1_a", "Str_Rel_3_2_1_b", "Str_Rel_3_2_1_c", "Str_Rel_3_2_1_d",
                "Str_Rel_3_2_1_e", "Str_Rel_3_2_1_f", "Str_Rel_3_2_1_g", "Str_Rel_3_2_1_h",
            }),
            new("2.4.1", new[]
            {
                "Str_Rel_2_4_1_a", "Str_Rel_2_4_1_b", "Str_Rel_2_4_1_c", "Str_Rel_2_4_1_d",
            }),
            new("2.3.0", new[]
            {
                "Str_Rel_2_3_0_a", "Str_Rel_2_3_0_b",
            }),
            new("2.2.0", new[]
            {
                "Str_Rel_2_2_0_a", "Str_Rel_2_2_0_b", "Str_Rel_2_2_0_c", "Str_Rel_2_2_0_d", "Str_Rel_2_2_0_e",
                "Str_Rel_2_2_0_f", "Str_Rel_2_2_0_g", "Str_Rel_2_2_0_h", "Str_Rel_2_2_0_i", "Str_Rel_2_2_0_j",
            }),
            new("2.1.0", new[]
            {
                "Str_Rel_2_1_0_a", "Str_Rel_2_1_0_b", "Str_Rel_2_1_0_c", "Str_Rel_2_1_0_d",
                "Str_Rel_2_1_0_e", "Str_Rel_2_1_0_f", "Str_Rel_2_1_0_g",
                "Str_Rel_2_1_0_h", "Str_Rel_2_1_0_i", "Str_Rel_2_1_0_j", "Str_Rel_2_1_0_k",
            }),
        };

        /// <summary>
        /// The entries to show: every one newer than <paramref name="lastSeen"/> up to and including the running
        /// <paramref name="current"/> version (at most 3, newest first). Empty when nothing is new.
        /// </summary>
        public static List<ReleaseEntry> Pending(string lastSeen, string current)
        {
            var result = new List<ReleaseEntry>();
            if (!TryParse(current, out var cur)) return result;
            bool hasSeen = TryParse(lastSeen, out var seen);
            foreach (var entry in All)
            {
                if (!TryParse(entry.Version, out var v) || v > cur) continue;
                if (hasSeen && v <= seen) continue;
                result.Add(entry);
                if (result.Count == 3) break;
            }
            return result;
        }

        private static bool TryParse(string? text, out Version version)
        {
            version = new Version();
            if (string.IsNullOrWhiteSpace(text)) return false;
            // "2.1.0-beta" -> "2.1.0"
            int dash = text.IndexOf('-');
            return Version.TryParse(dash >= 0 ? text[..dash] : text, out version!);
        }
    }
}
