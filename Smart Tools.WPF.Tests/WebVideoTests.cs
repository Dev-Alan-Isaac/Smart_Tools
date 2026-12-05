using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    public class WebVideoTests
    {
        private const string Url = "https://www.youtube.com/watch?v=abc";

        private static List<string> Download(WebVideoQuality q = WebVideoQuality.P1080, WebVideoContainer c = WebVideoContainer.Mp4,
            WebSignIn? signIn = null, string? config = null, double? from = null, double? to = null) =>
            WebVideoMath.DownloadArgs(Url, @"C:\t\out", @"C:\ff", q, c, from, to, signIn ?? WebSignIn.None, config).ToList();

        [Fact]
        public void The_link_is_always_last_after_the_end_of_options()
        {
            var args = Download(signIn: new WebSignIn(WebSignInKind.Browser, Browser: "firefox"));
            Assert.Equal("--", args[^2]);
            Assert.Equal(Url, args[^1]);
            var info = WebVideoMath.InfoArgs(Url, WebSignIn.None, null).ToList();
            Assert.Equal(new[] { "--", Url }, info.TakeLast(2));
        }

        [Fact]
        public void Quality_is_a_ceiling_with_fallbacks()
        {
            var args = Download(WebVideoQuality.P720);
            Assert.Equal("bv*[height<=720]+ba/b[height<=720]/bv*+ba/b", args[args.IndexOf("-f") + 1]);
            Assert.Equal("bv*+ba/b", WebVideoMath.FormatChoice(WebVideoQuality.Best));
        }

        [Fact]
        public void Mp4_prefers_h264_and_mkv_the_highest_resolution()
        {
            var mp4 = Download(c: WebVideoContainer.Mp4);
            Assert.StartsWith("vcodec:h264", mp4[mp4.IndexOf("-S") + 1]);
            Assert.Equal("mp4", mp4[mp4.IndexOf("--merge-output-format") + 1]);
            var mkv = Download(c: WebVideoContainer.Mkv);
            Assert.StartsWith("res", mkv[mkv.IndexOf("-S") + 1]);
            Assert.Equal("mkv", mkv[mkv.IndexOf("--merge-output-format") + 1]);
        }

        [Fact]
        public void A_password_never_appears_on_the_command_line()
        {
            var signIn = new WebSignIn(WebSignInKind.Password, User: "me@x.com", Password: "s3cr3t!");
            var args = Download(signIn: signIn, config: @"C:\t\signin.conf");
            Assert.DoesNotContain(args, a => a.Contains("s3cr3t", StringComparison.Ordinal));
            Assert.DoesNotContain("--password", args);
            Assert.Equal(@"C:\t\signin.conf", args[args.IndexOf("--config-locations") + 1]);
            var info = WebVideoMath.InfoArgs(Url, signIn, @"C:\t\signin.conf");
            Assert.DoesNotContain(info, a => a.Contains("s3cr3t", StringComparison.Ordinal));
        }

        [Fact]
        public void ASCII_Video_Maker_signs_in_the_same_way_and_never_puts_the_password_on_the_command_line()
        {
            var plain = AsciiVideoMath.DownloadArgs(Url, @"C:\t", @"C:\ff");   // no sign-in: as before
            Assert.DoesNotContain("--config-locations", plain);
            Assert.Equal(new[] { "--", Url }, plain.TakeLast(2));

            var signIn = new WebSignIn(WebSignInKind.Password, User: "me", Password: "s3cr3t!");
            var args = AsciiVideoMath.DownloadArgs(Url, @"C:\t", @"C:\ff", signIn, @"C:\t\signin.conf").ToList();
            Assert.DoesNotContain(args, a => a.Contains("s3cr3t", StringComparison.Ordinal));
            Assert.Equal(@"C:\t\signin.conf", args[args.IndexOf("--config-locations") + 1]);
            Assert.Equal(new[] { "--", Url }, args.TakeLast(2));   // the link stays last, after the end of options

            var cookies = AsciiVideoMath.DownloadArgs(Url, @"C:\t", @"C:\ff", new WebSignIn(WebSignInKind.CookiesFile, CookiesFile: @"C:\c.txt")).ToList();
            Assert.Equal(@"C:\c.txt", cookies[cookies.IndexOf("--cookies") + 1]);
        }

        [Fact]
        public void The_config_file_quotes_and_escapes_the_values()
        {
            string text = WebVideoMath.ConfigFileText("me \"x\"", @"pa\ss ""word""");
            Assert.Equal("--username \"me \\\"x\\\"\"\n--password \"pa\\\\ss \\\"word\\\"\"\n", text);
        }

        [Fact]
        public void Browser_and_cookies_sign_ins()
        {
            var browser = Download(signIn: new WebSignIn(WebSignInKind.Browser, Browser: "edge"));
            Assert.Equal("edge", browser[browser.IndexOf("--cookies-from-browser") + 1]);
            var unknown = Download(signIn: new WebSignIn(WebSignInKind.Browser, Browser: "--exec calc"));   // only known browser names
            Assert.DoesNotContain("--cookies-from-browser", unknown);
            var cookies = Download(signIn: new WebSignIn(WebSignInKind.CookiesFile, CookiesFile: @"C:\me\cookies.txt"));
            Assert.Equal(@"C:\me\cookies.txt", cookies[cookies.IndexOf("--cookies") + 1]);
            Assert.DoesNotContain("--config-locations", Download(signIn: new WebSignIn(WebSignInKind.Password, "a", "b")));   // no file, no option
        }

        [Fact]
        public void Part_of_the_video()
        {
            var args = Download(from: 90, to: 165.5);
            Assert.Equal("*90-165.5", args[args.IndexOf("--download-sections") + 1]);
            Assert.DoesNotContain("--download-sections", Download());
        }

        [Theory]
        [InlineData("ERROR: [youtube] abc: Sign in to confirm your age. This video may be inappropriate for some users.", WebVideoProblem.NeedsSignIn)]
        [InlineData("ERROR: [vimeo] 123: This video requires login. Use --username and --password", WebVideoProblem.NeedsSignIn)]
        [InlineData("ERROR: [youtube] abc: Join this channel to get access to members-only content", WebVideoProblem.NeedsSignIn)]
        [InlineData("ERROR: [vimeo] Unable to log in: Incorrect username or password", WebVideoProblem.WrongSignIn)]
        [InlineData("ERROR: [Netflix] 80000: This video is DRM protected", WebVideoProblem.Drm)]
        [InlineData("ERROR: Unable to download webpage: HTTP Error 404", WebVideoProblem.None)]
        [InlineData("ERROR: [generic] Unsupported URL: https://example.com/DRMcafe", WebVideoProblem.None)]   // "DRM" inside a word is not DRM
        public void Login_and_drm_errors_are_recognised(string output, WebVideoProblem expected) =>
            Assert.Equal(expected, WebVideoMath.Problem(output));
    }
}
