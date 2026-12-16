using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Cursors = System.Windows.Input.Cursors;
using FlowDirection = System.Windows.FlowDirection;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace Smart_Tools.WPF.Controls
{
    /// <summary>Shared by Music Studio's three editors: the project they draw, theme brushes and the pinned headers.</summary>
    public abstract class StudioCanvas : FrameworkElement
    {
        protected const double Header = 24;
        private Point _offset;
        private double _playhead = -1;

        public StudioProject Project { get; private set; } = new();
        public StudioPattern Pattern { get; private set; } = new();
        public StudioChannel? Channel { get; private set; }

        /// <summary>Raised once before a change, so the page can keep an undo step.</summary>
        public event Action? Editing;
        /// <summary>Raised after a change is complete.</summary>
        public event Action? Edited;
        /// <summary>Asks the page to play a note briefly.</summary>
        public event Action<StudioChannel, int>? Audition;
        public event Action<StudioChannel>? ChannelPicked;

        protected void BeginEdit() => Editing?.Invoke();
        protected void EndEdit() { Edited?.Invoke(); Refresh(); }
        protected void Play(StudioChannel channel, int key) => Audition?.Invoke(channel, key);
        protected void Pick(StudioChannel channel) => ChannelPicked?.Invoke(channel);

        public void Show(StudioProject project, StudioPattern pattern, StudioChannel? channel)
        {
            (Project, Pattern, Channel) = (project, pattern, channel);
            Refresh();
        }

        public void Refresh()
        {
            InvalidateMeasure();
            InvalidateVisual();
        }

        /// <summary>How far the ScrollViewer around this is scrolled; headers are drawn there so they stay put.</summary>
        public Point Offset
        {
            get => _offset;
            set { if (_offset == value) return; _offset = value; InvalidateVisual(); }
        }

        /// <summary>Playback position in ticks, or -1 for none.</summary>
        public double Playhead
        {
            get => _playhead;
            set { if (_playhead == value) return; _playhead = value; InvalidateVisual(); }
        }

        private Size _viewport;

        /// <summary>The visible size of the ScrollViewer around this; the editors stretch to fill it.</summary>
        public Size Viewport
        {
            get => _viewport;
            set { if (_viewport == value) return; _viewport = value; Refresh(); }
        }

        protected abstract Size Content { get; }
        protected override Size MeasureOverride(Size availableSize) => Content;

        protected Brush Theme(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

        protected void Label(DrawingContext dc, string text, double x, double y, double maxWidth, string brush = "TextSecondary", double size = 11.5)
        {
            var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, Theme(brush), VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                MaxTextWidth = Math.Max(1, maxWidth),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis
            };
            dc.DrawText(ft, new Point(x, y));
        }
    }

    /// <summary>The step grid: one row per channel, one cell per sixteenth.</summary>
    public sealed class BeatsCanvas : StudioCanvas
    {
        private const double Gutter = 150;
        private double Cell => Math.Max(26, Math.Floor((Viewport.Width - Gutter) / (Pattern.Bars * 16)));
        private double Row => Math.Clamp(Math.Floor((Viewport.Height - Header) / Math.Max(1, Project.Channels.Count)), 34, 120);
        private bool _painting, _adding;

        protected override Size Content => new(Gutter + Pattern.Bars * 16 * Cell, Header + Project.Channels.Count * Row);

        private StudioNote? NoteAt(StudioChannel channel, int step) =>
            Pattern.Notes.FirstOrDefault(n => n.Channel == channel.Id && n.Start / StudioProject.Step == step);

        protected override void OnRender(DrawingContext dc)
        {
            var size = RenderSize;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(size));
            var off = Theme("RowBg");
            var border = new Pen(Theme("CardBorder"), 1);
            var on = Theme("AccentColor");
            int steps = Pattern.Bars * 16;
            var rows = Project.Channels;
            var index = rows.Select((c, i) => (c.Id, i)).ToDictionary(x => x.Id, x => x.i);
            var lit = new HashSet<(int, int)>();
            foreach (var n in Pattern.Notes)
                if (index.TryGetValue(n.Channel, out int r)) lit.Add((r, n.Start / StudioProject.Step));

            for (int r = 0; r < rows.Count; r++)
                for (int s = 0; s < steps; s++)
                {
                    var rect = new Rect(Gutter + s * Cell + 2, Header + r * Row + 4, Cell - 4, Row - 8);
                    if (lit.Contains((r, s))) dc.DrawRoundedRectangle(on, null, rect, 5, 5);
                    else
                    {
                        dc.PushOpacity(s / 4 % 2 == 0 ? 1 : 0.55);
                        dc.DrawRoundedRectangle(off, border, rect, 5, 5);
                        dc.Pop();
                    }
                }

            if (Playhead >= 0)
            {
                int s = (int)(Playhead / StudioProject.Step);
                dc.PushOpacity(0.18);
                dc.DrawRectangle(on, null, new Rect(Gutter + s * Cell, Header, Cell, rows.Count * Row));
                dc.Pop();
            }

            double top = Offset.Y, left = Offset.X;
            dc.DrawRectangle(Theme("CardBg"), null, new Rect(left, Header, Gutter, size.Height));
            for (int r = 0; r < rows.Count; r++)
            {
                if (ReferenceEquals(rows[r], Channel))
                    dc.DrawRoundedRectangle(Theme("AccentColorSubtle"), null, new Rect(left, Header + r * Row + 3, Gutter - 6, Row - 6), 7, 7);
                Label(dc, rows[r].Name, left + 10, Header + r * Row + Row / 2 - 8, Gutter - 24, ReferenceEquals(rows[r], Channel) ? "AccentColor" : "TextPrimary", 12);
            }
            dc.DrawRectangle(Theme("CardBg"), null, new Rect(0, top, size.Width, Header));
            for (int beat = 0; beat < steps / 4; beat++)
            {
                double x = Gutter + beat * 4 * Cell;
                if (x < left + Gutter - 1) continue;
                Label(dc, $"{beat / 4 + 1}.{beat % 4 + 1}", x + 4, top + 4, 4 * Cell, beat % 4 == 0 ? "TextPrimary" : "TextSecondary");
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            var p = e.GetPosition(this);
            if (p.Y - Offset.Y < Header) return;
            int r = (int)Math.Floor((p.Y - Header) / Row);
            if (r < 0 || r >= Project.Channels.Count) return;
            var channel = Project.Channels[r];
            Pick(channel);
            if (p.X - Offset.X < Gutter) { Play(channel, channel.Key); return; }
            int s = (int)Math.Floor((p.X - Gutter) / Cell);
            if (s < 0 || s >= Pattern.Bars * 16) return;
            _adding = NoteAt(channel, s) == null;
            _painting = true;
            BeginEdit();
            Set(channel, s);
            CaptureMouse();
            if (_adding) Play(channel, channel.Key);
            e.Handled = true;
        }

        private void Set(StudioChannel channel, int step)
        {
            if (!_adding) Pattern.Notes.RemoveAll(n => n.Channel == channel.Id && n.Start / StudioProject.Step == step);
            else if (NoteAt(channel, step) == null)
                Pattern.Notes.Add(new StudioNote { Channel = channel.Id, Key = channel.Key, Start = step * StudioProject.Step, Length = StudioProject.Step });
            InvalidateVisual();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!_painting || Channel == null) return;
            int s = (int)Math.Floor((e.GetPosition(this).X - Gutter) / Cell);
            if (s >= 0 && s < Pattern.Bars * 16) Set(Channel, s);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!_painting) return;
            ReleaseMouseCapture();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            if (!_painting) return;
            _painting = false;
            EndEdit();
        }
    }

    /// <summary>The piano roll of the picked channel: draw, move, stretch and delete notes.</summary>
    public sealed class PianoRollCanvas : StudioCanvas
    {
        public const double KeyHeight = 16;
        private const double Gutter = 58;
        private double PerTick => Math.Max(1.1, (Viewport.Width - Gutter) / (Pattern.Bars * StudioProject.Bar));
        public bool ShowNoteNames { get; set; } = true;
        private StudioNote? _drag;
        private bool _resizing;
        private int _grabTicks, _lastLength = StudioProject.Ppq / 2;

        protected override Size Content => new(Gutter + Math.Floor(Pattern.Bars * StudioProject.Bar * PerTick), Header + 128 * KeyHeight);

        private static double Y(int key) => Header + (127 - key) * KeyHeight;
        private static bool IsBlack(int key) => (key % 12) is 1 or 3 or 6 or 8 or 10;

        protected override void OnRender(DrawingContext dc)
        {
            var size = RenderSize;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(size));
            var line = new Pen(Theme("CardBorder"), 1);
            var accent = Theme("AccentColor");
            double width = Pattern.Bars * StudioProject.Bar * PerTick;

            for (int k = 0; k < 128; k++)
            {
                if (IsBlack(k)) dc.DrawRectangle(Theme("RowBg"), null, new Rect(Gutter, Y(k), width, KeyHeight));
                if (k % 12 == 0) dc.DrawLine(line, new Point(Gutter, Y(k) + KeyHeight), new Point(Gutter + width, Y(k) + KeyHeight));
            }
            for (int t = 0; t <= Pattern.Bars * StudioProject.Bar; t += StudioProject.Step)
            {
                dc.PushOpacity(t % StudioProject.Bar == 0 ? 1 : t % StudioProject.Ppq == 0 ? 0.6 : 0.25);
                dc.DrawLine(line, new Point(Gutter + t * PerTick, Header), new Point(Gutter + t * PerTick, size.Height));
                dc.Pop();
            }
            if (Channel != null)
                foreach (var n in Pattern.Notes)
                {
                    if (n.Channel != Channel.Id) continue;
                    dc.PushOpacity(0.45 + 0.55 * n.Velocity / 127.0);
                    dc.DrawRoundedRectangle(accent, null, new Rect(Gutter + n.Start * PerTick + 0.5, Y(n.Key) + 1, Math.Max(4, n.Length * PerTick - 1), KeyHeight - 2), 4, 4);
                    dc.Pop();
                }
            if (Playhead >= 0)
                dc.DrawRectangle(accent, null, new Rect(Gutter + Playhead * PerTick, Header, 1.5, size.Height));

            double left = Offset.X, top = Offset.Y;
            dc.DrawRectangle(Theme("CardBg"), null, new Rect(left, Header, Gutter, size.Height));
            for (int k = 0; k < 128; k++)
            {
                var rect = new Rect(left, Y(k), Gutter - 6, KeyHeight - 1);
                dc.DrawRoundedRectangle(Theme(IsBlack(k) ? "TextSecondary" : "RowBg"), line, rect, 3, 3);
                if (ShowNoteNames) Label(dc, PitchNotation.Name(k), left + 6, Y(k), Gutter - 10, IsBlack(k) ? "CardBg" : k % 12 == 0 ? "AccentColor" : "TextPrimary", 10);
            }
            dc.DrawRectangle(Theme("CardBg"), null, new Rect(0, top, size.Width, Header));
            for (int b = 0; b < Pattern.Bars; b++)
            {
                double x = Gutter + b * StudioProject.Bar * PerTick;
                if (x < left + Gutter - 1) continue;
                Label(dc, (b + 1).ToString(), x + 4, top + 4, 60, "TextPrimary");
            }
        }

        private (int Tick, int Key) At(Point p) =>
            ((int)((p.X - Gutter) / PerTick), 127 - (int)Math.Floor((p.Y - Header) / KeyHeight));

        private StudioNote? Hit(int tick, int key) =>
            Pattern.Notes.LastOrDefault(n => n.Channel == Channel?.Id && n.Key == key && tick >= n.Start && tick < n.Start + Math.Max(n.Length, 4));

        private static int Snap(int tick) => Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) ? tick : tick / StudioProject.Step * StudioProject.Step;

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            var p = e.GetPosition(this);
            if (Channel == null || p.Y - Offset.Y < Header) return;
            var (tick, key) = At(p);
            if (key is < 0 or > 127) return;
            if (p.X - Offset.X < Gutter) { Play(Channel, key); return; }
            int end = Pattern.Bars * StudioProject.Bar;
            if (tick < 0 || tick >= end) return;

            BeginEdit();
            _drag = Hit(tick, key);
            if (_drag == null)
            {
                int start = Snap(tick);
                _drag = new StudioNote { Channel = Channel.Id, Key = key, Start = start, Length = Math.Min(_lastLength, end - start) };
                Pattern.Notes.Add(_drag);
                _resizing = false;
                _grabTicks = tick - start;
            }
            else
            {
                _resizing = (_drag.Start + _drag.Length - tick) * PerTick < 9;
                _grabTicks = tick - _drag.Start;
            }
            Play(Channel, key);
            CaptureMouse();
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            var (tick, key) = At(p);
            if (_drag == null)
            {
                var over = Hit(tick, key);
                Cursor = over != null && (over.Start + over.Length - tick) * PerTick < 9 ? Cursors.SizeWE : over != null ? Cursors.SizeAll : Cursors.Arrow;
                return;
            }
            int end = Pattern.Bars * StudioProject.Bar;
            if (_resizing)
            {
                int to = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) ? tick : Snap(tick) + StudioProject.Step;
                _drag.Length = Math.Clamp(to - _drag.Start, 3, end - _drag.Start);
            }
            else
            {
                _drag.Start = Math.Clamp(Snap(tick - _grabTicks), 0, end - 1);
                int to = Math.Clamp(key, 0, 127);
                if (to != _drag.Key && Channel != null) Play(Channel, to);
                _drag.Key = to;
            }
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (_drag != null) ReleaseMouseCapture();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            if (_drag == null) return;
            _lastLength = _drag.Length;
            _drag = null;
            EndEdit();
        }

        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            var (tick, key) = At(e.GetPosition(this));
            if (_drag != null || Hit(tick, key) is not { } note) return;
            BeginEdit();
            Pattern.Notes.Remove(note);
            EndEdit();
            e.Handled = true;
        }
    }

    /// <summary>The song timeline: patterns placed as clips on lanes.</summary>
    public sealed class SongCanvas : StudioCanvas
    {
        private const double BarWidth = 76;
        private double Lane => Math.Max(46, Math.Floor((Viewport.Height - Header) / LaneCount));
        private const int Lanes = 8;
        private StudioClip? _drag;
        private int _grabBars;

        private int Bars => Math.Max(32, 8 + (Project.Clips.Count == 0 ? 0 : Project.Clips.Max(c => c.Bar + Length(c))));
        private StudioPattern? Of(StudioClip clip) => Project.Patterns.FirstOrDefault(x => x.Id == clip.Pattern);
        private int Length(StudioClip clip) => Of(clip)?.Bars ?? 1;
        private int LaneCount => Math.Max(Lanes, Project.Clips.Count == 0 ? 0 : Project.Clips.Max(c => c.Lane) + 1);

        protected override Size Content => new(Math.Max(Bars * BarWidth, Viewport.Width), Header + LaneCount * Lane);

        protected override void OnRender(DrawingContext dc)
        {
            var size = RenderSize;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(size));
            var line = new Pen(Theme("CardBorder"), 1);
            var accent = Theme("AccentColor");
            for (int l = 0; l < LaneCount; l++)
                if (l % 2 == 1) dc.DrawRectangle(Theme("RowBg"), null, new Rect(0, Header + l * Lane, size.Width, Lane));
            for (int b = 0; b <= Bars; b++)
            {
                dc.PushOpacity(b % 4 == 0 ? 1 : 0.4);
                dc.DrawLine(line, new Point(b * BarWidth, Header), new Point(b * BarWidth, size.Height));
                dc.Pop();
            }
            foreach (var clip in Project.Clips)
            {
                var rect = new Rect(clip.Bar * BarWidth + 1.5, Header + clip.Lane * Lane + 3, Length(clip) * BarWidth - 3, Lane - 6);
                dc.DrawRoundedRectangle(Theme("AccentColorSubtle"), new Pen(accent, 1.2), rect, 7, 7);
                Label(dc, Of(clip)?.Name ?? "", rect.X + 7, rect.Y + rect.Height / 2 - 9, rect.Width - 12, "TextPrimary");
            }
            if (Playhead >= 0)
                dc.DrawRectangle(accent, null, new Rect(Playhead / StudioProject.Bar * BarWidth, Header, 1.5, size.Height));

            double top = Offset.Y;
            dc.DrawRectangle(Theme("CardBg"), null, new Rect(0, top, size.Width, Header));
            for (int b = 0; b < Bars; b++)
                Label(dc, (b + 1).ToString(), b * BarWidth + 5, top + 4, BarWidth - 8, b % 4 == 0 ? "TextPrimary" : "TextSecondary");
        }

        private (int Bar, int Lane) At(Point p) => ((int)Math.Floor(p.X / BarWidth), (int)Math.Floor((p.Y - Header) / Lane));

        private StudioClip? Hit(int bar, int lane) =>
            Project.Clips.LastOrDefault(c => c.Lane == lane && bar >= c.Bar && bar < c.Bar + Length(c));

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            var p = e.GetPosition(this);
            if (p.Y - Offset.Y < Header) return;
            var (bar, lane) = At(p);
            if (bar < 0 || bar > StudioProject.MaxBars || lane < 0 || lane >= LaneCount) return;
            BeginEdit();
            _drag = Hit(bar, lane);
            if (_drag == null)
            {
                _drag = new StudioClip { Pattern = Pattern.Id, Bar = bar, Lane = lane };
                Project.Clips.Add(_drag);
            }
            _grabBars = bar - _drag.Bar;
            CaptureMouse();
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_drag == null) return;
            var (bar, lane) = At(e.GetPosition(this));
            _drag.Bar = Math.Clamp(bar - _grabBars, 0, StudioProject.MaxBars);
            _drag.Lane = Math.Clamp(lane, 0, LaneCount - 1);
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (_drag != null) ReleaseMouseCapture();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            if (_drag == null) return;
            _drag = null;
            EndEdit();
        }

        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            var (bar, lane) = At(e.GetPosition(this));
            if (_drag != null || Hit(bar, lane) is not { } clip) return;
            BeginEdit();
            Project.Clips.Remove(clip);
            EndEdit();
            e.Handled = true;
        }
    }
}
