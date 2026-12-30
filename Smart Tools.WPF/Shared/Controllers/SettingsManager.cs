using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Settings logic with no WPF: cleaning up extension lists, spotting an
    /// extension claimed by two categories, checking names and search
    /// patterns, and trying a pattern against sample text. The data itself
    /// lives in Modules/AppSettingsStore.cs (shared by every tool).
    /// </summary>
    public static class SettingsManager
    {
        // =================================================================
        //  Appearance
        // =================================================================

        public const string ThemeLight = "Light";
        public const string ThemeDark = "Dark";
        public const string ThemeGlass = "Glass";
        public const string ThemeSystem = "Match System";

        /// <summary>Known theme names; anything else (an old or hand-edited file) falls back to Light.</summary>
        public static string NormalizeTheme(string? theme) => theme?.Trim() switch
        {
            var t when string.Equals(t, ThemeDark, StringComparison.OrdinalIgnoreCase) => ThemeDark,
            var t when string.Equals(t, ThemeGlass, StringComparison.OrdinalIgnoreCase) => ThemeGlass,
            var t when string.Equals(t, ThemeSystem, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(t, "System", StringComparison.OrdinalIgnoreCase) => ThemeSystem,
            _ => ThemeLight,
        };

        public static readonly IReadOnlyList<(string Code, string Name)> Languages = new[] { ("en", "English"), ("es", "Español") };

        public static string NormalizeLanguage(string? code) =>
            Languages.Any(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase)) ? code!.ToLowerInvariant() : "en";

        // =================================================================
        //  Extensions
        // =================================================================

        private static readonly char[] Separators = { ',', ';', ' ', '\t', '\r', '\n' };
        private static readonly char[] BadExtensionChars = Path.GetInvalidFileNameChars().Concat(new[] { '*', '?', '/', '\\' }).Distinct().ToArray();

        /// <summary>
        /// "jpg PNG, *.gif;.webp" -> [".jpg", ".png", ".gif", ".webp"]:
        /// any separator, leading dot added, "*." accepted, lower case,
        /// duplicates dropped (first kept). Entries that can't be an
        /// extension (".", "a/b") are left out.
        /// </summary>
        public static List<string> ParseExtensions(string? raw)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string part in (raw ?? "").Split(Separators, StringSplitOptions.RemoveEmptyEntries))
            {
                string ext = part.Trim().ToLowerInvariant();
                if (ext.StartsWith("*.", StringComparison.Ordinal)) ext = ext[1..];
                if (!ext.StartsWith('.')) ext = "." + ext;
                if (ext.Length < 2 || ext.EndsWith('.') || ext[1..].IndexOfAny(BadExtensionChars) >= 0) continue;
                if (seen.Add(ext)) result.Add(ext);
            }
            return result;
        }

        /// <summary>The stored form: ".jpg,.png".</summary>
        public static string NormalizeExtensions(string? raw) => string.Join(",", ParseExtensions(raw));

        /// <summary>
        /// Warnings per category (by index): an extension another category
        /// above already claims (Organize Files uses the first match, so this
        /// one never gets it), or no extensions at all.
        /// </summary>
        public static List<string> CategoryWarnings(IReadOnlyList<(string Name, string Extensions)> categories)
        {
            var owner = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var warnings = new List<string>();
            foreach (var (name, extensions) in categories)
            {
                var list = ParseExtensions(extensions);
                var lost = new List<string>();
                foreach (string ext in list)
                {
                    if (owner.TryGetValue(ext, out string? first)) lost.Add($"{ext} ({first})");
                    else owner[ext] = string.IsNullOrWhiteSpace(name) ? "unnamed" : name.Trim();
                }

                if (list.Count == 0)
                    warnings.Add(string.Equals(name?.Trim(), "Other", StringComparison.OrdinalIgnoreCase)
                        ? ""
                        : Loc.T("Str_SettingsMgr_NoExtensions", "No extensions yet - nothing will be sorted into this category."));
                else if (lost.Count > 0)
                    warnings.Add(Loc.F("Str_SettingsMgr_AlreadyUsed", "Already used by a category above, so never sorted here: {0}.", string.Join(", ", lost)));
                else
                    warnings.Add("");
            }
            return warnings;
        }

        /// <summary>Null when fine; otherwise why the name can't be used.</summary>
        public static string? ValidateCategoryName(string? name, IEnumerable<string?> otherNames)
        {
            string trimmed = (name ?? "").Trim();
            if (trimmed.Length == 0) return Loc.T("Str_SettingsMgr_GiveName", "Give the category a name.");
            if (trimmed.Length > 60) return Loc.T("Str_SettingsMgr_NameTooLong", "Keep the name under 60 characters.");
            if (otherNames.Any(n => string.Equals(n?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)))
                return Loc.F("Str_SettingsMgr_CategoryExists", "There's already a category called \"{0}\".", trimmed);
            return null;
        }

        // =================================================================
        //  Search patterns
        // =================================================================

        public const string PatternRegex = "Regex";
        public const string PatternWildcard = "Wildcard";

        private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);

        public static string NormalizePatternType(string? type) =>
            string.Equals(type, PatternWildcard, StringComparison.OrdinalIgnoreCase) ? PatternWildcard : PatternRegex;

        /// <summary>"*.txt" -> ^.*\.txt$ ("?" = one character).</summary>
        public static string WildcardToRegex(string pattern)
        {
            var sb = new StringBuilder("^");
            foreach (char c in pattern)
            {
                sb.Append(c switch
                {
                    '*' => ".*",
                    '?' => ".",
                    _ => Regex.Escape(c.ToString()),
                });
            }
            return sb.Append('$').ToString();
        }

        /// <summary>Null when the pattern is usable; otherwise a short reason.</summary>
        public static string? ValidatePattern(string? pattern, string? type)
        {
            if (string.IsNullOrWhiteSpace(pattern)) return Loc.T("Str_SettingsMgr_EnterPattern", "Enter a pattern.");
            if (NormalizePatternType(type) == PatternWildcard)
            {
                char bad = pattern.FirstOrDefault(c => c is '<' or '>' or '|' or '"' || char.IsControl(c));
                return bad != default ? Loc.F("Str_SettingsMgr_BadWildcardChar", "'{0}' can't be in a file name wildcard.", bad) : null;
            }
            try
            {
                _ = new Regex(pattern, RegexOptions.CultureInvariant, MatchTimeout);
                return null;
            }
            catch (ArgumentException ex)
            {
                return ShortRegexError(ex.Message);
            }
        }

        /// <summary>.NET's messages start with the whole pattern; keep the useful tail.</summary>
        private static string ShortRegexError(string message)
        {
            var m = Regex.Match(message, @"^Invalid pattern '.*' at offset (\d+)\. (.*)$", RegexOptions.Singleline);
            if (m.Success) return Loc.F("Str_SettingsMgr_AtCharacter", "At character {0}: {1}", m.Groups[1].Value, m.Groups[2].Value.Trim());
            int i = message.LastIndexOf(" - ", StringComparison.Ordinal);
            return (i >= 0 ? message[(i + 3)..] : message).Trim();
        }

        /// <summary>Null when fine; otherwise why a saved pattern can't have this name (Search Files remembers ticks by name).</summary>
        public static string? ValidatePatternName(string? name, IEnumerable<string?> otherNames)
        {
            string trimmed = (name ?? "").Trim();
            if (trimmed.Length == 0) return Loc.T("Str_Lists_Pattern_GiveName", "Give the pattern a name.");
            return otherNames.Any(n => string.Equals(n?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                ? Loc.F("Str_Settings_MsgPatternExists", "There's already a pattern called \"{0}\".", trimmed) : null;
        }

        /// <summary>One thing a pattern found: the text on one line and its named parts ("year 2026 · month 10").</summary>
        public sealed record PatternHit(int Number, string Text, string Parts);

        public sealed record PatternResult(int Count, IReadOnlyList<PatternHit> Hits);

        /// <summary>
        /// What the pattern finds in <paramref name="text"/> (regex: anywhere; wildcard: whole lines, like file names),
        /// with the first <paramref name="maxHits"/> spelled out. Null when there is no text, or the pattern is
        /// invalid or too slow.
        /// </summary>
        public static PatternResult? TryPattern(string? pattern, string? type, string? text, int maxHits)
        {
            if (string.IsNullOrEmpty(text) || ValidatePattern(pattern, type) != null) return null;
            var hits = new List<PatternHit>();
            int count = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (NormalizePatternType(type) == PatternWildcard)
                {
                    var line = new Regex(WildcardToRegex(pattern!), RegexOptions.IgnoreCase, MatchTimeout);
                    foreach (string name in text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0 && line.IsMatch(l)))
                        if (++count <= maxHits) hits.Add(new PatternHit(count, name, ""));
                    return new PatternResult(count, hits);
                }

                var rx = new Regex(pattern!, RegexOptions.CultureInvariant, MatchTimeout);
                var named = rx.GetGroupNames().Where(n => !int.TryParse(n, out _)).ToList();
                for (var m = rx.Match(text); m.Success; m = m.NextMatch())
                {
                    if (clock.Elapsed > MatchTimeout) return null;
                    if (++count > maxHits) continue;
                    var parts = named.Where(n => m.Groups[n].Length > 0).Select(n => $"{n} {OneLine(m.Groups[n].Value)}");
                    string found = m.Length == 0 ? Loc.T("Str_Lists_Pattern_EmptyHit", "(empty)") : OneLine(m.Value);
                    hits.Add(new PatternHit(count, found, string.Join(" · ", parts)));
                }
                return new PatternResult(count, hits);
            }
            catch (RegexMatchTimeoutException)
            {
                return null;
            }
        }

        private static string OneLine(string text)
        {
            if (text.Length > 300) text = text[..300] + "…";
            return text.Replace("\r\n", "↵").Replace('\n', '↵').Replace('\r', '↵').Replace('\t', ' ');
        }
    }
}
