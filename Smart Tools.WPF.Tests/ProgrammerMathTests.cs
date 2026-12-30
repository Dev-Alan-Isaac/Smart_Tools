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
        [InlineData(1, "192.168.1.1", false, HopKind.HomeRouter)]
        [InlineData(2, "100.72.0.1", false, HopKind.LocalNetwork)]
        [InlineData(3, "172.32.0.1", false, HopKind.OnTheWay)]
        [InlineData(9, "142.250.1.1", true, HopKind.Destination)]
        [InlineData(4, "", false, HopKind.Silent)]
        public void KindOf_names_each_step(int ttl, string address, bool destination, HopKind expected) =>
            Assert.Equal(expected, TracerouteMath.KindOf(ttl, address, destination));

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

    }
}

namespace Smart_Tools.WPF.Tests
{
    public class AppConnectionLogTests
    {
        private static readonly DateTime At = new(2026, 1, 1, 10, 0, 0);

        [Fact]
        public void A_program_shows_the_name_people_know()
        {
            Assert.Equal("Google Chrome", AppIdentity.Describe("chrome", "", "Google Chrome", "Google LLC", []).Title);
            Assert.Equal("tool", AppIdentity.Describe("tool", "", " ", null, []).Title);
            Assert.Equal("Defender Service", AppIdentity.Describe("MsMpEng", "", null, null, ["Defender Service"]).Title);
            var host = AppIdentity.Describe("svchost", "", "Host Process for Windows Services", "Microsoft", ["A", "B", "C"]);
            Assert.Equal("A, B +1", host.Title);
            Assert.Equal("A, B, C", host.Services);
        }

        [Fact]
        public void Ports_say_what_they_are_used_for()
        {
            Assert.Equal(PortUse.SecureWeb, PortUses.Of(443));
            Assert.Equal(PortUse.Push, PortUses.Of(5229));
            Assert.Equal(PortUse.Unknown, PortUses.Of(50000));
        }

        [Fact]
        public void Each_app_has_one_group_with_its_totals()
        {
            var log = new AppConnectionLog();
            var chrome = new AppIdentity("chrome", "Google Chrome");
            log.Observe([new Sighting("chrome", "TCP", "1.1.1.1", 443, 10, chrome), new Sighting("chrome", "TCP", "2.2.2.2", 443, 10, chrome)], NoNames, At);
            log.Observe([new Sighting("chrome", "TCP", "2.2.2.2", 443, 11, chrome)], NoNames, At.AddMinutes(5));
            var group = Assert.Single(log.Groups);
            Assert.Equal((2, 1), (group.Count, group.ActiveCount));
            Assert.Equal("11, 10", group.PidText);
            Assert.Equal("10:00 - 10:05", group.Times);
            Assert.Equal("2.2.2.2, 1.1.1.1", group.Places);
            log.ApplyNames(new Dictionary<string, string> { ["2.2.2.2"] = "site.com" });
            Assert.Equal("site.com, 1.1.1.1", group.Places);
            Assert.True(log.Links[1].HasPid(10) && log.Links[1].HasPid(11));
        }

        [Fact]
        public void Two_service_hosts_stay_apart()
        {
            var log = new AppConnectionLog { ExpandNewGroups = true };
            log.Observe([new Sighting("svchost", "TCP", "1.1.1.1", 443, 1, new AppIdentity("svchost", "DNS Client")),
                         new Sighting("svchost", "TCP", "1.1.1.1", 443, 2, new AppIdentity("svchost", "Windows Update"))], NoNames, At);
            Assert.Equal(2, log.Links.Count);
            Assert.Equal(2, log.Groups.Count);
            Assert.All(log.Groups, g => Assert.True(g.IsExpanded));
        }

        private static readonly IReadOnlyDictionary<string, string> NoNames = new Dictionary<string, string>();

        [Fact]
        public void Same_endpoint_twice_in_one_reading_counts_once_and_a_later_reading_updates_it()
        {
            var log = new AppConnectionLog();
            var s = new Sighting("chrome", "TCP", "1.2.3.4", 443);
            var created = log.Observe(new[] { s, s }, NoNames, new DateTime(2026, 1, 1, 10, 0, 0));
            Assert.Single(created);
            Assert.Empty(log.Observe(new[] { s }, NoNames, new DateTime(2026, 1, 1, 10, 0, 2)));
            Assert.Equal(2, log.Links[0].Seen);
            Assert.Equal("10:00:02", log.Links[0].LastText);
        }

