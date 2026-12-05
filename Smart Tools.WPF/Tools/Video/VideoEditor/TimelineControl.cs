using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Cursors = System.Windows.Input.Cursors;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using FlowDirection = System.Windows.FlowDirection;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace Smart_Tools.WPF.Controls
{
    /// <summary>Which row of the timeline.</summary>
    public enum TimelineRow { Ruler, Video, Titles, Audio1, Audio2, None }

    /// <summary>
    /// The Video Editor's timeline, drawn by hand: a ruler, the video track, the title track and two audio tracks.
    /// Click picks (Ctrl adds), drag moves, drag an edge trims, click the ruler or empty space moves the playhead,
    /// wheel scrolls, Ctrl+wheel zooms, Esc cancels a drag. While dragging, the edited project is drawn live; the
    /// change is handed out once on release (<see cref="ProjectEdited"/>), so one drag is one undo step.
    /// Colours are theme tokens, read on each draw.
    /// </summary>
    public sealed class TimelineControl : FrameworkElement
    {
        private const double HeaderWidth = 84;
        private const double EdgeGrip = 7;
        private static readonly (TimelineRow Row, double Height)[] Rows =
        {
            (TimelineRow.Ruler, 26), (TimelineRow.Video, 62), (TimelineRow.Titles, 34), (TimelineRow.Audio1, 42), (TimelineRow.Audio2, 42),
        };

        private VideoProject _project = VideoProject.Empty("");
        private VideoProject? _live;                 // the project while a drag changes it
        private double _playhead, _pps = 40, _scroll;
        private double? _snapLine, _insertLine;

        public TimelineControl()
        {
            Focusable = true;
            AllowDrop = true;
            ClipToBounds = true;
            ThemeManager.ThemeChanged += (_, _) => InvalidateVisual();
        }

        // =================================================================
        //  What the view sets and hears
        // =================================================================

        public VideoProject Project
        {
            get => _project;
            set { _project = value; _live = null; InvalidateVisual(); }
        }

        public HashSet<string> Selection { get; } = new();

        public Func<string, bool>? IsMissing { get; set; }

        public bool SnapOn { get; set; } = true;

        /// <summary>Names shown on the track headers (the view localizes them).</summary>
        public string[] TrackNames { get; set; } = { "Video", "Titles", "Audio 1", "Audio 2" };

        public double Playhead
        {
            get => _playhead;
            set { _playhead = Math.Max(0, value); InvalidateVisual(); }
        }

        /// <summary>Zoom: pixels per second (2 .. 400).</summary>
        public double PixelsPerSecond
        {
            get => _pps;
            set { _pps = Math.Clamp(value, 2, 400); ViewChanged?.Invoke(this, EventArgs.Empty); InvalidateVisual(); }
        }

        /// <summary>The time at the left edge of the tracks.</summary>
        public double ScrollSeconds
        {
            get => _scroll;
            set { _scroll = Math.Clamp(value, 0, Math.Max(0, ContentSeconds - VisibleSeconds * 0.5)); ViewChanged?.Invoke(this, EventArgs.Empty); InvalidateVisual(); }
        }

        public double VisibleSeconds => Math.Max(0.1, (ActualWidth - HeaderWidth) / _pps);

        /// <summary>How far the timeline can be scrolled: the project plus some room to drop things after it.</summary>
        public double ContentSeconds => TimelineMath.Length(_live ?? _project) + Math.Max(10, VisibleSeconds * 0.5);

        public event EventHandler<(double Time, bool Final)>? PlayheadMoved;
        public event EventHandler? SelectionChanged;
        public event EventHandler<VideoProject>? ProjectEdited;
        public event EventHandler? ViewChanged;
        public event EventHandler<(string[] Paths, TimelineRow Row, double Time)>? MediaDropped;
        public event EventHandler<(string? Id, double Time)>? MenuRequested;
        public event EventHandler<string>? ItemDoubleClicked;

        /// <summary>Fits the whole project in view.</summary>
        public void ZoomToFit()
        {
            double len = Math.Max(5, TimelineMath.Length(_project));
            PixelsPerSecond = Math.Max(2, (ActualWidth - HeaderWidth - 30) / len);
            ScrollSeconds = 0;
        }

        /// <summary>Zooms in or out by <paramref name="factor"/>, keeping the time under <paramref name="anchorX"/> (or the playhead) still.</summary>
        public void Zoom(double factor, double? anchorX = null)
        {
            double x = anchorX ?? XOf(_playhead);
            if (x < HeaderWidth || x > ActualWidth) x = HeaderWidth + (ActualWidth - HeaderWidth) / 2;
            double t = TimeOf(x);
            _pps = Math.Clamp(_pps * factor, 2, 400);
            _scroll = Math.Max(0, t - (x - HeaderWidth) / _pps);
            ViewChanged?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
        }

        /// <summary>Scrolls so <paramref name="time"/> is in view (used while playing).</summary>
        public void Reveal(double time)
        {
            if (time < _scroll || time > _scroll + VisibleSeconds * 0.92) ScrollSeconds = Math.Max(0, time - VisibleSeconds * 0.1);
        }

        // =================================================================
        //  Geometry
        // =================================================================

        private double XOf(double t) => HeaderWidth + (t - _scroll) * _pps;
        private double TimeOf(double x) => Math.Max(0, _scroll + (x - HeaderWidth) / _pps);

        private static (double Top, double Height) RowBand(TimelineRow row)
        {
            double y = 0;
            foreach (var (r, h) in Rows)
            {
                if (r == row) return (y, h);
                y += h + (r == TimelineRow.Ruler ? 0 : 2);
            }
            return (0, 0);
        }

        private static TimelineRow RowAt(double y)
        {
            double top = 0;
            foreach (var (r, h) in Rows)
            {
                if (y >= top && y < top + h) return r;
                top += h + (r == TimelineRow.Ruler ? 0 : 2);
            }
            return TimelineRow.None;
        }

        protected override Size MeasureOverride(Size available)
        {
            double h = Rows.Sum(r => r.Height) + 2 * (Rows.Length - 1) + 4;
            return new Size(double.IsInfinity(available.Width) ? 600 : available.Width, h);
        }

        private enum Part { Body, Left, Right }

        private sealed record Hit(TimelineRow Row, string Id, Part Part, double Start, double End);

        /// <summary>The item under a point (the later video clip wins during a transition).</summary>
        private Hit? HitAt(Point pt)
        {
            if (pt.X < HeaderWidth) return null;
            var p = _project;
            var row = RowAt(pt.Y);
            double t = TimeOf(pt.X);
            Part PartOf(double s, double e)
            {
                double xs = XOf(s), xe = XOf(e);
                double grip = Math.Min(EdgeGrip, (xe - xs) / 3);
                return pt.X <= xs + grip ? Part.Left : pt.X >= xe - grip ? Part.Right : Part.Body;
            }
            switch (row)
            {
                case TimelineRow.Video:
                {
                    var starts = TimelineMath.VideoStarts(p.Video);
                    for (int i = p.Video.Count - 1; i >= 0; i--)
                    {
                        double s = starts[i], e = s + p.Video[i].Length;
                        if (t >= s && t <= e) return new Hit(row, p.Video[i].Id, PartOf(s, e), s, e);
                    }
                    break;
                }
                case TimelineRow.Titles:
                    foreach (var ti in p.Titles.Reverse())
                        if (t >= ti.Start && t <= ti.End) return new Hit(row, ti.Id, PartOf(ti.Start, ti.End), ti.Start, ti.End);
                    break;
                case TimelineRow.Audio1:
                case TimelineRow.Audio2:
                    int track = row == TimelineRow.Audio1 ? 0 : 1;
                    foreach (var a in p.Audio.Where(a => a.Track == track).Reverse())
                        if (t >= a.Start && t <= a.End) return new Hit(row, a.Id, PartOf(a.Start, a.End), a.Start, a.End);
                    break;
            }
            return null;
        }

        // =================================================================
        //  Drawing
        // =================================================================

        private Brush B(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= HeaderWidth + 10) return;
            var p = _live ?? _project;
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            var bg = B("CardBg", Brushes.Black);
            var rowBg = B("RowBg", Brushes.DimGray);
            var border = B("CardBorder", Brushes.Gray);
            var text = B("TextPrimary", Brushes.White);
            var muted = B("TextSecondary", Brushes.Gray);
            var accent = B("AccentColor", Brushes.DodgerBlue);
            var accentSoft = B("AccentColorSubtle", Brushes.SteelBlue);
            var warnFg = B("StatusWarningFg", Brushes.Orange);
            var warnBg = B("StatusWarningBg", Brushes.SaddleBrown);
            var okFg = B("StatusSuccessFg", Brushes.LimeGreen);
            var okBg = B("StatusSuccessBg", Brushes.DarkGreen);
            var errFg = B("StatusErrorFg", Brushes.Red);
            var infoFg = B("StatusInfoFg", Brushes.SkyBlue);
            var infoBg = B("StatusInfoBg", Brushes.DarkSlateBlue);

            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));

            // Track bands
            for (int i = 1; i < Rows.Length; i++)
            {
                var (top, height) = RowBand(Rows[i].Row);
                dc.DrawRectangle(rowBg, null, new Rect(HeaderWidth, top, w - HeaderWidth, height));
            }

            // Ruler
            DrawRuler(dc, w, text, muted, border, dpi);

            // Items (clipped to the track area)
            dc.PushClip(new RectangleGeometry(new Rect(HeaderWidth, 0, w - HeaderWidth, h)));
            DrawVideo(dc, p, accent, accentSoft, text, errFg, infoFg, infoBg, dpi);
            foreach (var t in p.Titles)
                DrawItem(dc, TimelineRow.Titles, t.Id, t.Start, t.End, warnBg, warnFg, "T  " + FirstLine(t.Text), text, dpi, false);
            foreach (var a in p.Audio)
                DrawItem(dc, a.Track == 0 ? TimelineRow.Audio1 : TimelineRow.Audio2, a.Id, a.Start, a.End, okBg, okFg,
                         "♪  " + System.IO.Path.GetFileName(a.Path), text, dpi, IsMissing?.Invoke(a.Path) == true, errFg);

            // Drop / reorder marker, snap line, playhead
            var guide = new Pen(warnFg, 2) { DashStyle = DashStyles.Dash };
            if (_insertLine is double il) dc.DrawLine(new Pen(accent, 3), new Point(XOf(il), RowBand(TimelineRow.Video).Top - 2), new Point(XOf(il), RowBand(TimelineRow.Video).Top + RowBand(TimelineRow.Video).Height + 2));
            if (_snapLine is double sl) dc.DrawLine(guide, new Point(XOf(sl), 0), new Point(XOf(sl), h));
            double px = XOf(_playhead);
            if (px >= HeaderWidth)
            {
                dc.DrawLine(new Pen(errFg, 1.5), new Point(px, 0), new Point(px, h));
                var head = new StreamGeometry();
                using (var g = head.Open())
                {
                    g.BeginFigure(new Point(px - 6, 0), true, true);
                    g.LineTo(new Point(px + 6, 0), true, false);
                    g.LineTo(new Point(px, 9), true, false);
                }
                head.Freeze();
                dc.DrawGeometry(errFg, null, head);
            }
            dc.Pop();

            // Track headers
            dc.DrawRectangle(bg, null, new Rect(0, 0, HeaderWidth, h));
            for (int i = 1; i < Rows.Length; i++)
            {
                var (top, height) = RowBand(Rows[i].Row);
                var ft = Text(TrackNames[i - 1], 11, muted, dpi, FontWeights.SemiBold, HeaderWidth - 14);
                dc.DrawText(ft, new Point(8, top + (height - ft.Height) / 2));
            }
            dc.DrawLine(new Pen(border, 1), new Point(HeaderWidth - 0.5, 0), new Point(HeaderWidth - 0.5, h));
            dc.Pop();
        }

        private void DrawRuler(DrawingContext dc, double w, Brush text, Brush muted, Brush border, double dpi)
        {
            var (top, height) = RowBand(TimelineRow.Ruler);
            dc.DrawLine(new Pen(border, 1), new Point(HeaderWidth, top + height - 0.5), new Point(w, top + height - 0.5));
            double[] steps = { 0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800 };
            double step = steps.FirstOrDefault(s => s * _pps >= 80, 3600);
            double minor = step / 5;
            var tick = new Pen(muted, 1);
            double first = Math.Floor(_scroll / minor) * minor;
            for (double t = first; XOf(t) < w; t += minor)
            {
                double x = XOf(t);
                if (x < HeaderWidth) continue;
                bool major = Math.Abs(t / step - Math.Round(t / step)) < 1e-6;
                dc.DrawLine(tick, new Point(x, top + height - (major ? 10 : 5)), new Point(x, top + height));
                if (major)
                {
                    var ft = Text(TimeText.Format(t, step < 1), 10, text, dpi, FontWeights.Normal, 200);
                    dc.DrawText(ft, new Point(x + 3, top + 3));
                }
            }
        }

        private void DrawVideo(DrawingContext dc, VideoProject p, Brush accent, Brush accentSoft, Brush text, Brush errFg, Brush infoFg, Brush infoBg, double dpi)
        {
            var starts = TimelineMath.VideoStarts(p.Video);
            var (top, height) = RowBand(TimelineRow.Video);
            for (int i = 0; i < p.Video.Count; i++)
            {
                var c = p.Video[i];
                DrawItem(dc, TimelineRow.Video, c.Id, starts[i], starts[i] + c.Length, accentSoft, accent,
                         System.IO.Path.GetFileName(c.Path) + (c.Muted ? "  🔇" : ""), text, dpi, IsMissing?.Invoke(c.Path) == true, errFg);
                // Transition: a band across the overlap with the kind's mark
                if (i > 0 && TimelineMath.TransitionSeconds(p.Video[i - 1], c) is double d and > 0)
                {
                    double x0 = XOf(starts[i]), x1 = XOf(starts[i] + d);
                    var band = new Rect(x0, top + height - 18, Math.Max(4, x1 - x0), 14);
                    dc.DrawRoundedRectangle(infoBg, new Pen(infoFg, 1), band, 4, 4);
                    var ft = Text("⇄", 10, infoFg, dpi, FontWeights.Bold, Math.Max(4, band.Width - 2));
                    dc.DrawText(ft, new Point(band.X + (band.Width - ft.Width) / 2, band.Y));
                }
            }
        }

        private void DrawItem(DrawingContext dc, TimelineRow row, string id, double start, double end, Brush fill, Brush edge, string label, Brush text, double dpi,
                              bool missing, Brush? missingBrush = null)
        {
            var (top, height) = RowBand(row);
            double x0 = XOf(start), x1 = XOf(end);
            if (x1 < HeaderWidth || x0 > ActualWidth) return;
            var rect = new Rect(x0 + 1, top + 3, Math.Max(2, x1 - x0 - 2), height - 6);
            bool picked = Selection.Contains(id);
            var pen = new Pen(missing ? missingBrush ?? edge : edge, picked ? 2.5 : 1);
            dc.DrawRoundedRectangle(fill, pen, rect, 5, 5);
            if (picked) dc.DrawRoundedRectangle(null, new Pen(edge, 1) { DashStyle = DashStyles.Dot }, new Rect(rect.X + 3, rect.Y + 3, Math.Max(1, rect.Width - 6), Math.Max(1, rect.Height - 6)), 3, 3);
            if (rect.Width > 24)
            {
                double visibleLeft = Math.Max(rect.X, HeaderWidth) + 6;
                var ft = Text(label, 11, missing ? missingBrush ?? text : text, dpi, FontWeights.SemiBold, Math.Max(4, rect.Right - visibleLeft - 6));
                dc.DrawText(ft, new Point(visibleLeft, rect.Y + 4));
                if (row == TimelineRow.Video && rect.Height > 34)
                {
                    var len = Text(TimeText.Format(end - start), 10, text, dpi, FontWeights.Normal, Math.Max(4, rect.Right - visibleLeft - 6));
                    len.SetForegroundBrush(text);
                    dc.PushOpacity(0.7);
                    dc.DrawText(len, new Point(visibleLeft, rect.Y + 20));
                    dc.Pop();
                }
            }
        }

        private static string FirstLine(string s)
        {
            string t = s.Replace("\r", "").Split('\n')[0];
            return t.Length > 60 ? t[..60] : t;
        }

        private FormattedText Text(string s, double size, Brush brush, double dpi, FontWeight weight, double maxWidth)
        {
            var ft = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal), size, brush, dpi)
            {
                MaxTextWidth = Math.Max(1, maxWidth),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            return ft;
        }

        // =================================================================
        //  Mouse
        // =================================================================

        private enum DragKind { None, Scrub, Video, VideoLeft, VideoRight, Title, TitleLeft, TitleRight, Audio, AudioLeft, AudioRight }

        private DragKind _drag;
        private Point _downAt;
        private bool _moved;
        private Hit? _hit;
        private TimelineVideoClip? _origVideo;
        private TimelineTitle? _origTitle;
        private TimelineAudio? _origAudio;

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            var pt = e.GetPosition(this);
            _downAt = pt;
            _moved = false;
            _hit = HitAt(pt);

            if (e.ClickCount == 2 && _hit != null)
            {
                ItemDoubleClicked?.Invoke(this, _hit.Id);
                e.Handled = true;
                return;
            }

            if (_hit == null || RowAt(pt.Y) == TimelineRow.Ruler)
            {
                if (pt.X < HeaderWidth) return;
                if (RowAt(pt.Y) != TimelineRow.Ruler && Selection.Count > 0 && Keyboard.Modifiers == ModifierKeys.None)
                {
                    Selection.Clear();
                    SelectionChanged?.Invoke(this, EventArgs.Empty);
                }
                _drag = DragKind.Scrub;
                MovePlayhead(TimeOf(pt.X), false);
                CaptureMouse();
                e.Handled = true;
                return;
            }

            bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            if (ctrl)
            {
                if (!Selection.Remove(_hit.Id)) Selection.Add(_hit.Id);
            }
            else if (!Selection.Contains(_hit.Id))
            {
                Selection.Clear();
                Selection.Add(_hit.Id);
            }
            SelectionChanged?.Invoke(this, EventArgs.Empty);

            _origVideo = _project.Video.FirstOrDefault(v => v.Id == _hit.Id);
            _origTitle = _project.Titles.FirstOrDefault(t => t.Id == _hit.Id);
            _origAudio = _project.Audio.FirstOrDefault(a => a.Id == _hit.Id);
            _drag = (_hit.Row, _hit.Part) switch
            {
                (TimelineRow.Video, Part.Left) => DragKind.VideoLeft,
                (TimelineRow.Video, Part.Right) => DragKind.VideoRight,
                (TimelineRow.Video, _) => DragKind.Video,
                (TimelineRow.Titles, Part.Left) => DragKind.TitleLeft,
                (TimelineRow.Titles, Part.Right) => DragKind.TitleRight,
                (TimelineRow.Titles, _) => DragKind.Title,
                (_, Part.Left) => DragKind.AudioLeft,
                (_, Part.Right) => DragKind.AudioRight,
                _ => DragKind.Audio,
            };
            CaptureMouse();
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var pt = e.GetPosition(this);
            if (_drag == DragKind.None)
            {
                var hit = HitAt(pt);
                Cursor = hit == null ? Cursors.Arrow : hit.Part == Part.Body ? Cursors.SizeAll : Cursors.SizeWE;
                return;
            }
            if (!_moved && Math.Abs(pt.X - _downAt.X) < 3 && Math.Abs(pt.Y - _downAt.Y) < 3) return;
            _moved = true;
            AutoScroll(pt.X);

            if (_drag == DragKind.Scrub)
            {
                MovePlayhead(TimeOf(pt.X), false);
                return;
            }

            double dt = (pt.X - _downAt.X) / _pps;
            double threshold = 8 / _pps;
            var points = SnapOn ? TimelineMath.Edges(_project, _hit!.Id).Append(_playhead).ToList() : new List<double>();
            _snapLine = null;
            _insertLine = null;

            double SnapTime(double t)
            {
                if (!SnapOn) return t;
                double s = TimelineMath.Snap(t, points, threshold, out bool hit);
                if (hit) _snapLine = s;
                return s;
            }

            // Snap whichever edge is nearer to something.
            double SnapMove(double start, double length)
            {
                if (!SnapOn) return start;
                double a = TimelineMath.Snap(start, points, threshold, out bool ha);
                double b = TimelineMath.Snap(start + length, points, threshold, out bool hb);
                if (ha && (!hb || Math.Abs(a - start) <= Math.Abs(b - start - length))) { _snapLine = a; return a; }
                if (hb) { _snapLine = b; return b - length; }
                return start;
            }

            switch (_drag)
            {
                case DragKind.Video when _origVideo != null:
                    _insertLine = InsertTime(TimeOf(pt.X), out _);
                    break;
                case DragKind.VideoRight when _origVideo != null:
                {
                    double end = SnapTime(_hit!.End + dt);
                    _live = TimelineEdit.TrimVideo(_project, _origVideo.Id, _origVideo.In, _origVideo.In + (end - _hit.Start));
                    break;
                }
                case DragKind.VideoLeft when _origVideo != null:
                    _live = TimelineEdit.TrimVideo(_project, _origVideo.Id, _origVideo.In + dt, _origVideo.Out);
                    break;
                case DragKind.Title when _origTitle != null:
                    _live = TimelineEdit.MoveTitle(_project, _origTitle.Id, SnapMove(_origTitle.Start + dt, _origTitle.Length));
                    break;
                case DragKind.TitleLeft when _origTitle != null:
                    _live = TimelineEdit.TrimTitle(_project, _origTitle.Id, Math.Min(SnapTime(_origTitle.Start + dt), _origTitle.End - TimelineMath.MinLength), _origTitle.End);
                    break;
                case DragKind.TitleRight when _origTitle != null:
                    _live = TimelineEdit.TrimTitle(_project, _origTitle.Id, _origTitle.Start, SnapTime(_origTitle.End + dt));
                    break;
                case DragKind.Audio when _origAudio != null:
                {
                    var row = RowAt(pt.Y);
                    int track = row == TimelineRow.Audio1 ? 0 : row == TimelineRow.Audio2 ? 1 : _origAudio.Track;
                    _live = TimelineEdit.MoveAudio(_project, _origAudio.Id, track, SnapMove(_origAudio.Start + dt, _origAudio.Length));
                    break;
                }
                case DragKind.AudioLeft when _origAudio != null:
                    _live = TimelineEdit.TrimAudio(_project, _origAudio.Id, SnapTime(_origAudio.Start + dt), _origAudio.End);
                    break;
                case DragKind.AudioRight when _origAudio != null:
                    _live = TimelineEdit.TrimAudio(_project, _origAudio.Id, _origAudio.Start, SnapTime(_origAudio.End + dt));
                    break;
            }
            InvalidateVisual();
        }

        /// <summary>Where dragged video clips would go: the boundary nearest <paramref name="time"/> (its time and the clip index).</summary>
        private double InsertTime(double time, out int index)
        {
            var v = _project.Video;
            var starts = TimelineMath.VideoStarts(v);
            index = v.Count;
            for (int i = 0; i < v.Count; i++)
            {
                if (time < starts[i] + v[i].Length / 2) { index = i; return starts[i]; }
            }
            return v.Count == 0 ? 0 : starts[^1] + v[^1].Length;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            var drag = _drag;
            var pt = e.GetPosition(this);
            EndDrag();
            if (drag == DragKind.Scrub)
            {
                MovePlayhead(_playhead, true);
                return;
            }
            if (!_moved) return;

            VideoProject? result = null;
            if (drag == DragKind.Video && _origVideo != null)
            {
                InsertTime(TimeOf(pt.X), out int index);
                var ids = _project.Video.Where(v => Selection.Contains(v.Id)).Select(v => v.Id).ToList();
                if (!ids.Contains(_origVideo.Id)) ids = new List<string> { _origVideo.Id };
                result = TimelineEdit.MoveVideo(_project, ids, index);
            }
            else if (_liveResult != null)
            {
                result = _liveResult;
            }
            _liveResult = null;
            if (result != null && !ReferenceEquals(result, _project)) ProjectEdited?.Invoke(this, result);
        }

        private VideoProject? _liveResult;

        private void EndDrag()
        {
            _liveResult = _live;
            _live = null;
            _drag = DragKind.None;
            _snapLine = null;
            _insertLine = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            InvalidateVisual();
        }

        protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _drag != DragKind.None)
            {
                _moved = false;
                EndDrag();
                _liveResult = null;
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (_drag != DragKind.None) { _moved = false; EndDrag(); _liveResult = null; }
        }

        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseRightButtonUp(e);
            var pt = e.GetPosition(this);
            if (pt.X < HeaderWidth) return;
            var hit = HitAt(pt);
            if (hit != null && !Selection.Contains(hit.Id))
            {
                Selection.Clear();
                Selection.Add(hit.Id);
                SelectionChanged?.Invoke(this, EventArgs.Empty);
                InvalidateVisual();
            }
            MenuRequested?.Invoke(this, (hit?.Id, TimeOf(pt.X)));
            e.Handled = true;
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                Zoom(e.Delta > 0 ? 1.25 : 0.8, e.GetPosition(this).X);
            else
                ScrollSeconds = _scroll - e.Delta / 120.0 * VisibleSeconds * 0.12;
            e.Handled = true;
        }

        private void AutoScroll(double x)
        {
            if (x > ActualWidth - 20) ScrollSeconds = _scroll + VisibleSeconds * 0.03;
            else if (x < HeaderWidth + 20 && _scroll > 0) ScrollSeconds = _scroll - VisibleSeconds * 0.03;
        }

        private void MovePlayhead(double t, bool final)
        {
            _playhead = Math.Max(0, t);
            InvalidateVisual();
            PlayheadMoved?.Invoke(this, (_playhead, final));
        }

        // =================================================================
        //  Drop (from the media list or Explorer)
        // =================================================================

        public const string MediaFormat = "SmartToolsVideoEditorMedia";

        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            bool ok = e.Data.GetDataPresent(MediaFormat) || e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            var pt = e.GetPosition(this);
            _insertLine = ok && RowAt(pt.Y) == TimelineRow.Video ? InsertTime(TimeOf(pt.X), out _) : null;
            _snapLine = ok && RowAt(pt.Y) is TimelineRow.Audio1 or TimelineRow.Audio2 or TimelineRow.Titles ? TimeOf(pt.X) : null;
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnDragLeave(DragEventArgs e)
        {
            base.OnDragLeave(e);
            _insertLine = null;
            _snapLine = null;
            InvalidateVisual();
        }

        protected override void OnDrop(DragEventArgs e)
        {
            base.OnDrop(e);
            _insertLine = null;
            _snapLine = null;
            InvalidateVisual();
            string[]? paths = e.Data.GetData(MediaFormat) as string[] ?? e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths is not { Length: > 0 }) return;
            var pt = e.GetPosition(this);
            var row = RowAt(pt.Y);
            if (row is TimelineRow.Ruler or TimelineRow.None) row = TimelineRow.Video;
            double time = TimeOf(pt.X);
            if (row == TimelineRow.Video) { InsertTime(time, out int index); time = index; }   // for video the "time" is the insert index
            MediaDropped?.Invoke(this, (paths, row, time));
            e.Handled = true;
        }
    }
}
