using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Modules;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Button = System.Windows.Controls.Button;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// The "Heartbeat and logs" section of Settings. While it is on screen, once a second it shows the same numbers the watchdog writes
    /// to heartbeat.log (<see cref="ResourceMonitor.Capture"/>) and follows the end of a log file as it grows. Nothing runs while the
    /// section is hidden. It only reads the files (shared, never locks them).
    /// </summary>
    public partial class DiagnosticsSettingsPanel : UserControl
    {
        private const int MaxLines = 600;
        private const long FirstReadBytes = 96 * 1024;

        // A log entry starts with a date; lines without one (exception stack traces) belong to the entry above.
        private static readonly Regex EntryStart = new(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d");
        private static readonly Regex ProblemStart = new(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d[.,]?\d* +(\[[^\]]*\] +)?(WARN|ERROR|FATAL|UI +NOT)");

        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
        private readonly List<string> _lines = new();
        private Decoder _decoder = Encoding.UTF8.GetDecoder();
        private string _path = "";
        private long _pos = -1;          // -1 = nothing read yet from this file
        private string _partial = "";    // the unfinished last line, completed by the next read
        private bool _skipFirst;         // the first read starts mid-file, so its first (cut) line is dropped
        private bool _dirty;

        public DiagnosticsSettingsPanel()
        {
            InitializeComponent();

            CmbSource.Items.Add(new ComboBoxItem { Content = Loc.T("Str_Settings_DgSrcBeat", "Heartbeat, warnings and errors"), Tag = DurableLog.FilePath });
            CmbSource.Items.Add(new ComboBoxItem { Content = Loc.T("Str_Settings_DgSrcApp", "Everything the app logs"), Tag = Path.Combine(Log.Folder, "smarttools.log") });
            CmbSource.SelectedIndex = 0;

            _timer.Tick += (_, _) => Refresh();
            IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is true) { Refresh(); _timer.Start(); }
                else _timer.Stop();
            };
            Unloaded += (_, _) => _timer.Stop();
        }

        // =================================================================
        //  Heartbeat
        // =================================================================

        private void Refresh()
        {
            try { ShowHeartbeat(); } catch (Exception ex) { Log.Warn("Live heartbeat view failed", ex); }
            if (ChkPause.IsChecked != true) PumpLog();
        }

        private void ShowHeartbeat()
        {
            var b = ResourceMonitor.Capture();
            bool stalled = ResourceMonitor.IsStalled;

            StateDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, stalled ? "StatusErrorFg" : "StatusSuccessFg");
            TxtState.Text = stalled ? Loc.T("Str_Settings_DgStalled", "Not responding") : Loc.T("Str_Settings_DgResponding", "Responding");
            if (ResourceMonitor.LastBeatTime == default)
            {
                TxtLastBeat.Text = Loc.T("Str_Settings_DgNoBeat", "No heartbeat written yet");
            }
            else
            {
                double ago = Math.Max(0, (DateTime.Now - ResourceMonitor.LastBeatTime).TotalSeconds);
                TxtLastBeat.Text = Loc.F("Str_Settings_DgLastBeat", "Last heartbeat {0} s ago (one every 5 s)", ago.ToString("0"));
            }

            ValUi.Text = $"{ResourceMonitor.UiLatencyMs:0} ms";
            ValWs.Text = $"{b.WorkingSetMb:N0} MB";
            ValPriv.Text = $"{b.PrivateMb:N0} MB";
            ValGc.Text = $"{b.GcMb:N0} MB";
            ValThreads.Text = b.Threads.ToString("N0");
            ValHandles.Text = b.Handles.ToString("N0");
            ValGui.Text = $"{b.Gdi:N0} / {b.User:N0}";
            ValFfmpeg.Text = b.Ffmpeg.ToString();

            TxtSystem.Text = b.System;
            TxtTool.Text = Loc.F("Str_Settings_DgTool", "Tool on screen: {0}", b.Tool.Length == 0 ? "-" : b.Tool);
            TxtActive.Text = Loc.F("Str_Settings_DgActive", "Running now: {0}", b.Active);
            TxtLast.Text = Loc.F("Str_Settings_DgLast", "Last logged action: {0}", b.Last.Length == 0 ? "-" : b.Last);
        }

        // =================================================================
        //  Log tail
        // =================================================================

        private void ResetSource()
        {
            _path = (CmbSource.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
            _lines.Clear();
            _decoder = Encoding.UTF8.GetDecoder();
            _partial = "";
            _pos = -1;
            _skipFirst = false;
            _dirty = true;
        }

        private void PumpLog()
        {
            if (_path.Length == 0) ResetSource();
            try
            {
                if (!File.Exists(_path))
                {
                    if (_lines.Count > 0 || _pos > 0) { _lines.Clear(); _pos = -1; _dirty = true; }
                    TxtLogInfo.Text = Loc.F("Str_Settings_DgNoFile", "{0} does not exist yet.", _path);
                    RenderLog();
                    return;
                }

                using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long length = stream.Length;
                if (_pos < 0)
                {
                    _pos = Math.Max(0, length - FirstReadBytes);
                    _skipFirst = _pos > 0;
                }
                else if (length < _pos)   // the file was rolled over or emptied: start again from the top
                {
                    _lines.Clear();
                    _decoder = Encoding.UTF8.GetDecoder();
                    _partial = "";
                    _pos = 0;
                    _skipFirst = false;
                    _dirty = true;
                }

                if (length > _pos)
                {
                    stream.Seek(_pos, SeekOrigin.Begin);
                    var buffer = new byte[(int)Math.Min(length - _pos, 1 << 20)];
                    int read = stream.Read(buffer, 0, buffer.Length);
                    _pos += read;
                    var chars = new char[_decoder.GetCharCount(buffer, 0, read)];
                    int n = _decoder.GetChars(buffer, 0, read, chars, 0);
                    AddLogText(new string(chars, 0, n));
                }
                TxtLogInfo.Text = Loc.F("Str_Settings_DgLogInfo", "{0} - {1} lines shown (the last {2} are kept)", _path, _lines.Count.ToString("N0"), MaxLines);
            }
            catch (Exception ex)
            {
                TxtLogInfo.Text = Loc.F("Str_Settings_DgReadFail", "Couldn't read {0}: {1}", _path, ex.Message);
            }
            RenderLog();
        }

        private void AddLogText(string text)
        {
            text = _partial + text;
            int start = 0;
            if (_skipFirst)
            {
                int cut = text.IndexOf('\n');
                if (cut < 0) { _partial = text; return; }   // still inside the cut line
                start = cut + 1;
                _skipFirst = false;
            }

            while (true)
            {
                int end = text.IndexOf('\n', start);
                if (end < 0) break;
                _lines.Add(text.Substring(start, end - start).TrimEnd('\r'));
                start = end + 1;
                _dirty = true;
            }
            _partial = text.Substring(start);
            if (_lines.Count > MaxLines) _lines.RemoveRange(0, _lines.Count - MaxLines);
        }

        private void RenderLog()
        {
            if (!_dirty) return;
            _dirty = false;

            bool onlyProblems = ChkProblems.IsChecked == true;
            var sb = new StringBuilder();
            bool showing = true;
            foreach (string line in _lines)
            {
                if (onlyProblems)
                {
                    if (EntryStart.IsMatch(line)) showing = ProblemStart.IsMatch(line);
                    if (!showing) continue;
                }
                sb.Append(line).Append('\n');
            }

            double offset = TxtLog.VerticalOffset;
            TxtLog.Text = sb.ToString();
            if (ChkFollow.IsChecked == true) TxtLog.ScrollToEnd();
            else TxtLog.ScrollToVerticalOffset(offset);
        }

        // =================================================================
        //  Buttons
        // =================================================================

        private void CmbSource_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded && !IsVisible) { _path = ""; return; }
            ResetSource();
            PumpLog();
        }

        private void Filter_Changed(object sender, RoutedEventArgs e)
        {
            _dirty = true;
            RenderLog();
        }

        private void Pause_Click(object sender, RoutedEventArgs e)
        {
            if (ChkPause.IsChecked != true) PumpLog();
        }

        /// <summary>Empties what the view shows; the file is not touched, and only lines written from now on appear.</summary>
        private void BtnClearView_Click(object sender, RoutedEventArgs e)
        {
            _lines.Clear();
            _partial = "";
            _skipFirst = false;
            _dirty = true;
            if (_pos >= 0) { try { _pos = new FileInfo(_path).Length; } catch { } }
            RenderLog();
        }

        private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            Directory.CreateDirectory(Log.Folder);
            string target = File.Exists(_path) ? _path : Log.Folder;
            if (ShellExplorer.Show(target) != ShellExplorer.ShowResult.Shown)
                AppModal.Show(Loc.F("Str_Settings_MsgCantOpenFolder", "Couldn't open {0}.", Log.Folder),
                    Loc.T("Str_Settings_DgLogHeader", "Logs"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