        [Fact]
        public void A_link_missing_from_the_next_reading_turns_inactive_and_returns_when_seen()
        {
            var log = new AppConnectionLog();
            var s = new Sighting("a", "TCP", "9.9.9.9", 80);
            log.Observe(new[] { s }, NoNames, DateTime.Now);
            log.Observe(Array.Empty<Sighting>(), NoNames, DateTime.Now);
            Assert.False(log.Links[0].IsActive);
            log.Observe(new[] { s }, NoNames, DateTime.Now);
            Assert.True(log.Links[0].IsActive);
            Assert.Single(log.Links);
        }

        [Fact]
        public void Names_are_applied_now_or_later()
        {
            var log = new AppConnectionLog();
            log.Observe(new[] { new Sighting("a", "TCP", "9.9.9.9", 80) }, NoNames, DateTime.Now);
            Assert.Equal("", log.Links[0].Name);
            log.ApplyNames(new Dictionary<string, string> { ["9.9.9.9"] = "dns.quad9.net" });
            Assert.Equal("dns.quad9.net", log.Links[0].Name);
        }

        [Fact]
        public void Cache_prefers_the_asked_name_over_the_cdn_name()
        {
            var rows = new[]
            {
                ("www.example.com", "www.example.com", 5, "e1.cdn.net."),
                ("www.example.com", "e1.cdn.net", 1, "5.6.7.8"),
                ("plain.org", "plain.org", 1, "1.1.1.1"),
            };
            var map = AppConnectionLog.NamesFromCache(rows);
            Assert.Equal("www.example.com", map["5.6.7.8"]);
            Assert.Equal("plain.org", map["1.1.1.1"]);
        }

        [Fact]
        public void Cname_loop_does_not_hang_and_endpoint_text_handles_ipv6()
        {
            var map = AppConnectionLog.NamesFromCache(new[] { ("a", "a", 5, "b"), ("b", "b", 5, "a"), ("a", "a", 1, "2.2.2.2") });
            Assert.True(map.ContainsKey("2.2.2.2"));
            Assert.Equal("[::1]:443", AppConnectionLog.Endpoint("::1", 443));
            Assert.Equal("1.2.3.4:80", AppConnectionLog.Endpoint("1.2.3.4", 80));
        }

        [Fact]
        public void Trim_removes_only_old_inactive_links_beyond_the_cap()
        {
            var log = new AppConnectionLog();
            var many = Enumerable.Range(0, AppConnectionLog.MaxLinks + 3).Select(i => new Sighting("a", "TCP", "10.0." + (i / 250) + "." + (i % 250), 80));
            log.Observe(many, NoNames, DateTime.Now);
            Assert.Empty(log.Trim());   // all active: nothing may go
            log.Observe(Array.Empty<Sighting>(), NoNames, DateTime.Now);
            Assert.Equal(3, log.Trim().Count);
            Assert.Equal(AppConnectionLog.MaxLinks, log.Links.Count);
        }
    }
}

namespace Smart_Tools.WPF.Tests
{
    public class ScientificMathTests
    {
        [Theory]
        [InlineData("x^2", 3481)]
        [InlineData("2x+1", 119)]
        [InlineData("xx", 3481)]
        [InlineData("X+1", 60)]
        [InlineData("pix", 185.353966561)]
        [InlineData("xpi", 185.353966561)]
        [InlineData("max(x,100)", 100)]
        public void Variable_x(string text, double expected)
        {
            var r = ScientificMath.Evaluate(text, x: 59);
            Assert.True(r.Ok, text + " -> " + r.Error);
            Assert.Equal(expected, r.Value, 6);
        }

        [Fact]
        public void X_without_a_value_says_so() => Assert.Equal(CalcError.NoVariable, ScientificMath.Evaluate("x^2").Error);

        [Theory]
        [InlineData("x=59", true, "59")]
        [InlineData(" X = x+1 ", true, "x+1")]
        [InlineData("x=", true, "")]
        [InlineData("x^2", false, "")]
        [InlineData("2=x", false, "")]
        public void Assignment_is_recognised(string text, bool assigns, string value)
        {
            Assert.Equal(assigns, ScientificMath.TryAssignment(text, out string got));
            Assert.Equal(value, got);
        }

