using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Smart_Tools.WPF.Modules
{
    /// <summary>
    /// Keeps the PC from going to sleep, and asks before a shutdown or sign-out, while a tool is processing something
    /// (Settings > Behavior > "Keep the PC awake while a tool is working"). It follows <see cref="Log.Activity"/>: a run
    /// marked there holds the PC awake until it ends. Live monitors, clocks and other timer-driven tools never mark
    /// themselves, so they never hold it. The screen may still turn off, except while the screen is being recorded.
    /// </summary>
    public static class KeepAwake
    {
        private static readonly object Gate = new();
        private static Dispatcher? _dispatcher;
        private static nint _request;              // one power request for the whole run of the app; 0 = not made yet
        private static bool _system, _screen;      // what is held right now
        private static nint _blockedWindow;        // window that carries the "a tool is still working" shutdown reason

        /// <summary>True while the PC is being kept awake (the option is on and a tool is working).</summary>
        public static bool IsHolding { get { lock (Gate) return _system; } }

        public static void Start(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher;
            Log.ActivityChanged += Refresh;
            Refresh();
        }

        public static void Stop()
        {
            Log.ActivityChanged -= Refresh;
            lock (Gate)
            {
                Hold(false, false);
                if (_request != 0) CloseHandle(_request);
                _request = 0;
            }
        }

        /// <summary>Looks again at what is running and at the option. Any thread.</summary>
        public static void Refresh()
        {
            lock (Gate)
            {
                bool on = AppSettingsStore.KeepAwakeWhileWorking;
                bool system = on && Log.HasActivity, screen = on && Log.HasScreenActivity;
                if (system == _system && screen == _screen) return;
                Hold(system, screen);
            }
            _dispatcher?.BeginInvoke(ShowShutdownReason);
        }

        /// <summary>
        /// Restarts Windows' idle countdown once. For work that arrives in small pieces with no clear end (a phone
        /// transfer): the PC stays awake while pieces keep coming, and an abandoned transfer holds nothing.
        /// </summary>
        public static void Nudge()
        {
            if (AppSettingsStore.KeepAwakeWhileWorking) SetThreadExecutionState(EsSystemRequired);
        }

        private static void Hold(bool system, bool screen)
        {
            if (_request == 0)
            {
                if (!system) return;
                _request = CreateRequest();
                if (_request == 0) return;
            }
            Change(RequestSystem, _system, system);
            Change(RequestExecution, _system, system);
            Change(RequestDisplay, _screen, screen);
            if (system != _system) Log.Info(system ? "Keeping the PC awake: a tool is working" : "The PC may sleep again");
            _system = system;
            _screen = screen;
        }

        private static void Change(int kind, bool was, bool now)
        {
            if (was == now) return;
            if (!(now ? PowerSetRequest(_request, kind) : PowerClearRequest(_request, kind)))
                Log.Warn($"Power request {kind} ({(now ? "set" : "clear")}) failed: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
        }

        private static nint CreateRequest()
        {
            // This text is what "powercfg /requests" lists.
            nint text = Marshal.StringToHGlobalUni("Smart Tools: a tool is working");
            try
            {
                var reason = new ReasonContext { Flags = ReasonSimpleString, Text = text };
                nint handle = PowerCreateRequest(ref reason);
                if (handle != 0 && handle != -1) return handle;
                Log.Warn($"Couldn't make a power request: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
                return 0;
            }
            finally
            {
                Marshal.FreeHGlobal(text);
            }
        }

        /// <summary>The line Windows shows under the app's name when a shutdown is waiting. UI thread (the window's own).</summary>
        private static void ShowShutdownReason()
        {
            if (IsHolding)
            {
                if (_blockedWindow != 0 || System.Windows.Application.Current?.MainWindow is not { } window) return;
                nint handle = new WindowInteropHelper(window).Handle;
                if (handle != 0 && ShutdownBlockReasonCreate(handle, Loc.T("Str_Shell_ShutdownBlocked", "A tool is still working. Shutting down now stops it.")))
                    _blockedWindow = handle;
            }
            else if (_blockedWindow != 0)
            {
                ShutdownBlockReasonDestroy(_blockedWindow);
                _blockedWindow = 0;
            }
        }

        private const int RequestDisplay = 0, RequestSystem = 1, RequestExecution = 3;
        private const uint ReasonSimpleString = 1, EsSystemRequired = 1;

        /// <summary>REASON_CONTEXT: the union's largest member is 24 bytes on 64-bit, so the simple-string form is padded to it.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct ReasonContext
        {
            public uint Version;
            public uint Flags;
            public nint Text;
            private readonly nint _pad1, _pad2;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern nint PowerCreateRequest(ref ReasonContext context);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PowerSetRequest(nint request, int type);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PowerClearRequest(nint request, int type);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(nint handle);

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShutdownBlockReasonCreate(nint window, string reason);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShutdownBlockReasonDestroy(nint window);
    }
}
