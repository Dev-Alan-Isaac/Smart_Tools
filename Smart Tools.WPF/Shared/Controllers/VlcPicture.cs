using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Image = System.Windows.Controls.Image;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Shows VLC's video in an ordinary WPF <see cref="Image"/>. VLC's own window can't be used everywhere: nothing can
    /// be drawn over it, and it stays invisible in a see-through window such as the mini player. Each frame is copied
    /// (at most 1920 x 1080), so the window is still the better choice where it works.
    /// Create it on the UI thread and give it to <see cref="VlcPlayer.SetPicture"/>.
    /// </summary>
    public sealed class VlcPicture
    {
        private const int MaxWidth = 1920, MaxHeight = 1080;

        private readonly Image _target;
        private readonly Dispatcher _ui;
        private readonly object _gate = new();
        private IntPtr _writing, _ready;   // VLC fills one while the other is shown
        private int _width, _height;
        private bool _drawQueued;
        private bool _waiting = true;   // no file, or one that hasn't started: frames still arriving are from the one before
        private WriteableBitmap? _bitmap;
        private (int Width, int Height) _shape;   // the size the bitmap was made to look like

        // VLC keeps these for as long as the player lives.
        internal readonly LockCallback Lock;
        internal readonly UnlockCallback Unlock;
        internal readonly DisplayCallback Display;
        internal readonly SetupCallback Setup;
        internal readonly CleanupCallback Cleanup;

        public VlcPicture(Image target)
        {
            _target = target;
            _ui = target.Dispatcher;
            Lock = OnLock;
            Unlock = (_, _, _) => { };
            Display = OnDisplay;
            Setup = OnSetup;
            Cleanup = _ => Free();
        }

        /// <summary>The visible size VLC reports for the file that is starting; 0 x 0 when it doesn't know.</summary>
        internal Func<(int Width, int Height)>? SourceSize { get; set; }

        /// <summary>True once the current file has shown a frame.</summary>
        public bool HasPicture => _target.Source != null;

        /// <summary>The video's own size (frames are copied at 1920 x 1080 at most).</summary>
        public (int Width, int Height) Size { get; private set; }

        /// <summary>Forgets the last frame (before another file opens).</summary>
        public void Clear()
        {
            lock (_gate) _waiting = true;
            _target.Source = null;
            _bitmap = null;
            Size = _shape = default;
        }

        // ---- VLC's threads ----

        private uint OnSetup(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitch, ref uint lines)
        {
            var (w, h) = SourceSize?.Invoke() ?? default;
            if (w <= 0 || h <= 0) (w, h) = ((int)width, (int)height);
            double scale = Math.Min(1, Math.Min((double)MaxWidth / Math.Max(w, h), (double)MaxHeight / Math.Min(w, h)));
            int outW = Math.Max(2, (int)Math.Round(w * scale)), outH = Math.Max(2, (int)Math.Round(h * scale));

            Marshal.Copy("RV32"u8.ToArray(), 0, chroma, 4);   // 32-bit blue, green, red, unused = WPF's Bgr32
            width = (uint)outW;
            height = (uint)outH;
            pitch = (uint)(outW * 4);
            lines = (uint)outH;
            lock (_gate)
            {
                FreeBuffers();
                _waiting = false;
                _width = outW;
                _height = outH;
                int bytes = outW * 4 * (outH + 1);   // a spare line: some of VLC's converters write a little past the end
                _writing = Marshal.AllocHGlobal(bytes);
                _ready = Marshal.AllocHGlobal(bytes);
            }
            return 1;
        }

        private IntPtr OnLock(IntPtr opaque, IntPtr planes)
        {
            Marshal.WriteIntPtr(planes, _writing);
            return IntPtr.Zero;
        }

        private void OnDisplay(IntPtr opaque, IntPtr picture)
        {
            lock (_gate)
            {
                (_writing, _ready) = (_ready, _writing);
                if (_drawQueued) return;   // the UI is still busy with an earlier one: it will show this frame instead
                _drawQueued = true;
            }
            _ui.BeginInvoke(DispatcherPriority.Render, Draw);
        }

        private void Free()
        {
            lock (_gate) FreeBuffers();
        }

        private void FreeBuffers()
        {
            Marshal.FreeHGlobal(_writing);
            Marshal.FreeHGlobal(_ready);
            _writing = _ready = IntPtr.Zero;
        }

        // ---- UI thread ----

        private void Draw()
        {
            lock (_gate)
            {
                _drawQueued = false;
                if (_waiting || _ready == IntPtr.Zero) return;   // stopped meanwhile
                if (_shape.Width == 0) _shape = SourceSize?.Invoke() ?? default;   // MPEG and TS: only known once the video runs
                var shape = _shape.Width > 0 && _shape.Height > 0 ? _shape : (_width, _height);
                if (_bitmap == null || _bitmap.PixelWidth != _width || _bitmap.PixelHeight != _height || Size != shape)
                {
                    // The frame may be a few lines taller than the real picture; the vertical resolution gives it its right shape.
                    double dpiY = 96.0 * _height * shape.Item1 / ((double)_width * shape.Item2);
                    _bitmap = new WriteableBitmap(_width, _height, 96, dpiY, PixelFormats.Bgr32, null);
                    Size = shape;
                }
                _bitmap.WritePixels(new System.Windows.Int32Rect(0, 0, _width, _height), _ready, _width * 4 * _height, _width * 4);
            }
            _target.Source = _bitmap;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate IntPtr LockCallback(IntPtr opaque, IntPtr planes);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void UnlockCallback(IntPtr opaque, IntPtr picture, IntPtr planes);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void DisplayCallback(IntPtr opaque, IntPtr picture);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate uint SetupCallback(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitch, ref uint lines);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate void CleanupCallback(IntPtr opaque);
    }
}
