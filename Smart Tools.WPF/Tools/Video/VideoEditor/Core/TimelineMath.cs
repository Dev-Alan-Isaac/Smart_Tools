using Smart_Tools.WPF.Models;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Where things are on the timeline: video clip start times (a transition makes a clip start before the one
    /// before it ends), the total length, what plays at a time, snapping, and cutting out a stretch for previews.
    /// </summary>
    public static class TimelineMath
    {
        /// <summary>Time still needed for a job that is <paramref name="done"/> (0..1) after <paramref name="elapsed"/>,
        /// at the speed so far; null while it is too early to tell.</summary>
        public static TimeSpan? TimeLeft(double done, TimeSpan elapsed) =>
            done < 0.02 || done > 1 || elapsed.TotalSeconds < 2 ? null : TimeSpan.FromSeconds(Math.Ceiling(elapsed.TotalSeconds * (1 - done) / done));

        /// <summary>The shortest clip, title or sound the editor makes (seconds).</summary>
        public const double MinLength = 0.1;

        /// <summary>The longest transition.</summary>
        public const double MaxTransition = 5;

        /// <summary>
        /// The transition really used between <paramref name="prev"/> and <paramref name="next"/>: never longer than
        /// half of either clip, so a clip with transitions at both ends still has room for both.
        /// </summary>
        public static double TransitionSeconds(TimelineVideoClip prev, TimelineVideoClip next)
        {
            if (next.Into is not { Kind: not TransitionKind.None } t || t.Seconds <= 0) return 0;
            double max = Math.Min(prev.Length, next.Length) / 2;
            return Math.Round(Math.Clamp(t.Seconds, 0, Math.Min(max, MaxTransition)), 3);
        }

        /// <summary>Start time of every video clip in the result.</summary>
        public static double[] VideoStarts(IReadOnlyList<TimelineVideoClip> video)
        {
            var starts = new double[video.Count];
            double t = 0;
            for (int i = 0; i < video.Count; i++)
            {
                if (i > 0) t -= TransitionSeconds(video[i - 1], video[i]);
                starts[i] = t;
                t += video[i].Length;
            }
            return starts;
        }

        public static double VideoLength(IReadOnlyList<TimelineVideoClip> video)
        {
            if (video.Count == 0) return 0;
            var starts = VideoStarts(video);
            return starts[^1] + video[^1].Length;
        }

        /// <summary>Length of the result: the end of whatever ends last (the picture is black after the video track).</summary>
        public static double Length(VideoProject p)
        {
            double end = VideoLength(p.Video);
            foreach (var t in p.Titles) end = Math.Max(end, t.End);
            foreach (var a in p.Audio) end = Math.Max(end, a.End);
            return end;
        }

        /// <summary>The video clip shown at <paramref name="time"/> (the later one during a transition), or -1.</summary>
        public static int VideoIndexAt(IReadOnlyList<TimelineVideoClip> video, double time)
        {
            var starts = VideoStarts(video);
            for (int i = video.Count - 1; i >= 0; i--)
                if (time >= starts[i] && time < starts[i] + video[i].Length) return i;
            return -1;
        }

        /// <summary>
        /// The project as it plays from <paramref name="start"/> on, for previews. Time 0 of the returned project is
        /// <c>start - Offset</c>: the caller skips <c>Offset</c> seconds of output (ffmpeg <c>-ss</c> after the inputs).
        /// Every frame from <paramref name="start"/> on is the same as in the full export: the first clip kept is the
        /// earliest one still playing (so a transition in progress has both its clips), and it is only shortened as
        /// far as its transition into the next clip keeps the same length.
        /// </summary>
        public static (VideoProject Project, double Offset) From(VideoProject p, double start)
        {
            if (start <= 0) return (p, 0);
            var starts = VideoStarts(p.Video);
            int k = -1;
            for (int i = 0; i < p.Video.Count; i++)
                if (start >= starts[i] && start < starts[i] + p.Video[i].Length) { k = i; break; }

            double cutAt;
            var video = new List<TimelineVideoClip>();
            if (k < 0)
            {
                cutAt = start;   // past the video track: only black, titles and sound remain
            }
            else
            {
                var first = p.Video[k];
                double outT = k < p.Video.Count - 1 ? TransitionSeconds(first, p.Video[k + 1]) : 0;
                double skip = Math.Max(0, Math.Min(start - starts[k], first.Length - 2 * outT - MinLength));
                video.Add(first with { In = first.In + skip, Into = null });
                for (int i = k + 1; i < p.Video.Count; i++) video.Add(p.Video[i]);
                cutAt = starts[k] + skip;
            }

            var titles = p.Titles.Where(t => t.End > cutAt).Select(t => t with { Start = t.Start - cutAt }).ToList();   // may start below 0: fades stay exact
            var audio = new List<TimelineAudio>();
            foreach (var a in p.Audio)
            {
                if (a.End <= cutAt) continue;
                if (a.Start >= cutAt) { audio.Add(a with { Start = a.Start - cutAt }); continue; }
                double into = cutAt - a.Start;
                audio.Add(a with { Start = 0, In = a.In + into, FadeIn = Math.Max(0, a.FadeIn - into) });
            }
            return (p with { Video = video, Titles = titles, Audio = audio }, start - cutAt);
        }

        /// <summary>
        /// Snaps <paramref name="time"/> to the nearest point within <paramref name="threshold"/> seconds
        /// (clip edges, the playhead...). Returns the time unchanged when nothing is near.
        /// </summary>
        public static double Snap(double time, IEnumerable<double> points, double threshold, out bool snapped)
        {
            double best = time, bestGap = threshold;
            snapped = false;
            foreach (double p in points)
            {
                double gap = Math.Abs(p - time);
                if (gap <= bestGap) { best = p; bestGap = gap; snapped = true; }
            }
            return best;
        }

        /// <summary>Every edge on the timeline (video clip starts and ends, titles, sounds), for snapping.</summary>
        public static List<double> Edges(VideoProject p, string? skipId = null)
        {
            var list = new List<double> { 0 };
            var starts = VideoStarts(p.Video);
            for (int i = 0; i < p.Video.Count; i++)
            {
                if (p.Video[i].Id == skipId) continue;
                list.Add(starts[i]);
                list.Add(starts[i] + p.Video[i].Length);
            }
            foreach (var t in p.Titles) if (t.Id != skipId) { list.Add(t.Start); list.Add(t.End); }
            foreach (var a in p.Audio) if (a.Id != skipId) { list.Add(a.Start); list.Add(a.End); }
            return list;
        }

        /// <summary>The picture size and frame rate for a project: its own, else the first video's (even sizes, rotation applied).</summary>
        public static VideoProjectFrame FrameFor(VideoProject p, IReadOnlyDictionary<string, MediaFileInfo> media)
        {
            if (p.Frame != null) return p.Frame;
            foreach (var c in p.Video)
            {
                if (media.TryGetValue(c.Path, out var info) && info.HasVideo && info.Width > 0 && info.Height > 0)
                {
                    double fps = info.Fps is > 1 and < 121 ? Math.Round(info.Fps, 3) : 30;
                    return new VideoProjectFrame(Even(info.Width), Even(info.Height), fps);
                }
            }
            return VideoProjectFrame.Default;
        }

        /// <summary>A small copy of <paramref name="frame"/> that fits in <paramref name="maxWidth"/> x <paramref name="maxHeight"/>, for previews.</summary>
        public static VideoProjectFrame PreviewFrame(VideoProjectFrame frame, int maxWidth = 640, int maxHeight = 360)
        {
            double scale = Math.Min(1, Math.Min((double)maxWidth / frame.Width, (double)maxHeight / frame.Height));
            return new VideoProjectFrame(Even((int)Math.Round(frame.Width * scale)), Even((int)Math.Round(frame.Height * scale)), Math.Min(frame.Fps, 30));
        }

        public static int Even(int n) => Math.Max(2, n - n % 2);
    }
}
