using Smart_Tools.WPF.Controls;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace Smart_Tools.WPF
{
    /// <summary>
    /// Windows refuses an ordinary drag (the OLE kind WPF uses) from a normal Explorer window into a program running as
    /// administrator, so the cursor shows "prohibited". The older file-drop message can be allowed through, so while the
    /// app is elevated the main window takes drops that way and hands them to the input card on the open tool.
    /// Not used when the app is not elevated: the normal drag works there.
    /// </summary>
    internal static class ElevatedFileDrop
    {
        private const int WmDropFiles = 0x0233, WmCopyData = 0x004A, WmCopyGlobalData = 0x0049, MsgFltAllow = 1;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, uint action, IntPtr changeInfo);

        [DllImport("shell32.dll")]
        private static extern void DragAcceptFiles(IntPtr hwnd, bool accept);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint DragQueryFile(IntPtr hDrop, uint index, StringBuilder? file, uint size);

        [DllImport("shell32.dll")]
        private static extern bool DragQueryPoint(IntPtr hDrop, out NativePoint point);

        [DllImport("shell32.dll")]
        private static extern void DragFinish(IntPtr hDrop);

        [DllImport("ole32.dll")]
        private static extern int RevokeDragDrop(IntPtr hwnd);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { public int X, Y; }

        public static bool IsElevated => Smart_Tools.WPF.Controllers.HardwareSensorsManager.IsAdministrator();

        /// <summary>Call once the window has a handle. Does nothing unless the app runs as administrator.</summary>
        public static void Enable(Window window)
        {
            if (!IsElevated) return;
            var helper = new WindowInteropHelper(window);
            if (HwndSource.FromHwnd(helper.Handle) is not { } source) return;
            foreach (uint message in new uint[] { WmDropFiles, WmCopyData, WmCopyGlobalData })
                ChangeWindowMessageFilterEx(helper.Handle, message, MsgFltAllow, IntPtr.Zero);
            source.AddHook(Hook);
            Claim(helper.Handle);
            // WPF may register its own (blocked) drop target again after the window is shown, so claim the window once more then.
            window.ContentRendered += (_, _) => Claim(helper.Handle);
            window.Activated += (_, _) => Claim(helper.Handle);
        }

        private static void Claim(IntPtr hwnd)
        {
            RevokeDragDrop(hwnd);
            DragAcceptFiles(hwnd, true);
        }

        private static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WmDropFiles) return IntPtr.Zero;
            handled = true;
            try
            {
                uint count = DragQueryFile(wParam, 0xFFFFFFFF, null, 0);
                var paths = new List<string>();
                for (uint i = 0; i < count; i++)
                {
                    var name = new StringBuilder((int)DragQueryFile(wParam, i, null, 0) + 1);
                    DragQueryFile(wParam, i, name, (uint)name.Capacity);
                    paths.Add(name.ToString());
                }
                DragQueryPoint(wParam, out var at);
                var source = HwndSource.FromHwnd(hwnd);
                var dip = source?.CompositionTarget?.TransformFromDevice.Transform(new System.Windows.Point(at.X, at.Y)) ?? new System.Windows.Point(at.X, at.Y);
                InputCardPageDrop.DropOnVisibleCard(paths.ToArray(), source?.RootVisual as UIElement, dip);
            }
            finally { DragFinish(wParam); }
            return IntPtr.Zero;
        }
    }
}
