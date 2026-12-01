using System.Diagnostics;
using System.Globalization;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// The bundled FFmpeg for every tool: where ffmpeg / ffprobe are, running ffmpeg with live progress (and stopping it when it hangs),
    /// a readable reason when it fails, and the length of a file. Moved out of the old Convert Files tool, unchanged.
    /// </summary>
    public static class Ffmpeg
    {
        /// <summary>Set by tests (or a settings page) to use a specific ffmpeg/ffprobe.</summary>
        public static string? PathOverride { get; set; }
        public static string? ProbePathOverride { get; set; }

        public static string Folder => FfmpegLocator.Folder;

        /// <summary>The bundled Engines\FFMPEG copy, else one on PATH, else null.</summary>
        public static string? Exe => FfmpegLocator.Resolve("ffmpeg", PathOverride);
        public static string? ProbeExe => FfmpegLocator.Resolve("ffprobe", ProbePathOverride);

        /// <summary>If ffmpeg writes nothing for this long it's treated as stuck and stopped.</summary>
        public static TimeSpan InactivityTimeout { get; set; } = TimeSpan.FromMinutes(3);

        private static readonly object SvtLock = new();
        private static string? _svtCheckedFor;
        private static bool _svtAvailable;

        /// <summary>Whether this ffmpeg has the fast SVT-AV1 encoder (checked once per ffmpeg).</summary>
        public static bool HasSvtAv1()
        {
            string? exe = Exe;
            if (exe == null) return false;
            lock (SvtLock)
            {
                if (_svtCheckedFor == exe) return _svtAvailable;
                bool found = false;
                try
                {
                    var psi = new ProcessStartInfo(exe)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    };
                    psi.ArgumentList.Add("-hide_banner");
                    psi.ArgumentList.Add("-encoders");
                    using var p = Process.Start(psi)!;
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    _ = p.StandardError.ReadToEndAsync();   // drained so ffmpeg never blocks on a full pipe
                    if (!p.WaitForExit(10_000))
                    {
                        try { p.Kill(true); } catch (Exception) { /* already gone */ }
                    }
                    string text = outTask.Wait(2_000) ? outTask.Result : "";
                    found = text.Contains("libsvtav1", StringComparison.Ordinal);
                }
                catch (Exception)
                {
                    found = false;
                }
                _svtCheckedFor = exe;
                _svtAvailable = found;
                return found;
            }
        }

        /// <summary>Length in seconds (0 if unknown - progress then jumps from 0 to 100).</summary>
        public static double ProbeDuration(string input)
        {
            string? exe = ProbeExe;
            if (exe == null) return 0;
            try
            {
                var psi = new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                foreach (string a in new[] { "-v", "error", "-show_entries", "format=duration", "-of", "default=nw=1:nk=1", input })
                    psi.ArgumentList.Add(a);
                using var p = Process.Start(psi)!;
                _ = p.StandardError.ReadToEndAsync();
                var outTask = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit((int)ProbeTimeout.For(input).TotalMilliseconds))
                {
                    try { p.Kill(true); } catch (Exception) { }
                    return 0;
                }
                return ParseDuration(outTask.Result);
            }
            catch (Exception)
            {
                return 0;
            }
        }

        /// <summary>Seconds from ffprobe's "format=duration" output, or 0.</summary>
        public static double ParseDuration(string ffprobeOutput) =>
            double.TryParse(ffprobeOutput.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) && d > 0 ? d : 0;

        /// <summary>
        /// Position from one line of "-progress pipe:1" output ("out_time_us=12345678",
        /// in microseconds; out_time_ms is also microseconds despite its name).
        /// </summary>
        public static double? ParseProgressSeconds(string line)
        {
            int eq = line.IndexOf('=');
            if (eq <= 0) return null;
            string key = line[..eq].Trim();
            if (key is not ("out_time_us" or "out_time_ms")) return null;
            return long.TryParse(line[(eq + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long us) && us >= 0 ? us / 1_000_000.0 : null;
        }

        /// <summary>Runs ffmpeg with "-progress pipe:1" and turns out_time into a percentage of <paramref name="durationSeconds"/>.</summary>
        public static async Task RunAsync(List<string> args, double durationSeconds, Action<double> onPercent, CancellationToken token)
        {
            string exe = Exe ?? throw new InvalidOperationException($"ffmpeg wasn't found in {Folder}.");
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-hide_banner");
            foreach (string a in args) psi.ArgumentList.Add(a);

            using var process = new Process { StartInfo = psi };
            var tail = new Queue<string>();
            long lastActivity = DateTime.UtcNow.Ticks;
            void Touch() => Interlocked.Exchange(ref lastActivity, DateTime.UtcNow.Ticks);

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                Touch();
                if (durationSeconds > 0 && ParseProgressSeconds(e.Data) is double seconds)
                    onPercent(Math.Min(99.5, seconds * 100.0 / durationSeconds));
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                Touch();
                lock (tail)
                {
                    tail.Enqueue(e.Data);
                    if (tail.Count > 30) tail.Dequeue();
                }
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            var exited = process.WaitForExitAsync(CancellationToken.None);
            while (true)
            {
                var done = await Task.WhenAny(exited, Task.Delay(200, CancellationToken.None)).ConfigureAwait(false);
                if (done == exited) break;

                bool stuck = DateTime.UtcNow - new DateTime(Interlocked.Read(ref lastActivity), DateTimeKind.Utc) > InactivityTimeout;
                if (token.IsCancellationRequested || stuck)
                {
                    try { process.Kill(entireProcessTree: true); } catch (Exception) { /* already gone */ }
                    await exited.ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    throw new TimeoutException($"ffmpeg stopped responding for {InactivityTimeout.TotalMinutes:0} minutes and was stopped - the file may be damaged.");
                }
            }
            process.WaitForExit();   // flushes the output events

            if (process.ExitCode != 0)
            {
                List<string> lines;
                lock (tail) lines = tail.ToList();
                throw new InvalidOperationException(FriendlyError(lines, process.ExitCode));
            }
            onPercent(100);
        }

        /// <summary>A readable reason from the end of ffmpeg's log.</summary>
        public static string FriendlyError(IReadOnlyList<string> stderrTail, int exitCode)
        {
            string all = string.Join("\n", stderrTail);
            if (all.Contains("matches no streams", StringComparison.OrdinalIgnoreCase))
            {
                if (all.Contains("0:a", StringComparison.Ordinal)) return "This file has no audio track.";
                if (all.Contains("0:v", StringComparison.Ordinal)) return "This file has no video track.";
            }
            if (all.Contains("Invalid data found when processing input", StringComparison.OrdinalIgnoreCase))
                return "The file couldn't be read - it may be damaged or not really a media file.";
            if (all.Contains("No space left on device", StringComparison.OrdinalIgnoreCase))
                return "The output drive is full.";
            if (all.Contains("Permission denied", StringComparison.OrdinalIgnoreCase))
                return "Access denied - the output folder can't be written to.";

            string? last = stderrTail.LastOrDefault(l => !string.IsNullOrWhiteSpace(l) && !l.StartsWith("  ", StringComparison.Ordinal));
            return last != null
                ? $"ffmpeg failed: {last.Trim()}"
                : string.Format(CultureInfo.InvariantCulture, "ffmpeg failed (exit code {0}).", exitCode);
        }
    }
}
