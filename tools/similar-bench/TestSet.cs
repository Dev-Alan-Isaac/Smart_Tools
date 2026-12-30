using MeltySynth;
using System.Diagnostics;
using System.Globalization;

/// <summary>Makes the files. Everything is generated from fixed seeds, so two runs make the same set.</summary>
internal sealed class TestSet(string bin, string root, int shift)
{
    private const int Rate = 44100;
    private readonly string _ffmpeg = bin + @"Engines\FFMPEG\ffmpeg.exe";
    private readonly SoundFont _font = new(bin + @"Engines\SoundFont\GeneralUser-GS.sf2");
    private readonly List<string[]> _jobs = [];
    private string _temp = "";

    public void Make(List<string> kinds)
    {
        _temp = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
        foreach (string kind in kinds)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, kind)).FullName;
            if (kind == "audio") Audio(folder);
            if (kind == "video") Video(folder);
            if (kind == "image") Images(folder);
            if (kind == "library") Library(folder);
            Drain();
        }
        Directory.Delete(_temp, true);
    }

    // ---- ffmpeg ------------------------------------------------------------------------------------------------
    private void Job(params string[] args) => _jobs.Add(args);

    private void Drain()
    {
        Parallel.ForEach(_jobs, new ParallelOptions { MaxDegreeOfParallelism = 6 }, job =>
        {
            var info = new ProcessStartInfo(_ffmpeg) { RedirectStandardError = true, UseShellExecute = false };
            foreach (string a in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-y" }.Concat(job)) info.ArgumentList.Add(a);
            using var p = Process.Start(info)!;
            string error = p.StandardError.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0) Console.WriteLine($"ffmpeg failed for {job[^1]}: {error}");
        });
        _jobs.Clear();
    }

    private static string N(double v) => v.ToString(CultureInfo.InvariantCulture);

    // ---- music -------------------------------------------------------------------------------------------------
    /// <summary>A song: <paramref name="tune"/> picks chords and melody, <paramref name="drums"/> the drum loop and tempo, <paramref name="sound"/> the instruments.</summary>
    private float[] Song(int tune, int drums, int sound, double seconds)
    {
        var synth = new Synthesizer(_font, new SynthesizerSettings(Rate));
        var t = new Random(tune + shift);
        var d = new Random(drums + shift);
        var s = new Random(sound + shift);
        int[] programs = [s.Next(0, 8), s.Next(24, 32), s.Next(32, 40), s.Next(48, 56), s.Next(56, 80)];
        for (int c = 0; c < programs.Length; c++) synth.ProcessMidiMessage(c, 0xC0, programs[c], 0);

        double step = 60.0 / d.Next(85, 145) / 4;
        bool[,] beat = new bool[3, 16];
        for (int i = 0; i < 16; i++) (beat[0, i], beat[1, i], beat[2, i]) = (i % 8 == 0 || d.Next(6) == 0, i % 8 == 4 || d.Next(12) == 0, i % 2 == 0 || d.Next(4) == 0);
        int key = t.Next(48, 60);
        int[] scale = t.Next(2) == 0 ? [0, 2, 4, 5, 7, 9, 11] : [0, 2, 3, 5, 7, 8, 10];
        int Pitch(int degree) => key + 12 * (int)Math.Floor(degree / 7.0) + scale[((degree % 7) + 7) % 7];

        int length = (int)(seconds * Rate);
        var left = new float[length];
        var right = new float[length];
        int[] chords = Enumerable.Range(0, 8).Select(_ => t.Next(0, 7)).ToArray();
        int melody = 7;
        for (int n = 0, at = 0; at < length; n++)
        {
            int slot = n % 16;
            if (n % 128 == 0 && n > 0) chords = Enumerable.Range(0, 8).Select(_ => t.Next(0, 7)).ToArray();   // a new part
            int chord = chords[n / 16 % 8];
            if (slot == 0)
            {
                synth.NoteOffAll(false);
                foreach (int third in new[] { 0, 2, 4 }) { synth.NoteOn(0, Pitch(chord + third), 70); synth.NoteOn(3, Pitch(chord + third), 55); }
            }
            if (slot % 4 == 0) { synth.NoteOff(2, Pitch(chord) - 12); synth.NoteOn(2, Pitch(chord) - 12, 95); }
            if (slot % 2 == 0 && t.Next(3) > 0) synth.NoteOn(1, Pitch(chord + t.Next(5)), 60);
            if (slot % 2 == 0 && t.Next(3) > 0)
            {
                synth.NoteOff(4, Pitch(melody));
                melody = Math.Clamp(melody + t.Next(-3, 4), 2, 14);
                synth.NoteOn(4, Pitch(melody), 90);
            }
            for (int k = 0; k < 3; k++) if (beat[k, slot]) synth.NoteOn(9, new[] { 36, 38, 42 }[k], k == 2 ? 60 : 100);
            int count = Math.Min((int)((n + 1) * step * Rate) - (int)(n * step * Rate), length - at);
            synth.Render(left.AsSpan(at, count), right.AsSpan(at, count));
            at += count;
        }
        return left.Zip(right, (l, r) => (l + r) * 0.4f).ToArray();
    }

    private string Wav(string name, float[] samples)
    {
        string path = Path.Combine(_temp, name + ".wav");
        using var w = new BinaryWriter(File.Create(path));
        int bytes = samples.Length * 2;
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(bytes);
        foreach (float f in samples) w.Write((short)(Math.Clamp(f, -1, 1) * 32767));
        return path;
    }

    private void Audio(string to)
    {
        var songs = new float[8][];
        // 6 and 7 are lookalikes: 6 has the tune of 0 played by other instruments, 7 the very drum loop of 1 under another tune.
        Parallel.For(0, 8, i => songs[i] = i switch { 6 => Song(100, 900, 7777, 75), 7 => Song(888, 201, 301, 75), _ => Song(100 + i, 200 + i, 300 + i, 60 + i * 6) });
        for (int i = 0; i < 8; i++)
        {
            string s = Wav($"song{i}", songs[i]), o = Path.Combine(to, $"song{i}~");
            Job("-i", s, "-b:a", "192k", o + "original.mp3");
            if (i >= 4) continue;
            Job("-i", s, "-b:a", "32k", "-ac", "1", o + "mp3-32k.mp3");
            Job("-i", s, "-b:a", "128k", o + "aac.m4a");
            Job("-i", s, "-b:a", "48k", o + "opus.opus");
            Job("-ss", "6", "-i", s, "-af", "volume=-14dB", "-b:a", "128k", o + "start-cut-quiet.mp3");
            Job("-i", s, "-af", "bass=g=8,treble=g=-6", "-b:a", "128k", o + "equalizer.mp3");
            Job("-i", s, "-f", "lavfi", "-i", "anoisesrc=a=0.03:c=pink:r=44100", "-filter_complex", "[0][1]amix=2:duration=first:normalize=0", "-b:a", "128k", o + "noise.mp3");
            Job("-i", s, "-af", "atempo=1.04", o + "tempo-1.04.mp3");
            Job("-i", s, "-af", "atempo=1.25", o + "tempo-1.25.mp3");
            Job("-i", s, "-af", "atempo=0.8", o + "tempo-0.8.mp3");
            Job("-i", s, "-af", "asetrate=44100*1.04,aresample=44100", o + "faster-and-higher-1.04.mp3");
            Job("-i", s, "-af", "asetrate=44100*1.25,aresample=44100", o + "nightcore-1.25.mp3");
        }

        // A half-hour mix and pieces of it.
        var parts = new float[10][];
        Parallel.For(0, 10, i => parts[i] = Song(500 + i, 600 + i, 700 + i, 180));
        string mix = Wav("mix", parts.SelectMany(p => p).ToArray()), m = Path.Combine(to, "mix~");
        Job("-i", mix, "-b:a", "128k", m + "original.mp3");
        foreach (var (at, name, filter) in new[]
        {
            (130, "clip-15s", "anull"), (700, "clip-20s-quiet", "volume=-10dB"), (1000, "clip-20s-tempo-1.25", "atempo=1.25"),
            (1300, "clip-20s-nightcore-1.25", "asetrate=44100*1.25,aresample=44100"), (1605, "clip-20s-tempo-1.04", "atempo=1.04"),
        })
            Job("-ss", N(at), "-t", name.Contains("15s") ? "15" : "20", "-i", mix, "-af", filter, "-b:a", "96k", $"{m}{name}-at-{at}.mp3");
    }

    // ---- video -------------------------------------------------------------------------------------------------
    private static string[] Pictures() => Directory.GetFiles(@"C:\Windows\Web", "*.jpg", SearchOption.AllDirectories)
        .Where(p => !p.Contains("touchkeyboard") && !p.Contains("4K")).Order().ToArray();

    /// <summary>Scenes of 2 to 5 seconds, each a slow move over part of a picture, with a song under them.</summary>
    private string Film(string name, int seed, double seconds, string? intro = null)
    {
        seed += shift;
        var r = new Random(seed);
        var pictures = Pictures();
        var scenes = new List<string>();
        for (double t = 0; t < seconds;)
        {
            double length = Math.Min(seconds - t, 2 + r.NextDouble() * 3);
            if (length < 0.5) break;
            string file = Path.Combine(_temp, $"{name}-{scenes.Count}.mp4");
            double zoom = 1.3 + r.NextDouble() * 1.5, x0 = r.NextDouble(), x1 = r.NextDouble(), y0 = r.NextDouble(), y1 = r.NextDouble();
            Job("-i", pictures[r.Next(pictures.Length)], "-vf",
                $"scale={(int)(640 * zoom)}:{(int)(360 * zoom)}:force_original_aspect_ratio=increase,format=yuv420p,loop=-1:1:0,setpts=N/30/TB,crop=640:360:(iw-640)*({N(x0)}+({N(x1 - x0)})*t/{N(length)}):(ih-360)*({N(y0)}+({N(y1 - y0)})*t/{N(length)}),hue=h={r.Next(-40, 40)},format=yuv420p",
                "-t", N(length), "-r", "30", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "20", file);
            scenes.Add(file);
            t += length;
        }
        Drain();
        if (intro != null) scenes.Insert(0, intro);
        string list = Path.Combine(_temp, name + ".txt"), film = Path.Combine(_temp, name + ".mkv");
        File.WriteAllLines(list, scenes.Select(s => $"file '{s.Replace('\\', '/')}'"));
        string song = Wav(name, Song(seed * 7, seed * 11, seed * 13, seconds + 10));
        Job("-f", "concat", "-safe", "0", "-i", list, "-i", song, "-shortest", "-c:v", "copy", "-c:a", "flac", film);
        Drain();
        return film;
    }

    private void Video(string to)
    {
        string other = Wav("other", Song(4321, 4322, 4323, 120));
        string[] x264 = ["-c:v", "libx264", "-preset", "veryfast"];
        for (int i = 0; i < 3; i++)
        {
            string f = Film($"film{i}", 40 + i, 45), o = Path.Combine(to, $"film{i}~");
            void Copy(string what, params string[] args) => Job([.. new[] { "-i", f }, .. args, o + what]);
            Copy("original.mp4", [.. x264, "-crf", "21"]);
            Copy("small.mp4", ["-vf", "scale=320:-2", .. x264, "-crf", "34", "-b:a", "48k"]);
            Copy("hevc-24fps.mkv", ["-r", "24", "-c:v", "libx265", "-preset", "ultrafast", "-crf", "30", "-x265-params", "log-level=error"]);
            Copy("start-cut.mp4", ["-ss", "7", .. x264]);
            Copy("mirrored-muted.mp4", ["-vf", "hflip", "-an", .. x264]);
            Copy("cropped-muted.mp4", ["-vf", "crop=iw*0.8:ih*0.8", "-an", .. x264]);
            Copy("black-bars-muted.mp4", ["-vf", "pad=iw:ih*1.33:0:(oh-ih)/2,scale=480:-2", "-an", .. x264]);
            Copy("logo-muted.mp4", ["-vf", "drawbox=x=10:y=10:w=170:h=70:color=red:t=fill,drawbox=x=100:y=310:w=440:h=40:color=black:t=fill", "-an", .. x264]);
            Job(["-i", f, "-i", other, "-map", "0:v", "-map", "1:a", "-shortest", .. x264, o + "other-music.mp4"]);
            Copy("speed-1.04.mp4", ["-vf", "setpts=PTS/1.04", "-af", "atempo=1.04", .. x264]);
            Copy("speed-1.25-muted.mp4", ["-vf", "setpts=PTS/1.25", "-an", .. x264]);
            Copy("recut-muted.mp4", ["-filter_complex", "[0:v]split[a][b];[a]trim=25,setpts=PTS-STARTPTS[x];[b]trim=0:25,setpts=PTS-STARTPTS[y];[x][y]concat", "-an", .. x264]);
        }

        // Two episodes that only share their opening: not copies.
        string intro = Path.Combine(_temp, "intro.mp4");
        Job("-i", Film("introfilm", 77, 6), "-an", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "20", intro);
        Drain();
        for (int i = 0; i < 2; i++) Job(["-i", Film($"episode{i}", 80 + i, 34, intro), .. x264, Path.Combine(to, $"episode{i}~original.mp4")]);

        // Eight minutes, and pieces of it.
        string whole = Film("long", 99, 480), l = Path.Combine(to, "long~");
        Job(["-i", whole, .. x264, "-crf", "23", l + "original.mp4"]);
        foreach (var (at, name, args) in new (int, string, string[])[]
        {
            (100, "clip-15s", ["-t", "15"]), (200, "clip-20s-muted", ["-t", "20", "-an"]), (290, "clip-20s-small-muted", ["-t", "20", "-an", "-vf", "scale=240:-2"]),
            (380, "clip-20s-speed-1.25-muted", ["-t", "16", "-an", "-vf", "setpts=PTS/1.25"]), (420, "clip-20s-cropped-muted", ["-t", "20", "-an", "-vf", "crop=iw*0.8:ih*0.8"]),
            (330, "clip-20s-vertical-muted", ["-t", "20", "-an", "-vf", "crop=ih*9/16:ih"]), (250, "clip-20s-mirrored-muted", ["-t", "20", "-an", "-vf", "hflip"]),
            (140, "clip-20s-speed-1.25", ["-t", "16", "-vf", "setpts=PTS/1.25", "-af", "atempo=1.25"]),
        })
            Job([.. new[] { "-ss", N(at), "-i", whole }, .. args, .. x264, "-crf", "28", $"{l}{name}-at-{at}.mp4"]);
        Job(["-ss", "445", "-t", "20", "-i", whole, "-i", other, "-map", "0:v", "-map", "1:a", "-shortest", .. x264, l + "clip-20s-other-music-at-445.mp4"]);
    }

    /// <summary>Full HD videos of which most have no copy, as in a real library: shows what reading them costs.</summary>
    private void Library(string to)
    {
        string other = Wav("other", Song(4321, 4322, 4323, 60));
        (string Name, string[] Args)[] copies =
        [
            ("small.mp4", ["-vf", "scale=640:-2"]), ("start-cut.mp4", ["-ss", "5", "-vf", "scale=1280:-2"]), ("muted-start-cut.mp4", ["-ss", "5", "-an", "-vf", "scale=1280:-2"]),
            ("mirrored-muted.mp4", ["-an", "-vf", "hflip"]), ("cropped-muted.mp4", ["-an", "-vf", "crop=iw*0.8:ih*0.8,scale=1280:-2"]),
        ];
        for (int i = 0; i < 34; i++)
        {
            string f = Film($"library{i}", 5000 + i, 16 + i % 5 * 4), o = Path.Combine(to, $"library{i:00}~");
            Job("-i", f, "-vf", "scale=1920:1080,noise=alls=6:allf=t", "-c:v", "libx264", "-preset", "veryfast", "-crf", "24", o + "original.mp4");
            if (i < copies.Length) Job(["-i", f, .. copies[i].Args, "-c:v", "libx264", "-preset", "veryfast", "-r", "25", o + copies[i].Name]);
            else if (i == copies.Length) Job("-i", f, "-i", other, "-map", "0:v", "-map", "1:a", "-shortest", "-vf", "scale=1280:-2", "-c:v", "libx264", "-preset", "veryfast", o + "other-music.mp4");
            else if (i == copies.Length + 1) Job("-i", f, "-ss", "5", "-i", other, "-map", "0:v", "-map", "1:a", "-shortest", "-vf", "trim=5,setpts=PTS-STARTPTS,scale=1280:-2", "-c:v", "libx264", "-preset", "veryfast", o + "other-music-start-cut.mp4");
        }
    }

    // ---- pictures ----------------------------------------------------------------------------------------------
    private void Images(string to)
    {
        // The wallpapers are smooth; collages of their parts have the detail a photo has.
        var walls = Pictures();
        var pictures = walls.ToList();
        for (int i = 0; i < 10; i++)
        {
            var r = new Random(1000 + i + shift);
            string file = Path.Combine(_temp, $"collage{i}.jpg");
            var inputs = Enumerable.Range(0, 12).SelectMany(_ => new[] { "-i", walls[r.Next(walls.Length)] });
            string cells = string.Concat(Enumerable.Range(0, 12).Select(c => $"[{c}:v]scale=1920:-2,crop={200 + r.Next(600)}:{200 + r.Next(500)}:{r.Next(800)}:{r.Next(300)},scale=600:600,hue=h={r.Next(360)}[c{c}];"));
            string layout = string.Join('|', Enumerable.Range(0, 12).Select(c => $"{c % 4 * 600}_{c / 4 * 600}"));
            Job([.. inputs, "-filter_complex", $"{cells}{string.Concat(Enumerable.Range(0, 12).Select(c => $"[c{c}]"))}xstack=inputs=12:layout={layout}[o]", "-map", "[o]", "-frames:v", "1", "-q:v", "2", file]);
            pictures.Add(file);
        }
        Drain();
        for (int i = 0; i < pictures.Count; i++)
        {
            string p = pictures[i], o = Path.Combine(to, $"picture{i:00}~");
            Job("-i", p, "-vf", "scale=2400:-2", "-q:v", "2", o + "original.jpg");
            if (i % 2 == 1) continue;   // the others are only there to be mistaken for something
            foreach (var (name, filter) in new[]
            {
                ("small.jpg", "scale=300:-2"), ("format.png", "scale=1000:-2"), ("low-quality.jpg", "scale=1600:-2"), ("format.webp", "scale=1200:-2"),
                ("mirrored.jpg", "scale=1600:-2,hflip"), ("turned.jpg", "scale=1600:-2,transpose=1"), ("upside-down.jpg", "scale=1600:-2,hflip,vflip"),
                ("bright.jpg", "scale=1600:-2,eq=brightness=0.1:contrast=1.25"), ("grey.jpg", "scale=1600:-2,hue=s=0"), ("warm.jpg", "scale=1600:-2,colorbalance=rs=.25:bs=-.25"),
                ("border.jpg", "scale=1600:-2,pad=iw+160:ih+160:80:80:white"), ("logo.jpg", "scale=1600:-2,drawbox=x=iw*0.6:y=ih*0.75:w=iw*0.35:h=ih*0.18:color=white:t=fill"),
                ("cropped-85.jpg", "scale=1600:-2,crop=iw*0.85:ih*0.85"), ("cropped-60.jpg", "scale=1600:-2,crop=iw*0.6:ih*0.6:iw*0.1:ih*0.3"),
                ("tilted-4.jpg", "scale=1600:-2,rotate=4*PI/180,crop=iw*0.88:ih*0.88"), ("blurred.jpg", "scale=1600:-2,gblur=6"),
            })
                Job("-i", p, "-vf", filter, "-frames:v", "1", "-q:v", name.StartsWith("low") ? "24" : "4", o + name);
        }
        // Lookalikes: plain and nearly plain pictures, and pages of text.
        string[] plain = ["gradients=s=1200x800:c0=0x203050:c1=0x90b0d0:x0=0:y0=0:x1=0:y1=800:n=2", "gradients=s=1200x800:c0=0x305020:c1=0xd0b090:x0=0:y0=0:x1=0:y1=800:n=2", "color=0x808080:s=1200x800", "color=0x3060a0:s=1200x800"];
        for (int i = 0; i < plain.Length; i++) Job("-f", "lavfi", "-i", plain[i], "-frames:v", "1", Path.Combine(to, $"plain{i}~original.png"));
        for (int i = 0; i < 4; i++)
        {
            var r = new Random(i);
            string boxes = string.Join(',', Enumerable.Range(0, 24).SelectMany(row => Enumerable.Range(0, 9).Select(w => $"drawbox=x={80 + w * 85}:y={80 + row * 45}:w={20 + r.Next(60)}:h=16:color=black:t=fill")));
            Job("-f", "lavfi", "-i", "color=white:s=900x1200", "-vf", boxes, "-frames:v", "1", Path.Combine(to, $"page{i}~original.png"));
        }
    }
}
