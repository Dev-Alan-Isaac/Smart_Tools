using Smart_Tools.WPF.Models;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    public class ProgrammerMathTests
    {
        [Theory]
        [InlineData("FF", 16, 8, 255UL)]
        [InlineData("0xff", 16, 8, 255UL)]
        [InlineData("1111 1111", 2, 8, 255UL)]
        [InlineData("-1", 10, 8, 255UL)]
        [InlineData("-128", 10, 8, 128UL)]
        [InlineData("377", 8, 8, 255UL)]
        public void Parse_reads_each_base(string text, int radix, int bits, ulong expected) =>
            Assert.Equal(expected, ProgrammerMath.Parse(text, radix, bits));

        [Theory]
        [InlineData("256", 10, 8)]
        [InlineData("-129", 10, 8)]
        [InlineData("G", 16, 16)]
        [InlineData("2", 2, 8)]
        [InlineData("", 10, 8)]
        public void Parse_refuses_what_does_not_fit(string text, int radix, int bits) =>
            Assert.Null(ProgrammerMath.Parse(text, radix, bits));

        [Fact]
        public void Parse_takes_the_most_negative_64_bit_number() =>
            Assert.Equal(0x8000_0000_0000_0000UL, ProgrammerMath.Parse("-9223372036854775808", 10, 64));

        [Fact]
        public void Signed_reads_the_top_bit_as_a_sign()
        {
            Assert.Equal(-1, ProgrammerMath.Signed(0xFF, 8));
            Assert.Equal(127, ProgrammerMath.Signed(0x7F, 8));
            Assert.Equal(long.MinValue, ProgrammerMath.Signed(0x8000_0000_0000_0000UL, 64));
        }

        [Fact]
        public void Format_groups_hex_and_binary()
        {
            Assert.Equal("00FF", ProgrammerMath.Format(255, 16, 16, false));
            Assert.Equal("0000 1010", ProgrammerMath.Format(10, 2, 8, false));
            Assert.Equal("-1", ProgrammerMath.Format(255, 10, 8, true));
            Assert.Equal("255", ProgrammerMath.Format(255, 10, 8, false));
        }

        [Fact]
        public void Shifts_and_rotates_stay_inside_the_word()
        {
            Assert.Equal(0xFEUL, ProgrammerMath.Apply(BitOp.ShiftLeft, 0xFF, 1, 8, false));
            Assert.Equal(0UL, ProgrammerMath.Apply(BitOp.ShiftLeft, 1, 8, 8, false));
            Assert.Equal(0xC0UL, ProgrammerMath.Apply(BitOp.ShiftRight, 0x80, 1, 8, true));   // sign copied
            Assert.Equal(0x40UL, ProgrammerMath.Apply(BitOp.ShiftRight, 0x80, 1, 8, false));
            Assert.Equal(0x03UL, ProgrammerMath.Apply(BitOp.RotateLeft, 0x81, 1, 8, false));
            Assert.Equal(0xC0UL, ProgrammerMath.Apply(BitOp.RotateRight, 0x81, 1, 8, false));
        }

        [Fact]
        public void Arithmetic_wraps_and_divides_by_the_chosen_reading()
        {
            Assert.Equal(0UL, ProgrammerMath.Apply(BitOp.Add, 255, 1, 8, false));
            Assert.Equal(0xFFUL, ProgrammerMath.Apply(BitOp.Subtract, 0, 1, 8, false));
            Assert.Equal(0xFFUL, ProgrammerMath.Apply(BitOp.Not, 0, 0, 8, false));
            Assert.Null(ProgrammerMath.Apply(BitOp.Divide, 4, 0, 8, false));
            Assert.Equal(0xFEUL, ProgrammerMath.Apply(BitOp.Divide, 0xFC, 2, 8, true));   // -4 / 2 = -2
            Assert.Equal(0x7EUL, ProgrammerMath.Apply(BitOp.Divide, 0xFC, 2, 8, false));  // 252 / 2
        }

        [Fact]
        public void Bits_can_be_set_and_counted()
        {
            ulong v = ProgrammerMath.SetBit(0, 3, true, 8);
            Assert.True(ProgrammerMath.GetBit(v, 3));
            Assert.Equal(1, ProgrammerMath.PopCount(v, 8));
            Assert.Equal(0UL, ProgrammerMath.SetBit(v, 3, false, 8));
        }

        [Fact]
        public void ParseAuto_knows_prefixes() =>
            Assert.Equal(new ulong?[] { 255, 5, 10 }, new[] { ProgrammerMath.ParseAuto("0xFF", 16), ProgrammerMath.ParseAuto("0b101", 16), ProgrammerMath.ParseAuto("10", 16) });
    }

    public class PartitionMathTests
    {
        private static PartitionSlice P(long off, long size) => new(1, off, size, PartitionKind.Data, "", "", "", 0, 0);

        [Fact]
        public void Gaps_are_added_between_and_after_partitions()
        {
            const long mb = 1024 * 1024;
            var slices = PartitionMath.WithGaps(new[] { P(1 * mb, 100 * mb), P(300 * mb, 100 * mb) }, 1000 * mb);
            Assert.Equal(new[] { PartitionKind.Data, PartitionKind.Free, PartitionKind.Data, PartitionKind.Free }, slices.Select(s => s.Kind));
            Assert.Equal(199 * mb, slices[1].Size);
        }

        [Fact]
        public void Alignment_padding_is_not_a_gap()
        {
            const long mb = 1024 * 1024;
            var slices = PartitionMath.WithGaps(new[] { P(1 * mb, 99 * mb), P(100 * mb, 100 * mb) }, 200 * mb);
            Assert.All(slices, s => Assert.Equal(PartitionKind.Data, s.Kind));
        }

        [Theory]
        [InlineData("{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}", PartitionKind.System)]
        [InlineData("{E3C9E316-0B5C-4DB8-817D-F92DF00215AE}", PartitionKind.Reserved)]
        [InlineData("{de94bba4-06d1-4d40-a16a-bfd50179d6ac}", PartitionKind.Recovery)]
        [InlineData("{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}", PartitionKind.Data)]
        public void Gpt_types_map_to_kinds(string guid, PartitionKind kind) =>
            Assert.Equal(kind, PartitionMath.KindOf(guid, 0, false, false));

        [Fact]
        public void Bar_shares_sum_to_one_and_keep_small_slices_visible()
        {
            var slices = new[] { P(0, 1000), P(1000, 1) };
            var shares = PartitionMath.BarShares(slices);
            Assert.Equal(1.0, shares.Sum(), 6);
            Assert.True(shares[1] >= 0.015);
        }
    }
}