        [Fact]
        public void Keyboard_takes_only_math_characters()
        {
            Assert.All("0123456789+-*/^%!().,=x×÷−π√", c => Assert.True(ScientificMath.IsTypable(c), c.ToString()));
            Assert.All("abcdefghijklmnopqrstuvwyz?@#$&_\"'", c => Assert.False(ScientificMath.IsTypable(c), c.ToString()));
        }

        [Theory]
        [InlineData("sin(30)+x", true)]
        [InlineData("x=12", true)]
        [InlineData("1/0", true)]
        [InlineData("hello", false)]
        [InlineData("2 apples", false)]
        public void Paste_takes_only_math(string text, bool ok) => Assert.Equal(ok, ScientificMath.CanPaste(text));

        private static double Ok(string s, AngleUnit u = AngleUnit.Degrees, double ans = 0)
        {
            var r = ScientificMath.Evaluate(s, u, ans);
            Assert.True(r.Ok, s + " -> " + r.Error);
            return r.Value;
        }

        [Theory]
        [InlineData("1+2*3", 7)]
        [InlineData("(1+2)*3", 9)]
        [InlineData("2^3^2", 512)]
        [InlineData("-2^2", -4)]
        [InlineData("2^-1", 0.5)]
        [InlineData("10/4", 2.5)]
        [InlineData("50%", 0.5)]
        [InlineData("5!", 120)]
        [InlineData("0!", 1)]
        [InlineData("2pi", 6.28318530718)]
        [InlineData("3(4+1)", 15)]
        [InlineData("(1)(2)", 2)]
        [InlineData("1.5e3", 1500)]
        [InlineData("2e", 5.43656365692)]
        [InlineData("sqrt(16)+cbrt(27)", 7)]
        [InlineData("2×3÷2−1", 2)]
        [InlineData("log(1000)", 3)]
        [InlineData("ln(e)", 1)]
        [InlineData("log2(8)", 3)]
        [InlineData("nCr(5,2)", 10)]
        [InlineData("nPr(5,2)", 20)]
        [InlineData("mod(-1,3)", 2)]
        [InlineData("root(27,3)", 3)]
        [InlineData("max(1,5,3)+min(4,2)", 7)]
        [InlineData("ans*2", 20)]
        public void Expressions(string text, double expected) => Assert.Equal(expected, Ok(text, AngleUnit.Degrees, 10), 9);

        [Fact]
        public void Angles_follow_the_unit_and_round_off_float_dust()
        {
            Assert.Equal(0, Ok("sin(180)"));
            Assert.Equal(1, Ok("sin(90)"));
            Assert.Equal(0.5, Ok("cos(60)"));
            Assert.Equal(45, Ok("atan(1)"));
            Assert.Equal(0, Ok("sin(pi)", AngleUnit.Radians));
            Assert.Equal(Math.PI / 4, Ok("atan(1)", AngleUnit.Radians), 9);
        }

        [Theory]
        [InlineData("", CalcError.Empty)]
        [InlineData("1/0", CalcError.DivideByZero)]
        [InlineData("0^-1", CalcError.DivideByZero)]
        [InlineData("sqrt(-1)", CalcError.Domain)]
        [InlineData("ln(0)", CalcError.Domain)]
        [InlineData("asin(2)", CalcError.Domain)]
        [InlineData("tan(90)", CalcError.Domain)]
        [InlineData("2.5!", CalcError.Domain)]
        [InlineData("171!", CalcError.Overflow)]
        [InlineData("10^400", CalcError.Overflow)]
        [InlineData("2+", CalcError.Syntax)]
        [InlineData("(1+2", CalcError.Syntax)]
        [InlineData("1+2)", CalcError.Syntax)]
        [InlineData("foo(1)", CalcError.Syntax)]
        [InlineData("sin", CalcError.Syntax)]
        [InlineData("nCr(5)", CalcError.Syntax)]
        [InlineData("1..2", CalcError.Syntax)]
        public void Errors(string text, CalcError expected) => Assert.Equal(expected, ScientificMath.Evaluate(text).Error);

        [Theory]
        [InlineData(0.1 + 0.2, "0.3")]
        [InlineData(1234.5, "1234.5")]
        [InlineData(1e20, "1E+20")]
        [InlineData(1.5e-12, "1.5E-12")]
        [InlineData(-0.25, "-0.25")]
        [InlineData(0, "0")]
        public void Display_text(double v, string expected) => Assert.Equal(expected, ScientificMath.Format(ScientificMath.RoundSignificant(v)));
    }
}
