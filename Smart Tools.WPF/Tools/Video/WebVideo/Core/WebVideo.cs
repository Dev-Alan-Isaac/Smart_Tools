using System.Text;

namespace Smart_Tools.WPF.Models
{
    /// <summary>Best = the highest the site offers; the others are a ceiling (a smaller video is taken when that size does not exist).</summary>
    public enum WebVideoQuality { Best, P2160, P1440, P1080, P720, P480, P360 }

    /// <summary>MP4 = plays everywhere (H.264 + AAC preferred, so often up to 1080p); MKV = the very best streams as they are (4K, VP9, AV1).</summary>
    public enum WebVideoContainer { Mp4, Mkv }

    /// <summary>How to sign in when a site asks for it. Nothing of a sign-in is ever saved.</summary>
    public enum WebSignInKind { None, Password, Browser, CookiesFile }

    /// <summary>
    /// A sign-in for one run. <see cref="Password"/> lives only in memory for the run (it reaches yt-dlp through a temp file deleted
    /// right after, never through the command line). <see cref="Browser"/> = a browser whose saved login yt-dlp reads (its cookies).
    /// </summary>
    public sealed record WebSignIn(WebSignInKind Kind, string User = "", string Password = "", string Browser = "", string CookiesFile = "")
    {
        public static WebSignIn None { get; } = new(WebSignInKind.None);
    }

    /// <summary>Why a video could not be saved, beyond what Web Audio Saver already knows.</summary>
    public enum WebVideoProblem { None, NeedsSignIn, WrongSignIn, Drm, Other }
}

namespace Smart_Tools.WPF.Controllers
{
    using Smart_Tools.WPF.Models;

    /// <summary>
    /// The video half of the yt-dlp command lines (Web Video Saver). Link checks, times, progress and errors are shared with
    /// <see cref="WebAudioMath"/>. Pure text: no process, no network, so it is tested. Arguments are a list and the link goes after "--".
    /// </summary>
    public static class WebVideoMath
    {
        /// <summary>The browsers yt-dlp can read a saved login from (its own names).</summary>
        public static readonly IReadOnlyList<string> Browsers = new[] { "firefox", "edge", "chrome", "brave", "opera", "vivaldi", "chromium" };

        public static int? MaxHeight(WebVideoQuality quality) => quality switch
        {
            WebVideoQuality.P2160 => 2160,
            WebVideoQuality.P1440 => 1440,
            WebVideoQuality.P1080 => 1080,
            WebVideoQuality.P720 => 720,
            WebVideoQuality.P480 => 480,
            WebVideoQuality.P360 => 360,
            _ => null,
        };

        public static string Extension(WebVideoContainer container) => container == WebVideoContainer.Mkv ? "mkv" : "mp4";

        /// <summary>
        /// The "-f" format choice: best video + best sound under the size ceiling, else one file that has both, else anything (some sites
        /// do not say the height of their streams).
        /// </summary>
        public static string FormatChoice(WebVideoQuality quality) =>
            MaxHeight(quality) is { } h ? $"bv*[height<={h}]+ba/b[height<={h}]/bv*+ba/b" : "bv*+ba/b";

        /// <summary>The "-S" order: MP4 prefers H.264 + AAC (plays on every device), MKV takes the highest resolution and frame rate.</summary>
        public static string SortOrder(WebVideoContainer container) =>
            container == WebVideoContainer.Mp4 ? "vcodec:h264,res,fps,acodec:m4a" : "res,fps,vcodec,acodec";

        /// <summary>Ask about the link only. The sign-in is passed too: some sites show nothing about a video without it.</summary>
        public static IReadOnlyList<string> InfoArgs(string url, WebSignIn signIn, string? configFile)
        {
            var args = new List<string> { "--dump-single-json", "--no-playlist", "--skip-download", "--no-warnings" };
            AddSignIn(args, signIn, configFile);
            args.Add("--");
            args.Add(url);
            return args;
        }

