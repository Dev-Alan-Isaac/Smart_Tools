using Smart_Tools.WPF.Models;
using System.Globalization;
using System.Text;

namespace Smart_Tools.WPF.Controllers
{
    public enum RenderTarget
    {
        /// <summary>The finished video.</summary>
        Export,

        /// <summary>A few seconds of small video with sound, to play in the editor.</summary>
        PreviewChunk,

        /// <summary>One still picture (JPEG) of the result at a time.</summary>
        Frame,
    }

    /// <summary>What to render. <see cref="Project"/> should already be cut with <see cref="TimelineMath.From"/> for previews.</summary>
    public sealed record RenderRequest(
        VideoProject Project,
        VideoProjectFrame Frame,
        RenderTarget Target,
        string Output,
        string FontFile,
        string WorkFolder,
        double Offset = 0,
        double? Duration = null,
        IReadOnlyList<string>? VideoCodecArgs = null,
        IReadOnlyList<string>? AudioCodecArgs = null,
        IReadOnlyList<string>? OutputArgs = null,
        string? CjkFontFile = null,
        string? KoreanFontFile = null);

    /// <summary>
    /// The ffmpeg command for a request: the arguments, the filter graph (written to <see cref="ScriptPath"/>, so long
    /// projects never hit the command-line length limit) and the title text files (drawtext reads text from a file,
    /// so no character in a title needs escaping).
    /// </summary>
    public sealed record RenderPlan(List<string> Args, string ScriptPath, string FilterScript, Dictionary<string, string> TextFiles, double OutputSeconds);

    /// <summary>
    /// Builds the ffmpeg graph for a project. Each clip is its own input with <c>-ss</c>/<c>-t</c> before <c>-i</c>
    /// (ffmpeg seeks fast and still starts on the exact frame), fitted to one size and frame rate, then the video
    /// clips are joined (xfade / acrossfade for transitions, concat otherwise), padded with black to the project's
    /// length, titles are drawn with drawtext, and the two audio tracks are mixed in at their times.
    /// </summary>
    public static class RenderPlanner
    {
        public const int SampleRate = 48000;

        public static string XfadeName(TransitionKind kind) => kind switch
        {
            TransitionKind.FadeBlack => "fadeblack",
            TransitionKind.FadeWhite => "fadewhite",
            TransitionKind.Dissolve => "dissolve",
            TransitionKind.WipeLeft => "wipeleft",
            TransitionKind.WipeRight => "wiperight",
            TransitionKind.SlideLeft => "slideleft",
            TransitionKind.SlideRight => "slideright",
            TransitionKind.CircleOpen => "circleopen",
            _ => "fade",
        };

