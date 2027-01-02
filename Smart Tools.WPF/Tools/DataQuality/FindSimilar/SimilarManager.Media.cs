using Smart_Tools.WPF.Models;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Per-file signatures: OpenCV for images and video (<see cref="SimilarImageEngine"/>, <see cref="SimilarVideoEngine"/>),
    /// ffmpeg for sound (<see cref="AudioSketcher"/>). ffmpeg/ffprobe (Engines\FFMPEG) also
    /// back up OpenCV for video codecs it can't open. Every call returns null for a file it can't read instead of failing
    /// the scan, and every external process is time-limited and killed on the way out.
    /// </summary>
    public sealed partial class SimilarManager
    {
        public static string FfmpegFolder => Smart_Tools.WPF.Controllers.FfmpegLocator.Folder;
        private static string FfmpegExe => Path.Combine(FfmpegFolder, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
        private static string FfprobeExe => Path.Combine(FfmpegFolder, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");

        /// <summary>Audio comparison and the video fallback need both tools.</summary>
        public static bool FfmpegAvailable => File.Exists(FfmpegExe) && File.Exists(FfprobeExe);

        /// <summary>One hung ffmpeg/ffprobe must not hold a scan slot forever.</summary>
        private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan DecodeTimeout = TimeSpan.FromMinutes(4);
        private static readonly TimeSpan ImageDecodeTimeout = TimeSpan.FromSeconds(60);

        /// <summary>Set by a scan from its options. Duplicate Finder's same-content stage leaves it off (exact frame reads).</summary>
        private volatile bool _fastVideo;

        /// <summary>A cached video signature is only reusable when it was made the same way (keyframes or exact reads).</summary>
        private bool CacheUsable(MediaSignature? sig, MediaKind kind) =>
            sig != null && kind switch
            {
                MediaKind.Image => SimilarImageEngine.IsCurrent(sig),
                MediaKind.Video => (_fastVideo || !sig.KeyframeSampled) && (sig.DurationSeconds >= SimilarVideoEngine.ShortSeconds || sig.VideoStep == MediaSignature.FineStep),
                MediaKind.Document => sig.Document?.Version == DocumentSketch.CurrentVersion,
                MediaKind.Audio => sig.Sound?.Version == AudioSketch.CurrentVersion,
                _ => true,
            };

        private async Task<MediaSignature?> ComputeSignatureAsync(string path, MediaKind kind, CancellationToken token)
        {
            switch (kind)
            {
                case MediaKind.Image:
                {
                    return await GiveUpWhenStuckAsync(path, () => SimilarImageEngine.Compute(path), token).ConfigureAwait(false);
                }
                case MediaKind.Document:
                {
                    if (new FileInfo(path).Length > DocumentSketcher.MaxBytes) return null;
                    var sketch = await GiveUpWhenStuckAsync(path, () => DocumentSketcher.Create(path, File.ReadAllBytes(path), token), token).ConfigureAwait(false);
                    return sketch == null ? null : new MediaSignature { Kind = kind, Document = sketch };
                }
                case MediaKind.Video:
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                    limit.CancelAfter(DecodeTimeout);
                    return await VideoSignatureAsync(path, limit.Token).ConfigureAwait(false);
                }
                default:
                    return await AudioSignatureAsync(path, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// OpenCV, Magick and the PDF reader cannot be cancelled in the middle of a file: if one hangs, give up on
        /// that file after a while (the stuck thread is abandoned) so the scan keeps moving instead of freezing.
        /// </summary>
        private static async Task<T?> GiveUpWhenStuckAsync<T>(string path, Func<T?> read, CancellationToken token) where T : class
        {
            var work = Task.Run(read);
            var done = await Task.WhenAny(work, Task.Delay(ImageDecodeTimeout, token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (done == work) return await work.ConfigureAwait(false);
            Log.Warn($"Reading took over {ImageDecodeTimeout.TotalSeconds:0}s, skipped: {path}");
            _ = work.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return null;
        }

        // =================================================================
        //  Video
        // =================================================================

        private async Task<MediaSignature?> VideoSignatureAsync(string path, CancellationToken token)
        {
            if (FfmpegAvailable && await ShortVideoSignatureAsync(path, token).ConfigureAwait(false) is { } whole) return whole;
            if (_fastVideo && FfmpegAvailable)
            {
                // Fast: one ffmpeg pass that decodes only the keyframes (skips every other frame), picking the one
                // nearest each sample time. Measured on a 15-minute 1080p file: 2.4 s instead of 189 s.
                var quick = await KeyframeSignatureAsync(path, token).ConfigureAwait(false);
                if (quick != null) return quick;
            }

            var sig = await Task.Run(() => SimilarVideoEngine.Sample(path, token), token).ConfigureAwait(false);
            if (sig != null || !FfmpegAvailable) return sig;

            // OpenCV couldn't read it: let ffmpeg decode one tiny gray frame every few seconds instead.
            var probe = await ProbeAsync(path, video: true, token).ConfigureAwait(false);
            if (probe.Duration <= 0) return null;

            int step = SimilarVideoEngine.StepFor(probe.Duration);
            byte[] raw = await RunForBytesAsync(FfmpegExe, new[]
            {
                "-threads", "2", "-i", path, "-an", "-sn", "-dn",
                "-vf", $"fps={RateFor(step)},scale={SimilarHashing.PHashSize}:{SimilarHashing.PHashSize}:flags=area,format=gray",
                "-frames:v", SimilarVideoEngine.MaxSamples.ToString(CultureInfo.InvariantCulture),
                "-f", "rawvideo", "-pix_fmt", "gray", "-",
            }, token, DecodeTimeout).ConfigureAwait(false);

            return SimilarVideoEngine.FromRawFrames(raw, probe.Duration, probe.Width, probe.Height, step);
        }

        /// <summary>
        /// Up to here the whole video is decoded in one go: one seek per sample decodes more frames than there are, since
        /// each starts at the stored frame before it. In a fast scan only where that costs about what the seeks do.
        /// </summary>
        private const double WholeReadSeconds = 900, WholeReadSecondsFast = 90;

        private async Task<MediaSignature?> ShortVideoSignatureAsync(string path, CancellationToken token)
        {
            var probe = await ProbeAsync(path, video: true, token).ConfigureAwait(false);
            if (probe.Duration <= 0 || probe.Duration > (_fastVideo ? WholeReadSecondsFast : WholeReadSeconds)) return null;

            byte[] raw = await RunForBytesAsync(FfmpegExe,
            [
                "-threads", "2", "-i", path, "-an", "-sn", "-dn", "-vf", WholeFilter(probe.Duration), "-f", "rawvideo", "-pix_fmt", "gray", "-",
            ], token, DecodeTimeout).ConfigureAwait(false);
            return await WholeSignatureAsync(raw, probe, token).ConfigureAwait(false);
        }

        /// <summary>The frame shown at 0, step, 2 x step...</summary>
        private static string WholeFilter(double seconds) => $"fps={RateFor(SimilarVideoEngine.StepFor(seconds))}:start_time=0:round=up,{LargeGray}";

        private static readonly string LargeGray = $"scale={SimilarVideoEngine.LargeFrameSide}:{SimilarVideoEngine.LargeFrameSide}:flags=area,format=gray";

        private static async Task<MediaSignature?> WholeSignatureAsync(byte[] raw, ProbeResult probe, CancellationToken token)
        {
            var frames = await Task.Run(() => SimilarVideoEngine.FromLargeFrames(raw, token), token).ConfigureAwait(false);
            if (frames == null || frames.Frames.Length < 3) return null;
            return WithFacts(frames, probe, SimilarVideoEngine.StepFor(probe.Duration), keyframes: false);
        }

        /// <summary>The sampling step as ffmpeg's frames per second.</summary>
        private static string RateFor(int step) => step == MediaSignature.FineStep ? "8" : $"1/{step}";

        private static MediaSignature WithFacts(MediaSignature frames, ProbeResult probe, int step, bool keyframes) => new()
        {
            Kind = MediaKind.Video, DurationSeconds = probe.Duration, Width = probe.Width, Height = probe.Height, VideoStep = step, KeyframeSampled = keyframes,
            Frames = frames.Frames, FramesMirror = frames.FramesMirror, FrameZoom = frames.FrameZoom, FrameQuads = frames.FrameQuads,
        };

        private static async Task<MediaSignature?> KeyframeSignatureAsync(string path, CancellationToken token, int most = int.MaxValue)
        {
            var probe = await ProbeAsync(path, video: true, token).ConfigureAwait(false);
            if (probe.Duration <= 0) return null;

            // Seeks straight to each sample time (one ffmpeg process, one input per sample, no accurate seek = the
            // keyframe at or before that time, one picture decoded each). Cost no longer depends on how the file
            // is encoded: a 100-minute 2.3 GB file took 401 s with a keyframe-only pass (every frame was a
            // keyframe) and 2.7 s this way. The step is a power of two so any two fast signatures line up.
            int step = FastStepFor(probe.Duration);
            int count = Math.Min(most, Math.Min(FastMaxSamples, (int)Math.Ceiling(probe.Duration / step)));
            if (count < 3) return null;

            var args = new List<string> { "-threads", "1" };
            var filter = new System.Text.StringBuilder();
            string size = SimilarVideoEngine.LargeFrameSide.ToString(CultureInfo.InvariantCulture);
            for (int i = 0; i < count; i++)
            {
                args.AddRange(new[] { "-noaccurate_seek", "-ss", (i * step).ToString(CultureInfo.InvariantCulture), "-i", path });
                filter.Append(CultureInfo.InvariantCulture, $"[{i}:v:0]scale={size}:{size}:flags=area,format=gray,trim=end_frame=1,setpts=PTS-STARTPTS[a{i}];");
            }
            for (int i = 0; i < count; i++) filter.Append($"[a{i}]");
            filter.Append(CultureInfo.InvariantCulture, $"concat=n={count}:v=1:a=0[o]");
            args.AddRange(new[] { "-filter_complex", filter.ToString(), "-map", "[o]", "-fps_mode", "passthrough", "-f", "rawvideo", "-pix_fmt", "gray", "-" });

            byte[] raw = await RunForBytesAsync(FfmpegExe, args, token, TimeSpan.FromMinutes(1)).ConfigureAwait(false);   // some files make ffmpeg hang here

            // A sample that produced no picture would shift every later one: use the exact reader instead.
            const int frameBytes = SimilarVideoEngine.LargeFrameSide * SimilarVideoEngine.LargeFrameSide;
            int expected = count * frameBytes;
            if (raw.Length != expected)
            {
                // Mostly the pictures simply end before the sound does. Without the last moments it is as good, and the exact reader takes up to 90 s.
                int got = raw.Length / frameBytes;
                if (most == int.MaxValue && got >= 3 && got >= count * 3 / 4) return await KeyframeSignatureAsync(path, token, got).ConfigureAwait(false);
                Log.Info($"Fast video read gave {raw.Length / frameBytes} of {count} pictures, using the exact reader: {path}");
                return null;
            }

            var frames = await Task.Run(() => SimilarVideoEngine.FromLargeFrames(raw, token), token).ConfigureAwait(false);
            return frames == null ? null : WithFacts(frames, probe, step, keyframes: true);
        }

        // Each sample is one disk seek, so on a spinning drive the time per file is about this number x 45 ms.
        // 32 is plenty to tell a copy from a different video (and 240 inputs would pass the Windows command-line limit).
        private const int FastMaxSamples = 32;

        /// <summary>Seconds between samples: 1, 2, 4, 8... so that at most <see cref="FastMaxSamples"/> fit in the video.</summary>
        internal static int FastStepFor(double durationSeconds)
        {
            int step = 1;
            while (durationSeconds / step > FastMaxSamples) step *= 2;
            return step;
        }

        // =================================================================
        //  Audio
        // =================================================================

        /// <summary>The whole soundtrack, however long: it is sketched while ffmpeg decodes it, never held in memory. Null when there is none, or only silence.</summary>
        private static async Task<MediaSignature?> AudioSignatureAsync(string path, CancellationToken token)
        {
            var sketcher = new AudioSketcher();
            await RunForBytesAsync(FfmpegExe, new[]
            {
                "-threads", "1", "-i", path, "-vn", "-sn", "-dn",
                "-ac", "1", "-ar", AudioSketch.SampleRate.ToString(CultureInfo.InvariantCulture), "-f", "s16le", "-",
            }, token, LongDecodeLimit, sink: (bytes, count) => sketcher.Add(bytes.AsSpan(0, count))).ConfigureAwait(false);
            return sketcher.Finish() is { } sound ? new MediaSignature { Kind = MediaKind.Audio, DurationSeconds = sound.Seconds, Sound = sound } : null;
        }

        private static readonly TimeSpan LongDecodeLimit = TimeSpan.FromMinutes(20);

        // =================================================================
        //  ffprobe / ffmpeg
        // =================================================================

        /// <summary>Duration (and for video, size corrected for rotation) in one ffprobe call.</summary>
        private static async Task<ProbeResult> ProbeAsync(string path, bool video, CancellationToken token)
        {
            var args = new List<string> { "-v", "error" };
            if (video) args.AddRange(new[] { "-select_streams", "v:0", "-show_entries", "stream=width,height:stream_tags=rotate:stream_side_data=rotation:format=duration" });
            else args.AddRange(new[] { "-show_entries", "format=duration" });
            args.AddRange(new[] { "-of", "default=noprint_wrappers=1", path });

            byte[] output = await RunForBytesAsync(FfprobeExe, args, token).ConfigureAwait(false);
            return ParseProbe(System.Text.Encoding.UTF8.GetString(output));
        }

        private static async Task ReadErrorsAsync(StreamReader from, Action<string>? onLine, CancellationToken token)
        {
            if (onLine == null) await from.ReadToEndAsync(token).ConfigureAwait(false);
            else while (await from.ReadLineAsync(token).ConfigureAwait(false) is { } line) onLine(line);
        }

        /// <summary>Copies the program's output, or hands it to <paramref name="sink"/>, telling <paramref name="onBytes"/> how much has arrived so far.</summary>
        private static async Task CopyOutputAsync(Stream from, MemoryStream to, Action<long>? onBytes, Action<byte[], int>? sink, CancellationToken token)
        {
            var chunk = new byte[64 * 1024];
            int read;
            while ((read = await from.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
            {
                if (sink != null) sink(chunk, read);
                else to.Write(chunk, 0, read);
                onBytes?.Invoke(to.Length);
            }
        }

        /// <summary>
        /// Runs a tool and returns its stdout. Empty on failure or on the
        /// per-file timeout; throws only when <paramref name="token"/> (the
        /// scan) is cancelled. stderr is drained in parallel so its pipe
        /// can't fill up and deadlock the process. With a <paramref name="sink"/> the output goes there and nothing is returned.
        /// </summary>
        internal static async Task<byte[]> RunForBytesAsync(string exe, IEnumerable<string> args, CancellationToken token, TimeSpan? limit = null, Action<long>? onBytes = null,
            Action<byte[], int>? sink = null, Action<string>? onErrorLine = null)
        {
            if (!File.Exists(exe)) return Array.Empty<byte>();

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            if (Path.GetFileNameWithoutExtension(exe).Equals("ffmpeg", StringComparison.OrdinalIgnoreCase))
            {
                psi.ArgumentList.Add("-nostdin");   // never wait on the console
                psi.ArgumentList.Add("-y");
            }
            foreach (string a in args) psi.ArgumentList.Add(a);

            var allowed = limit ?? ProcessTimeout;
            using var process = new Process { StartInfo = psi };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(allowed);

            try
            {
                process.Start();
                TrySetLowPriority(process);
                using var kill = timeout.Token.Register(() => TryKill(process));

                using var buffer = new MemoryStream();
                var stdout = CopyOutputAsync(process.StandardOutput.BaseStream, buffer, onBytes, sink, timeout.Token);
                var stderr = ReadErrorsAsync(process.StandardError, onErrorLine, timeout.Token);
                await stdout.ConfigureAwait(false);
                await stderr.ConfigureAwait(false);
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                return buffer.ToArray();
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                // Not logged per successful run (28k files), only the ones that go wrong.
                Log.Warn($"{Path.GetFileName(exe)} timed out after {allowed.TotalSeconds:0}s and was killed: {string.Join(' ', args.TakeLast(1))}");
                return Array.Empty<byte>();   // this file timed out - skip it
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                Log.Warn($"{Path.GetFileName(exe)} failed to run: {string.Join(' ', args.TakeLast(1))}", ex);
                return Array.Empty<byte>();
            }
            finally
            {
                TryKill(process);
            }
        }

        /// <summary>A scan of thousands of files must not starve the UI and the rest of Windows.</summary>
        private static void TrySetLowPriority(Process process)
        {
            try
            {
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                // already exited
            }
        }

        private static void TryKill(Process process)
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                // never started or already gone
            }
        }
    }
}