        /// <summary>Save one video into <paramref name="folder"/>, named after its title; the caller moves it to its real place under a free name.</summary>
        public static IReadOnlyList<string> DownloadArgs(string url, string folder, string ffmpegFolder, WebVideoQuality quality, WebVideoContainer container,
            double? startSeconds, double? endSeconds, WebSignIn signIn, string? configFile)
        {
            var args = new List<string>
            {
                "-f", FormatChoice(quality),
                "-S", SortOrder(container),
                "--merge-output-format", Extension(container),
                "--remux-video", Extension(container),
                "--no-playlist", "--newline", "--no-mtime", "--no-warnings", "--windows-filenames", "--embed-metadata",
                "--progress-template", "download:PROGRESS|%(progress._percent_str)s|%(progress._speed_str)s|%(progress._eta_str)s",
                "--ffmpeg-location", ffmpegFolder,
                "-o", System.IO.Path.Combine(folder, "%(title).120B.%(ext)s"),
            };
            if (startSeconds != null || endSeconds != null)
            {
                args.Add("--download-sections");
                args.Add("*" + Time(startSeconds ?? 0) + "-" + (endSeconds == null ? "inf" : Time(endSeconds.Value)));
                args.Add("--force-keyframes-at-cuts");
            }
            AddSignIn(args, signIn, configFile);
            args.Add("--");
            args.Add(url);
            return args;
        }

        /// <summary>
        /// The sign-in options. A password is never put on the command line (other programs can read command lines): it is in
        /// <paramref name="configFile"/>, written with <see cref="ConfigFileText"/>, and only its path is passed.
        /// </summary>
        private static void AddSignIn(List<string> args, WebSignIn signIn, string? configFile) => args.AddRange(SignInArgs(signIn, configFile));

        /// <summary>
        /// The yt-dlp options for a sign-in (none for <see cref="WebSignInKind.None"/>). Shared by every tool that downloads from a link.
        /// A password is never an argument: only the path of the config file that holds it.
        /// </summary>
        public static IReadOnlyList<string> SignInArgs(WebSignIn signIn, string? configFile)
        {
            var args = new List<string>();
            switch (signIn.Kind)
            {
                case WebSignInKind.Password when configFile != null:
                    args.Add("--config-locations");
                    args.Add(configFile);
                    break;
                case WebSignInKind.Browser when Browsers.Contains(signIn.Browser):
                    args.Add("--cookies-from-browser");
                    args.Add(signIn.Browser);
                    break;
                case WebSignInKind.CookiesFile when signIn.CookiesFile.Length > 0:
                    args.Add("--cookies");
                    args.Add(signIn.CookiesFile);
                    break;
            }
            return args;
        }

        /// <summary>The yt-dlp config file that carries a username and password (each value quoted; quotes and backslashes escaped).</summary>
        public static string ConfigFileText(string user, string password)
        {
            var text = new StringBuilder();
            text.Append("--username ").Append(Quote(user)).Append('\n');
            text.Append("--password ").Append(Quote(password)).Append('\n');
            return text.ToString();
        }

        private static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        /// <summary>
        /// What yt-dlp's complaint means for signing in: the site wants an account (age check, members only, private, "login required"),
        /// the account was refused, or the video is DRM-protected (streaming services: no tool may save those).
        /// </summary>
        public static WebVideoProblem Problem(string output)
        {
            bool Has(string s) => output.Contains(s, StringComparison.OrdinalIgnoreCase);
            if (Has("DRM protected") || Has("is DRM") || Has("DRM-protected")) return WebVideoProblem.Drm;
            if (Has("Incorrect username") || Has("incorrect password") || Has("Unable to log in") || Has("Unable to login") || Has("login failed")
                || Has("Invalid username") || Has("wrong password")) return WebVideoProblem.WrongSignIn;
            if (Has("Sign in to confirm") || Has("confirm your age") || Has("age-restricted") || Has("members-only") || Has("Private video")
                || Has("login required") || Has("requires login") || Has("requires authentication") || Has("--username") || Has("--cookies")
                || Has("logged-in") || Has("account to view") || Has("This video is only available for registered users")) return WebVideoProblem.NeedsSignIn;
            return WebVideoProblem.None;
        }

        private static string Time(double seconds) => seconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
    }
}
