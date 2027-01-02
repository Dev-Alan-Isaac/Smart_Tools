using System.Numerics;
using System.Collections.Concurrent;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// The same recording in two files. <paramref name="A"/> is the shorter one; <paramref name="Line"/> leads from its
    /// seconds to those of <paramref name="B"/>. <paramref name="Pitch"/> 1.25 = A sounds 1.25 times as high.
    /// </summary>
    public sealed record AudioMatch(int A, int B, double Similarity, TimeLine Line, double Pitch)
    {
        public bool OtherSpeed => Math.Abs(Line.Speed - 1) > 0.005 || Math.Abs(Pitch - 1) > 0.02;
    }

    /// <summary>
    /// Finds recordings that are the same, or a part of each other, among any number of <see cref="AudioSketch"/>es.
    /// Pairs of nearby peaks are the words looked up in an index in memory; words that agree on one time shift name
    /// the candidates, the line fit gives the exact shift and speed, and the peaks themselves decide.
    /// Files with no partner are tried again at other speeds, with and without the change of pitch that goes with it.
    /// </summary>
    public static class AudioMatcher
    {
        /// <summary>A second is the same when this share of its peaks is in the other file too. By chance it is about 5 %; a shared drum loop gives about 20.</summary>
        private const double SameShare = 0.32;
        /// <summary>A file at another speed is a version, not a copy: never shown as more alike than this.</summary>
        public const double OtherSpeedCap = 95;

        private const int Fan = 6;                       // partners per peak
        private const int ShortestGap = 2, LongestGap = 64;   // frames between the two
        private const double PitchStep = AudioSketch.UnitsPerOctave / 24, GapPitchStep = AudioSketch.UnitsPerOctave / 36;
        private const int GapPitches = 48;               // most steps up or down between the two
        private const double GapStep = 2;
        private const int Words = 128 * (2 * GapPitches + 1) * 32;

        private const int IndexLimit = 4_000_000;       // words in one index (4 bytes each); small enough that counting votes stays in the processor's own memory
        private const int MostWordsAsked = 2000, MostWordsAskedAtSpeed = 800, WordsToTrySpeed = 200;
        private const int SpeedSearchFrames = 60 * 31;   // a minute from the middle is enough to try a speed
        private const int CommonWord = 2000;             // in this many places: says nothing
        private const int MinVotes = 6;
        private const double MinVoteShare = 0.03;        // of the words asked: chance gives 1 to 3 %, the poorest real copies (other speed, noise) gave 9 %
        private const double PromisingShare = 0.05;       // the same for the few words that try a speed: chance weighs more there
        private const int BinFrames = 8;                 // a quarter of a second
        private const int Candidates = 24;
        private const double WorthComparing = 0.2;       // of the votes the best candidate got
        private const int Room = 60 * 31;                // looked at before and after where the votes point: a part may be cut out
        private const double LineTolerance = 0.1;
        private const int MinOnLine = 12;

        private static readonly double[] OtherSpeeds = [.. Enumerable.Range(1, 20).SelectMany(i => new[] { Math.Exp(i * 0.035), Math.Exp(-i * 0.035) })];

        // =================================================================
        //  Words
        // =================================================================

        /// <summary>A pair of peaks. The parts are kept unrounded, so a lookup can also try the word next door.</summary>
        private readonly record struct Pair(float Time, float Pitch, float GapPitch, float Gap)
        {
            public int Word => Join((int)Pitch, (int)GapPitch, (int)Gap);

            public static int Join(int pitch, int gapPitch, int gap) =>
                pitch is < 0 or > 127 || gapPitch is < 0 or > 2 * GapPitches || gap is < 0 or > 31 ? -1
                    : (pitch * (2 * GapPitches + 1) + gapPitch) * 32 + gap;
        }

        [ThreadStatic] private static List<Pair>? _pairs;

        /// <summary>
        /// The words of a sketch as if it had been played at another speed and pitch. The list is used again by the next
        /// call on the same thread: a new one of this size, 80 times a song, took longer than the search itself.
        /// </summary>
        private static List<Pair> PairsOf(AudioSketch s, double speed = 1, double pitch = 1, int from = 0, int to = int.MaxValue)
        {
            double shift = Math.Log2(pitch) * AudioSketch.UnitsPerOctave;
            int start = Array.BinarySearch(s.Times, from);
            if (start < 0) start = ~start; else while (start > 0 && s.Times[start - 1] == from) start--;
            var pairs = _pairs ??= [];
            pairs.Clear();
            for (int i = start; i < s.Times.Length && s.Times[i] <= to; i++)
            {
                double p = (s.Pitches[i] - shift) / PitchStep;
                if (p < 0) continue;
                for (int j = i + 1, partners = 0; j < s.Times.Length && partners < Fan; j++)
                {
                    double gap = (s.Times[j] - s.Times[i]) * speed;
                    if (gap < ShortestGap) continue;
                    if (gap >= LongestGap) break;
                    double gapPitch = (s.Pitches[j] - (double)s.Pitches[i]) / GapPitchStep;
                    if (Math.Abs(gapPitch) > GapPitches) continue;
                    partners++;
                    pairs.Add(new Pair((float)(s.Times[i] * speed), (float)p, (float)(gapPitch + GapPitches + 0.5), (float)(gap / GapStep)));
                }
            }
            return pairs;
        }

        /// <summary>The word itself and, for parts close to an edge, the one they would fall in with a slight change.</summary>
        private static int Around(in Pair p, Span<int> words)
        {
            int count = 0;
            Span<int> pitch = [(int)p.Pitch, Next(p.Pitch)], gapPitch = [(int)p.GapPitch, Next(p.GapPitch)], gap = [(int)p.Gap, Next(p.Gap)];
            for (int a = 0; a < 2; a++)
                for (int b = 0; b < 2; b++)
                    for (int c = 0; c < 2; c++)
                    {
                        if (a == 1 && pitch[1] == pitch[0] || b == 1 && gapPitch[1] == gapPitch[0] || c == 1 && gap[1] == gap[0]) continue;
                        int word = Pair.Join(pitch[a], gapPitch[b], gap[c]);
                        if (word >= 0) words[count++] = word;
                    }
            return count;

            static int Next(float v)
            {
                float part = v - (int)v;
                return part < 0.2f ? (int)v - 1 : part > 0.8f ? (int)v + 1 : (int)v;
            }
        }

        // =================================================================
        //  Index
        // =================================================================

        /// <summary>Every word of a batch of files with the places it is at. A place is a frame counted through all files, one after another.</summary>
        private sealed class Index
        {
            public readonly int First, Last;      // files, Last not included
            private readonly long[] _starts;
            private readonly int[] _from = new int[Words + 1];
            private readonly uint[] _places;
            public readonly int Bins;

            public Index(IReadOnlyList<AudioSketch?> all, int first, int last)
            {
                (First, Last) = (first, last);
                _starts = new long[last - first + 1];
                for (int i = first; i < last; i++) _starts[i - first + 1] = _starts[i - first] + (all[i] is { } s ? s.Times[^1] + 1 : 0);
                Bins = (int)(_starts[^1] / BinFrames) + 2;

                var counts = new int[Words];
                Parallel.For(first, last, i =>
                {
                    if (all[i] is not { } s) return;
                    foreach (var p in PairsOf(s)) if (p.Word is >= 0 and var w) Interlocked.Increment(ref counts[w]);
                });
                for (int w = 0; w < Words; w++) _from[w + 1] = _from[w] + counts[w];
                _places = new uint[_from[Words]];
                Parallel.For(first, last, i =>
                {
                    if (all[i] is not { } s) return;
                    long start = _starts[i - first];
                    foreach (var p in PairsOf(s))
                        if (p.Word is >= 0 and var w) _places[_from[w] + Interlocked.Decrement(ref counts[w])] = (uint)(start + (int)p.Time);
                });
            }

            public ReadOnlySpan<uint> Places(int word) => _places.AsSpan(_from[word], _from[word + 1] - _from[word]);

            public int FileAt(uint place)
            {
                int i = Array.BinarySearch(_starts, place);
                if (i < 0) return First + ~i - 1;
                while (i + 1 < _starts.Length && _starts[i + 1] == place) i++;   // files without sound take no room
                return First + i;
            }

            /// <summary>
            /// The files most words agree on, each at one time shift: added to <paramref name="best"/> when this beats what
            /// other speeds gave.
            /// </summary>
            public void Ask(int self, double speed, double pitch, List<Pair> asked, ushort[] votes, Dictionary<int, Hint> best)
            {
                if (asked.Count == 0) return;
                int needed = Math.Max(MinVotes, (int)Math.Ceiling(asked.Count * MinVoteShare));
                if (Count(asked, votes, needed))
                {
                    double back = asked[^1].Time;
                    Span<int> words = stackalloc int[8];
                    foreach (var p in asked)
                    {
                        int n = Around(p, words);
                        for (int k = 0; k < n; k++)
                        {
                            var places = Places(words[k]);
                            if (places.Length > CommonWord) continue;
                            foreach (uint place in places)
                            {
                                int bin = (int)((ulong)(place + (long)(back - p.Time)) / BinFrames), sum = Sum(votes, bin);
                                if (sum < needed) continue;
                                int file = FileAt(place);
                                if (file != self && (!best.TryGetValue(file, out var known) || sum > known.Votes))
                                    best[file] = new Hint(sum, (bin + 0.5) * BinFrames - back - _starts[file - First], speed, pitch);
                            }
                        }
                    }
                }
                Array.Clear(votes, 0, VoteRoom(asked[^1].Time));
            }

            /// <summary>Whether a few words already point at one place, other than where the file itself is.</summary>
            public bool Promising(List<Pair> asked, ushort[] votes)
            {
                if (asked.Count == 0) return false;
                bool any = Count(asked, votes, Math.Max(MinVotes, (int)Math.Ceiling(asked.Count * PromisingShare)));
                Array.Clear(votes, 0, VoteRoom(asked[^1].Time));
                return any;
            }

            /// <summary>Every place a word is at votes for a time shift. True when some shift gets <paramref name="needed"/>.</summary>
            private bool Count(List<Pair> asked, ushort[] votes, int needed)
            {
                double back = asked[^1].Time;   // shifts can be negative: the file asked about may start earlier
                Span<int> words = stackalloc int[8];
                foreach (var p in asked)
                {
                    int n = Around(p, words);
                    for (int k = 0; k < n; k++)
                    {
                        var places = Places(words[k]);
                        if (places.Length > CommonWord) continue;
                        long shift = (long)(back - p.Time);
                        foreach (uint place in places) votes[(int)((ulong)(place + shift) / BinFrames)]++;
                    }
                }

                // One of the two bins side by side must have half of it: eight and more are looked over at once.
                int room = VoteRoom(back);
                var half = new Vector<ushort>((ushort)((needed + 1) / 2));
                for (int i = 0; i < room; i += Vector<ushort>.Count)
                {
                    if (i + Vector<ushort>.Count <= room && !Vector.GreaterThanOrEqualAny(new Vector<ushort>(votes, i), half)) continue;
                    for (int bin = i; bin < Math.Min(room - 1, i + Vector<ushort>.Count); bin++)
                        if (Sum(votes, bin) >= needed) return true;
                }
                return false;
            }

            /// <summary>Two bins side by side: a shift may lie on the edge between them.</summary>
            private static int Sum(ushort[] votes, int bin) => votes[bin] + Math.Max(votes[bin + 1], bin > 0 ? votes[bin - 1] : (ushort)0);

            public int VoteRoom(double back) => Bins + (int)(back / BinFrames) + 3;
        }

        /// <summary>Where another file seems to have the same sound: its frame = frame here x <paramref name="Speed"/> + <paramref name="Shift"/>.</summary>
        private readonly record struct Hint(int Votes, double Shift, double Speed, double Pitch);

        // =================================================================
        //  Search
        // =================================================================

        /// <param name="threshold">0-100: the least alike two files may be. The number is the share of the shorter file that is in the longer.</param>
        /// <param name="onProgress">Files looked up, of how many.</param>
        /// <param name="alsoOtherSpeeds">Try files without a partner again at other speeds: by far the slowest part.</param>
        /// <param name="own">Files from this index on are only compared with those before it, and don't look for other speeds themselves.</param>
        public static List<AudioMatch> Find(IReadOnlyList<AudioSketch?> sketches, double threshold, Action<int, int>? onProgress = null, CancellationToken token = default, bool alsoOtherSpeeds = true, int own = int.MaxValue)
        {
            sketches = sketches.Select(s => s is { Times.Length: > 0 } ? s : null).ToList();   // a silent film has an empty one
            var found = new ConcurrentDictionary<(int, int), AudioMatch>();
            var partnered = new int[sketches.Count];
            var batches = Batches(sketches, own);
            int done = 0, total = batches.Count * sketches.Count * 2;
            var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };

            // Usual speed first, in every batch: only then is it known who has no partner.
            foreach (bool otherSpeeds in alsoOtherSpeeds ? new[] { false, true } : [false])
                foreach (var (first, last) in batches)
                {
                    var alone = Enumerable.Range(0, sketches.Count).Where(i => sketches[i] != null && (i < own || first < own && !otherSpeeds) && (!otherSpeeds || partnered[i] == 0)).ToArray();
                    done += sketches.Count - alone.Length;
                    if (alone.Length == 0) continue;
                    var index = new Index(sketches, first, last);
                    Parallel.ForEach(Partitioner.Create(alone, EnumerablePartitionerOptions.NoBuffering), options, () => Array.Empty<ushort>(), (i, _, votes) =>
                    {
                        var sketch = sketches[i]!;
                        double longest = sketch.Times[^1] * 2.1;
                        if (votes.Length < index.VoteRoom(longest)) votes = new ushort[index.VoteRoom(longest)];

                        var hints = new Dictionary<int, Hint>();
                        if (!otherSpeeds) index.Ask(i, 1, 1, Thin(PairsOf(sketch), MostWordsAsked), votes, hints);
                        else
                        {
                            int middle = sketch.Times[^1] / 2;
                            foreach (double speed in OtherSpeeds)
                                foreach (double pitch in new[] { 1, speed })
                                {
                                    token.ThrowIfCancellationRequested();
                                    var asked = Thin(PairsOf(sketch, speed, pitch, middle - SpeedSearchFrames / 2, middle + SpeedSearchFrames / 2), MostWordsAskedAtSpeed);
                                    if (index.Promising(Thin(asked, WordsToTrySpeed), votes)) index.Ask(i, speed, pitch, asked, votes, hints);
                                }
                        }

                        int most = hints.Count == 0 ? 0 : hints.Values.Max(h => h.Votes);
                        foreach (var (other, hint) in hints.Where(h => h.Value.Votes >= most * WorthComparing).OrderByDescending(h => h.Value.Votes).Take(Candidates))
                        {
                            token.ThrowIfCancellationRequested();
                            bool shorter = (sketch.Seconds, i).CompareTo((sketches[other]!.Seconds, other)) < 0;
                            var (a, b) = shorter ? (i, other) : (other, i);
                            if (found.TryGetValue((a, b), out var known) && known.Similarity >= OtherSpeedCap) continue;

                            double speed = shorter ? hint.Speed : 1 / hint.Speed, start = shorter ? hint.Shift : -hint.Shift / hint.Speed;
                            double length = sketches[a]!.Times[^1], room = Room + length / 4;
                            var match = Compare(a, b, sketches[a]!, sketches[b]!, speed, shorter ? hint.Pitch : 1 / hint.Pitch, (int)(start - room), (int)(start + length * speed + room));
                            if (match == null || match.Similarity < threshold) continue;
                            found.AddOrUpdate((a, b), match, (_, old) => old.Similarity >= match.Similarity ? old : match);
                            Volatile.Write(ref partnered[a], 1);
                            Volatile.Write(ref partnered[b], 1);
                        }
                        onProgress?.Invoke(Interlocked.Increment(ref done), total);
                        return votes;
                    }, _ => { });
                }
            return found.Values.OrderBy(m => m.A).ThenBy(m => m.B).ToList();
        }

        private static List<(int First, int Last)> Batches(IReadOnlyList<AudioSketch?> sketches, int own)
        {
            var batches = new List<(int, int)>();
            int first = 0;
            long words = 0;
            for (int i = 0; i < sketches.Count; i++)
            {
                long more = (sketches[i]?.Times.Length ?? 0) * (long)Fan;
                if (i == own || words > 0 && words + more > IndexLimit)
                {
                    if (words > 0) batches.Add((first, i));
                    (first, words) = (i, 0);
                }
                words += more;
            }
            if (words > 0) batches.Add((first, sketches.Count));
            return batches;
        }

        /// <summary>At most this many, taken evenly from start to end.</summary>
        private static List<Pair> Thin(List<Pair> pairs, int most) =>
            pairs.Count <= most ? pairs : Enumerable.Range(0, most).Select(i => pairs[(int)((long)i * pairs.Count / most)]).ToList();

        // =================================================================
        //  Two files
        // =================================================================

        /// <summary>The match of two files at the usual speed, or null.</summary>
        public static AudioMatch? Between(AudioSketch a, AudioSketch b)
        {
            if (a.Times.Length == 0 || b.Times.Length == 0) return null;
            return a.Seconds <= b.Seconds ? Compare(0, 1, a, b, 1, 1) : Compare(1, 0, b, a, 1, 1);
        }

        /// <summary>How much of <paramref name="a"/> (the shorter) is in <paramref name="b"/>, near the given speed and pitch. Null when nothing lines up.</summary>
        private static AudioMatch? Compare(int ia, int ib, AudioSketch a, AudioSketch b, double speed, double pitch, int from = 0, int to = int.MaxValue)
        {
            var places = new Dictionary<int, List<float>>();
            foreach (var p in PairsOf(a, speed, pitch))
                if (p.Word is >= 0 and var w) (places.TryGetValue(w, out var list) ? list : places[w] = []).Add((float)(p.Time / speed));

            var matches = new HashSet<TimeMatch>();
            Span<int> words = stackalloc int[8];
            foreach (var p in PairsOf(b, from: from, to: to))
            {
                int n = Around(p, words);
                for (int k = 0; k < n; k++)
                    if (places.TryGetValue(words[k], out var times) && times.Count < 200)
                        foreach (float t in times) matches.Add(new TimeMatch(Math.Round(t) / AudioSketch.FramesPerSecond, p.Time / AudioSketch.FramesPerSecond));
                if (matches.Count > 400_000) break;   // a loop repeated for hours
            }

            // A song with a part cut out lies on two lines.
            var lines = LineFit.Find(matches.ToList(), LineTolerance, MinOnLine, maxLines: 4, minSpeed: speed * 0.97, maxSpeed: speed * 1.03);
            if (lines.Count == 0) return null;
            if (pitch != 1) pitch = lines[0].Speed;   // played faster, not squeezed: both change together

            double share = SharedSeconds(a, b, lines, pitch);
            var match = new AudioMatch(ia, ib, Math.Round(100 * share), lines[0], pitch);
            return match.OtherSpeed ? match with { Similarity = Math.Min(match.Similarity, OtherSpeedCap) } : match;
        }

        /// <summary>The share of <paramref name="a"/>'s seconds (those with something to hear) whose peaks are in <paramref name="b"/>.</summary>
        private static double SharedSeconds(AudioSketch a, AudioSketch b, List<TimeLine> lines, double pitch)
        {
            const double Near = 2.2;              // frames
            const double Same = 0.045 * AudioSketch.UnitsPerOctave;   // half a semitone
            const int Span = 2;                   // seconds looked at together
            double shift = Math.Log2(pitch) * AudioSketch.UnitsPerOctave;
            int spanFrames = (int)(Span * AudioSketch.FramesPerSecond), heard = 0, same = 0;
            for (int i = 0; i < a.Times.Length;)
            {
                int end = i, until = (a.Times[i] / spanFrames + 1) * spanFrames;
                while (end < a.Times.Length && a.Times[end] < until) end++;
                if (end - i >= 6)
                {
                    heard++;
                    if (lines.Any(line => Shared(line, i, end) >= SameShare * (end - i))) same++;
                }
                i = end;
            }
            return heard == 0 ? 0 : (double)same / heard;

            int Shared(TimeLine line, int from, int to)
            {
                int count = 0;
                for (int k = from; k < to; k++)
                {
                    double at = line.At(a.Times[k] / AudioSketch.FramesPerSecond) * AudioSketch.FramesPerSecond, wanted = a.Pitches[k] - shift;
                    int j = Array.BinarySearch(b.Times, (int)Math.Ceiling(at - Near));
                    if (j < 0) j = ~j; else while (j > 0 && b.Times[j - 1] == b.Times[j]) j--;
                    for (; j < b.Times.Length && b.Times[j] <= at + Near; j++)
                        if (Math.Abs(b.Pitches[j] - wanted) <= Same) { count++; break; }
                }
                return count;
            }
        }
    }
}
