using Smart_Tools.WPF.Controllers;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Smart_Tools.WPF.Modules
{
    /// <summary>
    /// A file-type group used by Organize Files' "Category" rule
    /// (e.g. Name="Images", Extensions=".jpg,.png,.gif"). Categories are
    /// checked top to bottom and the first match wins.
    /// </summary>
    public class FileCategory : NamedList
    {
        private string _extensions = "";

        /// <summary>Comma-separated, e.g. ".jpg,.jpeg,.png,.gif".</summary>
        public string Extensions
        {
            get => _extensions;
            set
            {
                _extensions = value ?? "";
                OnValuesChanged();
            }
        }

        [JsonIgnore]
        public override IReadOnlyList<string> ValueList => SettingsManager.ParseExtensions(_extensions);

        public override void SetValues(IEnumerable<string> values) => Extensions = string.Join(",", values);
    }

    /// <summary>
    /// A named list of values the user keeps for the Mock Data Generator
    /// (e.g. "Departments": Sales, Support, Finance). Picked on a list column.
    /// </summary>
    public class MockDataList : NamedList
    {
        private string _values = "";

        /// <summary>One value per line (commas and semicolons also separate when typed).</summary>
        public string Values
        {
            get => _values;
            set
            {
                _values = value ?? "";
                OnValuesChanged();
            }
        }

        [JsonIgnore]
        public override IReadOnlyList<string> ValueList => MockDataManager.SplitList(_values);

        public override void SetValues(IEnumerable<string> values) => Values = string.Join("\n", values);
    }

    /// <summary>A holiday or special day (e.g. "Christmas Day", 25 Dec, every year, non-working). Kept in Settings; no tool reads them at the moment.</summary>
    public class EventDay : NamedItem
    {
        public const string DateFormat = "yyyy-MM-dd";

        private string _date = "";
        private bool _repeats = true;
        private bool _nonWorking = true;

        /// <summary>yyyy-MM-dd. For an event that repeats every year only the month and day count.</summary>
        public string Date
        {
            get => _date;
            set
            {
                _date = value ?? "";
                OnPropertyChanged();
                OnPropertyChanged(nameof(Preview));
            }
        }

        public bool Repeats
        {
            get => _repeats;
            set
            {
                _repeats = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Preview));
            }
        }

        /// <summary>A day off.</summary>
        public bool NonWorking
        {
            get => _nonWorking;
            set
            {
                _nonWorking = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Preview));
            }
        }

        [JsonIgnore]
        public DateTime? ParsedDate =>
            DateTime.TryParseExact(_date.Trim(), DateFormat, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;

        /// <summary>Dates are written in the app's language, not in Windows' one.</summary>
        [JsonIgnore]
        public static System.Globalization.CultureInfo Culture => System.Globalization.CultureInfo.GetCultureInfo(AppSettingsStore.Language == "es" ? "es-MX" : "en-US");

        [JsonIgnore]
        public override string Preview
        {
            get
            {
                if (ParsedDate is not { } date) return "";
                string text = date.ToString(Repeats ? "M" : "d MMM yyyy", Culture);
                return NonWorking ? text + " · " + Loc.T("Str_Lists_Event_DayOff", "day off") : text;
            }
        }

        [JsonIgnore]
        public override string Badge => "";

        /// <summary>The date, or null when that month has no such day.</summary>
        public static DateTime? Make(int year, int month, int day) =>
            year is >= 1 and <= 9999 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month) ? new DateTime(year, month, day) : null;

        /// <summary>The next time it comes, <paramref name="today"/> included; its own date when it happens once; null without a readable date.</summary>
        public DateTime? Next(DateTime today)
        {
            if (ParsedDate is not { } date || !Repeats) return ParsedDate;
            for (int year = today.Year; year <= today.Year + 8; year++)   // 29 February can be 8 years away
                if (Make(year, date.Month, date.Day) is { } next && next >= today.Date) return next;
            return null;
        }

        /// <summary>The same name on the same day (only month and day when one of them comes every year).</summary>
        public bool IsSameAs(EventDay other) =>
            ParsedDate is { } a && other.ParsedDate is { } b && a.Month == b.Month && a.Day == b.Day && (Repeats || other.Repeats || a.Year == b.Year)
            && string.Equals(Name.Trim(), other.Name.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A reusable named pattern, offered as a quick pick in File Search.</summary>
    public class SavedSearchPattern : NamedItem
    {
        private string _pattern = "";
        private string _type = SettingsManager.PatternRegex;
        private int? _found;

        public string Pattern
        {
            get => _pattern;
            set
            {
                _pattern = value ?? "";
                OnPropertyChanged();
                OnPropertyChanged(nameof(Preview));
            }
        }

        /// <summary>"Regex" or "Wildcard".</summary>
        public string Type
        {
            get => _type;
            set
            {
                _type = SettingsManager.NormalizePatternType(value);
                OnPropertyChanged();
            }
        }

        /// <summary>Matches in the text typed in Settings to try the patterns (null = not tried).</summary>
        [JsonIgnore]
        public int? Found
        {
            get => _found;
            set
            {
                if (_found == value) return;
                _found = value;
                OnPropertyChanged(nameof(Badge));
                OnPropertyChanged(nameof(BadgeIsGood));
            }
        }

        [JsonIgnore]
        public override string Preview => _pattern;

        [JsonIgnore]
        public override string Badge => _found?.ToString("N0") ?? "";

        [JsonIgnore]
        public override bool BadgeIsGood => _found > 0;
    }

    /// <summary>
    /// A "if a log line matches this, color it like this" rule used by the
    /// Log Viewer. First match wins, so specific rules go above broad ones.
    /// </summary>
    public class LogHighlightRule : INotifyPropertyChanged
    {
        private string _name = "";
        private string _pattern = "";
        private string _colorHex = "#EF4444";
        private bool _isRegex;
        private bool _caseSensitive;
        private bool _enabled = true;

        public string Name
        {
            get => _name;
            set
            {
                _name = value ?? "";
                OnPropertyChanged();
            }
        }

        public string Pattern
        {
            get => _pattern;
            set
            {
                _pattern = value ?? "";
                OnPropertyChanged();
            }
        }

        public string ColorHex
        {
            get => _colorHex;
            set
            {
                _colorHex = value ?? "#EF4444";
                OnPropertyChanged();
            }
        }

        public bool IsRegex
        {
            get => _isRegex;
            set
            {
                _isRegex = value;
                OnPropertyChanged();
            }
        }

        public bool CaseSensitive
        {
            get => _caseSensitive;
            set
            {
                _caseSensitive = value;
                OnPropertyChanged();
            }
        }

        public bool Enabled
        {
            get => _enabled;
            set
            {
                _enabled = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// App-wide settings shared across tools, kept in
    /// %AppData%\Smart Tools\settings.json. Loaded on first use, saved after
    /// each change (and once more on shutdown from App.xaml.cs).
    /// </summary>
    public static class AppSettingsStore
    {
        public static ObservableCollection<FileCategory> FileCategories { get; } = new();
        public static ObservableCollection<SavedSearchPattern> SavedPatterns { get; } = new();
        public static ObservableCollection<LogHighlightRule> LogHighlightRules { get; } = new();
        public static ObservableCollection<MockDataList> MockLists { get; } = new();
        public static ObservableCollection<EventDay> EventDays { get; } = new();

        public static string Theme { get; set; } = SettingsManager.ThemeLight;
        public static string Language { get; set; } = "en";
        public static bool ConfirmBeforeDeleting { get; set; } = true;
        public static bool ShowDesktopNotifications { get; set; } = true;

        /// <summary>No sleep, and a question before shutting down, while a tool is processing something (see KeepAwake).</summary>
        public static bool KeepAwakeWhileWorking { get; set; } = true;

        /// <summary>The first time a tool is opened a small card says what it does and offers its guided tour.</summary>
        public static bool ShowToolTips { get; set; } = true;

        /// <summary>Tool ids whose first-time card was already shown (ids only, never paths).</summary>
        public static HashSet<string> ToolTipsSeen { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Once a day at start-up, ask GitHub whether a newer version is out (see <see cref="Controllers.UpdateCheck"/>).</summary>
        public static bool CheckForUpdates { get; set; } = true;

        /// <summary>When the last check got an answer (UTC); null = never.</summary>
        public static DateTime? LastUpdateCheckUtc { get; set; }

        /// <summary>A version the user chose to skip: its prompt is not shown again (a newer one is).</summary>
        public static string? SkippedUpdateVersion { get; set; }

        // Keyboard shortcuts: only what differs from each action's default is stored, keyed by action id.
        // A value of "" means the user cleared the key.
        public static Dictionary<string, string> Shortcuts { get; private set; } = new();
        public static HashSet<string> DisabledShortcuts { get; private set; } = new();
        public static bool GlobalHotkeysEnabled { get; set; } = true;
        public static bool CloseToTray { get; set; }
        public static bool StartWithWindows { get; set; }

        /// <summary>Clipboard History records copies from startup, even if its tool was never opened.</summary>
        public static bool ClipboardBackgroundRecording { get; set; }

        /// <summary>Clipboard History is saved (encrypted) and put back the next time Smart Tools starts.</summary>
        public static bool ClipboardKeepHistory { get; set; }

        public static string SettingsDirectory { get; } = AppPaths.DataRoot;

        public static string SettingsFilePath { get; } = Path.Combine(SettingsDirectory, "settings.json");

        /// <summary>Set when settings.json couldn't be read and was set aside (shown in Settings).</summary>
        public static string? LoadProblem { get; private set; }

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
        private static readonly object SaveLock = new();

        static AppSettingsStore() => Reload();

        /// <summary>Reads settings.json again (defaults when there's none).</summary>
        internal static void Reload()
        {
            LoadProblem = null;
            if (!Load())
            {
                Theme = SettingsManager.ThemeLight;
                Language = "en";
                ConfirmBeforeDeleting = true;
                ShowDesktopNotifications = true;
                KeepAwakeWhileWorking = true;
                ShowToolTips = true;
                ToolTipsSeen = new(StringComparer.OrdinalIgnoreCase);
                CheckForUpdates = true;
                LastUpdateCheckUtc = null;
                SkippedUpdateVersion = null;
                Shortcuts = new();
                DisabledShortcuts = new();
                GlobalHotkeysEnabled = true;
                CloseToTray = false;
                StartWithWindows = false;
                ClipboardBackgroundRecording = false;
                ClipboardKeepHistory = false;
                ResetCategories(save: false);
                ResetPatterns(save: false);
                ResetLogRules();
                ResetMockLists(save: false);
                ResetEventDays(save: false);
            }
        }

        /// <summary>
        /// Writes settings.json via a temp file, so a crash mid-save can't
        /// leave a half-written file (the old direct write could, and the
        /// next start then replaced everything with the defaults).
        /// </summary>
        public static void Save()
        {
            try
            {
                lock (SaveLock)
                {
                    var dto = new PersistedSettings
                    {
                        Theme = Theme,
                        Language = Language,
                        ConfirmBeforeDeleting = ConfirmBeforeDeleting,
                        ShowDesktopNotifications = ShowDesktopNotifications,
                        KeepAwakeWhileWorking = KeepAwakeWhileWorking,
                        ShowToolTips = ShowToolTips,
                        ToolTipsSeen = ToolTipsSeen.OrderBy(id => id).ToList(),
                        CheckForUpdates = CheckForUpdates,
                        LastUpdateCheckUtc = LastUpdateCheckUtc,
                        SkippedUpdateVersion = SkippedUpdateVersion,
                        Shortcuts = new Dictionary<string, string>(Shortcuts),
                        DisabledShortcuts = DisabledShortcuts.ToList(),
                        GlobalHotkeysEnabled = GlobalHotkeysEnabled,
                        CloseToTray = CloseToTray,
                        StartWithWindows = StartWithWindows,
                        ClipboardBackgroundRecording = ClipboardBackgroundRecording,
                        ClipboardKeepHistory = ClipboardKeepHistory,
                        FileCategories = FileCategories.ToList(),
                        SavedPatterns = SavedPatterns.ToList(),
                        PatternSeed = PatternSeedVersion,
                        LogHighlightRules = LogHighlightRules.ToList(),
                        MockLists = MockLists.ToList(),
                        EventDays = EventDays.ToList(),
                    };
                    AtomicFile.WriteAllText(SettingsFilePath, JsonSerializer.Serialize(dto, JsonOptions));
                }
            }
            catch (Exception ex)
            {
                // Best effort: a failed save (locked AppData, full disk) must not crash the app,
                // but it is logged so lost settings leave a trace. AtomicFile removes its own temp file.
                Log.Warn("Couldn't save settings.json", ex);
            }
        }

        private static bool Load()
        {
            if (!File.Exists(SettingsFilePath)) return false;
            try
            {
                var dto = JsonSerializer.Deserialize<PersistedSettings>(File.ReadAllText(SettingsFilePath), JsonOptions)
                          ?? throw new JsonException("The file is empty.");

                Theme = SettingsManager.NormalizeTheme(dto.Theme);
                Language = SettingsManager.NormalizeLanguage(dto.Language);
                // Missing keys (older files) keep the defaults instead of turning into false.
                ConfirmBeforeDeleting = dto.ConfirmBeforeDeleting ?? true;
                ShowDesktopNotifications = dto.ShowDesktopNotifications ?? true;
                KeepAwakeWhileWorking = dto.KeepAwakeWhileWorking ?? true;
                ShowToolTips = dto.ShowToolTips ?? true;
                ToolTipsSeen = new(dto.ToolTipsSeen ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
                CheckForUpdates = dto.CheckForUpdates ?? true;
                LastUpdateCheckUtc = dto.LastUpdateCheckUtc;
                SkippedUpdateVersion = string.IsNullOrWhiteSpace(dto.SkippedUpdateVersion) ? null : dto.SkippedUpdateVersion.Trim();
                Shortcuts = dto.Shortcuts != null ? new Dictionary<string, string>(dto.Shortcuts) : new();
                DisabledShortcuts = dto.DisabledShortcuts != null ? new HashSet<string>(dto.DisabledShortcuts) : new();
                GlobalHotkeysEnabled = dto.GlobalHotkeysEnabled ?? true;
                CloseToTray = dto.CloseToTray ?? false;
                StartWithWindows = dto.StartWithWindows ?? false;
                ClipboardBackgroundRecording = dto.ClipboardBackgroundRecording ?? false;
                ClipboardKeepHistory = dto.ClipboardKeepHistory ?? false;

                FileCategories.Clear();
                foreach (var c in dto.FileCategories ?? DefaultCategories())
                {
                    if (c == null) continue;
                    c.Extensions = SettingsManager.NormalizeExtensions(c.Extensions);
                    FileCategories.Add(c);
                }

                SavedPatterns.Clear();
                foreach (var p in dto.SavedPatterns ?? DefaultPatterns())
                    if (p != null) SavedPatterns.Add(p);

                // A list saved before a set of built-in patterns existed gets that set once (by name, so a pattern the person
                // already has or renamed is not doubled); after that the list is theirs and a deleted one stays deleted.
                int seed = dto.PatternSeed ?? 1;
                var missing = (seed < 2 ? SpecialCharacterPatterns() : Enumerable.Empty<SavedSearchPattern>())
                    .Concat(seed < 3 ? PartsPatterns() : Enumerable.Empty<SavedSearchPattern>());
                foreach (var p in missing)
                    if (!SavedPatterns.Any(x => string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase))) SavedPatterns.Add(p);

                if (dto.LogHighlightRules != null)
                {
                    LogHighlightRules.Clear();
                    foreach (var r in dto.LogHighlightRules)
                        if (r != null) LogHighlightRules.Add(r);
                }
                else
                {
                    ResetLogRules();
                }

                // Older files have no lists yet: start with the built-in ones (an empty saved list stays empty).
                MockLists.Clear();
                foreach (var l in dto.MockLists ?? DefaultMockLists())
                    if (l != null) MockLists.Add(l);

                EventDays.Clear();
                foreach (var e in dto.EventDays ?? DefaultEventDays())
                    if (e != null) EventDays.Add(e);

                return true;
            }
            catch (Exception ex)
            {
                // Any failure (bad JSON, unreadable file, a malformed entry) must fall back to defaults:
                // this runs in the static constructor, so a leaked exception would kill the app at startup.
                Log.Warn("Couldn't read settings.json", ex);
                // Keep the broken file instead of silently overwriting the
                // user's categories and patterns with the defaults on the next save.
                try
                {
                    string backup = Path.Combine(SettingsDirectory, $"settings.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                    File.Copy(SettingsFilePath, backup, overwrite: true);
                    LoadProblem = $"settings.json couldn't be read, so defaults were loaded. The old file was kept as {Path.GetFileName(backup)}.";
                }
                catch (Exception)
                {
                    LoadProblem = "settings.json couldn't be read, so defaults were loaded.";
                }
                return false;
            }
        }

        private sealed class PersistedSettings
        {
            public string? Theme { get; set; }
            public string? Language { get; set; }
            public bool? ConfirmBeforeDeleting { get; set; }
            public bool? ShowDesktopNotifications { get; set; }
            public bool? KeepAwakeWhileWorking { get; set; }
            public bool? ShowToolTips { get; set; }
            public List<string>? ToolTipsSeen { get; set; }
            public bool? CheckForUpdates { get; set; }
            public DateTime? LastUpdateCheckUtc { get; set; }
            public string? SkippedUpdateVersion { get; set; }
            public Dictionary<string, string>? Shortcuts { get; set; }
            public List<string>? DisabledShortcuts { get; set; }
            public bool? GlobalHotkeysEnabled { get; set; }
            public bool? CloseToTray { get; set; }
            public bool? StartWithWindows { get; set; }
            public bool? ClipboardBackgroundRecording { get; set; }
            public bool? ClipboardKeepHistory { get; set; }
            public List<FileCategory>? FileCategories { get; set; }
            public List<SavedSearchPattern>? SavedPatterns { get; set; }
            /// <summary>Which built-in pattern set the saved list already got (1 = original eight, 2 = plus emoji and special characters, 3 = plus email and date parts).</summary>
            public int? PatternSeed { get; set; }
            public List<LogHighlightRule>? LogHighlightRules { get; set; }
            public List<MockDataList>? MockLists { get; set; }
            public List<EventDay>? EventDays { get; set; }
        }

        // =================================================================
        //  Defaults
        // =================================================================

        public static List<FileCategory> DefaultCategories() => new()
        {
            new FileCategory { Name = "Documents", Extensions = ".pdf,.doc,.docx,.txt,.rtf,.odt" },
            new FileCategory { Name = "Images", Extensions = ".jpg,.jpeg,.png,.gif,.bmp,.webp,.svg" },
            new FileCategory { Name = "Videos", Extensions = ".mp4,.mkv,.avi,.mov,.webm,.flv" },
            new FileCategory { Name = "Audio", Extensions = ".mp3,.wav,.flac,.aac,.ogg,.m4a" },
            new FileCategory { Name = "Archives", Extensions = ".zip,.rar,.7z,.tar,.gz" },
            new FileCategory { Name = "Other", Extensions = "" },
        };

        public static List<SavedSearchPattern> DefaultPatterns() => new()
        {
            new SavedSearchPattern { Name = "Email Address", Pattern = @"[\w\.-]+@[\w\.-]+\.\w+", Type = "Regex" },
            new SavedSearchPattern { Name = "URL", Pattern = @"(?<scheme>https?)://(?<host>[^\s/:?#]+)(?<rest>[^\s]*)", Type = "Regex" },
            new SavedSearchPattern { Name = "Phone Number", Pattern = @"\+?\d{1,4}?[-.\s]?\(?\d{1,3}?\)?[-.\s]?\d{1,4}[-.\s]?\d{1,4}[-.\s]?\d{1,9}", Type = "Regex" },
            new SavedSearchPattern { Name = "IPv4 Address", Pattern = @"\b(?:\d{1,3}\.){3}\d{1,3}\b", Type = "Regex" },
            new SavedSearchPattern { Name = "IPv6 Address", Pattern = @"\b(?:[A-Fa-f0-9]{1,4}:){7}[A-Fa-f0-9]{1,4}\b", Type = "Regex" },
            new SavedSearchPattern { Name = "Date (YYYY-MM-DD)", Pattern = @"\b(?<year>\d{4})-(?<month>\d{2})-(?<day>\d{2})\b", Type = "Regex" },
            new SavedSearchPattern { Name = "Windows File Path", Pattern = @"(?<drive>[a-zA-Z]):\\(?<folders>(?:[^\\/:*?""<>|\r\n]+\\)*)(?<name>[^\\/:*?""<>|\r\n]*)", Type = "Regex" },
            new SavedSearchPattern { Name = "MD5 / SHA Hash", Pattern = @"\b[a-fA-F0-9]{32,64}\b", Type = "Regex" },
            new SavedSearchPattern { Name = "Emoji", Pattern = @"[\uD83C-\uD83E][\uDC00-\uDFFF]|[☀-➿⬀-⯿]", Type = "Regex" },
            new SavedSearchPattern { Name = "Any non-ASCII character", Pattern = @"[^\x00-\x7F]", Type = "Regex" },
            new SavedSearchPattern { Name = "Symbols (math, arrows, shapes, currency)", Pattern = @"\p{S}", Type = "Regex" },
            new SavedSearchPattern { Name = "Right angle and angle quotes", Pattern = @"[∟⊾›»⟩〉〉]", Type = "Regex" },
            new SavedSearchPattern { Name = "Right-pointing triangles and arrows", Pattern = @"[▶►▸←-⇿]", Type = "Regex" },
            new SavedSearchPattern { Name = "Invisible characters (zero-width, BOM)", Pattern = @"[​-‏‪-‮⁠﻿]", Type = "Regex" },
            new SavedSearchPattern { Name = "Email parts", Pattern = @"(?<Name>[\w.+-]+)(?<At>@)(?<Domain>[\w-]+(?:\.[\w-]+)*)(?<Ending>\.[A-Za-z]{2,})", Type = "Regex" },
            new SavedSearchPattern { Name = "Date parts (DDMMYYYY)", Pattern = @"(?<!\d)(?<Day>0[1-9]|[12]\d|3[01])([-/. ]?)(?<Month>0[1-9]|1[0-2])\1(?<Year>(?:19|20)\d{2})(?!\d)", Type = "Regex" },
            new SavedSearchPattern { Name = "Date parts (MMDDYYYY)", Pattern = @"(?<!\d)(?<Month>0[1-9]|1[0-2])([-/. ]?)(?<Day>0[1-9]|[12]\d|3[01])\1(?<Year>(?:19|20)\d{2})(?!\d)", Type = "Regex" },
            new SavedSearchPattern { Name = "Date parts (YYYYMMDD)", Pattern = @"(?<!\d)(?<Year>(?:19|20)\d{2})([-/. ]?)(?<Month>0[1-9]|1[0-2])\1(?<Day>0[1-9]|[12]\d|3[01])(?!\d)", Type = "Regex" },
        };

        /// <summary>Bump when new built-in patterns are added: saved lists made before it get them once on load (see Load).</summary>
        private const int PatternSeedVersion = 3;

        /// <summary>The emoji and special-character patterns (six of <see cref="DefaultPatterns"/>).</summary>
        private static IEnumerable<SavedSearchPattern> SpecialCharacterPatterns() => DefaultPatterns().Skip(8).Take(6);

        /// <summary>The patterns that split a match into named parts (the last four of <see cref="DefaultPatterns"/>).</summary>
        private static IEnumerable<SavedSearchPattern> PartsPatterns() => DefaultPatterns().Skip(14);

        public static List<MockDataList> DefaultMockLists() => new()
        {
            new MockDataList { Name = "Departments", Values = "Sales\nSupport\nFinance\nMarketing\nEngineering\nHuman Resources" },
            new MockDataList { Name = "Order status", Values = "pending\nshipped\ndelivered\ncanceled" },
            new MockDataList { Name = "Payment method", Values = "Credit card\nDebit card\nPayPal\nBank transfer\nCash" },
            new MockDataList { Name = "Priority", Values = "Low\nMedium\nHigh\nUrgent" },
        };

        /// <summary>Fixed-date days most countries share; the year is only a placeholder because they repeat every year.</summary>
        public static List<EventDay> DefaultEventDays() => new()
        {
            new EventDay { Name = "New Year's Day", Date = "2025-01-01", Repeats = true, NonWorking = true },
            new EventDay { Name = "Labor Day", Date = "2025-05-01", Repeats = true, NonWorking = true },
            new EventDay { Name = "Christmas Day", Date = "2025-12-25", Repeats = true, NonWorking = true },
        };

        public static void ResetEventDays(bool save = true)
        {
            EventDays.Clear();
            foreach (var e in DefaultEventDays()) EventDays.Add(e);
            if (save) Save();
        }

        public static void ResetMockLists(bool save = true)
        {
            MockLists.Clear();
            foreach (var l in DefaultMockLists()) MockLists.Add(l);
            if (save) Save();
        }

        public static void ResetCategories(bool save = true)
        {
            FileCategories.Clear();
            foreach (var c in DefaultCategories()) FileCategories.Add(c);
            if (save) Save();
        }

        public static void ResetPatterns(bool save = true)
        {
            SavedPatterns.Clear();
            foreach (var p in DefaultPatterns()) SavedPatterns.Add(p);
            if (save) Save();
        }

        private static void ResetLogRules()
        {
            LogHighlightRules.Clear();
            // Most severe first, so "FATAL ... error ..." matches Fatal.
            LogHighlightRules.Add(new LogHighlightRule { Name = "Fatal", Pattern = "FATAL", ColorHex = "#DC2626" });
            LogHighlightRules.Add(new LogHighlightRule { Name = "Error", Pattern = "ERROR", ColorHex = "#F97316" });
            LogHighlightRules.Add(new LogHighlightRule { Name = "Warning", Pattern = "WARN", ColorHex = "#EAB308" });
            LogHighlightRules.Add(new LogHighlightRule { Name = "Info", Pattern = "INFO", ColorHex = "#3B82F6" });
            LogHighlightRules.Add(new LogHighlightRule { Name = "Debug", Pattern = "DEBUG", ColorHex = "#6B7280" });
        }
    }
}