        public static RenderPlan Build(RenderRequest r)
        {
            bool withAudio = r.Target != RenderTarget.Frame;
            double total = Math.Max(TimelineMath.Length(r.Project), r.Offset + (r.Duration ?? 0));
            if (total <= 0) total = TimelineMath.MinLength;
            double outputSeconds = r.Duration is double d ? Math.Min(d, Math.Max(0, total - r.Offset)) : total - r.Offset;

            // A preview only needs what starts before its end.
            var p = r.Duration is double want ? Until(r.Project, r.Offset + want) : r.Project;
            var f = r.Frame;
            string fps = N(f.Fps);

            var args = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error" };
            if (r.Target == RenderTarget.Export) args.AddRange(new[] { "-progress", "pipe:1", "-nostats" });
            var graph = new List<string>();
            var texts = new Dictionary<string, string>();
            int input = 0;

            // ---------------- video track ----------------
            string? curV = null, curA = null;
            double curLen = 0;
            for (int i = 0; i < p.Video.Count; i++)
            {
                var c = p.Video[i];
                args.AddRange(new[] { "-ss", N(c.In), "-t", N(c.Length), "-i", c.Path });
                int n = input++;
                graph.Add($"[{n}:v]scale={f.Width}:{f.Height}:force_original_aspect_ratio=decrease,pad={f.Width}:{f.Height}:(ow-iw)/2:(oh-ih)/2:color=black," +
                          $"setsar=1,fps={fps},format=yuv420p,setpts=PTS-STARTPTS,tpad=stop_mode=clone:stop_duration=2,trim=duration={N(c.Length)},setpts=PTS-STARTPTS[v{i}]");
                if (withAudio)
                {
                    graph.Add(c.HasAudio && !c.Muted && c.Volume > 0
                        ? $"[{n}:a]{AudioFormat},volume={N(c.Volume)},asetpts=PTS-STARTPTS,apad,atrim=duration={N(c.Length)},asetpts=PTS-STARTPTS[a{i}]"
                        : $"anullsrc=r={SampleRate}:cl=stereo,atrim=duration={N(c.Length)},{AudioFormat}[a{i}]");
                }

                if (i == 0)
                {
                    curV = $"v{i}"; curA = $"a{i}"; curLen = c.Length;
                    continue;
                }
                double t = TimelineMath.TransitionSeconds(p.Video[i - 1], c);
                if (t > 0)
                {
                    graph.Add($"[{curV}][v{i}]xfade=transition={XfadeName(c.Into!.Kind)}:duration={N(t)}:offset={N(curLen - t)}[xv{i}]");
                    if (withAudio) graph.Add($"[{curA}][a{i}]acrossfade=d={N(t)}:c1=tri:c2=tri[xa{i}]");
                    curLen += c.Length - t;
                }
                else
                {
                    graph.Add($"[{curV}][v{i}]concat=n=2:v=1:a=0[xv{i}]");
                    if (withAudio) graph.Add($"[{curA}][a{i}]concat=n=2:v=0:a=1[xa{i}]");
                    curLen += c.Length;
                }
                curV = $"xv{i}"; curA = $"xa{i}";
            }

            // ---------------- base of the full length (black after the video track) ----------------
            if (curV == null)
            {
                graph.Add($"color=c=black:s={f.Width}x{f.Height}:r={fps}:d={N(total)},format=yuv420p,setsar=1[vbase]");
                if (withAudio) graph.Add($"anullsrc=r={SampleRate}:cl=stereo,atrim=duration={N(total)},{AudioFormat}[abase]");
            }
            else
            {
                graph.Add(curLen < total - 1e-6
                    ? $"[{curV}]tpad=stop_mode=add:stop_duration={N(total - curLen)}:color=black[vbase]"
                    : $"[{curV}]null[vbase]");
                if (withAudio) graph.Add(curLen < total - 1e-6 ? $"[{curA}]apad=whole_dur={N(total)}[abase]" : $"[{curA}]anull[abase]");
            }

            // ---------------- titles ----------------
            var draw = new List<string>();
            foreach (var title in p.Titles)
            {
                if (title.Text.Trim().Length == 0 || title.End <= 0) continue;
                // One drawtext per line: ffmpeg's drawtext shows a box for a line break, and per-line drawing
                // also centres or right-aligns each line on its own.
                var lines = TitleLines(title.Text);
                for (int i = 0; i < lines.Count; i++)
                {
                    if (lines[i].Trim().Length == 0) continue;
                    string file = System.IO.Path.Combine(r.WorkFolder, $"title-{title.Id}-{i}.txt");
                    texts[file] = lines[i];
                    draw.Add(DrawText(title, f, FontForLine(lines[i], r), file, i, lines.Count));
                }
            }
            graph.Add(draw.Count == 0 ? "[vbase]null[vout]" : "[vbase]" + string.Join(",", draw) + "[vout]");

            // ---------------- audio tracks ----------------
            if (withAudio)
            {
                var mixIns = new List<string>();
                for (int j = 0; j < p.Audio.Count; j++)
                {
                    var a = p.Audio[j];
                    if (a.Volume <= 0 || a.Length <= 0) continue;
                    args.AddRange(new[] { "-ss", N(a.In), "-t", N(a.Length), "-i", a.Path });
                    int n = input++;
                    var chain = new StringBuilder($"[{n}:a]{AudioFormat},volume={N(a.Volume)},asetpts=PTS-STARTPTS,atrim=duration={N(a.Length)}");
                    if (a.FadeIn > 0) chain.Append($",afade=t=in:st=0:d={N(a.FadeIn)}");
                    if (a.FadeOut > 0) chain.Append($",afade=t=out:st={N(Math.Max(0, a.Length - a.FadeOut))}:d={N(a.FadeOut)}");
                    long ms = (long)Math.Round(a.Start * 1000);
                    if (ms > 0) chain.Append($",adelay=delays={ms}:all=1");
                    chain.Append($"[m{j}]");
                    graph.Add(chain.ToString());
                    mixIns.Add($"[m{j}]");
                }
                graph.Add(mixIns.Count == 0
                    ? "[abase]anull[aout]"
                    : $"[abase]{string.Concat(mixIns)}amix=inputs={mixIns.Count + 1}:duration=first:dropout_transition=0:normalize=0[aout]");
            }

            // ---------------- output ----------------
            string script = System.IO.Path.Combine(r.WorkFolder, "graph.txt");
            args.AddRange(new[] { "-/filter_complex", script, "-map", "[vout]" });
            if (withAudio) args.AddRange(new[] { "-map", "[aout]" });
            if (r.Offset > 0) args.AddRange(new[] { "-ss", N(r.Offset) });

            switch (r.Target)
            {
                case RenderTarget.Frame:
                    args.AddRange(new[] { "-frames:v", "1", "-q:v", "3", "-f", "image2", "-update", "1" });
                    break;
                case RenderTarget.PreviewChunk:
                    args.AddRange(new[] { "-t", N(outputSeconds), "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-crf", "28", "-pix_fmt", "yuv420p",
                                          "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart" });
                    break;
                default:
                    args.AddRange(new[] { "-t", N(outputSeconds) });
                    if (r.VideoCodecArgs != null) args.AddRange(r.VideoCodecArgs);
                    if (r.AudioCodecArgs != null) args.AddRange(r.AudioCodecArgs);
                    break;
            }
            if (r.OutputArgs != null) args.AddRange(r.OutputArgs);
            args.Add(r.Output);

            return new RenderPlan(args, script, string.Join(";\n", graph), texts, outputSeconds);
        }

