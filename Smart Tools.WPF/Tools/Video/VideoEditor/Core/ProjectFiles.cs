using Smart_Tools.WPF.Models;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Smart_Tools.WPF.Controllers
{
    public enum ExportFormat { Mp4, Mkv, Mov, Webm }

    public enum ExportSize { Project, P2160, P1080, P720, P480 }

    public enum ExportQuality { Small, Standard, High }

    /// <summary>
    /// Video Editor - pure reading and writing: ffprobe's answer, the project file (.stvproj, JSON), output formats,
    /// and ffmpeg's error lines in plain words.
    /// </summary>
    public static class ProjectFiles
    {
        public const string Extension = ".stvproj";
        public const int Version = 1;

        // =================================================================
        //  ffprobe
        // =================================================================

        /// <summary>
        /// Reads "ffprobe -print_format json -show_format -show_streams". Cover art (attached pictures) is not video;
        /// a phone video stored sideways reports its shown size. Null when the text is not ffprobe JSON or has no streams.
        /// </summary>
        public static MediaFileInfo? ParseProbe(string path, string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                double seconds = 0;
                if (root.TryGetProperty("format", out var format) && format.TryGetProperty("duration", out var d))
                    seconds = Num(d.GetString());

                JsonElement? video = null, audio = null;
                if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
                {
                    foreach (var s in streams.EnumerateArray())
                    {
                        string type = Str(s, "codec_type");
                        if (type == "video" && video == null && !IsAttachedPicture(s)) video = s;
                        else if (type == "audio" && audio == null) audio = s;
                    }
                }
                if (video == null && audio == null) return null;
                if (seconds <= 0 && video is { } vs) seconds = Num(Str(vs, "duration"));
                if (seconds <= 0 && audio is { } au) seconds = Num(Str(au, "duration"));

                int w = 0, h = 0;
                double fps = 0;
                if (video is { } v)
                {
                    w = Int(v, "width");
                    h = Int(v, "height");
                    if (Math.Abs(Rotation(v) % 180) == 90) (w, h) = (h, w);
                    double baseRate = Rate(Str(v, "r_frame_rate")), avg = Rate(Str(v, "avg_frame_rate"));
                    fps = baseRate is > 0 and <= 120 ? baseRate : avg > 0 ? avg : 0;
                }
                return new MediaFileInfo(path, seconds, video != null, audio != null, w, h, fps);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static bool IsAttachedPicture(JsonElement s) =>
            s.TryGetProperty("disposition", out var disp) && disp.TryGetProperty("attached_pic", out var ap) && ap.ValueKind == JsonValueKind.Number && ap.GetInt32() == 1;

        private static int Rotation(JsonElement s)
        {
            double r = 0;
            if (s.TryGetProperty("tags", out var tags) && tags.TryGetProperty("rotate", out var rot))
                r = Num(rot.ValueKind == JsonValueKind.String ? rot.GetString() : rot.ToString());
            if (r == 0 && s.TryGetProperty("side_data_list", out var side) && side.ValueKind == JsonValueKind.Array)
                foreach (var sd in side.EnumerateArray())
                    if (sd.TryGetProperty("rotation", out var rr) && rr.ValueKind == JsonValueKind.Number) r = rr.GetDouble();
            int deg = (int)Math.Round(r) % 360;
            return deg < 0 ? deg + 360 : deg;
        }

        private static string Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var p) ? p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : p.ToString() : "";

        private static int Int(JsonElement e, string name) =>
            e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int v) ? v : 0;

        private static double Num(string? text) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v : 0;

        /// <summary>"30000/1001" -> 29.97; "0/0" or junk -> 0.</summary>
        public static double Rate(string? rate)
        {
            if (string.IsNullOrWhiteSpace(rate)) return 0;
            var parts = rate.Split('/');
            if (parts.Length == 2)
            {
                double n = Num(parts[0]), dn = Num(parts[1]);
                return dn > 0 && n > 0 ? n / dn : 0;
            }
            return Math.Max(0, Num(rate));
        }

        /// <summary>"out_time_us=12345678" (ffmpeg -progress) -> seconds; null for other lines.</summary>
        public static double? ProgressSeconds(string line)
        {
            if (!line.StartsWith("out_time_us=", StringComparison.Ordinal)) return null;
            return long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out long us) && us >= 0 ? us / 1_000_000.0 : null;
        }

        // =================================================================
        //  Project file
        // =================================================================

        private static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() },
        };

        private sealed record ProjectFile(int Version, VideoProject Project);

        public static string ToJson(VideoProject project) => JsonSerializer.Serialize(new ProjectFile(Version, project), Json);

        /// <summary>Reads a project file. False with a reason for a file that is not one or is from a newer version.</summary>
        public static bool TryRead(string json, out VideoProject project, out string reason)
        {
            project = VideoProject.Empty("");
            reason = "";
            try
            {
                var file = JsonSerializer.Deserialize<ProjectFile>(json, Json);
                if (file?.Project == null) { reason = "not a project"; return false; }
                if (file.Version > Version) { reason = "newer version"; return false; }
                project = Sanitize(file.Project);
                return true;
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
            {
                reason = "not a project";
                return false;
            }
        }

        /// <summary>Makes a read project safe to use: no nulls, sane numbers, unique ids, clips inside their files.</summary>
        public static VideoProject Sanitize(VideoProject p)
        {
            var ids = new HashSet<string>();
            string Id(string? id) => !string.IsNullOrWhiteSpace(id) && ids.Add(id) ? id : Fresh();
            string Fresh() { string id; do id = TimelineEdit.NewId(); while (!ids.Add(id)); return id; }
            static double Ok(double v, double lo, double hi, double fallback) => double.IsFinite(v) ? Math.Clamp(v, lo, hi) : fallback;

            var video = (p.Video ?? Array.Empty<TimelineVideoClip>()).Where(v => v != null && !string.IsNullOrWhiteSpace(v.Path)).Select(v =>
            {
                double src = Ok(v.SourceSeconds, TimelineMath.MinLength, 1e7, TimelineMath.MinLength);
                double inn = Ok(v.In, 0, src - TimelineMath.MinLength, 0);
                double outt = Ok(v.Out, inn + TimelineMath.MinLength, src, src);
                var into = v.Into is { } t && t.Kind != TransitionKind.None ? t with { Seconds = Ok(t.Seconds, 0.1, TimelineMath.MaxTransition, 1) } : null;
                return v with { Id = Id(v.Id), SourceSeconds = src, In = inn, Out = outt, Volume = Ok(v.Volume, 0, 4, 1), Into = into };
            }).Take(TimelineEdit.MaxItems).ToList();
            if (video.Count > 0) video[0] = video[0] with { Into = null };

            var titles = (p.Titles ?? Array.Empty<TimelineTitle>()).Where(t => t != null).Select(t => t with
            {
                Id = Id(t.Id),
                Text = t.Text ?? "",
                Start = Ok(t.Start, 0, 1e7, 0),
                Length = Ok(t.Length, TimelineMath.MinLength, 1e7, 3),
                Size = Ok(t.Size, 0.02, 0.4, 0.08),
                Color = t.Color ?? "#FFFFFF",
                Fade = Ok(t.Fade, 0, 10, 0.3),
            }).Take(TimelineEdit.MaxItems).OrderBy(t => t.Start).ToList();

            var audio = (p.Audio ?? Array.Empty<TimelineAudio>()).Where(a => a != null && !string.IsNullOrWhiteSpace(a.Path)).Select(a =>
            {
                double src = Ok(a.SourceSeconds, TimelineMath.MinLength, 1e7, TimelineMath.MinLength);
                double inn = Ok(a.In, 0, src - TimelineMath.MinLength, 0);
                double outt = Ok(a.Out, inn + TimelineMath.MinLength, src, src);
                return a with { Id = Id(a.Id), Track = Math.Clamp(a.Track, 0, 1), Start = Ok(a.Start, 0, 1e7, 0), SourceSeconds = src, In = inn, Out = outt,
                                Volume = Ok(a.Volume, 0, 4, 1), FadeIn = Ok(a.FadeIn, 0, 60, 0), FadeOut = Ok(a.FadeOut, 0, 60, 0) };
            }).Take(TimelineEdit.MaxItems).OrderBy(a => a.Start).ToList();

            var frame = p.Frame is { Width: >= 16 and <= 7680, Height: >= 16 and <= 7680 } f && f.Fps is > 1 and <= 120
                ? new VideoProjectFrame(TimelineMath.Even(f.Width), TimelineMath.Even(f.Height), f.Fps) : null;
            return new VideoProject(p.Name ?? "", frame, video, titles, audio);
        }

        // =================================================================
        //  Output
        // =================================================================

        public static string FileExtension(ExportFormat f) => f switch
        {
            ExportFormat.Mkv => ".mkv",
            ExportFormat.Mov => ".mov",
            ExportFormat.Webm => ".webm",
            _ => ".mp4",
        };

        /// <summary>The picture size for an export: the project's, or a standard height keeping the project's shape.</summary>
        public static VideoProjectFrame ExportFrame(VideoProjectFrame project, ExportSize size)
        {
            int height = size switch { ExportSize.P2160 => 2160, ExportSize.P1080 => 1080, ExportSize.P720 => 720, ExportSize.P480 => 480, _ => 0 };
            if (height == 0) return project;
            bool tall = project.Height > project.Width;
            // For a tall project the "height" names the short side (1080p vertical = 1080 x 1920).
            double scale = (double)height / (tall ? project.Width : project.Height);
            return new VideoProjectFrame(TimelineMath.Even((int)Math.Round(project.Width * scale)), TimelineMath.Even((int)Math.Round(project.Height * scale)), project.Fps);
        }

        /// <summary>Audio codec arguments for a container.</summary>
        public static List<string> AudioArgs(ExportFormat f, ExportQuality q) => f switch
        {
            ExportFormat.Webm => new() { "-c:a", "libopus", "-b:a", q == ExportQuality.Small ? "96k" : "160k" },
            _ => new() { "-c:a", "aac", "-b:a", q switch { ExportQuality.Small => "128k", ExportQuality.High => "256k", _ => "192k" } },
        };

        /// <summary>The processor encoder's arguments (always works; used when no graphics-card encoder is there or one fails).</summary>
        public static List<string> SoftwareVideoArgs(ExportFormat f, ExportQuality q) => f == ExportFormat.Webm
            ? new() { "-c:v", "libvpx-vp9", "-b:v", "0", "-crf", q switch { ExportQuality.Small => "38", ExportQuality.High => "26", _ => "32" }, "-row-mt", "1", "-deadline", "good", "-cpu-used", "3", "-pix_fmt", "yuv420p" }
            : new() { "-c:v", "libx264", "-preset", q == ExportQuality.High ? "slow" : "medium", "-crf", q switch { ExportQuality.Small => "27", ExportQuality.High => "18", _ => "21" }, "-pix_fmt", "yuv420p" };

        public static List<string> OutputArgs(ExportFormat f) => f switch
        {
            ExportFormat.Mp4 or ExportFormat.Mov => new() { "-movflags", "+faststart" },
            _ => new(),
        };

        /// <summary>The useful line from ffmpeg's error output, in plain words where it is a common one (English; the view localizes the known ones).</summary>
        public static string PlainError(IEnumerable<string> errorLines)
        {
            var lines = errorLines.Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            bool Has(string text) => lines.Any(l => l.Contains(text, StringComparison.OrdinalIgnoreCase));
            if (Has("Invalid data found") || Has("moov atom not found")) return "damaged";
            if (Has("No such file")) return "missing";
            if (Has("Permission denied")) return "denied";
            if (Has("No space left")) return "full";
            return lines.LastOrDefault(l => !l.StartsWith("Conversion failed", StringComparison.OrdinalIgnoreCase)) ?? "";
        }
    }
}
