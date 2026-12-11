using Smart_Tools.WPF.Controllers;
using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Models;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Border = System.Windows.Controls.Border;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBoxImage = System.Windows.MessageBoxImage;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// Reaction Time Test - UI only. While it runs, round follows round: the box turns green after a random wait and the first key or mouse
    /// button after that is timed from the devices' own timestamps (<see cref="RawInputListener"/>), so the number is the person plus the device, not the UI thread's delay.
    /// Nothing is read while the page isn't showing. The maths (wait, summary) is in <see cref="KeyboardMouseTestManager"/>.
    /// </summary>
    public partial class ReactionTimeView : UserControl
    {
        private const int MaxHistory = 500;
        private const string SettingsName = "reaction_time";
        private enum State { Idle, Waiting, Go, TooEarly, Done }
        private sealed record Row(string When, string Device, string Speed);

        private readonly DispatcherTimer _pump;
        private readonly DispatcherTimer _waitTimer = new();
        private readonly DispatcherTimer _nextTimer = new() { Interval = TimeSpan.FromSeconds(1.6) };
        private readonly ReactionTimeSettings _settings = JsonSettings.Load<ReactionTimeSettings>(SettingsName);
        private readonly Random _random = new();
        private RawInputListener? _listener;
        private Window? _window;
        private State _state = State.Idle;
        private bool _running;
        private double _waitStarted, _goTime;
        private bool _loadedOnce;

        public ReactionTimeView()
        {
            InitializeComponent();
            _pump = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(4) };
            _pump.Tick += (_, _) => Pump();
            _waitTimer.Tick += (_, _) => { _waitTimer.Stop(); GoSignal(); };
            _nextTimer.Tick += (_, _) => { _nextTimer.Stop(); NextRound(); };
            Show(State.Idle);
            UpdateRunButton();
            UpdateList();
        }

        /// <summary>Called from MainWindow when the app closes.</summary>
        public void CancelActiveRun() => StopListening();

        private void Root_Loaded(object sender, RoutedEventArgs e)
        {
            _loadedOnce = true;
            // Typing in another program must not be timed: the rounds stop when this window is left.
            if (_window == null && Window.GetWindow(this) is { } window)
            {
                _window = window;
                _window.Deactivated += (_, _) => StopRounds();
            }
            if (IsVisible) StartListening();
            UpdateList();   // the language may have changed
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
            StopRounds();
            _pump.Stop();
            _listener?.Dispose();
            _listener = null;
        }

        // Keys would press the focused button or scroll: the page only needs them as the signal. Esc stops.
        private void Root_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!IsVisible) return;
            e.Handled = true;
            if (e.Key == Key.Escape) StopRounds();
        }

        private void Root_PreviewMouseDown(object sender, MouseButtonEventArgs e) { if (!IsKeyboardFocusWithin) Focus(); }

        private void Pump()
        {
            var listener = _listener;
            if (listener == null) return;
            while (listener.KeyEvents.TryDequeue(out var key))
                if (key.Down && !Keyboard.IsKeyDown(Key.Escape)) OnInput(key.Time, mouse: false);
            const MouseButtonFlags anyDown = MouseButtonFlags.LeftDown | MouseButtonFlags.RightDown | MouseButtonFlags.MiddleDown | MouseButtonFlags.Button4Down | MouseButtonFlags.Button5Down;
            // A click on Stop, in the history or outside the page is not an answer.
            while (listener.ButtonEvents.TryDequeue(out var click))
                if ((click.Buttons & anyDown) != 0 && IsMouseOver && !BtnRun.IsMouseOver && !HistoryCard.IsMouseOver) OnInput(click.Time, mouse: true);
            listener.TakeFrameDelta();   // movement is not used here; keep its counters from piling up
        }

        private void BtnRun_Click(object sender, RoutedEventArgs e)
        {
            if (_running) { StopRounds(); return; }
            if (_listener == null) return;
            _running = true;
            UpdateRunButton();
            Focus();
            NextRound();
        }

        private void NextRound()
        {
            if (!_running || _listener == null) return;
            _waitStarted = _listener.Now;
            Show(State.Waiting);
            _waitTimer.Interval = TimeSpan.FromSeconds(KeyboardMouseTestManager.ReactionDelaySeconds(_random.NextDouble()));
            _waitTimer.Start();
        }

        private void StopRounds()
        {
            _waitTimer.Stop();
            _nextTimer.Stop();
            if (!_running) return;
            _running = false;
            UpdateRunButton();
            if (_state is State.Waiting or State.Go or State.TooEarly) Show(State.Idle);
        }

        private void UpdateRunButton()
        {
            IcoRun.Kind = _running ? PackIconKind.Stop : PackIconKind.Play;
            TxtRun.SetResourceReference(TextBlock.TextProperty, _running ? "Str_Reaction_Stop" : "Str_Reaction_Start");
        }

        private void GoSignal()
        {
            if (_listener == null || _state != State.Waiting) return;
            Show(State.Go);
            _goTime = _listener.Now;   // the clock starts as the colour is set; the press time is the device's own timestamp
        }

        private void OnInput(double time, bool mouse)
        {
            if (!_running || time <= _waitStarted) return;
            if (_state == State.Waiting)
            {
                _waitTimer.Stop();
                Show(State.TooEarly);
                _nextTimer.Start();
            }
            else if (_state == State.Go && time >= _goTime)
            {
                double ms = (time - _goTime) * 1000;
                _settings.History.Insert(0, new ReactionEntry(DateTime.Now, ms, mouse));
                if (_settings.History.Count > MaxHistory) _settings.History.RemoveRange(MaxHistory, _settings.History.Count - MaxHistory);
                JsonSettings.Save(SettingsName, _settings);
                Show(State.Done, ms, DeviceName(mouse));
                UpdateList();
                _nextTimer.Start();
            }
        }

        private void BtnReset_Click(object sender, RoutedEventArgs e)
        {
            if (_settings.History.Count == 0) return;
            StopRounds();
            if (AppModal.Show(Str("Str_Reaction_ClearAsk"), Str("Str_Tool_reaction-time_Name"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _settings.History.Clear();
            JsonSettings.Save(SettingsName, _settings);
            UpdateList();
            Show(State.Idle);
        }

        private string DeviceName(bool mouse) => Str(mouse ? "Str_KbMouse_DeviceMouse" : "Str_KbMouse_DeviceKeyboard");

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
                    TxtReactionMain.Text = Str("Str_Reaction_Idle");
                    TxtReactionSub.Text = string.Empty;
                    break;
            }
            Smart_Tools.WPF.Controls.UiMotion.Pop(ReactionTarget);
        }

        private void UpdateList()
        {
            var history = _settings.History;
            ReactionList.ItemsSource = history
                .Select(r => new Row(r.When.ToString("g", CultureInfo.CurrentCulture), DeviceName(r.Mouse), string.Format(CultureInfo.CurrentCulture, "{0:0} ms", r.Milliseconds)))
                .ToList();
            var s = KeyboardMouseTestManager.SummarizeReactions(history.Select(r => new ReactionResult(r.Milliseconds, string.Empty)).ToList());
            TxtReactionSummary.Text = s == null ? Str("Str_Reaction_Empty") : string.Format(CultureInfo.CurrentCulture, Str("Str_KbMouse_ReactionSummary"), s.Count, s.Average, s.Best, s.Median);
        }

        private string Str(string key) => TryFindResource(key) as string ?? key;
    }
}