        private static readonly string AudioFormat = $"aresample={SampleRate},aformat=sample_fmts=fltp:channel_layouts=stereo";

        /// <summary>Leaves out what starts at or after <paramref name="end"/> (a preview never shows it).</summary>
        public static VideoProject Until(VideoProject p, double end)
        {
            var starts = TimelineMath.VideoStarts(p.Video);
            var video = p.Video.Where((_, i) => starts[i] < end).ToList();
            return p with
            {
                Video = video,
                Titles = p.Titles.Where(t => t.Start < end).ToList(),
                Audio = p.Audio.Where(a => a.Start < end).ToList(),
            };
        }

        /// <summary>The font for one title line: a Korean or CJK font when the line needs one and it is there, else the main font.</summary>
        public static string FontForLine(string line, RenderRequest r)
        {
            if (!NeedsCjkFont(line)) return r.FontFile;
            bool hangul = line.Any(c => c is >= '\uAC00' and <= '\uD7AF' or >= '\u1100' and <= '\u11FF');
            string? pick = hangul ? r.KoreanFontFile ?? r.CjkFontFile : r.CjkFontFile ?? r.KoreanFontFile;
            return string.IsNullOrEmpty(pick) ? r.FontFile : pick;
        }

        /// <summary>True when a line has Chinese, Japanese or Korean characters (the Latin title font has none of them).</summary>
        public static bool NeedsCjkFont(string line) => line.Any(c =>
            c is >= '\u3040' and <= '\u30FF'     // Japanese kana
              or >= '\u3400' and <= '\u9FFF'     // CJK ideographs
              or >= '\uAC00' and <= '\uD7AF'     // Hangul
              or >= '\u1100' and <= '\u11FF'
              or >= '\uFF00' and <= '\uFFEF');   // full-width forms

