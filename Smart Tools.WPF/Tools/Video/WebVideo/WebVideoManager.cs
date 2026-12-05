using System.IO;
using Smart_Tools.WPF.Models;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>How the tool is set up. Never a sign-in: no user name, password or cookies file is ever saved (the browser name is).</summary>
    public sealed class WebVideoSettings
    {
        public WebVideoQuality Quality { get; set; } = WebVideoQuality.P1080;
        public WebVideoContainer Container { get; set; } = WebVideoContainer.Mp4;
        public string Browser { get; set; } = "firefox";
        public bool OpenFolderWhenDone { get; set; } = true;
    }

    public sealed record WebVideoInfoResult(WebAudioInfo? Info, WebAudioError Error, WebVideoProblem Problem, string Text);

    public sealed record WebVideoResult(bool Ok, bool Cancelled, WebAudioError Error, WebVideoProblem Problem, string Text, IReadOnlyList<string> Files);

    /// <summary>
    /// Saving a video from a web link through the bundled yt-dlp and FFmpeg (the same programs and runner as Web Audio Saver). The network
    /// is only used when a button is pressed. Nothing is ever replaced (made in a temp folder, then moved under a free name), a stopped or
    /// failed run removes its own temp folder, and a password reaches yt-dlp only through a temp config file inside that folder, deleted
    /// with it when the run ends.
    /// </summary>
    public static class WebVideoManager
    {
        private const string SettingsName = "web_video";

        public static WebVideoSettings LoadSettings(string? path = null)
        {
            var settings = JsonSettings.Load<WebVideoSettings>(SettingsName, path);
            if (!WebVideoMath.Browsers.Contains(settings.Browser)) settings.Browser = "firefox";
            return settings;
        }

        public static void SaveSettings(WebVideoSettings settings, string? path = null) => JsonSettings.Save(SettingsName, settings, path);

        public static string DefaultFolder() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Smart Tools", "Web Video");

        public static bool IsAvailable => WebAudioManager.IsAvailable;

        /// <summary>A new empty folder for one run (also used by other tools that sign in); delete it with <see cref="DeleteFolder"/>.</summary>
        public static string NewTempFolder(string tool = "web-video")
        {
            string temp = Path.Combine(Path.GetTempPath(), "Smart Tools", tool, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            return temp;
        }

        /// <summary>The config file with the user name and password, inside the run's own temp folder; null when there is no password sign-in.</summary>
        public static string? WriteSignIn(string temp, WebSignIn signIn)
        {
            if (signIn.Kind != WebSignInKind.Password) return null;
            string file = Path.Combine(temp, "signin.conf");
            File.WriteAllText(file, WebVideoMath.ConfigFileText(signIn.User, signIn.Password));
            return file;
        }

        public static void DeleteFolder(string folder)
        {
            try
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // a leftover temp folder is harmless; the sign-in file in it is tried once more on its own
                try { File.Delete(Path.Combine(folder, "signin.conf")); } catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { }
            }
        }

        public static async Task<WebVideoInfoResult> GetInfoAsync(string url, WebSignIn signIn, CancellationToken token)
        {
            string temp = NewTempFolder();
            try
            {
                var run = await WebAudioManager.RunAsync(WebAudioManager.ExePath, WebVideoMath.InfoArgs(url, signIn, WriteSignIn(temp, signIn)), null, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var info = run.Code == 0 ? WebAudioMath.ParseInfo(run.Output) : null;
                if (info != null) return new WebVideoInfoResult(info, WebAudioError.None, WebVideoProblem.None, "");
                return new WebVideoInfoResult(null, WebAudioMath.Classify(run.Output), WebVideoMath.Problem(run.Output), WebAudioMath.LastError(run.Output));
            }
            finally
            {
                DeleteFolder(temp);
            }
        }

        public static async Task<WebVideoResult> DownloadAsync(string url, string destination, WebVideoSettings settings, double? start, double? end,
            WebSignIn signIn, IProgress<WebAudioProgress>? progress, CancellationToken token)
        {
            string temp = NewTempFolder();
            string output = Path.Combine(temp, "out");
            Directory.CreateDirectory(output);
            try
            {
                var args = WebVideoMath.DownloadArgs(url, output, FfmpegLocator.Folder, settings.Quality, settings.Container, start, end, signIn, WriteSignIn(temp, signIn));
                var run = await WebAudioManager.RunAsync(WebAudioManager.ExePath, args, line =>
                {
                    if (progress != null && WebAudioMath.ParseProgress(line) is { } percent)
                    {
                        var (speed, eta) = WebAudioMath.ParseSpeedEta(line);
                        progress.Report(new WebAudioProgress(percent, speed, eta));
                    }
                }, token).ConfigureAwait(false);

                if (run.Cancelled) return new WebVideoResult(false, true, WebAudioError.None, WebVideoProblem.None, "", Array.Empty<string>());
                string ext = "." + WebVideoMath.Extension(settings.Container);
                var made = Directory.GetFiles(output).Where(f => f.EndsWith(ext, StringComparison.OrdinalIgnoreCase)).ToList();
                if (run.Code != 0 || made.Count == 0)
                {
                    string text = WebAudioMath.LastError(run.Output);
                    return new WebVideoResult(false, false, WebAudioMath.Classify(run.Output), WebVideoMath.Problem(run.Output),
                        text.Length > 0 ? text : $"yt-dlp stopped with code {run.Code}.", Array.Empty<string>());
                }

                Directory.CreateDirectory(destination);
                var saved = new List<string>();
                foreach (string file in made)
                {
                    string target = SafeFileOps.UniquePath(Path.Combine(destination, Path.GetFileName(file)));   // a name that is taken becomes " (2)"
                    File.Move(file, target);
                    saved.Add(target);
                }
                return new WebVideoResult(true, false, WebAudioError.None, WebVideoProblem.None, "", saved);
            }
            finally
            {
                DeleteFolder(temp);
            }
        }
    }
}
