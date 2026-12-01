using Smart_Tools.WPF.Controllers;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    public class InstallPlanTests
    {
        [Fact]
        public void Files_the_new_version_dropped_are_the_leftovers()
        {
            var old = new[] { "SmartTools.exe", @"Engines\Old\old.dll", @"Images\a.png", "gone.dll" };
            var now = new[] { "SmartTools.exe", @"Images\A.PNG", "new.dll" };   // case does not matter on Windows
            Assert.Equal(new[] { @"Engines\Old\old.dll", "gone.dll" }, InstallPlan.Leftovers(old, now));
        }

        [Fact]
        public void A_first_install_or_a_folder_without_a_list_removes_nothing()
        {
            Assert.Empty(InstallPlan.Leftovers(InstallPlan.ReadManifest(null), new[] { "SmartTools.exe" }));
            Assert.Empty(InstallPlan.Leftovers(InstallPlan.ReadManifest(""), new[] { "SmartTools.exe" }));
        }

        [Theory]
        [InlineData(@"..\outside.txt")]
        [InlineData(@"Engines\..\..\outside.txt")]
        [InlineData(@"C:\Windows\notepad.exe")]
        [InlineData(@"\\server\share\x.dll")]
        [InlineData(@"\rooted.dll")]
        [InlineData(@"UserData\settings.json")]   // a portable copy's data
        [InlineData("portable.txt")]
        [InlineData("install-files.txt")]
        [InlineData("")]
        public void Nothing_outside_the_app_files_is_ever_removed(string line)
        {
            Assert.False(InstallPlan.IsSafe(line));
            Assert.Empty(InstallPlan.Leftovers(new[] { line }, Array.Empty<string>()));
        }

        [Fact]
        public void The_file_list_round_trips()
        {
            string text = InstallPlan.WriteManifest(new[] { "b.dll", @"Engines/x.dll", "a.dll", "b.dll", "portable.txt" });
            Assert.Equal(new[] { "a.dll", "b.dll", @"Engines\x.dll" }, InstallPlan.ReadManifest(text));
            Assert.Equal(new[] { "a.dll", "b.dll" }, InstallPlan.ReadManifest("a.dll\r\nb.dll\r\n\r\n"));
        }

        [Theory]
        [InlineData("3.2.1", "3.5.1", false, true)]
        [InlineData("3.5.1", "3.5.1", false, false)]   // same version: nothing to update
        [InlineData("3.6.0", "3.5.1", false, false)]   // the installed one is newer
        [InlineData("3.2.1", "3.5.1", true, false)]    // this IS the installed copy
        [InlineData(null, "3.5.1", false, false)]      // nothing installed
        public void An_update_is_offered_only_from_a_newer_copy(string? installed, string running, bool sameFolder, bool offer) =>
            Assert.Equal(offer, InstallPlan.ShouldOfferUpdate(installed, running, sameFolder));
    }
}
