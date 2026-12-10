using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Diagnostics;
using System.IO;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    public class VideoEditorTimelineTests
    {
        [Theory]
        [InlineData(0.5, 10, 10)]
        [InlineData(0.25, 30, 90)]
        [InlineData(1, 30, 0)]
        public void Time_left_follows_the_speed_so_far(double done, double elapsed, double left) =>
            Assert.Equal(TimeSpan.FromSeconds(left), TimelineMath.TimeLeft(done, TimeSpan.FromSeconds(elapsed)));

        [Theory]
        [InlineData(0.01, 60)]
        [InlineData(0.5, 1)]
        public void Time_left_is_unknown_at_the_start(double done, double elapsed) =>
            Assert.Null(TimelineMath.TimeLeft(done, TimeSpan.FromSeconds(elapsed)));

        private static MediaFileInfo Vid(string name, double seconds, bool audio = true) => new($"C:\\v\\{name}.mp4", seconds, true, audio, 1920, 1080, 30);
        private static MediaFileInfo Snd(string name, double seconds) => new($"C:\\a\\{name}.mp3", seconds, false, true, 0, 0, 0);

        private static VideoProject Three(out string a, out string b, out string c)
        {
            var p = VideoProject.Empty("t");
            p = TimelineEdit.AddVideo(p, Vid("a", 10), 99, out a);
            p = TimelineEdit.AddVideo(p, Vid("b", 6), 99, out b);
            p = TimelineEdit.AddVideo(p, Vid("c", 4), 99, out c);
            return p;
        }

        [Fact]
        public void Clips_play_back_to_back_and_a_transition_overlaps_them()
        {
            var p = Three(out _, out string b, out _);
            Assert.Equal(new[] { 0.0, 10, 16 }, TimelineMath.VideoStarts(p.Video));
            Assert.Equal(20, TimelineMath.Length(p));

            p = TimelineEdit.SetTransition(p, b, TransitionKind.Fade, 1);
            Assert.Equal(new[] { 0.0, 9, 15 }, TimelineMath.VideoStarts(p.Video));
            Assert.Equal(19, TimelineMath.Length(p));
        }

        [Fact]
        public void A_transition_is_never_longer_than_half_a_clip()
        {
            var p = Three(out _, out _, out string c);
            p = TimelineEdit.SetTransition(p, c, TransitionKind.Dissolve, 5);   // c is 4 s, b is 6 s
            Assert.Equal(2, TimelineMath.TransitionSeconds(p.Video[1], p.Video[2]));
        }

        [Fact]
        public void The_first_clip_has_no_transition()
        {
            var p = Three(out string a, out _, out _);
            Assert.Same(p, TimelineEdit.SetTransition(p, a, TransitionKind.Fade, 1));
        }

        [Fact]
        public void Split_makes_two_clips_that_play_the_same()
        {
            var p = Three(out string a, out _, out _);
            p = TimelineEdit.Split(p, a, 4, out string made);
            Assert.NotEqual("", made);
            Assert.Equal(4, p.Video.Count);
            Assert.Equal((0.0, 4.0), (p.Video[0].In, p.Video[0].Out));
            Assert.Equal((4.0, 10.0), (p.Video[1].In, p.Video[1].Out));
            Assert.Equal(20, TimelineMath.Length(p));
        }

        [Fact]
        public void Split_too_near_an_edge_does_nothing()
        {
            var p = Three(out string a, out _, out _);
            Assert.Same(p, TimelineEdit.Split(p, a, 0.05, out _));
            Assert.Same(p, TimelineEdit.Split(p, a, 9.97, out _));
            Assert.Same(p, TimelineEdit.Split(p, a, 12, out _));   // not inside a
        }

        [Fact]
        public void SplitAt_with_nothing_picked_splits_the_video_under_the_playhead()
        {
            var p = Three(out _, out _, out _);
            p = TimelineEdit.SplitAt(p, 12, Array.Empty<string>(), out var made);
            Assert.Single(made);
            Assert.Equal(4, p.Video.Count);
            Assert.Equal(2, p.Video[1].Length, 6);
        }

        [Fact]
        public void Trim_ripples_and_stays_inside_the_file()
        {
            var p = Three(out string a, out _, out _);
            p = TimelineEdit.TrimVideo(p, a, 2, 7);
            Assert.Equal(new[] { 0.0, 5, 11 }, TimelineMath.VideoStarts(p.Video));
            p = TimelineEdit.TrimVideo(p, a, -5, 50);
            Assert.Equal((0.0, 10.0), (p.Video[0].In, p.Video[0].Out));
            p = TimelineEdit.TrimVideo(p, a, 6, 6);   // empty -> minimum length
            Assert.Equal(TimelineMath.MinLength, p.Video[0].Length, 6);
        }

        [Fact]
        public void Move_and_delete_close_the_gap()
        {
            var p = Three(out string a, out string b, out string c);
            p = TimelineEdit.SetTransition(p, b, TransitionKind.Fade, 1);
            p = TimelineEdit.MoveVideo(p, new[] { c }, 0);
            Assert.Equal(new[] { c, a, b }, p.Video.Select(v => v.Id));
            p = TimelineEdit.Delete(p, new[] { c });
            Assert.Equal(new[] { a, b }, p.Video.Select(v => v.Id));
            Assert.Null(p.Video[0].Into);
            p = TimelineEdit.Delete(p, new[] { a });
            Assert.Null(p.Video[0].Into);   // b became first: its transition goes
        }

        [Fact]
        public void Move_to_the_same_place_returns_the_same_project()
        {
            var p = Three(out _, out string b, out _);
            Assert.Same(p, TimelineEdit.MoveVideo(p, new[] { b }, 1));
            Assert.Same(p, TimelineEdit.MoveVideo(p, new[] { b }, 2));   // before c = where it is
        }

        [Fact]
        public void Audio_never_overlaps_on_one_track()
        {
            var p = VideoProject.Empty("t");
            p = TimelineEdit.AddAudio(p, Snd("m1", 5), 0, 0, out string m1);
            p = TimelineEdit.AddAudio(p, Snd("m2", 5), 0, 2, out string m2);   // would overlap: goes after m1
            Assert.Equal(5, p.Audio.Single(x => x.Id == m2).Start);
            p = TimelineEdit.MoveAudio(p, m2, 0, 3);   // stops against m1
            Assert.Equal(5, p.Audio.Single(x => x.Id == m2).Start);
            p = TimelineEdit.MoveAudio(p, m2, 1, 3);   // other track is free
            var moved = p.Audio.Single(x => x.Id == m2);
            Assert.Equal((1, 3.0), (moved.Track, moved.Start));
        }

        [Fact]
        public void Trimming_a_sound_start_moves_where_it_starts_in_its_file()
        {
            var p = TimelineEdit.AddAudio(VideoProject.Empty("t"), Snd("m", 10), 0, 5, out string m);
            p = TimelineEdit.TrimAudio(p, m, 7, 15);
            var a = p.Audio[0];
            Assert.Equal((7.0, 2.0, 10.0), (a.Start, a.In, a.Out));
            p = TimelineEdit.TrimAudio(p, m, 0, 15);   // cannot start before the file's beginning
            Assert.Equal((5.0, 0.0), (p.Audio[0].Start, p.Audio[0].In));
        }

        [Fact]
        public void Length_covers_titles_and_sounds_past_the_video()
        {
            var p = Three(out _, out _, out _);
            p = TimelineEdit.AddTitle(p, "End", 19, 4, out _);
            Assert.Equal(23, TimelineMath.Length(p));
        }

        [Fact]
        public void From_keeps_a_transition_in_progress_whole()
        {
            var p = Three(out _, out string b, out _);
            p = TimelineEdit.SetTransition(p, b, TransitionKind.Fade, 2);   // a 0-10, b starts at 8
            var (cut, offset) = TimelineMath.From(p, 9);                    // inside the fade
            Assert.Equal(3, cut.Video.Count);
            Assert.Equal(TimelineMath.TransitionSeconds(p.Video[0], p.Video[1]), TimelineMath.TransitionSeconds(cut.Video[0], cut.Video[1]));
            // The time at 9 in the full project is at "offset" in the cut one, and the second clip starts at the same distance before it.
            double fullStartB = TimelineMath.VideoStarts(p.Video)[1];
            double cutStartB = TimelineMath.VideoStarts(cut.Video)[1];
            Assert.Equal(9 - fullStartB, offset - cutStartB, 6);
        }

        [Fact]
        public void From_moves_titles_and_cuts_sounds()
        {
            var p = Three(out _, out _, out _);
            p = TimelineEdit.AddTitle(p, "Hi", 11, 3, out _);
            p = TimelineEdit.AddAudio(p, Snd("m", 30), 0, 4, out _);
            var (cut, offset) = TimelineMath.From(p, 12);   // in clip b (10-16) on its own
            double zero = 12 - offset;
            Assert.Equal(11 - zero, cut.Titles[0].Start, 6);
            Assert.Equal(0, cut.Audio[0].Start);
            Assert.Equal(zero - 4, cut.Audio[0].In, 6);
        }

        [Fact]
        public void History_undoes_and_redoes()
        {
            var h = new ProjectHistory();
            var p0 = VideoProject.Empty("t");
            var p1 = TimelineEdit.AddTitle(p0, "x", 0, 1, out _);
            h.Push(p0);
            Assert.Same(p0, h.Undo(p1));
            Assert.Same(p1, h.Redo(p0));
            Assert.False(h.CanRedo);
        }

        [Theory]
        [InlineData("75", 75)]
        [InlineData("1:15", 75)]
        [InlineData("1:15.5", 75.5)]
        [InlineData("0:01:15,25", 75.25)]
        public void TimeText_reads(string text, double seconds)
        {
            Assert.True(TimeText.TryParse(text, out double v));
            Assert.Equal(seconds, v, 6);
        }

        [Theory]
        [InlineData("")]
        [InlineData("1:75")]
        [InlineData("-3")]
        [InlineData("a:b")]
        public void TimeText_refuses(string text) => Assert.False(TimeText.TryParse(text, out _));

        [Fact]
        public void TimeText_formats() => Assert.Equal("1:05.50", TimeText.Format(65.5));

        [Fact]
        public void Project_file_round_trips_and_is_sanitized()
        {
            var p = Three(out _, out string b, out _);
            p = TimelineEdit.SetTransition(p, b, TransitionKind.WipeLeft, 1.5);
            p = TimelineEdit.AddTitle(p, "Hola \"mundo\"\nline 2", 1, 3, out _);
            p = TimelineEdit.AddAudio(p, Snd("m", 30), 1, 2, out _);
            Assert.True(ProjectFiles.TryRead(ProjectFiles.ToJson(p), out var back, out _));
            Assert.Equal(ProjectFiles.ToJson(p), ProjectFiles.ToJson(back));

            Assert.False(ProjectFiles.TryRead("{ nope", out _, out _));
            string bad = ProjectFiles.ToJson(p).Replace("\"Volume\": 1", "\"Volume\": 99");
            Assert.True(ProjectFiles.TryRead(bad, out var clamped, out _));
            Assert.All(clamped.Video, v => Assert.True(v.Volume <= 4));
        }

        [Fact]
        public void Export_size_keeps_the_shape()
        {
            Assert.Equal(new VideoProjectFrame(1280, 720, 30), ProjectFiles.ExportFrame(new VideoProjectFrame(1920, 1080, 30), ExportSize.P720));
            Assert.Equal(new VideoProjectFrame(720, 1280, 30), ProjectFiles.ExportFrame(new VideoProjectFrame(1080, 1920, 30), ExportSize.P720));
        }

        [Fact]
        public void Filter_values_are_escaped_for_both_levels()
        {
            Assert.Equal("'C\\:/Windows/Fonts/arial.ttf'", RenderPlanner.Value("C:\\Windows\\Fonts\\arial.ttf"));
            Assert.Equal("'it'\\''s'", RenderPlanner.Quote("it's"));
            Assert.Equal("0xFF8800", RenderPlanner.Color("#ff8800"));
            Assert.Equal("0xFFFFFF", RenderPlanner.Color("nope"));
        }

        [Fact]
        public void Title_lines_are_split_and_cleaned()
        {
            Assert.Equal(new[] { "a", "b c", "", "d" }, RenderPlanner.TitleLines("a\r\nb\tc\n\nd\n"));
            Assert.True(RenderPlanner.NeedsCjkFont("hello 日本"));
            Assert.True(RenderPlanner.NeedsCjkFont("안녕"));
            Assert.False(RenderPlanner.NeedsCjkFont("Línea — ñ ü"));
            var r = new RenderRequest(VideoProject.Empty("t"), VideoProjectFrame.Default, RenderTarget.Frame, "o.jpg", "latin.ttf", "w", CjkFontFile: "cjk.ttc", KoreanFontFile: "ko.ttf");
            Assert.Equal("ko.ttf", RenderPlanner.FontForLine("안녕", r));
            Assert.Equal("cjk.ttc", RenderPlanner.FontForLine("日本", r));
            Assert.Equal("latin.ttf", RenderPlanner.FontForLine("hi", r));
        }

        [Fact]
        public void Plan_uses_xfade_for_transitions_and_concat_otherwise()
        {
            var p = Three(out _, out string b, out _);
            p = TimelineEdit.SetTransition(p, b, TransitionKind.SlideLeft, 1);
            var plan = RenderPlanner.Build(new RenderRequest(p, VideoProjectFrame.Default, RenderTarget.Export, "out.mp4", "C:\\f.ttf", "C:\\work"));
            Assert.Contains("xfade=transition=slideleft:duration=1:offset=9", plan.FilterScript);
            Assert.Contains("concat=n=2:v=1:a=0", plan.FilterScript);
            Assert.Equal(19, plan.OutputSeconds, 6);
            Assert.Equal(3, plan.Args.Count(a => a == "-i"));
        }
    }

    /// <summary>Runs the real bundled ffmpeg on a tiny project: export, a preview chunk and a still frame.</summary>
    public class VideoEditorRenderTests
    {
        private static string? Find(string name)
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                string exe = Path.Combine(dir.FullName, "Smart Tools.WPF", "Engines", "FFMPEG", name);
                if (File.Exists(exe)) return exe;
            }
            return null;
        }

        private static (int Code, string Out, string Err) Run(string exe, IEnumerable<string> args)
        {
            var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEndAsync();
            string e = p.StandardError.ReadToEnd();
            p.WaitForExit();
            return (p.ExitCode, o.Result, e);
        }

        private static MediaFileInfo Probe(string ffprobe, string path)
        {
            var r = Run(ffprobe, new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", path });
            Assert.Equal(0, r.Code);
            return ProjectFiles.ParseProbe(path, r.Out)!;
        }

        [Fact]
        public void A_project_with_a_transition_a_title_and_music_renders()
        {
            string? ffmpeg = Find("ffmpeg.exe"), ffprobe = Find("ffprobe.exe");
            string font = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts", "arial.ttf");
            if (ffmpeg == null || ffprobe == null || !File.Exists(font)) return;

            string dir = Path.Combine(Path.GetTempPath(), "st-videoeditor-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string a = Path.Combine(dir, "a b's.mp4"), b = Path.Combine(dir, "b.mp4"), m = Path.Combine(dir, "music.m4a");
                Assert.Equal(0, Run(ffmpeg, new[] { "-y", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc=size=320x240:rate=25:duration=2", "-f", "lavfi", "-i", "sine=frequency=440:duration=2", "-shortest", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", a }).Code);
                Assert.Equal(0, Run(ffmpeg, new[] { "-y", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=240x320:rate=30:duration=3", "-c:v", "libx264", "-pix_fmt", "yuv420p", b }).Code);   // no sound, portrait
                Assert.Equal(0, Run(ffmpeg, new[] { "-y", "-loglevel", "error", "-f", "lavfi", "-i", "sine=frequency=660:duration=4", "-c:a", "aac", m }).Code);

                var p = VideoProject.Empty("test") with { Frame = new VideoProjectFrame(320, 240, 25) };
                p = TimelineEdit.AddVideo(p, Probe(ffprobe, a), 9, out _);
                p = TimelineEdit.AddVideo(p, Probe(ffprobe, b), 9, out string bid);
                p = TimelineEdit.SetTransition(p, bid, TransitionKind.Fade, 0.5);
                p = TimelineEdit.AddTitle(p, "Hello: it's 50% \"done\"\nsecond line", 0.5, 2, out _);
                p = TimelineEdit.AddAudio(p, Probe(ffprobe, m), 0, 1, out _);
                Assert.Equal(5, TimelineMath.Length(p), 6);   // 2 + 3 - 0.5 = 4.5 video, music 1..5

                // Export
                string work = Path.Combine(dir, "work"); Directory.CreateDirectory(work);
                string outFile = Path.Combine(dir, "out.mp4");
                var plan = RenderPlanner.Build(new RenderRequest(p, p.Frame!, RenderTarget.Export, outFile, font, work,
                    VideoCodecArgs: ProjectFiles.SoftwareVideoArgs(ExportFormat.Mp4, ExportQuality.Small), AudioCodecArgs: ProjectFiles.AudioArgs(ExportFormat.Mp4, ExportQuality.Small)));
                File.WriteAllText(plan.ScriptPath, plan.FilterScript);
                foreach (var t in plan.TextFiles) File.WriteAllText(t.Key, t.Value);
                var run = Run(ffmpeg, plan.Args);
                Assert.True(run.Code == 0, run.Err + "\n" + plan.FilterScript);
                var result = Probe(ffprobe, outFile);
                Assert.True(result.HasVideo && result.HasAudio);
                Assert.Equal(5, result.Seconds, 1);
                Assert.Equal((320, 240), (result.Width, result.Height));

                // Preview chunk from inside the transition (1.7 s), 2 seconds long
                var (cut, offset) = TimelineMath.From(p, 1.7);
                string chunk = Path.Combine(dir, "chunk.mp4");
                var cplan = RenderPlanner.Build(new RenderRequest(cut, TimelineMath.PreviewFrame(p.Frame!), RenderTarget.PreviewChunk, chunk, font, work, offset, 2));
                File.WriteAllText(cplan.ScriptPath, cplan.FilterScript);
                foreach (var t in cplan.TextFiles) File.WriteAllText(t.Key, t.Value);
                run = Run(ffmpeg, cplan.Args);
                Assert.True(run.Code == 0, run.Err + "\n" + cplan.FilterScript);
                Assert.Equal(2, Probe(ffprobe, chunk).Seconds, 1);

                // Still frame after the video track ended (black + music + no title)
                var (cut2, offset2) = TimelineMath.From(p, 4.8);
                string jpg = Path.Combine(dir, "frame.jpg");
                var fplan = RenderPlanner.Build(new RenderRequest(cut2, TimelineMath.PreviewFrame(p.Frame!), RenderTarget.Frame, jpg, font, work, offset2, 0.05));
                File.WriteAllText(fplan.ScriptPath, fplan.FilterScript);
                run = Run(ffmpeg, fplan.Args);
                Assert.True(run.Code == 0, run.Err + "\n" + fplan.FilterScript);
                Assert.True(new FileInfo(jpg).Length > 0);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }
    }
}
