using Smart_Tools.WPF.Models;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Music Studio: new projects, the .stsong format, and reading and writing .mid files. No WPF, no audio.</summary>
    public static class MusicStudioFiles
    {
        public static StudioProject NewProject()
        {
            var p = new StudioProject();
            void Drum(string name, int key) => p.Channels.Add(new StudioChannel { Name = name, Kind = StudioChannelKind.Drums, Key = key });
            Drum("Kick", 36);
            Drum("Snare", 38);
            Drum("Clap", 39);
            Drum("Hi-hat", 42);
            p.Channels.Add(new StudioChannel { Name = "Bass", Program = 33, Key = 36 });
            p.Channels.Add(new StudioChannel { Name = "Piano", Program = 0, Key = 60 });
            p.Patterns.Add(new StudioPattern { Name = "Pattern 1" });
            return p;
        }

        public static string ToJson(StudioProject project) => JsonSerializer.Serialize(project);

        /// <summary>Reads a project and makes it safe to use (ranges, missing lists, at least one pattern). Throws InvalidDataException when it is not one.</summary>
        public static StudioProject FromJson(string json)
        {
            StudioProject? p;
            try { p = JsonSerializer.Deserialize<StudioProject>(json); }
            catch (JsonException ex) { throw new InvalidDataException(ex.Message); }
            if (p?.Channels == null || p.Patterns == null || p.Clips == null || p.Channels.Contains(null!) || p.Patterns.Contains(null!) || p.Clips.Contains(null!))
                throw new InvalidDataException("Not a Music Studio project.");
            p.Bpm = double.IsFinite(p.Bpm) ? Math.Clamp(p.Bpm, 20, 400) : 120;
            foreach (var c in p.Channels)
            {
                c.Id ??= Guid.NewGuid().ToString("N");
                c.Name ??= "";
                c.SamplePath ??= "";
                c.Program = Math.Clamp(c.Program, 0, 127);
                c.Key = Math.Clamp(c.Key, 0, 127);
            }
            if (p.Patterns.Count == 0) p.Patterns.Add(new StudioPattern { Name = "Pattern 1" });
            foreach (var pat in p.Patterns)
            {
                pat.Name ??= "";
                pat.Bars = Math.Clamp(pat.Bars, 1, StudioProject.MaxBars);
                pat.Notes ??= new();
                pat.Notes.RemoveAll(n => n == null || n.Key is < 0 or > 127 || n.Start < 0 || n.Start >= pat.Bars * StudioProject.Bar);
                foreach (var n in pat.Notes)
                {
                    n.Length = Math.Clamp(n.Length, 1, pat.Bars * StudioProject.Bar);
                    n.Velocity = Math.Clamp(n.Velocity, 1, 127);
                }
            }
            p.Clips.RemoveAll(c => c.Bar < 0 || c.Bar > StudioProject.MaxBars || c.Lane < 0 || p.Patterns.All(x => x.Id != c.Pattern));
            return p;
        }

        public static StudioProject ImportMidi(string path)
        {
            var song = MidiPlayAlongManager.ReadSong(path);
            double bpm = Math.Clamp(song.FirstBpm, 20, 400);
            // Through milliseconds, so a file whose tempo changes keeps its real timing at the project's single tempo.
            int ToTick(long tick) => (int)Math.Round(MidiPlayAlongManager.TickToMs(song, tick) * bpm * StudioProject.Ppq / 60000.0);

            var p = new StudioProject { Bpm = bpm };
            var channels = new Dictionary<(int Track, int Ch), StudioChannel>();
            var programs = new int[16];
            var open = new Dictionary<(int Track, int Ch, int Key), Stack<(int Start, int Velocity)>>();
            var notes = new List<StudioNote>();
            foreach (var e in song.Events)
            {
                int kind = e.Status & 0xF0, ch = e.Status & 0x0F;
                if (kind == 0xC0) { programs[ch] = e.Data1 & 127; continue; }
                if (kind != 0x90 && kind != 0x80) continue;
                var id = (e.Track, ch, (int)e.Data1);
                if (kind == 0x90 && e.Data2 > 0)
                {
                    if (!open.TryGetValue(id, out var stack)) open[id] = stack = new();
                    stack.Push((ToTick(e.Tick), e.Data2));
                    if (!channels.ContainsKey((e.Track, ch)))
                    {
                        bool drums = ch == 9;
                        string name = drums ? "Drums" : MidiInstrumentCatalog.All.FirstOrDefault(i => !i.IsDrumKit && i.Program == programs[ch])?.Name ?? $"Track {channels.Count + 1}";
                        var c = new StudioChannel { Name = name, Kind = drums ? StudioChannelKind.Drums : StudioChannelKind.Instrument, Program = drums ? 0 : programs[ch], Key = drums ? 36 : 60 };
                        channels[(e.Track, ch)] = c;
                        p.Channels.Add(c);
                    }
                }
                else if (open.TryGetValue(id, out var stack) && stack.Count > 0)
                {
                    var (start, velocity) = stack.Pop();
                    notes.Add(new StudioNote { Channel = channels[(e.Track, ch)].Id, Key = e.Data1, Start = start, Length = Math.Max(1, ToTick(e.Tick) - start), Velocity = velocity });
                }
            }
            if (notes.Count == 0) throw new InvalidDataException("The file has no notes.");
            int end = notes.Max(n => n.Start + n.Length);
            int bars = Math.Clamp((end + StudioProject.Bar - 1) / StudioProject.Bar, 1, StudioProject.MaxBars);
            notes.RemoveAll(n => n.Start >= bars * StudioProject.Bar);
            var pattern = new StudioPattern { Name = Path.GetFileNameWithoutExtension(path), Bars = bars, Notes = notes.OrderBy(n => n.Start).ToList() };
            p.Patterns.Add(pattern);
            p.Clips.Add(new StudioClip { Pattern = pattern.Id });
            return p;
        }

        /// <summary>A format 1 .mid of the song (or of one pattern when the song is empty). Sample channels have no notes a .mid can carry and are left out.</summary>
        public static byte[] BuildMidi(StudioProject p, StudioPattern fallback)
        {
            var placed = p.Clips.Count > 0
                ? p.Clips.Select(c => (Pattern: p.Patterns.First(x => x.Id == c.Pattern), Offset: c.Bar * StudioProject.Bar)).ToList()
                : new List<(StudioPattern Pattern, int Offset)> { (fallback, 0) };

            var tracks = new List<byte[]>();
            int micros = (int)Math.Round(60_000_000 / p.Bpm);
            tracks.Add(new byte[] { 0, 0xFF, 0x51, 3, (byte)(micros >> 16), (byte)(micros >> 8), (byte)micros, 0, 0xFF, 0x2F, 0 });

            int next = 0;
            foreach (var c in p.Channels.Where(c => c.Kind != StudioChannelKind.Sample))
            {
                var events = new List<(int Tick, int Order, byte[] Data)>();
                int ch = c.Kind == StudioChannelKind.Drums ? 9 : next % 15;
                if (c.Kind == StudioChannelKind.Instrument && ch >= 9) ch++;
                foreach (var (pattern, offset) in placed)
                    foreach (var n in pattern.Notes.Where(n => n.Channel == c.Id))
                    {
                        events.Add((offset + n.Start, 1, new[] { (byte)(0x90 | ch), (byte)n.Key, (byte)n.Velocity }));
                        events.Add((offset + n.Start + n.Length, 0, new[] { (byte)(0x80 | ch), (byte)n.Key, (byte)0 }));
                    }
                if (events.Count == 0) continue;
                if (c.Kind == StudioChannelKind.Instrument) next++;

                var t = new List<byte>();
                byte[] name = Encoding.ASCII.GetBytes(new string(c.Name.Select(x => x < 128 ? x : '?').ToArray()));
                t.AddRange(new byte[] { 0, 0xFF, 0x03 });
                t.AddRange(MidiInstrumentsManager.VariableLength(name.Length));
                t.AddRange(name);
                if (c.Kind == StudioChannelKind.Instrument) t.AddRange(new byte[] { 0, (byte)(0xC0 | ch), (byte)c.Program });
                int last = 0;
                foreach (var e in events.OrderBy(e => e.Tick).ThenBy(e => e.Order))
                {
                    t.AddRange(MidiInstrumentsManager.VariableLength(e.Tick - last));
                    t.AddRange(e.Data);
                    last = e.Tick;
                }
                t.AddRange(new byte[] { 0, 0xFF, 0x2F, 0 });
                tracks.Add(t.ToArray());
            }

            var file = new List<byte>();
            void Big(int value, int bytes) { for (int i = bytes - 1; i >= 0; i--) file.Add((byte)(value >> (8 * i))); }
            file.AddRange("MThd"u8.ToArray());
            Big(6, 4); Big(1, 2); Big(tracks.Count, 2); Big(StudioProject.Ppq, 2);
            foreach (var t in tracks)
            {
                file.AddRange("MTrk"u8.ToArray());
                Big(t.Length, 4);
                file.AddRange(t);
            }
            return file.ToArray();
        }
    }
}
