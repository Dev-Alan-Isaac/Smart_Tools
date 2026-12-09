using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Border = System.Windows.Controls.Border;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// Reaction Time Test - UI only. The box turns green after a random wait; the first key or mouse button after that is timed from the
    /// devices' own timestamps (<see cref="RawInputListener"/>), so the number is the person plus the device, not the UI thread's delay.
    /// Nothing is read while the page isn't showing. The maths (wait, summary) is in <see cref="KeyboardMouseTestManager"/>.
    /// </summary>
    public partial class ReactionTimeView : UserControl
    {
        private const int History = 10;
        private enum State { Idle, Waiting, Go, TooEarly, Done }

        private readonly DispatcherTimer _pump;
        private readonly DispatcherTimer _waitTimer = new();
        private readonly List<ReactionResult> _results = new();
        private readonly Random _random = new();
        private RawInputListener? _listener;
        private State _state = State.Idle;
        private double _waitStarted, _goTime;
        private bool _loadedOnce;

        public ReactionTimeView()
        {
            InitializeComponent();
            _pump = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(4) };
            _pump.Tick += (_, _) => Pump();
            _waitTimer.Tick += (_, _) => { _waitTimer.Stop(); GoSignal(); };
            Show(State.Idle);
        }

        /// <summary>Called from MainWindow when the app closes.</summary>
        public void CancelActiveRun() => StopListening();

        private void Root_Loaded(object sender, RoutedEventArgs e)
        {
            _loadedOnce = true;
            if (IsVisible) StartListening();
        }

        private void Root_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!_loadedOnce) return;
            if (IsVisible) StartListening(); else StopListening();
        }

        private void StartListening()
        {
            if (_listener == null)
            {
                try { _listener = new RawInputListener(); }
                catch (InvalidOperationException ex)
                {
                    TxtReactionSub.Text = string.Format(Str("Str_KbMouse_ListenFailed"), ex.Message);
                    return;
                }
            }
            _listener.Enabled = true;
            _pump.Start();
            Focus();
        }

        private void StopListening()
        {
            _pump.Stop();
            _waitTimer.Stop();
            if (_state is State.Waiting or State.Go) Show(State.Idle);
            _listener?.Dispose();
            _listener = null;
        }

        // Keys would press the focused button or scroll: the page only needs them as the signal.
        private void Root_PreviewKeyDown(object sender, KeyEventArgs e) { if (IsVisible) e.Handled = true; }

        private void Root_PreviewMouseDown(object sender, MouseButtonEventArgs e) { if (!IsKeyboardFocusWithin) Focus(); }

        private void Pump()
        {
            var listener = _listener;
            if (listener == null) return;
            while (listener.KeyEvents.TryDequeue(out var key))
                if (key.Down) OnInput(key.Time, Str("Str_KbMouse_DeviceKeyboard"));
            const MouseButtonFlags anyDown = MouseButtonFlags.LeftDown | MouseButtonFlags.RightDown | MouseButtonFlags.MiddleDown | MouseButtonFlags.Button4Down | MouseButtonFlags.Button5Down;
            while (listener.ButtonEvents.TryDequeue(out var mouse))
                if ((mouse.Buttons & anyDown) != 0) OnInput(mouse.Time, Str("Str_KbMouse_DeviceMouse"));
            listener.TakeFrameDelta();   // movement is not used here; keep its counters from piling up
        }

        private void BtnReactionStart_Click(object sender, RoutedEventArgs e)
        {
            if (_listener == null) return;
            _waitTimer.Stop();
            _waitStarted = _listener.Now;
            Show(State.Waiting);
            _waitTimer.Interval = TimeSpan.FromSeconds(KeyboardMouseTestManager.ReactionDelaySeconds(_random.NextDouble()));
            _waitTimer.Start();
        }

        private void GoSignal()
        {
            if (_listener == null || _state != State.Waiting) return;
            Show(State.Go);
            _goTime = _listener.Now;   // the clock starts as the colour is set; the press time is the device's own timestamp
        }

        private void OnInput(double time, string device)
        {
            if (time <= _waitStarted) return;
            if (_state == State.Waiting)
            {
                _waitTimer.Stop();
                Show(State.TooEarly);
            }
            else if (_state == State.Go && time >= _goTime)
            {
                double ms = (time - _goTime) * 1000;
                _results.Add(new ReactionResult(ms, device));
                if (_results.Count > History) _results.RemoveAt(0);
                Show(State.Done, ms, device);
                UpdateList();
            }
        }

        private void BtnReset_Click(object sender, RoutedEventArgs e)
        {
            _results.Clear();
            _waitTimer.Stop();
            UpdateList();
            Show(State.Idle);
        }

        private void Show(State state, double ms = 0, string device = "")
        {
            _state = state;
            switch (state)
            {
                case State.Waiting:
                    ReactionTarget.SetResourceReference(Border.BackgroundProperty, "StatusErrorBg");
                    TxtReactionMain.Text = Str("Str_KbMouse_ReactionWait");
                    TxtReactionSub.Text = Str("Str_KbMouse_ReactionWaitHint");
                    break;
                case State.Go:
                    ReactionTarget.SetResourceReference(Border.BackgroundProperty, "StatusSuccessBg");
                    TxtReactionMain.Text = Str("Str_KbMouse_ReactionGo");
                    TxtReactionSub.Text = Str("Str_KbMouse_ReactionGoHint");
                    break;
                case State.TooEarly:
                    ReactionTarget.SetResourceReference(Border.BackgroundProperty, "StatusWarningBg");
                    TxtReactionMain.Text = Str("Str_KbMouse_ReactionEarly");
                    TxtReactionSub.Text = Str("Str_KbMouse_ReactionEarlyHint");
                    break;
                case State.Done:
                    ReactionTarget.SetResourceReference(Border.BackgroundProperty, "RowBg");
                    TxtReactionMain.Text = string.Format(CultureInfo.CurrentCulture, "{0:0} ms", ms);
                    TxtReactionSub.Text = string.Format(Str("Str_KbMouse_ReactionDone"), device);
                    break;
                default:
                    ReactionTarget.SetResourceReference(Border.BackgroundProperty, "RowBg");
                    TxtReactionMain.Text = Str("Str_KbMouse_ReactionIdle");
                    TxtReactionSub.Text = string.Empty;
                    break;
            }
            Smart_Tools.WPF.Controls.UiMotion.Pop(ReactionTarget);
        }

        private void UpdateList()
        {
            ReactionList.ItemsSource = _results.AsEnumerable().Reverse().Select(r => $"{r.Milliseconds,6:0} ms   {r.Device}").ToList();
            var s = KeyboardMouseTestManager.SummarizeReactions(_results);
            TxtReactionSummary.Text = s == null ? string.Empty : string.Format(CultureInfo.CurrentCulture, Str("Str_KbMouse_ReactionSummary"), s.Count, s.Average, s.Best, s.Median);
        }

        private string Str(string key) => TryFindResource(key) as string ?? key;
    }
}
