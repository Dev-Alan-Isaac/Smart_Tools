using Smart_Tools.WPF.Controllers;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    public class InstalledAppsMathTests
    {
        [Theory]
        [InlineData("20240315", 2024, 3, 15)]
        [InlineData("2024-03-15", 2024, 3, 15)]
        [InlineData("2024/03/15", 2024, 3, 15)]
        public void InstallDate_reads_the_registry_forms(string text, int y, int m, int d) =>
            Assert.Equal(new DateTime(y, m, d), InstalledAppsMath.ParseInstallDate(text));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("00000000")]
        [InlineData("garbage")]
        public void InstallDate_unknown_is_null(string? text) => Assert.Null(InstalledAppsMath.ParseInstallDate(text));

        [Fact]
        public void EstimatedSize_is_kilobytes()
        {
            Assert.Equal(2048L * 1024, InstalledAppsMath.SizeFromEstimate(2048));
            Assert.Null(InstalledAppsMath.SizeFromEstimate(0));
            Assert.Null(InstalledAppsMath.SizeFromEstimate(null));
            Assert.Equal(3_000_000_000L * 1024, InstalledAppsMath.SizeFromEstimate(unchecked((int)3_000_000_000u)));   // REG_DWORD above int.MaxValue
        }

        [Fact]
        public void Msi_repair_command_becomes_a_remove()
        {
            var c = InstalledAppsMath.SplitCommand("MsiExec.exe /I{12345678-1234-1234-1234-123456789ABC}");
            Assert.NotNull(c);
            Assert.True(c!.IsMsi);
            Assert.Equal("msiexec.exe", c.FileName);
            Assert.Equal("/X{12345678-1234-1234-1234-123456789ABC}", c.Arguments);
        }

        [Fact]
        public void Quoted_command_keeps_its_arguments()
        {
            var c = InstalledAppsMath.SplitCommand("\"C:\\Program Files\\App\\unins000.exe\" /SILENT");
            Assert.Equal("C:\\Program Files\\App\\unins000.exe", c!.FileName);
            Assert.Equal("/SILENT", c.Arguments);
            Assert.False(c.IsMsi);
        }

        [Fact]
        public void Unquoted_path_with_spaces_ends_at_exe()
        {
            var c = InstalledAppsMath.SplitCommand("C:\\Program Files (x86)\\My App\\uninstall.exe --remove");
            Assert.Equal("C:\\Program Files (x86)\\My App\\uninstall.exe", c!.FileName);
            Assert.Equal("--remove", c.Arguments);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("msiexec /x")]
        public void Nothing_runnable_is_null(string text) => Assert.Null(InstalledAppsMath.SplitCommand(text));

        [Theory]
        [InlineData("Notepad++ 8.6.4 (x64)", "Notepad++")]
        [InlineData("7-Zip 24.08 (x64)", "7-Zip")]
        [InlineData("VLC media player", "VLC media player")]
        [InlineData("Python 3.12.1 (64-bit)", "Python")]
        public void StripTail_drops_versions_and_bitness(string name, string expected) => Assert.Equal(expected, InstalledAppsMath.StripTail(name));

        [Fact]
        public void LeftoverNames_skip_shared_and_short_names()
        {
            var names = InstalledAppsMath.LeftoverNames("Notepad++ 8.6.4 (x64)", "C:\\Program Files\\Notepad++");
            Assert.Contains("Notepad++", names);
            Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());

            Assert.Empty(InstalledAppsMath.LeftoverNames("Microsoft", "C:\\Program Files\\Common Files"));
            Assert.Empty(InstalledAppsMath.LeftoverNames("App", null));
        }

        [Fact]
        public void Leftover_is_never_a_protected_root_or_a_parent_of_one()
        {
            string pf = "C:\\Program Files";
            Assert.False(InstalledAppsMath.IsSafeLeftover(pf, new[] { pf }, Array.Empty<string>()));
            Assert.False(InstalledAppsMath.IsSafeLeftover("C:\\Users\\Bob\\AppData", new[] { "C:\\Users\\Bob\\AppData\\Roaming" }, Array.Empty<string>()));
            Assert.False(InstalledAppsMath.IsSafeLeftover("C:\\Notepad++", Array.Empty<string>(), Array.Empty<string>()));   // too near the root
            Assert.True(InstalledAppsMath.IsSafeLeftover("C:\\Program Files\\Notepad++", new[] { pf }, Array.Empty<string>()));
        }

        [Fact]
        public void Leftover_is_never_a_folder_another_app_uses()
        {
            var others = new[] { "C:\\Program Files\\Vendor Suite\\Editor" };
            Assert.False(InstalledAppsMath.IsSafeLeftover("C:\\Program Files\\Vendor Suite", Array.Empty<string>(), others));          // holds it
            Assert.False(InstalledAppsMath.IsSafeLeftover("C:\\Program Files\\Vendor Suite\\Editor", Array.Empty<string>(), others));  // is it
            Assert.False(InstalledAppsMath.IsSafeLeftover("C:\\Program Files\\Vendor Suite\\Editor\\Plugins", Array.Empty<string>(), others)); // inside it
            Assert.True(InstalledAppsMath.IsSafeLeftover("C:\\Program Files\\Vendor Suite\\Viewer", Array.Empty<string>(), others));
        }

        [Fact]
        public void Search_needs_every_word()
        {
            Assert.True(InstalledAppsMath.Matches("note x64", "Notepad++ (x64)", "Don Ho"));
            Assert.True(InstalledAppsMath.Matches("don note", "Notepad++", "Don Ho"));
            Assert.False(InstalledAppsMath.Matches("note vlc", "Notepad++", "Don Ho"));
            Assert.True(InstalledAppsMath.Matches("  ", "anything"));
        }
    }

    public class DriversMathTests
    {
        [Fact]
        public void Cim_date_reads_the_day()
        {
            Assert.Equal(new DateTime(2023, 5, 17), DriversMath.ParseCimDate("20230517000000.******+000"));
            Assert.Null(DriversMath.ParseCimDate(""));
            Assert.Null(DriversMath.ParseCimDate("2023"));
        }

        [Theory]
        [InlineData("Microsoft", true)]
        [InlineData("Microsoft Corporation", true)]
        [InlineData("(Standard system devices)", true)]
        [InlineData("Intel", false)]
        [InlineData("NVIDIA", false)]
        [InlineData("", false)]
        public void From_windows(string provider, bool expected) => Assert.Equal(expected, DriversMath.IsFromWindows(provider));

        [Fact]
        public void Age_in_whole_years()
        {
            var today = new DateTime(2026, 11, 30);
            Assert.Equal(0, DriversMath.AgeYears(new DateTime(2026, 1, 1), today));
            Assert.Equal(2, DriversMath.AgeYears(new DateTime(2024, 11, 30), today));
            Assert.Equal(1, DriversMath.AgeYears(new DateTime(2024, 12, 1), today));
            Assert.Null(DriversMath.AgeYears(null, today));
            Assert.Null(DriversMath.AgeYears(new DateTime(2027, 1, 1), today));
        }

        [Fact]
        public void Problem_codes()
        {
            Assert.Equal("Str_Drivers_Problem_28", DriversMath.ProblemText(28).Key);
            Assert.Equal("Str_Drivers_Problem_Other", DriversMath.ProblemText(999).Key);
            Assert.True(DriversMath.IsFault(43));
            Assert.False(DriversMath.IsFault(0));
            Assert.False(DriversMath.IsFault(45));   // not connected is not a fault
            Assert.False(DriversMath.IsFault(22));   // turned off on purpose
        }

        [Fact]
        public void Export_arguments_only_take_plain_inf_names()
        {
            Assert.Equal("/export-driver oem12.inf \"D:\\Backup\"", DriversMath.ExportArguments("oem12.inf", "D:\\Backup\\"));
            Assert.Equal("/export-driver * \"D:\\Backup\"", DriversMath.ExportArguments("*", "D:\\Backup"));
            Assert.Null(DriversMath.ExportArguments("oem1.inf & calc", "D:\\Backup"));
            Assert.Null(DriversMath.ExportArguments("oem1.inf", "D:\\Bad\"Folder"));
            Assert.Null(DriversMath.ExportArguments("notes.txt", "D:\\Backup"));
        }

        [Theory]
        [InlineData("oem42.inf", true)]
        [InlineData("OEM3.INF", true)]
        [InlineData("usbport.inf", false)]
        [InlineData("", false)]
        public void Oem_inf(string inf, bool expected) => Assert.Equal(expected, DriversMath.IsOemInf(inf));
    }
}
