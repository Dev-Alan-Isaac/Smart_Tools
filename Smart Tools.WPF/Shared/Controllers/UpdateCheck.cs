using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>The newest published release on GitHub: its version, the page to open and its notes.</summary>
    public sealed record ReleaseInfo(string Version, string Name, string PageUrl, string Notes);

    /// <summary>What a check found.</summary>
    public enum UpdateCheckOutcome
    {
        UpToDate,
        NewVersion,
        Failed,
    }

    public sealed record UpdateCheckResult(UpdateCheckOutcome Outcome, ReleaseInfo? Release = null, string? Problem = null);

    /// <summary>
    /// Looks on GitHub for a newer Smart Tools: one request to the repository's public "latest release" address (no token, a generic
    /// User-Agent, nothing about the user or this PC). It only TELLS: nothing is downloaded or installed; the prompt opens the release page.
    /// The rules (reading the reply, comparing versions, once a day) are pure and tested.
    /// </summary>
    public static class UpdateCheck
    {
        public const string Repository = "Dev-Alan-Isaac/Smart_Tools";
        public const string LatestReleaseApi = "https://api.github.com/repos/" + Repository + "/releases/latest";
        public const string ReleasesPage = "https://github.com/" + Repository + "/releases";

        /// <summary>The automatic check runs at most this often.</summary>
        public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

        private const int MaxNotesLength = 4000;
        private const int MaxReplyBytes = 1_000_000;

        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = MaxReplyBytes };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("SmartTools");   // GitHub requires one; a generic name only
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return http;
        }

        /// <summary>"v2.4.1", "2.4.1-beta", "2.4" -> a version; null when it is not one.</summary>
        public static Version? ParseVersion(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string s = text.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s[1..];
            int cut = s.IndexOfAny(new[] { '-', '+', ' ' });
            if (cut >= 0) s = s[..cut];
            if (!Version.TryParse(s, out var v)) return null;
            // 2.4 and 2.4.0 are the same release
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
        }

        /// <summary>True only when both read as versions and <paramref name="latest"/> is higher.</summary>
        public static bool IsNewer(string? latest, string? current) =>
            ParseVersion(latest) is { } l && ParseVersion(current) is { } c && l > c;

        /// <summary>The automatic check is due: never checked, a day has passed, or the clock went back.</summary>
        public static bool IsDue(DateTime? lastCheckUtc, DateTime nowUtc) =>
            lastCheckUtc is not { } last || last > nowUtc || nowUtc - last >= Interval;

        /// <summary>
        /// Reads GitHub's "latest release" reply. Null for a draft, a pre-release, a tag that is not a version, or a page that is not on
        /// github.com (only a GitHub page is ever opened).
        /// </summary>
        public static ReleaseInfo? ParseLatest(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return null;
                if (Bool(root, "draft") || Bool(root, "prerelease")) return null;

                string tag = Text(root, "tag_name");
                if (ParseVersion(tag) is not { } version) return null;
                string page = Text(root, "html_url");
                if (!IsGitHubPage(page)) page = ReleasesPage;
                string name = Text(root, "name");
                string notes = Text(root, "body").Replace("\r\n", "\n").Trim();
                if (notes.Length > MaxNotesLength) notes = notes[..MaxNotesLength].TrimEnd() + "…";
                return new ReleaseInfo(tag.TrimStart('v', 'V'), string.IsNullOrWhiteSpace(name) ? tag : name.Trim(), page, notes);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public static bool IsGitHubPage(string? url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase);

        /// <summary>Asks GitHub for the latest release and compares it with <paramref name="currentVersion"/>.</summary>
        public static async Task<UpdateCheckResult> CheckAsync(string currentVersion, CancellationToken token = default)
        {
            try
            {
                using var reply = await Http.GetAsync(LatestReleaseApi, token).ConfigureAwait(false);
                if (reply.StatusCode == System.Net.HttpStatusCode.NotFound)
                    return new UpdateCheckResult(UpdateCheckOutcome.UpToDate);   // no published release yet
                if (!reply.IsSuccessStatusCode)
                    return new UpdateCheckResult(UpdateCheckOutcome.Failed, Problem: $"GitHub answered {(int)reply.StatusCode}");
                string json = await reply.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                if (ParseLatest(json) is not { } release)
                    return new UpdateCheckResult(UpdateCheckOutcome.UpToDate);   // a draft / pre-release / odd tag: nothing to offer
                return IsNewer(release.Version, currentVersion)
                    ? new UpdateCheckResult(UpdateCheckOutcome.NewVersion, release)
                    : new UpdateCheckResult(UpdateCheckOutcome.UpToDate, release);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException)
            {
                return new UpdateCheckResult(UpdateCheckOutcome.Failed, Problem: ex.Message);
            }
        }

        private static string Text(JsonElement root, string name) =>
            root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        private static bool Bool(JsonElement root, string name) =>
            root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    }
}
