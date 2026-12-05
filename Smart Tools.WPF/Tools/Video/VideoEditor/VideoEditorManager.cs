using Smart_Tools.WPF.Models;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Smart_Tools.WPF.Models
{
    /// <summary>How the Video Editor is set up, plus the open project (kept so work survives closing the app).</summary>
    public sealed class VideoEditorSettings
    {
        /// <summary>The open project as project-file JSON (read back through <c>ProjectFiles.TryRead</c>, which sanitizes it).</summary>
        public string? ProjectJson { get; set; }

        public Smart_Tools.WPF.Controllers.ExportFormat Format { get; set; } = Smart_Tools.WPF.Controllers.ExportFormat.Mp4;
        public Smart_Tools.WPF.Controllers.ExportSize Size { get; set; } = Smart_Tools.WPF.Controllers.ExportSize.Project;
        public Smart_Tools.WPF.Controllers.ExportQuality Quality { get; set; } = Smart_Tools.WPF.Controllers.ExportQuality.Standard;
        public bool Snap { get; set; } = true;
        public double Zoom { get; set; } = 40;
        public double PreviewVolume { get; set; } = 1;
    }

    public sealed record ExportResult(bool Ok, string Path, string Error, TimeSpan Elapsed, string Encoder);
}

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Video Editor - running ffprobe/ffmpeg: reading files, the still frame and the short preview clips the editor
    /// shows, and the export (graphics-card encoder first, the processor's when that fails). Every file is made in a
    /// temporary folder first; the export is renamed to a free name at the end, so a stop or an error never leaves a
    /// half-written video and never replaces one.
    /// </summary>
    public static class VideoEditorManager
    {
        private const string SettingsName = "video_editor";

        public static VideoEditorSettings LoadSettings() => JsonSettings.Load<VideoEditorSettings>(SettingsName);
        public static void SaveSettings(VideoEditorSettings s) => JsonSettings.Save(SettingsName, s);

        public static string? Ffmpeg => VideoReplayManager.FfmpegExe;
        public static string? Ffprobe => VideoReplayManager.FfprobeExe;

        /// <summary>Videos\Smart Tools\Video Editor.</summary>
        public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Smart Tools", "Video Editor");

        /// <summary>The font titles are drawn with (Segoe UI, else Arial, else the first .ttf found).</summary>
        public static string FontFile
        {
            get
            {
                string fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
                foreach (string name in new[] { "segoeuib.ttf", "segoeui.ttf", "arialbd.ttf", "arial.ttf" })
                {
                    string path = Path.Combine(fonts, name);
                    if (File.Exists(path)) return path;
                }
                try { return Directory.EnumerateFiles(fonts, "*.ttf").FirstOrDefault() ?? ""; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
            }
        }

        /// <summary>A Windows font with Chinese and Japanese characters, for title lines that need them ("" when none is there).</summary>
        public static string CjkFontFile => FirstFont("YuGothB.ttc", "msyhbd.ttc", "YuGothM.ttc", "msyh.ttc", "msgothic.ttc", "simsun.ttc");

        /// <summary>A Windows font with Korean characters ("" when none is there).</summary>
        public static string KoreanFontFile => FirstFont("malgunbd.ttf", "malgun.ttf");

        private static string FirstFont(params string[] names)
        {
            string fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            return names.Select(n => Path.Combine(fonts, n)).FirstOrDefault(File.Exists) ?? "";
        }

        // =================================================================
        //  Temporary folders
        // =================================================================

        private static readonly string Root = Path.Combine(Path.GetTempPath(), "Smart Tools", "Video Editor");
        private static readonly string Session = Path.Combine(Root, Environment.ProcessId.ToString());

        /// <summary>A new empty folder for one render (inside this run's own folder).</summary>
        private static string NewWork()
        {
            string dir = Path.Combine(Session, Guid.NewGuid().ToString("N")[..10]);
            Directory.CreateDirectory(dir);
            return dir;
        }

        /// <summary>Removes this run's temporary files, and those of runs that are no longer open.</summary>
        public static void CleanTemp(bool thisRunToo)
        {
            try
            {
                if (!Directory.Exists(Root)) return;
                foreach (string dir in Directory.EnumerateDirectories(Root))
                {
                    bool mine = string.Equals(dir, Session, StringComparison.OrdinalIgnoreCase);
                    if (mine && !thisRunToo) continue;
                    if (!mine && int.TryParse(Path.GetFileName(dir), out int pid) && IsRunning(pid)) continue;
                    try { Directory.Delete(dir, recursive: true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a preview still open; next time */ }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        private static bool IsRunning(int pid)
        {
            try { using var p = Process.GetProcessById(pid); return !p.HasExited && p.ProcessName.Contains("SmartTools", StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return false; }
        }

        public static void DeleteWork(string? file)
        {
            if (string.IsNullOrEmpty(file)) return;
            try
            {
                string? dir = Path.GetDirectoryName(file);
                if (dir != null && dir.StartsWith(Session, StringComparison.OrdinalIgnoreCase) && Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        // =================================================================
        //  Reading files
        // =================================================================

        private static readonly ConcurrentDictionary<string, (DateTime Stamp, MediaFileInfo Info)> ProbeCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly SemaphoreSlim ProbeGate = new(3);

        /// <summary>What ffprobe says about a file (cached while the file is unchanged); null when it is not a video or sound.</summary>
        public static async Task<MediaFileInfo?> ProbeAsync(string path, CancellationToken token)
        {
            if (Ffprobe is not { } exe || !SafeIo.TryGetWriteTime(path, out DateTime stamp)) return null;
            if (ProbeCache.TryGetValue(path, out var hit) && hit.Stamp == stamp) return hit.Info;
            await ProbeGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var run = await RunAsync(exe, new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", path }, null, ProbeTimeout.For(path), token).ConfigureAwait(false);
                var info = run.Code == 0 ? ProjectFiles.ParseProbe(path, run.Output) : null;
                if (info != null && info.Seconds > 0) ProbeCache[path] = (stamp, info);
                return info is { Seconds: > 0 } ? info : null;
            }
            finally
            {
                ProbeGate.Release();
            }
        }

        // =================================================================
        //  Preview
        // =================================================================

        /// <summary>A still picture of the result at <paramref name="time"/> (JPEG path), or null when ffmpeg could not make it.</summary>
        public static async Task<string?> RenderFrameAsync(VideoProject project, VideoProjectFrame frame, double time, CancellationToken token)
        {
            if (Ffmpeg is not { } exe) return null;
            var (cut, offset) = TimelineMath.From(project, time);
            string work = NewWork();
            string output = Path.Combine(work, "frame.jpg");
            var plan = RenderPlanner.Build(new RenderRequest(cut, TimelineMath.PreviewFrame(frame), RenderTarget.Frame, output, FontFile, work, offset, 0.1, CjkFontFile: CjkFontFile, KoreanFontFile: KoreanFontFile));
            var run = await RunPlanAsync(exe, plan, null, TimeSpan.FromSeconds(60), token).ConfigureAwait(false);
            if (run.Code == 0 && File.Exists(output)) return output;
            if (!token.IsCancellationRequested) Log.Info("Video Editor frame failed: " + string.Join(" | ", run.Errors.TakeLast(3)));
            DeleteWork(output);
            return null;
        }

        /// <summary>A short, small video of the result from <paramref name="start"/> for <paramref name="seconds"/> (path), or null.</summary>
        public static async Task<string?> RenderChunkAsync(VideoProject project, VideoProjectFrame frame, double start, double seconds, CancellationToken token)
        {
            if (Ffmpeg is not { } exe) return null;
            var (cut, offset) = TimelineMath.From(project, start);
            string work = NewWork();
            string output = Path.Combine(work, "chunk.mp4");
            var plan = RenderPlanner.Build(new RenderRequest(cut, TimelineMath.PreviewFrame(frame), RenderTarget.PreviewChunk, output, FontFile, work, offset, seconds, CjkFontFile: CjkFontFile, KoreanFontFile: KoreanFontFile));
            var run = await RunPlanAsync(exe, plan, null, TimeSpan.FromMinutes(2), token).ConfigureAwait(false);
            if (run.Code == 0 && File.Exists(output)) return output;
            if (!token.IsCancellationRequested) Log.Info("Video Editor preview failed: " + string.Join(" | ", run.Errors.TakeLast(3)));
            DeleteWork(output);
            return null;
        }

        // =================================================================
        //  Export
        // =================================================================

        /// <summary>
        /// Makes the finished video. <paramref name="target"/> is the wanted file; the result goes to a free name next
        /// to it. <paramref name="progress"/> gets 0..1.
        /// </summary>
        public static async Task<ExportResult> ExportAsync(VideoProject project, VideoProjectFrame frame, ExportFormat format, ExportQuality quality, string target,
                                                           IProgress<double>? progress, CancellationToken token)
        {
            var clock = Stopwatch.StartNew();
            if (Ffmpeg is not { } exe) return new ExportResult(false, "", "no ffmpeg", clock.Elapsed, "");
            string? folder = Path.GetDirectoryName(target);
            if (string.IsNullOrEmpty(folder)) return new ExportResult(false, "", "bad path", clock.Elapsed, "");
            Directory.CreateDirectory(folder);

            string work = NewWork();
            string temp = Path.Combine(folder, $"~{Path.GetFileNameWithoutExtension(target)}.{Guid.NewGuid().ToString("N")[..6]}.partial{ProjectFiles.FileExtension(format)}");
            double total = TimelineMath.Length(project);
            var errors = new List<string>();
            try
            {
                foreach (var (name, videoArgs) in await EncodersAsync(exe, format, quality, token).ConfigureAwait(false))
                {
                    token.ThrowIfCancellationRequested();
                    var plan = RenderPlanner.Build(new RenderRequest(project, frame, RenderTarget.Export, temp, FontFile, work,
                        VideoCodecArgs: videoArgs, AudioCodecArgs: ProjectFiles.AudioArgs(format, quality), OutputArgs: ProjectFiles.OutputArgs(format), CjkFontFile: CjkFontFile, KoreanFontFile: KoreanFontFile));
                    var run = await RunPlanAsync(exe, plan, line =>
                    {
                        if (ProjectFiles.ProgressSeconds(line) is double s && total > 0) progress?.Report(Math.Clamp(s / total, 0, 1));
                    }, Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);

                    if (run.Code == 0 && File.Exists(temp) && new FileInfo(temp).Length > 0)
                    {
                        string final = SafeFileOps.UniquePath(target);
                        File.Move(temp, final);
                        progress?.Report(1);
                        return new ExportResult(true, final, "", clock.Elapsed, name);
                    }
                    errors = run.Errors;
                    SafeFileOps.TryDelete(temp);
                    Log.Info($"Video Editor export with {name} failed: {string.Join(" | ", run.Errors.TakeLast(4))}");
                    if (name != "libx264" && name != "libvpx-vp9") lock (FailedEncoders) FailedEncoders.Add(name);
                    // A problem with a clip (damaged, missing, full disk) will not go away with another encoder.
                    if (ProjectFiles.PlainError(run.Errors) is "damaged" or "missing" or "denied" or "full") break;
                }
                return new ExportResult(false, "", ProjectFiles.PlainError(errors), clock.Elapsed, "");
            }
            catch (OperationCanceledException)
            {
                SafeFileOps.TryDelete(temp);
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SafeFileOps.TryDelete(temp);
                return new ExportResult(false, "", ex.Message, clock.Elapsed, "");
            }
            finally
            {
                try { Directory.Delete(work, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        private static readonly HashSet<string> FailedEncoders = new();

        /// <summary>
        /// Encoders to try in order: for "High" quality only the processor's (best picture); otherwise the graphics card's
        /// first (much faster; shared list with Video Replay) and the processor's last. WebM is always VP9.
        /// </summary>
        private static async Task<List<(string Name, List<string> Args)>> EncodersAsync(string ffmpeg, ExportFormat format, ExportQuality quality, CancellationToken token)
        {
            var software = format == ExportFormat.Webm ? "libvpx-vp9" : "libx264";
            var list = new List<(string, List<string>)>();
            if (format != ExportFormat.Webm && quality != ExportQuality.High)
            {
                var order = await VideoReplayManager.EncoderOrderAsync(ffmpeg, token).ConfigureAwait(false);
                lock (FailedEncoders) order.RemoveAll(e => FailedEncoders.Contains(e) || e == "libx264");
                foreach (string e in order) list.Add((e, VideoReplayManager.EncoderArgs(e)));
            }
            list.Add((software, ProjectFiles.SoftwareVideoArgs(format, quality)));
            return list;
        }

        // =================================================================
        //  Running ffmpeg
        // =================================================================

        public sealed record ToolRun(int Code, string Output, List<string> Errors);

        private static async Task<ToolRun> RunPlanAsync(string exe, RenderPlan plan, Action<string>? onLine, TimeSpan timeout, CancellationToken token)
        {
            await File.WriteAllTextAsync(plan.ScriptPath, plan.FilterScript, new UTF8Encoding(false), token).ConfigureAwait(false);
            foreach (var (file, text) in plan.TextFiles)
                await File.WriteAllTextAsync(file, text, new UTF8Encoding(false), token).ConfigureAwait(false);
            return await RunAsync(exe, plan.Args, onLine, timeout, token).ConfigureAwait(false);
        }

        /// <summary>Runs a tool with both outputs read as they come, killed on cancel or when the time is up; keeps the last error lines.</summary>
        public static async Task<ToolRun> RunAsync(string exe, IEnumerable<string> args, Action<string>? onLine, TimeSpan timeout, CancellationToken token)
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (string a in args) psi.ArgumentList.Add(a);

            using var p = new Process { StartInfo = psi };
            var output = new StringBuilder();
            var errors = new List<string>();
            p.OutputDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                lock (output)
                {
                    output.AppendLine(e.Data);
                    if (output.Length > 262_144) output.Remove(0, output.Length - 131_072);
                }
                onLine?.Invoke(e.Data);
            };
            p.ErrorDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                lock (errors)
                {
                    errors.Add(e.Data);
                    if (errors.Count > 40) errors.RemoveAt(0);
                }
            };
            p.Start();
            try { p.StandardInput.Close(); } catch (IOException) { }
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { /* exited already */ }
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (timeout != Timeout.InfiniteTimeSpan) limit.CancelAfter(timeout);
            try
            {
                await p.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch (Exception) { /* already gone */ }
                await p.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                lock (errors) { errors.Add("timed out"); return new ToolRun(-1, "", errors.ToList()); }
            }
            p.WaitForExit();
            lock (output) lock (errors) return new ToolRun(p.ExitCode, output.ToString(), errors.ToList());
        }
    }
}
