using Smart_Tools.WPF.Controllers;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    public class UpdateCheckTests
    {
        [Theory]
        [InlineData("v2.5.0", "2.4.1", true)]
        [InlineData("2.4.10", "2.4.9", true)]      // numbers, not text
        [InlineData("v2.4.1", "2.4.1", false)]
        [InlineData("2.4", "2.4.0", false)]         // the same release
        [InlineData("v2.4.0", "2.4.1", false)]      // older on GitHub
        [InlineData("v3.0.0-beta", "2.9.9", true)]
        [InlineData("latest", "2.4.1", false)]      // not a version: never offered
        [InlineData("v2.5.0", "", false)]
        public void Only_a_higher_version_is_new(string latest, string current, bool newer) =>
            Assert.Equal(newer, UpdateCheck.IsNewer(latest, current));

        [Fact]
        public void The_check_runs_at_most_once_a_day()
        {
            var now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
            Assert.True(UpdateCheck.IsDue(null, now));
            Assert.False(UpdateCheck.IsDue(now.AddHours(-23), now));
            Assert.True(UpdateCheck.IsDue(now.AddHours(-24), now));
            Assert.True(UpdateCheck.IsDue(now.AddDays(3), now));   // clock went back: check again
        }

        [Fact]
        public void A_release_reply_is_read()
        {
            const string json = """
                {"tag_name":"v2.5.0","name":"Smart Tools 2.5.0","html_url":"https://github.com/Dev-Alan-Isaac/Smart_Tools/releases/tag/v2.5.0",
                 "draft":false,"prerelease":false,"body":"- New thing\r\n- Fix"}
                """;
            var r = UpdateCheck.ParseLatest(json)!;
            Assert.Equal("2.5.0", r.Version);
            Assert.Equal("Smart Tools 2.5.0", r.Name);
            Assert.Equal("https://github.com/Dev-Alan-Isaac/Smart_Tools/releases/tag/v2.5.0", r.PageUrl);
            Assert.Equal("- New thing\n- Fix", r.Notes);
        }

        [Theory]
        [InlineData("""{"tag_name":"v2.5.0","draft":true}""")]
        [InlineData("""{"tag_name":"v2.5.0","prerelease":true}""")]
        [InlineData("""{"tag_name":"nightly"}""")]
        [InlineData("""not json""")]
        [InlineData("""[]""")]
        public void Drafts_pre_releases_and_odd_replies_offer_nothing(string json) =>
            Assert.Null(UpdateCheck.ParseLatest(json));

        [Fact]
        public void Only_a_github_page_is_ever_opened()
        {
            var r = UpdateCheck.ParseLatest("""{"tag_name":"v9.0.0","html_url":"https://evil.example/download"}""")!;
            Assert.Equal(UpdateCheck.ReleasesPage, r.PageUrl);
            Assert.False(UpdateCheck.IsGitHubPage("http://github.com/x"));
            Assert.False(UpdateCheck.IsGitHubPage("https://github.com.evil.example/x"));
            Assert.True(UpdateCheck.IsGitHubPage("https://github.com/Dev-Alan-Isaac/Smart_Tools/releases"));
        }
    }
}