namespace Smart_Tools.WPF.Tests
{
    public class TracerouteMathTests
    {
        [Theory]
        [InlineData("example.com", "example.com")]
        [InlineData("https://example.com/a/b?x=1", "example.com")]
        [InlineData("http://user:pw@example.com:8080/", "example.com")]
        [InlineData("1.1.1.1:53", "1.1.1.1")]
        [InlineData("[::1]:80", "::1")]
        [InlineData("2001:db8::1", "2001:db8::1")]
        [InlineData("example.com.", "example.com")]
        public void CleanTarget_keeps_only_the_host(string input, string expected) =>
            Assert.Equal(expected, TracerouteMath.CleanTarget(input));

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("two words")]
        [InlineData("https:///")]
        public void CleanTarget_refuses_nothing_usable(string input) => Assert.Null(TracerouteMath.CleanTarget(input));

        [Fact]
        public void Summarize_counts_loss_and_range()
        {
            var hop = TracerouteMath.Summarize(3, "10.0.0.1", "gw", new long?[] { 10, null, 30 }, false);
            Assert.Equal(1, hop.Lost);
            Assert.Equal(10, hop.MinMs);
            Assert.Equal(30, hop.MaxMs);
            Assert.Equal(20, hop.AvgMs);
            Assert.Equal("33 %", hop.LossText);
        }

        [Fact]
        public void Silent_hop_shows_a_star_and_no_bar()
        {
            var rows = TracerouteMath.WithBars(new[] { TracerouteMath.Summarize(1, "", "", new long?[] { null, null }, false), TracerouteMath.Summarize(2, "a", "", new long?[] { 40 }, false) });
            Assert.Equal("*", rows[0].AvgText);
            Assert.Equal(0, rows[0].BarShare);
            Assert.Equal(1, rows[1].BarShare);
        }
    }
}

namespace Smart_Tools.WPF.Tests
{
    public class SystemToolRulesTests
    {
        [Theory]
        [InlineData("\\Microsoft\\Windows\\Defrag\\", true)]
        [InlineData("\\microsoft\\windows\\x\\", true)]
        [InlineData("\\Microsoft\\Office\\", false)]
        [InlineData("\\", false)]
        public void Windows_tasks_are_recognised(string path, bool expected) => Assert.Equal(expected, ScheduledTaskRules.IsWindowsTask(path));

        [Theory]
        [InlineData(null, "\\")]
        [InlineData("Folder", "\\Folder\\")]
        [InlineData("/A/B", "\\A\\B\\")]
        public void Path_is_normalised(string? input, string expected) => Assert.Equal(expected, ScheduledTaskRules.NormalizePath(input));

        [Fact]
        public void Task_commands_are_exact_and_refuse_odd_names()
        {
            Assert.Equal(new[] { "/Change", "/TN", "\\Foo\\Bar", "/DISABLE" }, ScheduledTaskRules.Arguments(TaskOp.Disable, "\\Foo\\Bar"));
            Assert.Equal(new[] { "/Delete", "/TN", "\\Foo", "/F" }, ScheduledTaskRules.Arguments(TaskOp.Delete, "\\Foo"));
            Assert.Null(ScheduledTaskRules.Arguments(TaskOp.Run, "\\Foo\"; calc"));
            Assert.Null(ScheduledTaskRules.Arguments(TaskOp.Run, "NoSlash"));
            Assert.Null(ScheduledTaskRules.Arguments(TaskOp.Run, "\\Folder\\"));
        }

        [Fact]
        public void Windows_tasks_cannot_be_removed()
        {
            Assert.False(ScheduledTaskRules.CanDelete(new ScheduledTaskInfo { Name = "X", Path = "\\Microsoft\\Windows\\A\\" }));
            Assert.True(ScheduledTaskRules.CanDelete(new ScheduledTaskInfo { Name = "X", Path = "\\" }));
        }

        [Fact]
        public void Feature_names_and_commands()
        {
            Assert.True(WindowsFeatureRules.IsValidName("Microsoft-Hyper-V-All"));
            Assert.False(WindowsFeatureRules.IsValidName("a b"));
            Assert.False(WindowsFeatureRules.IsValidName("x:y /z"));
            Assert.Equal("/FeatureName:TFTP", WindowsFeatureRules.Arguments("TFTP", true)![2]);
            Assert.DoesNotContain("/All", WindowsFeatureRules.Arguments("TFTP", false)!);
            Assert.Null(WindowsFeatureRules.Arguments("bad name", true));
            Assert.True(WindowsFeatureRules.NeedsRestart(3010));
            Assert.Equal(3, WindowsFeatureRules.KnownIndex("tftp") + 2);
        }
    }
}
