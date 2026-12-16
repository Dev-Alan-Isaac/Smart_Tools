using Smart_Tools.WPF.Controllers;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Rectangle = System.Windows.Shapes.Rectangle;
using Brushes = System.Windows.Media.Brushes;

namespace Smart_Tools.WPF.Controls
{
    /// <summary>
    /// A dashed outline drawn over the screen, showing where the picture will be taken from while the countdown runs:
    /// the whole screen, or the window in front (it follows that window while the user brings it forward).
    /// Clicks go through it and it never takes focus. It is closed before the picture is taken, so it is not in it.
    /// </summary>
    internal sealed class ScreenshotOutline : Window
    {
        private const int GwlExStyle = -20, WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExNoActivate = 0x08000000;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

        private readonly bool _followWindow;
        private readonly Visual _dpiSource;
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(150) };

        public ScreenshotOutline(bool followWindow, Visual dpiSource)
        {
            _followWindow = followWindow;
            _dpiSource = dpiSource;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Focusable = false;

            var dash = new Rectangle { RadiusX = 4, RadiusY = 4, StrokeDashArray = new DoubleCollection { 5, 3 }, StrokeThickness = 4, Margin = new Thickness(2), Fill = Brushes.Transparent };
            dash.SetResourceReference(Shape.StrokeProperty, "AccentColor");
            Content = new Grid { Children = { dash } };

            SourceInitialized += (_, _) =>
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                SetWindowLong(hwnd, GwlExStyle, GetWindowLong(hwnd, GwlExStyle) | WsExTransparent | WsExToolWindow | WsExNoActivate);
            };
            _timer.Tick += (_, _) => Place();
            Place();
            Loaded += (_, _) => _timer.Start();
            Closed += (_, _) => _timer.Stop();
        }

        /// <summary>Moves the outline to the area that would be taken now; hidden when there is none.</summary>
        private void Place()
        {
            System.Drawing.Rectangle px;
            if (_followWindow)
            {
                if (ScreenshotManager.ForegroundWindowBounds() is not { } b)
                {
                    if (IsVisible) Hide();
                    return;
                }
                px = new System.Drawing.Rectangle(b.X, b.Y, b.Width, b.Height);
            }
            else px = System.Windows.Forms.SystemInformation.VirtualScreen;

            var dpi = VisualTreeHelper.GetDpi(_dpiSource);
            Left = px.Left / dpi.DpiScaleX;
            Top = px.Top / dpi.DpiScaleY;
            Width = px.Width / dpi.DpiScaleX;
            Height = px.Height / dpi.DpiScaleY;
            if (!IsVisible) Show();
        }
    }
}
