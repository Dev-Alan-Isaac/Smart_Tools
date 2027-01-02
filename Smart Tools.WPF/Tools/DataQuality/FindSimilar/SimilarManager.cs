using Microsoft.VisualBasic.FileIO;
using Smart_Tools.WPF.Models;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Find Similar Files backend. This file: scanning (off the UI thread),
    /// grouping, keep rules, move/delete and settings. The engines are
    /// <see cref="SimilarImageEngine"/> and <see cref="SimilarVideoEngine"/> (OpenCV) and
    /// <see cref="AudioMatcher"/> (sound); <see cref="SimilarMatcher"/> turns their
    /// signatures into groups; SimilarManager.Media.cs reads the files (OpenCV, ffmpeg).
    ///
    /// A scan handles one media kind. Within it, files match across file formats, resolutions and
    /// encodings; flipped/rotated images, cropped/edited images, trimmed or mirrored videos and
    /// trimmed or re-encoded audio are found too. Signatures are cached on disk
    /// (<see cref="SimilarFingerprintCache"/>) so a rescan only reads what changed.
    /// </summary>
    public sealed partial class SimilarManager
    {
        private const long ReportIntervalMs = 100;

        /// <summary>Computes a file's signature; null when it can't be read. Swappable for tests.</summary>
        public delegate Task<MediaSignature?> Signer(string path, MediaKind kind, CancellationToken token);

        private readonly Signer _signer;
        private readonly bool _usesMediaDecoders;

        public SimilarManager()
        {
            _signer = ComputeSignatureAsync;
            _usesMediaDecoders = true;
        }

        public SimilarManager(Signer signer) => _signer = signer;

        // =================================================================
        //  Methods
        // =================================================================

        public static bool IsImplemented(SimilarDetectionMethod method) => method is
            SimilarDetectionMethod.ImageOpenCv or SimilarDetectionMethod.VideoOpenCv or SimilarDetectionMethod.AudioFingerprint
            or SimilarDetectionMethod.AutoAllTypes or SimilarDetectionMethod.DocumentContents;

        public static bool IsAuto(SimilarDetectionMethod method) => method == SimilarDetectionMethod.AutoAllTypes;

        /// <summary>Older saved methods become the engine for their media kind.</summary>
        public static SimilarDetectionMethod Normalize(SimilarDetectionMethod method) => method == SimilarDetectionMethod.AutoAllTypes ? method : KindOf(method) switch
        {
            MediaKind.Video => SimilarDetectionMethod.VideoOpenCv,
            MediaKind.Audio => SimilarDetectionMethod.AudioFingerprint,
            MediaKind.Document => SimilarDetectionMethod.DocumentContents,
            _ => SimilarDetectionMethod.ImageOpenCv,
        };

        /// <summary>The media kind a method works on; <see cref="MediaKind.Unsupported"/> for Auto (it covers every kind).</summary>
        public static MediaKind KindOf(SimilarDetectionMethod method) => method switch
        {
            SimilarDetectionMethod.AutoAllTypes => MediaKind.Unsupported,
            SimilarDetectionMethod.DocumentContents => MediaKind.Document,
            SimilarDetectionMethod.PHash or SimilarDetectionMethod.WHash or SimilarDetectionMethod.DHash
                or SimilarDetectionMethod.Ssim or SimilarDetectionMethod.FeatureMatching
                or SimilarDetectionMethod.ImageOpenCv => MediaKind.Image,

            SimilarDetectionMethod.VideoFrameHash or SimilarDetectionMethod.VideoFrameSsim
                or SimilarDetectionMethod.VideoPerceptualHash or SimilarDetectionMethod.VideoSceneDetection
                or SimilarDetectionMethod.VideoMotionFlow or SimilarDetectionMethod.VideoOpenCv => MediaKind.Video,

            _ => MediaKind.Audio,
        };

        public static string DisplayName(SimilarDetectionMethod method) => Normalize(method) switch
        {
            SimilarDetectionMethod.ImageOpenCv => "Images (OpenCV)",
            SimilarDetectionMethod.VideoOpenCv => "Videos (OpenCV)",
            SimilarDetectionMethod.AutoAllTypes => "All types",
            SimilarDetectionMethod.DocumentContents => "Documents",
            _ => "Audio",
        };

        // =================================================================
        //  Scan
        // =================================================================

        private sealed class ScanState
        {
            public int Processed;
            public int Total;
            public int Unreadable;
            public int Inaccessible;
            public int Links;
            public SimilarScanPhase Phase;
            public MediaKind? Kind;
            public long LastReport = long.MinValue;
            public readonly Stopwatch Watch = Stopwatch.StartNew();
            public IProgress<SimilarScanProgress>? Progress;
            public readonly object Lock = new();

            /// <summary>Files being read right now (index -> path, start ms), so a stall can name the file.</summary>
            public readonly ConcurrentDictionary<int, (string Path, long Start)> InFlight = new();

            public (string Path, long Seconds)? Oldest()
            {
                long now = Watch.ElapsedMilliseconds;
                (string Path, long Start)? oldest = null;
                foreach (var v in InFlight.Values)
                    if (oldest == null || v.Start < oldest.Value.Start) oldest = v;
                return oldest is { } o ? (o.Path, (now - o.Start) / 1000) : null;
            }

            /// <summary>A new step: its files are counted from 0.</summary>
            public void Restart(SimilarScanPhase phase, int total)
            {
                lock (Lock)
                {
                    Phase = phase;
                    Total = Math.Max(1, total);
                    Volatile.Write(ref Processed, 0);
                }
                Report("", force: true);
            }

            private long _lastLog = -LogIntervalMs;
            private const long LogIntervalMs = 5000;

            public void Report(string path, bool force = false)
            {
                if (Progress == null) return;
                lock (Lock)
                {
                    long now = Watch.ElapsedMilliseconds;
                    if (force || now - _lastLog >= LogIntervalMs)
                    {
                        _lastLog = now;
                        Log.Info($"Scan {Phase}: {Volatile.Read(ref Processed)}/{Total} done, {Unreadable} unreadable, {now / 1000}s elapsed, now: {path}");
                    }
                    if (!force && now - LastReport < ReportIntervalMs) return;
                    LastReport = now;
                    Progress.Report(new SimilarScanProgress(Phase, Volatile.Read(ref Processed), Total, path, Kind));
                }
            }
        }

        /// <summary>
        /// Finds groups of similar files. Runs entirely off the calling
        /// thread (the old version listed files on the UI thread). Groups
        /// come back biggest-savings first, each with a keeper chosen by
        /// <paramref name="keepRule"/> and the rest selected.
        /// </summary>
        public Task<SimilarScanResult> ScanAsync(SimilarScanOptions options, SimilarKeepRule keepRule, IProgress<SimilarScanProgress>? progress, CancellationToken token = default)
        {
            if (IsAuto(options.Method)) return Task.Run(() => ScanAllTypesAsync(options, keepRule, progress, token), token);

            var kind = KindOf(options.Method);
            if (kind == MediaKind.Audio && _usesMediaDecoders && !FfmpegAvailable)
                throw new InvalidOperationException(Loc.F("Str_FindSimilar_NeedsFfmpeg", "Needs ffmpeg.exe and ffprobe.exe in {0} - they weren't found.", FfmpegFolder));

            return Task.Run(() => ScanCoreAsync(options, kind, keepRule, progress, token), token);
        }

        /// <summary>
        /// Auto: pictures, then videos, songs and documents, each with its own method and compared only with files of its
        /// own kind (a video is never matched against a picture). Groups from all of them are returned together, biggest
        /// savings first. Songs are skipped, and the result says so, if ffmpeg is missing.
        /// </summary>
        private async Task<SimilarScanResult> ScanAllTypesAsync(SimilarScanOptions options, SimilarKeepRule keepRule, IProgress<SimilarScanProgress>? progress, CancellationToken token)
        {
            var watch = Stopwatch.StartNew();
            var groups = new List<SimilarGroup>();
            var moments = new List<(MomentPair Pair, SharedMoment Moment)>();
            int files = 0, unreadable = 0, inaccessible = 0, links = 0, fromCache = 0, earlier = 0;
            bool skippedAudio = false;

            foreach (var kind in new[] { MediaKind.Image, MediaKind.Video, MediaKind.Audio, MediaKind.Document })
            {
                token.ThrowIfCancellationRequested();
                if (kind == MediaKind.Audio && _usesMediaDecoders && !FfmpegAvailable)
                {
                    skippedAudio = true;
                    Log.Warn("Auto scan: ffmpeg not found, songs skipped.");
                    continue;
                }

                var result = await ScanCoreAsync(options, kind, keepRule, progress, token).ConfigureAwait(false);
                groups.AddRange(result.Groups);
                moments.AddRange(result.ClipMoments);
                files += result.FilesScanned;
                unreadable += result.UnreadableFiles;
                fromCache += result.FilesFromCache;
                earlier += result.EarlierFiles;
                inaccessible = Math.Max(inaccessible, result.InaccessibleFolders);   // the same folders are walked once per kind
                links = Math.Max(links, result.SkippedLinks);
            }

            groups.Sort((a, b) => b.PotentialBytes.CompareTo(a.PotentialBytes));
            for (int i = 0; i < groups.Count; i++) groups[i].Id = i + 1;
            Log.Info($"Auto scan done: {groups.Count} groups from {files} files in {watch.Elapsed.TotalSeconds:0.0}s");

            return new SimilarScanResult
            {
                Groups = groups,
                Kind = MediaKind.Unsupported,
                FilesScanned = files,
                UnreadableFiles = unreadable,
                FilesFromCache = fromCache,
                EarlierFiles = earlier,
                InaccessibleFolders = inaccessible,
                SkippedLinks = links,
                Elapsed = watch.Elapsed,
                SkippedAudioNoFfmpeg = skippedAudio,
                ClipMoments = moments,
            };
        }

        private async Task<SimilarScanResult> ScanCoreAsync(SimilarScanOptions options, MediaKind kind, SimilarKeepRule keepRule, IProgress<SimilarScanProgress>? progress, CancellationToken token)
        {
            _fastVideo = options.FastVideo;
            _hardDisk = !options.SolidState;
            int workers = options.Workers(kind);
            var state = new ScanState { Progress = progress, Phase = SimilarScanPhase.Listing, Kind = kind };
            Log.Info($"Scan start: {kind}, threshold {options.ThresholdPercent}%, crops {options.FindCroppedCopies}, {workers} workers, {options.Folders.Count()} folder(s)");
            var files = EnumerateCandidateFiles(options, kind, state, token);
            Log.Info($"Scan listed {files.Count} candidate files in {state.Watch.Elapsed.TotalSeconds:0.0}s");

            // ---- 1. A signature per file (cached for images and videos) ----
            state.Phase = SimilarScanPhase.Fingerprinting;
            state.Total = files.Count;
            state.Report("", force: true);

            var cache = _usesMediaDecoders ? SimilarFingerprintCache.Load() : null;
            int cached = 0;

            // Files of earlier scans come after the chosen ones, from index "own" on. Two of them are never compared with each other.
            int own = files.Count;
            if (options.CompareEarlier && cache != null && own > 0)
            {
                files.AddRange(EarlierFiles(options, kind, files, cache, token));
                state.Total = files.Count;
                Log.Info($"Scan also compares with {files.Count - own} files of earlier scans");
            }
            // A cancelled scan keeps what it has read: the journal is flushed and closed the moment Cancel is pressed.
            using var closeJournalOnCancel = token.Register(() => cache?.Close());
            var sigs = new MediaSignature?[files.Count];

            // Heartbeat: progress is otherwise only reported when a file finishes, so if every worker is stuck on
            // a bad file the screen would freeze. Every 2 s show (and log) the file that has been running longest.
            using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            var heartbeat = Task.Run(async () =>
            {
                try
                {
                    while (!heartbeatCts.IsCancellationRequested)
                    {
                        await Task.Delay(2000, heartbeatCts.Token).ConfigureAwait(false);
                        if (state.Oldest() is { } slow && slow.Seconds >= 10)
                        {
                            Log.Warn($"Scan slow: {slow.Path} has been reading for {slow.Seconds}s ({state.InFlight.Count} in progress, {Volatile.Read(ref state.Processed)}/{state.Total} done)");
                            state.Report(slow.Path, force: true);
                        }
                    }
                }
                catch (OperationCanceledException) { }
            });

            try
            {
            if (kind == MediaKind.Video && cache != null && FfmpegAvailable)
                cached = await ReadVideosAsync(files, own, sigs, cache, state, workers, token).ConfigureAwait(false);
            else await Parallel.ForEachAsync(Enumerable.Range(0, files.Count), new ParallelOptions
            {
                MaxDegreeOfParallelism = workers,
                CancellationToken = token,
            }, async (i, ct) =>
            {
                state.InFlight[i] = (files[i].FullName, state.Watch.ElapsedMilliseconds);
                try
                {
                    var hit = cache?.TryGet(files[i]);
                    if (CacheUsable(hit, kind))
                    {
                        sigs[i] = hit;
                        Interlocked.Increment(ref cached);   // CacheUsable guarantees hit is not null
                    }
                    else
                    {
                        sigs[i] = await _signer(files[i].FullName, kind, ct).ConfigureAwait(false);
                        if (sigs[i] != null) cache?.Put(files[i], sigs[i]!);
                    }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    // A per-file timeout (hung ffmpeg) - skip just this file.
                    Log.Warn($"Fingerprint timed out, skipped: {files[i].FullName}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    // Capped: a bad drive could fail thousands of files.
                    if (Volatile.Read(ref state.Unreadable) < 50) Log.Info($"Fingerprint failed, skipped: {files[i].FullName} ({ex.GetType().Name}: {ex.Message})");
                }
                finally
                {
                    state.InFlight.TryRemove(i, out _);
                }

                if (sigs[i] == null) Interlocked.Increment(ref state.Unreadable);
                Interlocked.Increment(ref state.Processed);
                state.Report(files[i].FullName);
            }).ConfigureAwait(false);
            }
            finally
            {
                heartbeatCts.Cancel();
                await heartbeat.ConfigureAwait(false);
            }

            // A part is not a copy: with the clip search on, very different lengths are left to it (its groups never tick
            // anything). For recordings it costs nothing extra, so there it is always on.
            bool findClips = kind == MediaKind.Audio || options.FindShortClips && kind == MediaKind.Video && _usesMediaDecoders && FfmpegAvailable;
            if (!findClips) cache?.Save();   // otherwise after the clip search, which adds to it
            Log.Info($"Scan fingerprinting finished in {state.Watch.Elapsed.TotalSeconds:0.0}s ({cached} from the cache), matching");

            // ---- 2. Which files are the same content ----
            state.Phase = SimilarScanPhase.Matching;
            state.Processed = 0;
            state.Total = 1;
            state.Report("", force: true);
            void OnMatching(int done, int total)
            {
                state.Total = Math.Max(1, total);
                Volatile.Write(ref state.Processed, Math.Min(done, state.Total));
                state.Report("");
            }

            List<AudioMatch> sounds = [];
            List<SimilarEdge> AudioEdges()
            {
                sounds = AudioMatcher.Find(sigs.Select(s => s?.Sound).ToList(), Math.Min(options.ThresholdPercent, ClipSearch.MinSoundCoverage * 100), OnMatching, token, own: own);
                return sounds.Where(m => m.Similarity >= options.ThresholdPercent)
                    .Select(m => new SimilarEdge(Math.Min(m.A, m.B), Math.Max(m.A, m.B), m.Similarity, m.OtherSpeed ? SimilarTag.OtherSpeed : SimilarTag.None)).ToList();
            }

            var hints = new List<(int A, int B)>();
            // Videos with exactly the same frames are compared with the others once, by the first of them.
            var first = kind == MediaKind.Video ? await Task.Run(() => SimilarMatcher.FirstOfSame(sigs), token).ConfigureAwait(false) : [];
            List<SimilarEdge> VideoEdges()
            {
                var firsts = sigs.Select((s, i) => first[i] == i ? s : null).ToList();
                return [.. SimilarMatcher.ForAllSame(SimilarMatcher.VideoEdges(firsts, options.ThresholdPercent, hints, OnMatching, token, own), first),
                    .. SimilarMatcher.AmongSame(sigs, first, options.ThresholdPercent)];
            }
            List<SimilarEdge> edges = await Task.Run(() => kind switch
            {
                MediaKind.Image => SimilarMatcher.ImageEdges(sigs, options.ThresholdPercent, options.FindCroppedCopies, OnMatching, token, own),
                MediaKind.Video => VideoEdges(),
                MediaKind.Document => DocumentMatcher.Edges(sigs.Select(s => s?.Document).ToList(), options.ThresholdPercent, OnMatching, token, own),
                _ => AudioEdges(),
            }, token).ConfigureAwait(false);
            edges.RemoveAll(e => e.A >= own);   // same videos speak for each other, also for two earlier ones

            Log.Info($"Scan matching finished in {state.Watch.Elapsed.TotalSeconds:0.0}s: {edges.Count} matching pairs, grouping");
            state.Phase = SimilarScanPhase.Grouping;
            state.Report("", force: true);

            if (findClips)
                edges.RemoveAll(e => ClipSearch.IsClipLength(Math.Min(sigs[e.A]!.DurationSeconds, sigs[e.B]!.DurationSeconds),
                    Math.Max(sigs[e.A]!.DurationSeconds, sigs[e.B]!.DurationSeconds)));

            // What only the second look or the ear can tell about a pair.
            // Saved at the end, also of a scan that is stopped half way.
            using var looks = new LookStore(Path.Combine(AppPaths.DataRoot, "similar_looks.txt"));
            var special = new Dictionary<(int A, int B), SimilarTag>();
            foreach (var e in edges.Where(e => e.Tags.HasFlag(SimilarTag.OtherSpeed))) special[(e.A, e.B)] = SimilarTag.OtherSpeed;
            if (kind == MediaKind.Video && _usesMediaDecoders && FfmpegAvailable)
            {
                hints.RemoveAll(p => findClips && ClipSearch.IsClipLength(Math.Min(sigs[p.A]!.DurationSeconds, sigs[p.B]!.DurationSeconds), Math.Max(sigs[p.A]!.DurationSeconds, sigs[p.B]!.DurationSeconds)));
                state.Restart(SimilarScanPhase.Checking, hints.Count);
                var confirmed = await SecondLookAsync(files, sigs, hints, options.ThresholdPercent, looks, workers, (done, total, _) => OnMatching(done, total), token).ConfigureAwait(false);
                foreach (var e in SimilarMatcher.ForAllSame(confirmed, first).Where(e => e.A < own))
                {
                    edges.Add(e);
                    special[(e.A, e.B)] = e.Tags;
                }
                state.Phase = SimilarScanPhase.Grouping;
            }

            // Another speed is a version: shown in the group, not ticked.
            var otherSpeed = edges.Where(e => e.Tags.HasFlag(SimilarTag.OtherSpeed)).Select(e => (e.A, e.B)).ToHashSet();

            // ---- 3. Groups ----
            var groups = new List<SimilarGroup>();
            var items = new Dictionary<int, SimilarFileItem>();
            SimilarFileItem ItemAt(int index)
            {
                if (items.TryGetValue(index, out var known)) return known;
                var file = files[index];
                var sig = sigs[index]!;
                return items[index] = new SimilarFileItem
                {
                    FullPath = file.FullName,
                    Name = file.Name,
                    Folder = file.DirectoryName ?? "",
                    SizeBytes = file.Length,
                    Kind = kind,
                    ModifiedTime = SafeLastWrite(file),
                    Hash = sig.Document?.ContentId.ToString("X16") ?? (sig.ImageHashes.Length > 0 ? sig.ImageHashes[0].ToString("X16") : ""),
                    Units = sig.Document?.Units ?? 0,
                    DurationSeconds = sig.DurationSeconds,
                    Width = sig.Width,
                    Height = sig.Height,
                    Earlier = index >= own,
                };
            }
            int KeeperOf(IReadOnlyList<int> indexes)
            {
                // A song played slower is the longest and largest of its copies, but not the one to keep.
                if (otherSpeed.Count > 0)
                {
                    var usual = indexes.Where(i => edges.Any(e => !e.Tags.HasFlag(SimilarTag.OtherSpeed) && (e.A == i && indexes.Contains(e.B) || e.B == i && indexes.Contains(e.A)))).ToList();
                    if (usual.Count > 0) indexes = usual;
                }
                var keeper = PickKeeper(indexes.Select(ItemAt).ToList(), keepRule);
                return indexes.First(i => ReferenceEquals(ItemAt(i), keeper));
            }

            foreach (var found in SimilarGrouping.Group(files.Count, edges, KeeperOf,
                (a, b) => SimilarMatcher.Compare(kind, sigs[a]!, sigs[b]!, options.ThresholdPercent, options.FindCroppedCopies), token))
            {
                token.ThrowIfCancellationRequested();
                if (found.Members.All(i => i >= own)) continue;   // what is left once the chosen file went to another group
                var group = new SimilarGroup { Kind = kind, SimilarityPercent = (int)Math.Round(found.MeanSimilarity) };
                var fileIndex = new Dictionary<SimilarFileItem, int>();
                foreach (int index in found.Members.OrderBy(i => files[i].FullName, StringComparer.OrdinalIgnoreCase))
                {
                    var item = ItemAt(index);
                    item.GroupInfo = group;
                    group.Items.Add(item);
                    fileIndex[item] = index;
                }
                foreach (var (a, b) in found.Unlike.Concat(otherSpeed.Where(p => found.Members.Contains(p.A) && found.Members.Contains(p.B))))
                {
                    (ItemAt(a).Unlike ??= new(StringComparer.OrdinalIgnoreCase)).Add(ItemAt(b).FullPath);
                    (ItemAt(b).Unlike ??= new(StringComparer.OrdinalIgnoreCase)).Add(ItemAt(a).FullPath);
                }
                // One way only: with the longer one kept, the shorter may go.
                foreach (var ((a, b), _) in special.Where(p => p.Value.HasFlag(SimilarTag.LooseTiming) && found.Members.Contains(p.Key.A) && found.Members.Contains(p.Key.B)))
                {
                    var (shorter, longer) = ItemAt(a).DurationSeconds <= ItemAt(b).DurationSeconds ? (ItemAt(a), ItemAt(b)) : (ItemAt(b), ItemAt(a));
                    if (IsClearlyLonger(longer, shorter)) (longer.Unlike ??= new(StringComparer.OrdinalIgnoreCase)).Add(shorter.FullPath);
                }
                ApplyKeepRule(group, keepRule);
                DescribeDifferences(group, fileIndex, sigs, kind, options.ThresholdPercent, special);
                groups.Add(group);
            }

            // ---- 4. Short clips inside long files ----
            var moments = new List<(MomentPair Pair, SharedMoment Moment)>();
            if (findClips)
            {
                state.Restart(SimilarScanPhase.Clips, files.Count);
                // Copies already in a group are represented by the file kept.
                var copies = groups.SelectMany(g => g.Items.Where(i => !i.IsKeep)).Select(i => i.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var candidates = Enumerable.Range(0, files.Count)
                    .Where(i => sigs[i] is { DurationSeconds: > 0 } && !copies.Contains(files[i].FullName)).ToList();

                foreach (var (longer, hits) in await FindClipsAsync(files, own, sigs, candidates, kind, sounds, cache, looks, workers, (done, total, path) =>
                {
                    state.Total = Math.Max(1, total);
                    state.Processed = done;
                    state.Report(path, force: true);
                }, token).ConfigureAwait(false))
                {
                    var group = new SimilarGroup { Kind = kind, IsClips = true, SimilarityPercent = (int)Math.Round(hits.Average(h => h.Similarity)) };
                    SimilarFileItem Fresh(int index)
                    {
                        items.Remove(index);   // its own row: the same file may also be in a group of copies
                        var item = ItemAt(index);
                        item.GroupInfo = group;
                        group.Items.Add(item);
                        return item;
                    }

                    var whole = Fresh(longer);
                    whole.IsKeep = true;
                    foreach (var hit in hits.OrderBy(h => h.StartSeconds))
                    {
                        var clip = Fresh(hit.Clip);
                        clip.Why = Loc.F("Str_FindSimilar_ClipAt", "Part of the longer file, starts at {0}", SimilarText.FormatDuration(hit.StartSeconds));
                        if (hit.OtherSpeed) clip.Why += " · " + DescribeTags(SimilarTag.OtherSpeed);
                        moments.Add((new MomentPair(whole.FullPath, clip.FullPath, whole.DurationSeconds, clip.DurationSeconds),
                            new SharedMoment(hit.StartSeconds, 0)));
                    }
                    groups.Add(group);
                }
            }

            if (findClips) cache?.Save();

            groups.Sort((a, b) => b.PotentialBytes.CompareTo(a.PotentialBytes));
            for (int i = 0; i < groups.Count; i++) groups[i].Id = i + 1;

            state.Phase = SimilarScanPhase.Done;
            state.Report("", force: true);
            Log.Info($"Scan done: {groups.Count} groups from {own} files ({state.Unreadable} unreadable) in {state.Watch.Elapsed.TotalSeconds:0.0}s");

            return new SimilarScanResult
            {
                Groups = groups,
                Kind = kind,
                FilesScanned = own,
                UnreadableFiles = state.Unreadable,
                FilesFromCache = Math.Max(0, cached - (files.Count - own)),   // every earlier file is one of them
                EarlierFiles = files.Count - own,
                InaccessibleFolders = state.Inaccessible,
                SkippedLinks = state.Links,
                Elapsed = state.Watch.Elapsed,
                ClipMoments = moments,
            };
        }

        /// <summary>
        /// Fills each copy's "Why" line: what makes it differ from the rest (flipped, cropped, trimmed from the pairs
        /// that matched it; other size or other format from comparing it with the keeper). The keeper itself stays blank.
        /// </summary>
        private static void DescribeDifferences(SimilarGroup group, Dictionary<SimilarFileItem, int> fileIndex, MediaSignature?[] sigs, MediaKind kind, double threshold, Dictionary<(int A, int B), SimilarTag> special)
        {
            var keeper = group.Items.FirstOrDefault(i => i.IsKeep);
            var keeperSig = keeper != null && fileIndex.TryGetValue(keeper, out int keeperIndex) ? sigs[keeperIndex] : null;
            foreach (var item in group.Items)
            {
                if (ReferenceEquals(item, keeper)) continue;

                var tags = SimilarTag.None;
                if (keeperSig != null && fileIndex.TryGetValue(item, out int index) && sigs[index] is { } itemSig)
                {
                    tags = SimilarMatcher.Describe(kind, itemSig, keeperSig, threshold);
                    int kept = fileIndex[keeper!];
                    if (special.TryGetValue((Math.Min(index, kept), Math.Max(index, kept)), out var known)) tags = known;
                }

                if (keeper != null)
                {
                    if (item.Width > 0 && keeper.Width > 0 && (item.Width != keeper.Width || item.Height != keeper.Height))
                        tags |= SimilarTag.DifferentResolution;
                    if (!string.Equals(Path.GetExtension(item.Name), Path.GetExtension(keeper.Name), StringComparison.OrdinalIgnoreCase))
                        tags |= SimilarTag.DifferentFormat;
                }
                item.Why = DescribeTags(tags);
                if (keeper != null && tags.HasFlag(SimilarTag.LooseTiming) && IsClearlyLonger(item, keeper))
                    item.Why = Loc.T("Str_Similar_LongerThanKept", "Longer than the one kept, so not ticked") + " · " + item.Why;
            }
        }

        private static bool IsClearlyLonger(SimilarFileItem item, SimilarFileItem than) => item.DurationSeconds > than.DurationSeconds * 1.1;

        public static string DescribeTags(SimilarTag tags)
        {
            var parts = new List<string>();
            if (tags.HasFlag(SimilarTag.Flipped)) parts.Add(Loc.T("Str_FindSimilar_Tag_Flipped", "Flipped"));
            if (tags.HasFlag(SimilarTag.Rotated)) parts.Add(Loc.T("Str_FindSimilar_Tag_Rotated", "Rotated"));
            if (tags.HasFlag(SimilarTag.Cropped)) parts.Add(Loc.T("Str_FindSimilar_Tag_Cropped", "Cropped or edited"));
            if (tags.HasFlag(SimilarTag.Trimmed)) parts.Add(Loc.T("Str_FindSimilar_Tag_Trimmed", "Trimmed or different length"));
            if (tags.HasFlag(SimilarTag.DifferentResolution)) parts.Add(Loc.T("Str_FindSimilar_Tag_Resolution", "Different size"));
            if (tags.HasFlag(SimilarTag.DifferentFormat)) parts.Add(Loc.T("Str_FindSimilar_Tag_Format", "Different format"));
            if (tags.HasFlag(SimilarTag.EditedText)) parts.Add(Loc.T("Str_Similar_Tag_Edited", "Contents differ"));
            if (tags.HasFlag(SimilarTag.DifferentNumbers)) parts.Add(Loc.T("Str_Similar_Tag_Numbers", "Other numbers"));
            if (tags.HasFlag(SimilarTag.DifferentPictures)) parts.Add(Loc.T("Str_Similar_Tag_Pictures", "Other pictures, comments or formulas"));
            if (tags.HasFlag(SimilarTag.OtherSpeed)) parts.Add(Loc.T("Str_Similar_Tag_Speed", "Other speed or pitch"));
            return string.Join(" · ", parts);
        }

        private static DateTime SafeLastWrite(FileInfo f)
        {
            try
            {
                return f.LastWriteTime;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return default;
            }
        }

        private static List<FileInfo> EnumerateCandidateFiles(SimilarScanOptions options, MediaKind kind, ScanState state, CancellationToken token)
        {
            var files = new List<FileInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var enumeration = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0, RecurseSubdirectories = false };

            foreach (string root in options.Folders)
            {
                if (!Directory.Exists(root)) continue;
                var pending = new Stack<DirectoryInfo>();
                pending.Push(new DirectoryInfo(root));

                while (pending.Count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var dir = pending.Pop();

                    FileSystemInfo[] entries;
                    try
                    {
                        entries = dir.GetFileSystemInfos("*", enumeration);
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
                    {
                        state.Inaccessible++;
                        continue;
                    }

                    foreach (var entry in entries)
                    {
                        FileAttributes attrs;
                        try
                        {
                            attrs = entry.Attributes;
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            continue;
                        }
                        if (options.IgnoreSystemFiles && attrs.HasFlag(FileAttributes.System)) continue;

                        if (entry is DirectoryInfo sub)
                        {
                            if (!options.IncludeSubfolders) continue;
                            // Junctions/symlinks aren't followed (the old walk did: loops, double counting).
                            if (attrs.HasFlag(FileAttributes.ReparsePoint))
                            {
                                state.Links++;
                                continue;
                            }
                            pending.Push(sub);
                        }
                        else if (entry is FileInfo file && !attrs.HasFlag(FileAttributes.ReparsePoint))
                        {
                            if (!FileTypeDetector.IsKind(file.Name, kind)) continue;
                            if (kind == MediaKind.Document && file.Name.StartsWith("~$", StringComparison.Ordinal)) continue;   // Office's lock file of an open document
                            long length;
                            try
                            {
                                length = file.Length;
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                continue;
                            }
                            if (length == 0 || length < options.MinFileSizeBytes || !seen.Add(file.FullName)) continue;
                            files.Add(file);
                            state.Total = files.Count;
                            state.Report(file.FullName);
                        }
                    }
                }
            }
            // Links inside a folder are not followed, so only a second folder can lead to the same files again.
            return options.Folders.Count > 1 ? SameFile.OnePathEach(files, token) : files;
        }

        // =================================================================
        //  ffprobe output
        // =================================================================

        internal readonly record struct ProbeResult(double Duration, int Width, int Height);

        /// <summary>
        /// Parses ffprobe key=value output. Phone videos store portrait as
        /// landscape + a 90° rotation tag; the size is swapped so a rotated
        /// copy and a re-encoded upright copy still pass the aspect check
        /// (the old parser ignored rotation).
        /// </summary>
        internal static ProbeResult ParseProbe(string output)
        {
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line[..eq].Trim();
                if (key.StartsWith("TAG:", StringComparison.OrdinalIgnoreCase)) key = key[4..];
                fields.TryAdd(key, line[(eq + 1)..].Trim());
            }

            double duration = fields.TryGetValue("duration", out var d) && double.TryParse(d, NumberStyles.Float, CultureInfo.InvariantCulture, out double dv) ? dv : 0;
            int width = fields.TryGetValue("width", out var w) && int.TryParse(w, out int wv) ? wv : 0;
            int height = fields.TryGetValue("height", out var h) && int.TryParse(h, out int hv) ? hv : 0;

            string? rotation = fields.TryGetValue("rotation", out var r1) ? r1 : fields.TryGetValue("rotate", out var r2) ? r2 : null;
            if (rotation != null && double.TryParse(rotation, NumberStyles.Float, CultureInfo.InvariantCulture, out double deg)
                && Math.Abs(Math.Round(deg) % 180) == 90)
                (width, height) = (height, width);

            return new ProbeResult(SimilarText.SaneSeconds(duration), width, height);
        }

        // =================================================================
        //  Keep rules
        // =================================================================

        public static SimilarFileItem? PickKeeper(IReadOnlyList<SimilarFileItem> items, SimilarKeepRule rule)
        {
            if (items.Count == 0) return null;
            static DateTime Known(DateTime d) => d == default ? DateTime.MaxValue : d;
            // Documents have no resolution: the best version of one is the newest.
            if (rule == SimilarKeepRule.BestQuality && items[0].Kind == MediaKind.Document) rule = SimilarKeepRule.Newest;

            IOrderedEnumerable<SimilarFileItem> ordered = rule switch
            {
                SimilarKeepRule.LargestFile => items.OrderByDescending(i => i.SizeBytes),
                SimilarKeepRule.Oldest => items.OrderBy(i => Known(i.ModifiedTime)),
                SimilarKeepRule.Newest => items.OrderByDescending(i => i.ModifiedTime),
                SimilarKeepRule.SmallestFile => items.OrderBy(i => i.SizeBytes),
                // Whole seconds: re-encodes of one video differ by a few milliseconds.
                SimilarKeepRule.Longest => items.OrderByDescending(i => Math.Round(i.DurationSeconds)).ThenByDescending(i => i.Units).ThenByDescending(i => i.PixelCount).ThenByDescending(i => i.SizeBytes),
                // Resolution first: a re-saved copy can be bigger in bytes but smaller in pixels.
                _ => items.OrderByDescending(i => i.PixelCount).ThenByDescending(i => i.DurationSeconds).ThenByDescending(i => i.SizeBytes),
            };
            return ordered.ThenBy(i => i.FullPath.Length).ThenBy(i => i.FullPath, StringComparer.OrdinalIgnoreCase).First();
        }

        /// <summary>Keeper by rule, everything else selected.</summary>
        public static void ApplyKeepRule(SimilarGroup group, SimilarKeepRule rule)
        {
            if (group.IsClips) return;   // the long file stays the kept one and nothing is ticked
            var keeper = PickKeeper(group.Items, rule);
            if (keeper != null) group.SetKeep(keeper);
        }

        public static void ApplyKeepRule(IEnumerable<SimilarGroup> groups, SimilarKeepRule rule)
        {
            foreach (var g in groups) ApplyKeepRule(g, rule);
        }

        public static List<SimilarGroup> GroupsLosingEveryCopy(IEnumerable<SimilarGroup> groups) => groups.Where(g => g.AllSelected).ToList();

        // =================================================================
        //  Move / delete
        // =================================================================

        public sealed class ActionResult
        {
            public List<SimilarFileItem> Succeeded { get; } = new();
            public List<(SimilarFileItem Item, string Error)> Failed { get; } = new();
            public long Bytes { get; set; }
        }

        /// <summary>Deletes off the UI thread - to the Recycle Bin unless told otherwise (the old Delete Selected was permanent).</summary>
        public Task<ActionResult> DeleteAsync(IReadOnlyList<SimilarFileItem> items, bool sendToRecycleBin, Func<SimilarFileItem, bool> keptCopyIsSafe, CancellationToken token = default) =>
            Task.Run(() =>
            {
                var result = new ActionResult();
                foreach (var item in items)
                {
                    if (token.IsCancellationRequested) break;
                    if (!keptCopyIsSafe(item))
                    {
                        result.Failed.Add((item, Loc.T("Str_DataQuality_MsgKeptGone", "Left alone: the copy you are keeping is gone or has changed. Scan again first.")));
                        continue;
                    }
                    try
                    {
                        if (File.Exists(item.FullPath))
                        {
                            if (sendToRecycleBin && OperatingSystem.IsWindows())
                                FileSystem.DeleteFile(item.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                            else
                                File.Delete(item.FullPath);
                        }
                        result.Succeeded.Add(item);
                        result.Bytes += item.SizeBytes;
                    }
                    catch (Exception ex)
                    {
                        result.Failed.Add((item, ex is OperationCanceledException ? "Cancelled" : ex.Message));
                    }
                }
                return result;
            }, CancellationToken.None);

        public Task<ActionResult> MoveAsync(IReadOnlyList<SimilarFileItem> items, string destination, Func<SimilarFileItem, bool> keptCopyIsSafe, CancellationToken token = default) =>
            Task.Run(() =>
            {
                var result = new ActionResult();
                Directory.CreateDirectory(destination);
                foreach (var item in items)
                {
                    if (token.IsCancellationRequested) break;
                    if (!keptCopyIsSafe(item))
                    {
                        result.Failed.Add((item, Loc.T("Str_DataQuality_MsgKeptGone", "Left alone: the copy you are keeping is gone or has changed. Scan again first.")));
                        continue;
                    }
                    try
                    {
                        if (!File.Exists(item.FullPath))
                        {
                            result.Failed.Add((item, "The file no longer exists."));
                            continue;
                        }
                        MoveFile(item.FullPath, Path.Combine(destination, item.Name));
                        result.Succeeded.Add(item);
                        result.Bytes += item.SizeBytes;
                    }
                    catch (Exception ex)
                    {
                        result.Failed.Add((item, ex.Message));
                    }
                }
                return result;
            }, CancellationToken.None);

        /// <summary>Drops handled files, then groups left with fewer than two (renumbered). Re-picks a keeper if it went.</summary>
        public static List<SimilarGroup> RemoveHandled(List<SimilarGroup> groups, IEnumerable<SimilarFileItem> handled, Func<MediaKind, SimilarKeepRule> ruleFor)
        {
            var gone = new HashSet<SimilarFileItem>(handled);
            var remaining = new List<SimilarGroup>();
            foreach (var group in groups)
            {
                group.Items.RemoveAll(gone.Contains);
                if (group.Items.Count < 2 || group.Items.All(i => i.Earlier)) continue;
                if (group.IsClips && !group.Items.Any(i => i.IsKeep)) continue;   // the long file is gone: clips are not copies of each other
                if (!group.Items.Any(i => i.IsKeep))
                {
                    var keeper = PickKeeper(group.Items, ruleFor(group.Kind))!;
                    keeper.IsKeep = true;
                    foreach (var item in group.Items)
                        if (item == keeper || !item.Matches(keeper)) item.IsSelected = false;
                }
                remaining.Add(group);
            }
            for (int i = 0; i < remaining.Count; i++)
            {
                remaining[i].Id = i + 1;
                remaining[i].Refresh();
            }
            return remaining;
        }

        public static string UniquePath(string path) => SafeFileOps.UniquePath(path);

        public static bool HasRecycleBin(string path) => SafeFileOps.HasRecycleBin(path);

        /// <summary>
        /// Moves without ever overwriting. On the same drive that is a rename; across drives the file is copied
        /// to a temp name, its hash checked against the source, and only then is the original removed.
        /// </summary>
        private static void MoveFile(string source, string destination)
        {
            string target = SafeFileOps.UniquePath(destination);
            if (SafeFileOps.SameVolume(source, target))
            {
                File.Move(source, target);
                return;
            }

            string temp = target + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
            try
            {
                string sourceHash = SafeFileOps.CopyToTemp(source, temp);
                string copyHash;
                using (var copy = File.OpenRead(temp)) copyHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(copy));
                if (!string.Equals(sourceHash, copyHash, StringComparison.Ordinal))
                    throw new IOException(Loc.T("Str_FindSimilar_MoveVerifyFailed", "The copy did not match the original, so nothing was moved."));

                SafeFileOps.CopyTimestamps(source, temp);
                File.Move(temp, target);
                SafeFileOps.ClearReadOnly(source);
                File.Delete(source);
            }
            catch
            {
                SafeFileOps.DeleteQuietly(temp);
                throw;
            }
        }

        // =================================================================
        //  Settings
        // =================================================================

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        private static string SettingsPath => Path.Combine(
            AppPaths.DataRoot, "similar_files.json");

        public static SimilarFinderSettings LoadSettings(string? path = null)
        {
            try
            {
                string file = path ?? SettingsPath;
                if (!File.Exists(file)) return new SimilarFinderSettings();
                var s = JsonSerializer.Deserialize<SimilarFinderSettings>(File.ReadAllText(file), JsonOptions) ?? new SimilarFinderSettings();
                s.Method = Normalize(s.Method);   // older hash/frame/chromaprint choices become the current engines
                s.ThresholdPercent = Math.Clamp(s.ThresholdPercent, 70, 100);
                return s;
            }
            catch (Exception)
            {
                return new SimilarFinderSettings();
            }
        }

        public static void SaveSettings(SimilarFinderSettings settings, string? path = null) =>
            Smart_Tools.WPF.Controllers.JsonSettings.SaveFile(path ?? SettingsPath, settings, JsonOptions);
    }
}
