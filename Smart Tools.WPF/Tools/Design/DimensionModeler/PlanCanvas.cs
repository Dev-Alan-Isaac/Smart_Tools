using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using FlowDirection = System.Windows.FlowDirection;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace Smart_Tools.WPF.Views
{
    public enum PlanTool
    {
        Select,
        Wall,
        Room,
        Floor,
        Line,
        Scale,
    }

    /// <summary>
    /// The flat drawing surface of the Plan tab: shows the reference picture and the drawn walls, floors and lines from above, and
    /// does the pointer work (draw, pick, drag, pan with the right or middle button, zoom with the wheel). It never changes the plan
    /// itself: it raises <see cref="Changed"/> with the new one. The maths is in Core\Plan.cs.
    /// </summary>
    public sealed class PlanCanvas : FrameworkElement
    {
        private const double ReachPixels = 9;

        private PlanDrawing _plan = PlanDrawing.Empty;
        private Point _centre = new(0, 0);       // the plan point (mm) in the middle of the view
        private double _mmPerPixel = 20;
        private bool _fitPending = true;

        private PlanTool _tool = PlanTool.Select;
        private readonly List<OutlinePoint> _drawing = new();
        private OutlinePoint? _hover;
        private string? _selected;

        private Point? _pan;
        private PlanHit? _dragHit;
        private PlanItem? _dragOriginal, _dragPreview;
        private OutlinePoint _dragFrom;
        private Point _pressedAt;

        private string? _pictureKey;
        private BitmapSource? _picture;
        private double? _opacityPreview;

        public PlanCanvas()
        {
            Focusable = true;
            FocusVisualStyle = null;
            ClipToBounds = true;
        }

        /// <summary>The grid points land on, in mm; 0 = none.</summary>
        public Func<double> Grid { get; set; } = () => 10;

        public LengthUnit Unit { get; set; } = LengthUnit.Millimetres;

        public double NewThickness { get; set; } = 150;

        public double NewHeight { get; set; } = 2400;

        public double NewFloor { get; set; } = 100;

        public event Action<PlanDrawing, string?>? Changed;

        public event Action<string>? Status;

        public event Action? SelectionChanged;

        /// <summary>Esc left a drawing tool: the toolbar goes back to Select.</summary>
        public event Action? ToolLeft;

        /// <summary>Two points were clicked with the scale tool.</summary>
        public event Action<OutlinePoint, OutlinePoint>? ScaleAsked;

        public PlanItem? Selected => _plan.Items.FirstOrDefault(i => i.Id == _selected);

        public PlanTool Tool
        {
            get => _tool;
            set
            {
                _tool = value;
                _drawing.Clear();
                _hover = null;
                Cursor = value == PlanTool.Select ? Cursors.Arrow : Cursors.Cross;
                if (value != PlanTool.Select) Select(null);
                InvalidateVisual();
            }
        }

        public void Load(PlanDrawing plan)
        {
            bool wasEmpty = _plan.IsEmpty;
            _plan = plan;
            _dragHit = null;
            _dragOriginal = _dragPreview = null;
            if (_selected != null && Selected == null) Select(null);
            if (wasEmpty && !plan.IsEmpty && _drawing.Count == 0) _fitPending = true;
            InvalidateVisual();
        }

        public void Fit()
        {
            _fitPending = true;
            InvalidateVisual();
        }

        public void PreviewOpacity(double? opacity)
        {
            _opacityPreview = opacity;
            InvalidateVisual();
        }

        private void Select(string? id)
        {
            if (_selected == id) return;
            _selected = id;
            SelectionChanged?.Invoke();
            InvalidateVisual();
        }

        private void ApplyFit()
        {
            if (ActualWidth < 10 || ActualHeight < 10) return;
            _fitPending = false;
            var b = PlanEdit.Bounds(_plan) ?? (-5000, -4000, 5000, 4000);
            _centre = new Point((b.MinX + b.MaxX) / 2, (b.MinZ + b.MaxZ) / 2);
            double w = Math.Max(b.MaxX - b.MinX, 100), d = Math.Max(b.MaxZ - b.MinZ, 100);
            _mmPerPixel = Math.Clamp(Math.Max(w / (ActualWidth * 0.9), d / (ActualHeight * 0.85)), 0.05, 1000);
        }

        private Point ToScreen(OutlinePoint p) => new((p.X - _centre.X) / _mmPerPixel + ActualWidth / 2, (p.Z - _centre.Y) / _mmPerPixel + ActualHeight / 2);

        private OutlinePoint ToPlan(Point s) => new((s.X - ActualWidth / 2) * _mmPerPixel + _centre.X, (s.Y - ActualHeight / 2) * _mmPerPixel + _centre.Y);

        private OutlinePoint Snapped(Point screen)
        {
            var raw = ToPlan(screen);
            bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            OutlinePoint? from = shift && _drawing.Count > 0 && _tool != PlanTool.Room ? _drawing[^1] : null;
            // measuring the scale must not jump to the grid: the picture's marks lie anywhere
            double grid = _tool == PlanTool.Scale ? 0 : Grid();
            return PlanEdit.Snap(_plan, raw, grid, ReachPixels * _mmPerPixel, _drawing, from);
        }

        // =================================================================
        //  Mouse
        // =================================================================

        protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) => new PointHitTestResult(this, hitTestParameters.HitPoint);

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            var at = e.GetPosition(this);
            if (e.ChangedButton is MouseButton.Right or MouseButton.Middle)
            {
                _pan = at;
                CaptureMouse();
                e.Handled = true;
                return;
            }
            if (e.ChangedButton != MouseButton.Left) return;
            e.Handled = true;
            _pressedAt = at;

            if (_tool == PlanTool.Select)
            {
                var hit = PlanEdit.HitTest(_plan, ToPlan(at), ReachPixels * _mmPerPixel);
                Select(hit?.Id);
                if (hit is { } found && Selected is { } item)
                {
                    _dragHit = found;
                    _dragOriginal = item;
                    _dragFrom = ToPlan(at);
                    CaptureMouse();
                }
                return;
            }

            if (e.ClickCount > 1 && _tool is PlanTool.Wall or PlanTool.Line or PlanTool.Floor)
            {
                Finish(false);
                return;
            }
            var point = Snapped(at);
            if (_tool is PlanTool.Wall or PlanTool.Line or PlanTool.Floor && _drawing.Count >= 3 && (ToScreen(_drawing[0]) - at).Length <= ReachPixels * 1.3)
            {
                Finish(true);
                return;
            }
            if (_drawing.Count > 0 && PlanEdit.Distance(_drawing[^1], point) < 1e-6) return;
            _drawing.Add(point);
            if (_tool == PlanTool.Room && _drawing.Count == 2) FinishRoom();
            else if (_tool == PlanTool.Scale && _drawing.Count == 2)
            {
                var (a, b) = (_drawing[0], _drawing[1]);
                _drawing.Clear();
                ScaleAsked?.Invoke(a, b);
            }
            InvalidateVisual();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var at = e.GetPosition(this);
            if (_pan is { } last)
            {
                _centre = new Point(_centre.X - (at.X - last.X) * _mmPerPixel, _centre.Y - (at.Y - last.Y) * _mmPerPixel);
                _pan = at;
                InvalidateVisual();
                return;
            }
            if (_dragHit is { } hit && _dragOriginal is { } original)
            {
                if (_dragPreview == null && (at - _pressedAt).Length < 4) return;
                var now = ToPlan(at);
                if (hit.Point >= 0)
                    _dragPreview = PlanEdit.MovedPoint(original, hit.Point, PlanEdit.Snap(_plan, now, Grid(), ReachPixels * _mmPerPixel, except: original.Id));
                else
                {
                    double grid = Grid(), dx = now.X - _dragFrom.X, dz = now.Z - _dragFrom.Z;
                    if (grid > 0) (dx, dz) = (Math.Round(dx / grid) * grid, Math.Round(dz / grid) * grid);
                    _dragPreview = PlanEdit.Moved(original, dx, dz);
                }
                InvalidateVisual();
                return;
            }
            if (_tool == PlanTool.Select) return;
            _hover = Snapped(at);
            if (_drawing.Count > 0)
                Status?.Invoke(_tool == PlanTool.Room
                    ? $"{LengthFormat.Format(Math.Abs(_hover.Value.X - _drawing[0].X), Unit)} × {LengthFormat.Format(Math.Abs(_hover.Value.Z - _drawing[0].Z), Unit)}"
                    : LengthFormat.Format(PlanEdit.Distance(_drawing[^1], _hover.Value), Unit));
            InvalidateVisual();
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            base.OnMouseUp(e);
            if (_pan != null && e.ChangedButton is MouseButton.Right or MouseButton.Middle)
            {
                _pan = null;
                ReleaseMouseCapture();
                return;
            }
            if (e.ChangedButton != MouseButton.Left) return;
            if (_tool == PlanTool.Room && _drawing.Count == 1 && (e.GetPosition(this) - _pressedAt).Length > 8)
            {
                _drawing.Add(Snapped(e.GetPosition(this)));   // dragged from corner to corner
                FinishRoom();
                return;
            }
            if (_dragHit == null) return;
            var preview = _dragPreview;
            _dragHit = null;
            _dragOriginal = _dragPreview = null;
            ReleaseMouseCapture();
            if (preview != null) Changed?.Invoke(PlanEdit.Replace(_plan, preview), null);
            InvalidateVisual();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            _pan = null;
            _dragHit = null;
            _dragOriginal = _dragPreview = null;
            InvalidateVisual();
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            var at = e.GetPosition(this);
            var before = ToPlan(at);
            _mmPerPixel = Math.Clamp(_mmPerPixel * (e.Delta > 0 ? 1 / 1.2 : 1.2), 0.05, 1000);
            var after = ToPlan(at);
            _centre = new Point(_centre.X + before.X - after.X, _centre.Y + before.Z - after.Z);
            e.Handled = true;
            InvalidateVisual();
        }

        // =================================================================
        //  Keys and finishing
        // =================================================================

        /// <summary>Esc, Enter, Backspace and Delete on the plan. False when the key meant nothing here.</summary>
        public bool HandleKey(Key key)
        {
            switch (key)
            {
                case Key.Escape:
                    if (_dragHit != null) ReleaseMouseCapture();
                    else if (_drawing.Count > 0) _drawing.Clear();
                    else if (_tool != PlanTool.Select) ToolLeft?.Invoke();
                    else if (_selected != null) Select(null);
                    else return false;
                    InvalidateVisual();
                    return true;
                case Key.Enter when _drawing.Count > 0:
                    Finish(false);
                    return true;
                case Key.Back when _drawing.Count > 0:
                    _drawing.RemoveAt(_drawing.Count - 1);
                    InvalidateVisual();
                    return true;
                case Key.Delete or Key.Back when Selected is { } item:
                    Select(null);
                    Changed?.Invoke(PlanEdit.Remove(_plan, item.Id), Loc.T("Str_Modeler_Plan_Removed", "Removed. Ctrl+Z brings it back."));
                    return true;
                default:
                    return false;
            }
        }

        private void Finish(bool closed)
        {
            var kind = _tool == PlanTool.Floor ? PlanKind.Floor : _tool == PlanTool.Line ? PlanKind.Line : PlanKind.Wall;
            if (kind == PlanKind.Floor)
            {
                var problem = Extrude.Check(_drawing);
                if (problem != OutlineProblem.None)
                {
                    Status?.Invoke(problem == OutlineProblem.Crossing
                        ? Loc.T("Str_Modeler_Plan_Crossing", "The outline crosses itself. Backspace takes the last point back.")
                        : Loc.T("Str_Modeler_Plan_NeedPoints", "A floor needs at least three corners."));
                    return;
                }
                closed = true;
            }
            if (_drawing.Count < 2) return;
            var item = new PlanItem(SceneEdit.NewId(), kind, _drawing.ToList(), closed, NewThickness, kind == PlanKind.Floor ? NewFloor : NewHeight);
            _drawing.Clear();
            Add(item);
        }

        private void FinishRoom()
        {
            var (a, b) = (_drawing[0], _drawing[1]);
            _drawing.Clear();
            if (Math.Abs(a.X - b.X) < 1e-6 || Math.Abs(a.Z - b.Z) < 1e-6)
            {
                InvalidateVisual();
                return;
            }
            Add(new PlanItem(SceneEdit.NewId(), PlanKind.Wall, new[] { a, new OutlinePoint(b.X, a.Z), b, new OutlinePoint(a.X, b.Z) }, true, NewThickness, NewHeight));
        }

        private void Add(PlanItem item)
        {
            var next = PlanEdit.Add(_plan, item);
            if (next.Items.Count == _plan.Items.Count)
                Status?.Invoke(Loc.F("Str_Modeler_Plan_TooMany", "A plan can have at most {0} drawn things.", PlanEdit.MaxItems));
            else Changed?.Invoke(next, null);
            InvalidateVisual();
        }

        // =================================================================
        //  Drawing
        // =================================================================

        private Brush Theme(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (_fitPending) ApplyFit();
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
            var line = Theme("CardBorder", Brushes.Gray);
            var text = Theme("TextPrimary", Brushes.Black);
            var faint = Theme("TextSecondary", Brushes.Gray);
            var accent = Theme("AccentColor", Brushes.SteelBlue);
            var warn = Theme("StatusWarningFg", Brushes.Orange);
            var back = Theme("PopupBg", Brushes.White);

            DrawPicture(dc);
            DrawGrid(dc, line, faint);

            foreach (var item in _plan.Items.OrderBy(i => i.Kind == PlanKind.Floor ? 0 : i.Kind == PlanKind.Wall ? 1 : 2))
            {
                var shown = _dragPreview?.Id == item.Id ? _dragPreview : item;
                bool picked = item.Id == _selected;
                DrawItem(dc, shown, picked ? accent : text, picked ? accent : faint);
                if (!picked) continue;
                foreach (var p in shown.Points) dc.DrawRectangle(back, new Pen(accent, 2), Around(ToScreen(p), 4.5));
                foreach (var (a, b) in PlanEdit.Segments(shown)) Label(dc, a, b, text, back);
            }

            if (_drawing.Count == 0)
            {
                if (_tool != PlanTool.Select && _hover is { } only) dc.DrawEllipse(accent, null, ToScreen(only), 3.5, 3.5);
                return;
            }
            var pen = new Pen(_tool == PlanTool.Scale ? warn : accent, 2) { DashStyle = DashStyles.Dash };
            var path = _drawing.ToList();
            if (_hover is { } hover)
            {
                if (_tool == PlanTool.Room)
                    path = new List<OutlinePoint> { path[0], new(hover.X, path[0].Z), hover, new(path[0].X, hover.Z), path[0] };
                else path.Add(hover);
            }
            for (int i = 0; i + 1 < path.Count; i++)
            {
                dc.DrawLine(pen, ToScreen(path[i]), ToScreen(path[i + 1]));
                Label(dc, path[i], path[i + 1], text, back);
            }
            dc.DrawEllipse(null, new Pen(accent, 2), ToScreen(_drawing[0]), 6, 6);
            foreach (var p in path) dc.DrawEllipse(accent, null, ToScreen(p), 3, 3);
        }

        private void DrawPicture(DrawingContext dc)
        {
            if (_plan.Image is not { } image) return;
            if (_pictureKey != image.Key)
            {
                _pictureKey = image.Key;
                _picture = Decode(image.Data);
            }
            if (_picture == null) return;
            var a = ToScreen(new OutlinePoint(image.X, image.Z));
            var b = ToScreen(new OutlinePoint(image.X + image.Width, image.Z + image.Depth));
            dc.PushOpacity(_opacityPreview ?? image.Opacity);
            dc.DrawImage(_picture, new Rect(a, b));
            dc.Pop();
        }

        private static BitmapSource? Decode(byte[] data)
        {
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = new MemoryStream(data);
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch (Exception ex) when (ex is NotSupportedException or IOException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                return null;
            }
        }

        private void DrawGrid(DrawingContext dc, Brush line, Brush strong)
        {
            // a step of 1, 2 or 5 times a power of ten that keeps the lines at least 24 pixels apart
            double step = 1;
            while (step / _mmPerPixel < 24)
                step *= step.ToString("0", CultureInfo.InvariantCulture)[0] == '2' ? 2.5 : 2;
            var thin = new Pen(line, 1);
            var axis = new Pen(strong, 1);
            var min = ToPlan(new Point(0, 0));
            var max = ToPlan(new Point(ActualWidth, ActualHeight));
            dc.PushOpacity(0.7);
            for (double x = Math.Ceiling(min.X / step) * step; x <= max.X; x += step)
            {
                double s = Math.Round(ToScreen(new OutlinePoint(x, 0)).X) + 0.5;
                dc.DrawLine(Math.Abs(x) < step / 2 ? axis : thin, new Point(s, 0), new Point(s, ActualHeight));
            }
            for (double z = Math.Ceiling(min.Z / step) * step; z <= max.Z; z += step)
            {
                double s = Math.Round(ToScreen(new OutlinePoint(0, z)).Y) + 0.5;
                dc.DrawLine(Math.Abs(z) < step / 2 ? axis : thin, new Point(0, s), new Point(ActualWidth, s));
            }
            dc.Pop();
            Write(dc, "▦ " + LengthFormat.Format(step, Unit), new Point(10, 8), strong, 11);
        }

        private void DrawItem(DrawingContext dc, PlanItem item, Brush stroke, Brush edge)
        {
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(ToScreen(item.Points[0]), item.Kind == PlanKind.Floor, item.Closed);
                g.PolyLineTo(item.Points.Skip(1).Select(ToScreen).ToList(), true, false);
            }
            geometry.Freeze();
            switch (item.Kind)
            {
                case PlanKind.Floor:
                    var fill = new SolidColorBrush(Color.FromArgb(55, 90, 140, 220));
                    dc.DrawGeometry(fill, new Pen(edge, 1.2), geometry);
                    break;
                case PlanKind.Wall:
                    var wide = new Pen(stroke, Math.Max(2, item.Thickness / _mmPerPixel))
                    {
                        LineJoin = PenLineJoin.Miter,
                        StartLineCap = PenLineCap.Square,
                        EndLineCap = PenLineCap.Square,
                    };
                    dc.PushOpacity(0.75);
                    dc.DrawGeometry(null, wide, geometry);
                    dc.Pop();
                    break;
                default:
                    dc.DrawGeometry(null, new Pen(Theme("AxisXBrush", Brushes.IndianRed), 1.5), geometry);
                    break;
            }
        }

        private static Rect Around(Point p, double r) => new(p.X - r, p.Y - r, 2 * r, 2 * r);

        private void Label(DrawingContext dc, OutlinePoint a, OutlinePoint b, Brush text, Brush back)
        {
            var (p, q) = (ToScreen(a), ToScreen(b));
            if ((q - p).Length < 40) return;
            var formatted = Format(LengthFormat.Format(PlanEdit.Distance(a, b), Unit), text, 11);
            var at = new Point((p.X + q.X) / 2 - formatted.Width / 2, (p.Y + q.Y) / 2 - formatted.Height / 2);
            dc.DrawRoundedRectangle(back, null, new Rect(at.X - 4, at.Y - 1, formatted.Width + 8, formatted.Height + 2), 4, 4);
            dc.DrawText(formatted, at);
        }

        private void Write(DrawingContext dc, string value, Point at, Brush brush, double size) => dc.DrawText(Format(value, brush, size), at);

        private FormattedText Format(string value, Brush brush, double size) =>
            new(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }
}