        /// <summary>The lines of a title (at most 20; tabs and other control characters become spaces).</summary>
        public static List<string> TitleLines(string text) =>
            text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n').Split('\n')
                .Take(20).Select(l => new string(l.Select(c => char.IsControl(c) ? ' ' : c).ToArray())).ToList();

        /// <summary>
        /// One line of a title as a drawtext filter: text from a file, size from the picture height, place on a 3 x 3
        /// grid (the block of <paramref name="lineCount"/> lines is placed; this line sits at <paramref name="line"/>), fades.
        /// </summary>
        public static string DrawText(TimelineTitle t, VideoProjectFrame f, string fontFile, string textFile, int line = 0, int lineCount = 1)
        {
            int size = Math.Max(8, (int)Math.Round(f.Height * t.Size));
            int col = (int)t.Place % 3, row = (int)t.Place / 3;
            int step = (int)Math.Round(size * 1.3);                   // distance between line tops
            int block = step * (lineCount - 1) + size;                 // height of the whole block
            string x = col switch { 0 => "w*0.05", 1 => "(w-text_w)/2", _ => "w-text_w-w*0.05" };
            string top = row switch { 0 => "h*0.06", 1 => $"(h-{block})/2", _ => $"h-h*0.08-{block}" };
            string y = $"{top}+{line * step}";
            double s = t.Start, e = t.End, fade = Math.Clamp(t.Fade, 0, t.Length / 2);

            var sb = new StringBuilder("drawtext=");
            sb.Append("fontfile=").Append(Value(fontFile));
            sb.Append(":textfile=").Append(Value(textFile));
            sb.Append(":expansion=none:fix_bounds=1");
            sb.Append(":fontsize=").Append(size);
            sb.Append(":fontcolor=").Append(Color(t.Color));
            sb.Append(":x=").Append(Quote(x)).Append(":y=").Append(Quote(y));
            if (t.Box) sb.Append(":box=1:boxcolor=black@0.5:boxborderw=").Append(Math.Max(3, (int)Math.Round(size * 0.18)));
            sb.Append(":enable=").Append(Quote($"between(t,{N(s)},{N(e)})"));
            if (fade > 0)
                sb.Append(":alpha=").Append(Quote($"if(lt(t,{N(s + fade)}),max(0,(t-{N(s)})/{N(fade)}),if(gt(t,{N(e - fade)}),max(0,({N(e)}-t)/{N(fade)}),1))"));
            return sb.ToString();
        }

        /// <summary>"#RRGGBB" (or "RRGGBB") to ffmpeg's "0xRRGGBB"; white when it is not a colour.</summary>
        public static string Color(string text)
        {
            string hex = text.Trim().TrimStart('#');
            return hex.Length == 6 && hex.All(Uri.IsHexDigit) ? "0x" + hex.ToUpperInvariant() : "0xFFFFFF";
        }

        /// <summary>
        /// A filter option value (a path) escaped for both levels ffmpeg reads it at: the option level (\ : ' escaped
        /// with a backslash), then quoted for the graph level.
        /// </summary>
        public static string Value(string raw)
        {
            string option = raw.Replace('\\', '/').Replace("\\", "\\\\").Replace(":", "\\:").Replace("'", "\\'");
            return Quote(option);
        }

        /// <summary>Quotes for the graph level, so commas and brackets inside stay part of the value.</summary>
        public static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";

        public static string N(double v) => Math.Round(v, 4).ToString("0.####", CultureInfo.InvariantCulture);
    }
}
