using MaterialDesignThemes.Wpf;
using NAudio.Wave;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Engines.Midi;
using Smart_Tools.WPF.Models;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using DragEventArgs = System.Windows.DragEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using RadioButton = System.Windows.Controls.RadioButton;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    public partial class MusicStudioView : UserControl
    {
        private const string SettingsName = "music_studio";
        private const int MaxUndo = 100;
        private static readonly string[] SampleExtensions = { ".wav", ".mp3", ".flac", ".m4a", ".aif", ".aiff", ".wma" };
        private static readonly string[] DrumNames =
        {
            "Acoustic kick", "Kick", "Side stick", "Snare", "Clap", "Electric snare", "Low floor tom", "Closed hi-hat",
            "High floor tom", "Pedal hi-hat", "Low tom", "Open hi-hat", "Low-mid tom", "High-mid tom", "Crash", "High tom",
            "Ride", "China cymbal", "Ride bell", "Tambourine", "Splash", "Cowbell", "Crash 2", "Vibraslap", "Ride 2"
        };
        private const int FirstDrumKey = 35;

        private readonly MusicStudioSettings _settings;
        private readonly MusicStudioEngine _engine = new();
        private readonly DispatcherTimer _clock;
        private readonly DispatcherTimer _saveTimer;
        private readonly List<string> _undo = new();
        private readonly List<string> _redo = new();
        private WaveOutEvent? _output;
        private WinMmMidiIn? _input;
        private StudioProject _project;
        private StudioPattern _pattern;
        private StudioChannel? _channel;
        private bool _syncing;
        private bool _exporting;

        public MusicStudioView()
        {
            _syncing = true;
            InitializeComponent();
            _settings = JsonSettings.Load<MusicStudioSettings>(SettingsName);
            _project = MusicStudioFiles.NewProject();
            if (_settings.Project.Length > 0)
            {
                try { _project = MusicStudioFiles.FromJson(_settings.Project); }
                catch (InvalidDataException) { }
            }
            _pattern = _project.Patterns[0];
            _channel = _project.Channels.FirstOrDefault();

            foreach (var canvas in new StudioCanvas[] { Beats, Roll, Song })
            {
                canvas.Editing += PushUndo;
                canvas.Edited += Changed;
                canvas.Audition += Audition;
                canvas.ChannelPicked += channel => { _channel = channel; ShowAll(); };
            }

            CmbProgram.ItemsSource = MidiInstrumentCatalog.All.Where(i => !i.IsDrumKit).OrderBy(i => i.Program).ToList();
            CmbDrum.ItemsSource = DrumNames;

            _clock = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
            _clock.Tick += (_, _) => ShowTransport();
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _saveTimer.Tick += (_, _) => SaveNow();
            ChkNoteNames.IsChecked = Roll.ShowNoteNames = _settings.ShowNoteNames;
            _syncing = false;
            ShowAll();
            (_settings.Tab switch { 1 => TabRoll, 2 => TabSong, 3 => TabMixer, _ => TabBeats }).IsChecked = true;
            ShowTab();
        }

        private bool SongMode => TabSong.IsChecked == true;

        // ---------------- lifetime ----------------

        private async void Root_Loaded(object sender, RoutedEventArgs e)
        {
            Focus();
            PitchNotation.Changed -= Roll.Refresh;
            PitchNotation.Changed += Roll.Refresh;
            Roll.Refresh();
            FillInputs();
            await Reload();
            if (!IsLoaded) return;
            if (_output == null)
            {
                try
                {
                    _output = new WaveOutEvent { BufferMilliseconds = 30 };
                    _output.Init(new NAudio.Wave.SampleProviders.SampleToWaveProvider(_engine));
                    _output.Play();
                }
                catch (Exception ex)
                {
                    _output?.Dispose();
                    _output = null;
                    Status(Loc.F("Str_Studio_NoAudio", "Couldn't open the sound output: {0}", ex.Message));
                }
            }
            _clock.Start();
        }

        private void Root_Unloaded(object sender, RoutedEventArgs e)
        {
            PitchNotation.Changed -= Roll.Refresh;
            CancelActiveRun();
        }

        private void ChkNoteNames_Changed(object sender, RoutedEventArgs e)
        {
            if (_syncing) return;
            _settings.ShowNoteNames = Roll.ShowNoteNames = ChkNoteNames.IsChecked == true;
            Roll.Refresh();
            JsonSettings.Save(SettingsName, _settings);
            Focus();
        }

        public void CancelActiveRun()
        {
            ReleaseHeld();
            _clock?.Stop();
            _engine.Stop(rewind: true);
            _output?.Dispose();
            _output = null;
            _input?.Dispose();
            _input = null;
            ChkRecord.IsChecked = false;
            SaveNow();
        }

        private void SaveNow()
        {
            _saveTimer.Stop();
            _settings.Project = MusicStudioFiles.ToJson(_project);
            JsonSettings.Save(SettingsName, _settings);
        }

        /// <summary>Hands the project to the engine. Sample files and the SoundFont are read off the UI thread.</summary>
        private async Task Reload()
        {
            var samples = _project.Channels.Where(c => c.Kind == StudioChannelKind.Sample && c.SamplePath.Length > 0).Select(c => c.SamplePath).ToList();
            var project = _project;
            var pattern = _pattern;
            bool song = SongMode;
            try
            {
                var missing = await Task.Run(() => samples.Where(path => MusicStudioEngine.LoadSample(path) == null).ToList());
                if (missing.Count > 0)
                {
                    foreach (string path in missing) MusicStudioEngine.ForgetSample(path);
                    Status(Loc.F("Str_Studio_SampleMissing", "Couldn't read {0}.", string.Join(", ", missing.Select(Path.GetFileName))));
                }
                string snapshot = MusicStudioFiles.ToJson(project);
                await Task.Run(() =>
                {
                    var copy = MusicStudioFiles.FromJson(snapshot);
                    _engine.Load(copy, copy.Patterns.FirstOrDefault(x => x.Id == pattern.Id) ?? copy.Patterns[0], song);
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Status(Loc.F("Str_Studio_NoSounds", "Couldn't load the instrument sounds: {0}", ex.Message));
            }
        }

        private async void Changed()
        {
            _saveTimer.Stop();
            _saveTimer.Start();
            ShowAll();
            await Reload();
        }

        private void Status(string text)
        {
            TxtStatus.Text = text;
            TxtStatus.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---------------- undo ----------------

        private void PushUndo()
        {
            _undo.Add(MusicStudioFiles.ToJson(_project));
            if (_undo.Count > MaxUndo) _undo.RemoveAt(0);
            _redo.Clear();
        }

        private void Step(List<string> from, List<string> to)
        {
            if (from.Count == 0 || Mouse.Captured != null) return;
            to.Add(MusicStudioFiles.ToJson(_project));
            string state = from[^1];
            from.RemoveAt(from.Count - 1);
            Use(MusicStudioFiles.FromJson(state));
        }

        private void Use(StudioProject project)
        {
            ReleaseHeld();
            string patternId = _pattern.Id;
            string? channelId = _channel?.Id;
            _project = project;
            _pattern = project.Patterns.FirstOrDefault(x => x.Id == patternId) ?? project.Patterns[0];
            _channel = project.Channels.FirstOrDefault(x => x.Id == channelId) ?? project.Channels.FirstOrDefault();
            Changed();
            BuildMixer();
        }

        private void BtnUndo_Click(object sender, RoutedEventArgs e) => Step(_undo, _redo);
        private void BtnRedo_Click(object sender, RoutedEventArgs e) => Step(_redo, _undo);

        // ---------------- showing state ----------------

        private void ShowAll()
        {
            _syncing = true;
            Beats.Show(_project, _pattern, _channel);
            Roll.Show(_project, _pattern, _channel);
            Song.Show(_project, _pattern, _channel);

            ListChannels.ItemsSource = null;
            ListChannels.ItemsSource = _project.Channels;
            ListChannels.SelectedItem = _channel;
            CmbPattern.ItemsSource = null;
            CmbPattern.ItemsSource = _project.Patterns;
            CmbPattern.SelectedItem = _pattern;
            TxtBars.Text = _pattern.Bars.ToString();
            if (!TxtBpm.IsKeyboardFocused) TxtBpm.Text = _project.Bpm.ToString("0.#");

            CardChannel.Visibility = _channel == null ? Visibility.Collapsed : Visibility.Visible;
            BtnDeleteChannel.IsEnabled = _channel != null;
            BtnDeletePattern.IsEnabled = _project.Patterns.Count > 1;
            if (_channel != null)
            {
                if (!TxtChannelName.IsKeyboardFocused) TxtChannelName.Text = _channel.Name;
                PanelProgram.Visibility = _channel.Kind == StudioChannelKind.Instrument ? Visibility.Visible : Visibility.Collapsed;
                PanelDrum.Visibility = _channel.Kind == StudioChannelKind.Drums ? Visibility.Visible : Visibility.Collapsed;
                PanelSample.Visibility = _channel.Kind == StudioChannelKind.Sample ? Visibility.Visible : Visibility.Collapsed;
                CmbProgram.SelectedIndex = _channel.Program;
                int drum = _channel.Key - FirstDrumKey;
                CmbDrum.SelectedIndex = drum >= 0 && drum < DrumNames.Length ? drum : -1;
                TxtSample.Text = _channel.SamplePath.Length > 0 ? Path.GetFileName(_channel.SamplePath) : Loc.T("Str_Studio_NoFile", "No file chosen yet.");
            }
            BtnUndo.IsEnabled = _undo.Count > 0;
            BtnRedo.IsEnabled = _redo.Count > 0;
            _syncing = false;
        }

        private void ShowTransport()
        {
            bool playing = _engine.IsPlaying;
            double tick = _engine.Position;
            Beats.Playhead = playing && !SongMode ? tick : -1;
            Roll.Playhead = playing && !SongMode ? tick : -1;
            Song.Playhead = playing && SongMode ? tick : -1;
            int beat = (int)(tick / StudioProject.Ppq);
            TxtPosition.Text = $"{beat / 4 + 1}.{beat % 4 + 1}";
            IconPlay.Kind = playing ? PackIconKind.Stop : PackIconKind.Play;
            TxtPlay.Text = playing ? Loc.T("Str_Studio_Stop", "Stop") : Loc.T("Str_Studio_Play", "Play");
        }

        private void Scroll_Changed(object sender, ScrollChangedEventArgs e)
        {
            if (sender is ScrollViewer { Content: StudioCanvas canvas } scroll)
            {
                canvas.Offset = new System.Windows.Point(scroll.HorizontalOffset, scroll.VerticalOffset);
                canvas.Viewport = new System.Windows.Size(scroll.ViewportWidth, scroll.ViewportHeight);
            }
        }

        private void ScrollMixer_SizeChanged(object sender, SizeChangedEventArgs e) => FitMixer();

        /// <summary>As many equal columns as fit, so the strips share the whole width.</summary>
        private void FitMixer()
        {
            int fit = Math.Max(1, (int)(ScrollMixer.ActualWidth / 228));
            PanelMixer.Columns = Math.Min(fit, Math.Max(1, _project.Channels.Count));
        }

        private async void Tab_Checked(object sender, RoutedEventArgs e)
        {
            if (_syncing || ScrollMixer == null) return;
            _settings.Tab = int.Parse((string)((RadioButton)sender).Tag);
            bool wasPlaying = _engine.IsPlaying;
            bool switchesSource = (ScrollSong.Visibility == Visibility.Visible) != SongMode;
            if (wasPlaying && switchesSource) _engine.Stop(rewind: true);
            ShowTab();
            _saveTimer.Stop();
            _saveTimer.Start();
            if (switchesSource) await Reload();
        }

        private void ShowTab()
        {
            ScrollBeats.Visibility = TabBeats.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            ScrollRoll.Visibility = TabRoll.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            ScrollSong.Visibility = SongMode ? Visibility.Visible : Visibility.Collapsed;
            ScrollMixer.Visibility = TabMixer.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            string key = TabRoll.IsChecked == true ? "Str_Studio_HintRoll" : SongMode ? "Str_Studio_HintSong" : TabMixer.IsChecked == true ? "Str_Studio_HintMixer" : "Str_Studio_HintBeats";
            TxtTabHint.SetResourceReference(TextBlock.TextProperty, key);
            if (TabMixer.IsChecked == true) BuildMixer();
            if (TabRoll.IsChecked == true)
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
                {
                    int key0 = _pattern.Notes.FirstOrDefault(n => n.Channel == _channel?.Id)?.Key ?? _channel?.Key ?? 60;
                    ScrollRoll.ScrollToVerticalOffset((127 - key0) * PianoRollCanvas.KeyHeight - ScrollRoll.ViewportHeight / 2);
                });
        }

        // ---------------- transport ----------------

        private void BtnPlay_Click(object sender, RoutedEventArgs e)
        {
            TogglePlay();
            Focus();
        }

        private void TogglePlay()
        {
            if (_engine.IsPlaying)
            {
                ReleaseHeld();
                _engine.Stop(rewind: true);
            }
            else if (SongMode && _project.Clips.Count == 0) Status(Loc.T("Str_Studio_EmptySong", "The song is empty. Click a lane to place the pattern first."));
            else
            {
                Status("");
                _engine.Play(0);
            }
            ShowTransport();
        }

        private void ChkRecord_Changed(object sender, RoutedEventArgs e)
        {
            if (SongMode) TabRoll.IsChecked = true;
            Focus();
        }

        private bool _bpmUndoTaken;

        private static bool TryReadBpm(string text, out double bpm) =>
            double.TryParse(text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out bpm) && double.IsFinite(bpm);

        /// <summary>Applies a tempo at once, playing or not. One undo step per visit to the box.</summary>
        private void SetBpm(double bpm)
        {
            bpm = Math.Clamp(bpm, 20, 400);
            if (bpm == _project.Bpm) return;
            if (!_bpmUndoTaken || !TxtBpm.IsKeyboardFocused)
            {
                PushUndo();
                _bpmUndoTaken = TxtBpm.IsKeyboardFocused;
            }
            _project.Bpm = bpm;
            _engine.SetBpm(bpm);
            BtnUndo.IsEnabled = true;
            BtnRedo.IsEnabled = false;
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        private void TxtBpm_GotFocus(object sender, KeyboardFocusChangedEventArgs e) => _bpmUndoTaken = false;

        private void TxtBpm_TextChanged(object sender, TextChangedEventArgs e)
        {
            // Out of range while typing is usually an unfinished number ("1" on the way to "140"); it waits.
            if (!_syncing && TxtBpm.IsKeyboardFocused && TryReadBpm(TxtBpm.Text, out double bpm) && bpm is >= 20 and <= 400) SetBpm(bpm);
        }

        private void TxtBpm_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key is Key.Up or Key.Down) NudgeBpm(e.Key == Key.Up ? 1 : -1);
            else if (e.Key == Key.Enter) Focus();
            else return;
            e.Handled = true;
        }

        private void TxtBpm_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            NudgeBpm(e.Delta > 0 ? 1 : -1);
            e.Handled = true;
        }

        private void NudgeBpm(int by)
        {
            SetBpm(Math.Round(_project.Bpm) + by);
            TxtBpm.Text = _project.Bpm.ToString("0.#");
            TxtBpm.CaretIndex = TxtBpm.Text.Length;
        }

        private void TxtBpm_LostFocus(object sender, RoutedEventArgs e)
        {
            if (TryReadBpm(TxtBpm.Text, out double bpm)) SetBpm(bpm);
            _bpmUndoTaken = false;
            TxtBpm.Text = _project.Bpm.ToString("0.#");
        }

        // ---------------- patterns ----------------

        private async void CmbPattern_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncing || CmbPattern.SelectedItem is not StudioPattern pattern) return;
            _pattern = pattern;
            ShowAll();
            Focus();
            if (!SongMode) await Reload();
        }

        private void BtnNewPattern_Click(object sender, RoutedEventArgs e)
        {
            PushUndo();
            _pattern = new StudioPattern { Name = $"Pattern {_project.Patterns.Count + 1}" };
            _project.Patterns.Add(_pattern);
            Changed();
        }

        private void BtnCopyPattern_Click(object sender, RoutedEventArgs e)
        {
            PushUndo();
            _pattern = new StudioPattern
            {
                Name = _pattern.Name + " (2)",
                Bars = _pattern.Bars,
                Notes = _pattern.Notes.Select(n => new StudioNote { Channel = n.Channel, Key = n.Key, Start = n.Start, Length = n.Length, Velocity = n.Velocity }).ToList()
            };
            _project.Patterns.Add(_pattern);
            Changed();
        }

        private void BtnRenamePattern_Click(object sender, RoutedEventArgs e)
        {
            string? name = TextPromptDialog.Ask(Loc.T("Str_Tool_music-studio_Name", "Music Studio"), Loc.T("Str_Studio_PatternName", "Name for this pattern"), _pattern.Name);
            if (string.IsNullOrWhiteSpace(name) || name == _pattern.Name) return;
            PushUndo();
            _pattern.Name = name.Trim();
            Changed();
        }

        private void BtnDeletePattern_Click(object sender, RoutedEventArgs e)
        {
            if (_project.Patterns.Count < 2) return;
            PushUndo();
            string id = _pattern.Id;
            _project.Clips.RemoveAll(c => c.Pattern == id);
            _project.Patterns.Remove(_pattern);
            _pattern = _project.Patterns[0];
            Changed();
        }

        private void BtnFewerBars_Click(object sender, RoutedEventArgs e) => SetBars(_pattern.Bars - 1);
        private void BtnMoreBars_Click(object sender, RoutedEventArgs e) => SetBars(_pattern.Bars + 1);

        private void SetBars(int bars)
        {
            bars = Math.Clamp(bars, 1, StudioProject.MaxBars);
            if (bars == _pattern.Bars) return;
            PushUndo();
            _pattern.Bars = bars;
            _pattern.Notes.RemoveAll(n => n.Start >= bars * StudioProject.Bar);
            Changed();
        }

        // ---------------- sounds ----------------

        private void ListChannels_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncing || ListChannels.SelectedItem is not StudioChannel channel) return;
            _channel = channel;
            Dispatcher.BeginInvoke(ShowAll);
        }

        private void AddChannel(StudioChannel channel)
        {
            PushUndo();
            _project.Channels.Add(channel);
            _channel = channel;
            Changed();
            BuildMixer();
        }

        private void BtnAddInstrument_Click(object sender, RoutedEventArgs e) =>
            AddChannel(new StudioChannel { Name = Loc.T("Str_Studio_NewInstrument", "Instrument") });

        private void BtnAddDrum_Click(object sender, RoutedEventArgs e) =>
            AddChannel(new StudioChannel { Name = DrumNames[36 - FirstDrumKey], Kind = StudioChannelKind.Drums, Key = 36 });

        private string? AskSample()
        {
            var dialog = new OpenFileDialog { Filter = Loc.T("Str_Studio_AudioFilter", "Audio files") + "|" + string.Join(";", SampleExtensions.Select(x => "*" + x)) };
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        private void BtnAddSample_Click(object sender, RoutedEventArgs e)
        {
            if (AskSample() is { } path) AddChannel(SampleChannel(path));
        }

        private static StudioChannel SampleChannel(string path) =>
            new() { Name = Path.GetFileNameWithoutExtension(path), Kind = StudioChannelKind.Sample, SamplePath = path };

        private void BtnChooseSample_Click(object sender, RoutedEventArgs e)
        {
            if (_channel == null || AskSample() is not { } path) return;
            PushUndo();
            _channel.SamplePath = path;
            Changed();
        }

        private void BtnDeleteChannel_Click(object sender, RoutedEventArgs e)
        {
            if (_channel == null) return;
            PushUndo();
            string id = _channel.Id;
            _project.Channels.Remove(_channel);
            foreach (var p in _project.Patterns) p.Notes.RemoveAll(n => n.Channel == id);
            _channel = _project.Channels.FirstOrDefault();
            Changed();
            BuildMixer();
        }

        private void TxtChannelName_LostFocus(object sender, RoutedEventArgs e)
        {
            string name = TxtChannelName.Text.Trim();
            if (_channel == null || name.Length == 0 || name == _channel.Name) return;
            PushUndo();
            _channel.Name = name;
            Changed();
            BuildMixer();
        }

        private void CmbProgram_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncing || _channel == null || CmbProgram.SelectedItem is not MidiInstrument instrument || instrument.Program == _channel.Program) return;
            PushUndo();
            _channel.Program = instrument.Program;
            _engine.Mix(_project);
            Changed();
            Audition(_channel, _channel.Key);
        }

        private void CmbDrum_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncing || _channel == null || CmbDrum.SelectedIndex < 0) return;
            int key = FirstDrumKey + CmbDrum.SelectedIndex;
            if (key == _channel.Key) return;
            PushUndo();
            string id = _channel.Id;
            int old = _channel.Key;
            foreach (var p in _project.Patterns)
                foreach (var n in p.Notes.Where(n => n.Channel == id && n.Key == old)) n.Key = key;
            _channel.Key = key;
            Changed();
            Audition(_channel, key);
        }

        private async void Audition(StudioChannel channel, int key)
        {
            string id = channel.Id;
            _engine.NoteOn(id, key, 100);
            await Task.Delay(280);
            _engine.NoteOff(id, key);
        }

        // ---------------- mixer ----------------

        private void BuildMixer()
        {
            PanelMixer.Children.Clear();
            if (TabMixer.IsChecked != true) return;
            FitMixer();
            foreach (var channel in _project.Channels)
            {
                var stack = new StackPanel();
                var name = new TextBlock { Text = channel.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = channel.Name };
                name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                stack.Children.Add(name);

                void Knob(string key, double min, double max, double value, Action<double> set, Func<double, string> text)
                {
                    var caption = new DockPanel { Margin = new Thickness(0, 10, 0, 2) };
                    var label = new TextBlock { FontSize = 11 };
                    label.SetResourceReference(TextBlock.TextProperty, key);
                    label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                    var readout = new TextBlock { FontSize = 11, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Text = text(value) };
                    readout.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                    DockPanel.SetDock(readout, Dock.Right);
                    caption.Children.Add(readout);
                    caption.Children.Add(label);
                    var slider = new Slider { Minimum = min, Maximum = max, Value = value, IsMoveToPointEnabled = true };
                    slider.PreviewMouseLeftButtonDown += (_, _) => PushUndo();
                    slider.ValueChanged += (_, e) =>
                    {
                        set(e.NewValue);
                        readout.Text = text(e.NewValue);
                        _engine.Mix(_project);
                        _saveTimer.Stop();
                        _saveTimer.Start();
                        BtnUndo.IsEnabled = _undo.Count > 0;
                    };
                    stack.Children.Add(caption);
                    stack.Children.Add(slider);
                }

                string Percent(double v) => $"{v * 100:0} %";
                string Db(double v) => $"{v:+0;-0;0} dB";
                Knob("Str_Studio_Volume", 0, 1.5, channel.Volume, v => channel.Volume = v, Percent);
                Knob("Str_Studio_Pan", -1, 1, channel.Pan, v => channel.Pan = v, v => Math.Abs(v) < 0.01 ? "C" : $"{(v < 0 ? "L" : "R")} {Math.Abs(v) * 100:0}");
                Knob("Str_Studio_Reverb", 0, 1, channel.Reverb, v => channel.Reverb = v, Percent);
                Knob("Str_Studio_Delay", 0, 1, channel.Delay, v => channel.Delay = v, Percent);
                Knob("Str_Studio_EqLow", -12, 12, channel.EqLow, v => channel.EqLow = Math.Round(v), Db);
                Knob("Str_Studio_EqMid", -12, 12, channel.EqMid, v => channel.EqMid = Math.Round(v), Db);
                Knob("Str_Studio_EqHigh", -12, 12, channel.EqHigh, v => channel.EqHigh = Math.Round(v), Db);

                var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
                void Toggle(string key, PackIconKind icon, bool value, Action<bool> set)
                {
                    var box = new CheckBox { IsChecked = value, Margin = new Thickness(0, 0, 6, 6) };
                    box.SetResourceReference(StyleProperty, "ToggleChipCheckBoxStyle");
                    box.SetResourceReference(ContentProperty, key);
                    ChoiceIcon.SetKind(box, icon);
                    box.Click += (_, _) =>
                    {
                        PushUndo();
                        set(box.IsChecked == true);
                        Changed();
                    };
                    buttons.Children.Add(box);
                }
                Toggle("Str_Studio_Mute", PackIconKind.VolumeOff, channel.Mute, v => channel.Mute = v);
                Toggle("Str_Studio_Solo", PackIconKind.Headphones, channel.Solo, v => channel.Solo = v);
                stack.Children.Add(buttons);

                var card = new Border { Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(12), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Child = stack };
                card.SetResourceReference(Border.BackgroundProperty, "RowBg");
                card.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
                PanelMixer.Children.Add(card);
            }
        }

        // ---------------- files ----------------

        private void BtnNew_Click(object sender, RoutedEventArgs e)
        {
            PushUndo();
            _engine.Stop(rewind: true);
            Use(MusicStudioFiles.NewProject());
            Status(Loc.T("Str_Studio_NewDone", "New project. Undo brings the previous one back."));
        }

        private void BtnOpen_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = Loc.T("Str_Studio_OpenFilter", "Music Studio project or MIDI file") + "|*.stsong;*.mid;*.midi" };
            if (dialog.ShowDialog() == true) _ = OpenFile(dialog.FileName);
        }

        private async Task OpenFile(string path)
        {
            bool midi = !Path.GetExtension(path).Equals(".stsong", StringComparison.OrdinalIgnoreCase);
            try
            {
                var project = await Task.Run(() => midi ? MusicStudioFiles.ImportMidi(path) : MusicStudioFiles.FromJson(File.ReadAllText(path)));
                PushUndo();
                _engine.Stop(rewind: true);
                Use(project);
                if (midi) TabRoll.IsChecked = true;
                ShowTab();
                Status(Loc.F("Str_Studio_Opened", "Opened {0}.", Path.GetFileName(path)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Status(Loc.F("Str_Studio_CantOpen", "Couldn't open {0}: {1}", Path.GetFileName(path), ex.Message));
            }
        }

        private async void Root_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] paths) return;
            e.Handled = true;
            foreach (string path in paths)
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext is ".mid" or ".midi" or ".stsong") { await OpenFile(path); return; }
            }
            foreach (string path in paths.Where(p => SampleExtensions.Contains(Path.GetExtension(p).ToLowerInvariant())))
                AddChannel(SampleChannel(path));
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog { Filter = Loc.T("Str_Studio_ProjectFilter", "Music Studio project") + "|*.stsong", DefaultExt = ".stsong", FileName = "My song.stsong" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                AtomicFile.WriteAllText(dialog.FileName, MusicStudioFiles.ToJson(_project));
                Status(Loc.F("Str_Studio_Saved", "Saved {0}", dialog.FileName));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Status(Loc.F("Str_Err_CouldntSave", "Couldn't save: {0}", ex.Message));
            }
        }

        private void MiExportMp3_Click(object sender, RoutedEventArgs e) => _ = Export(".mp3");
        private void MiExportWav_Click(object sender, RoutedEventArgs e) => _ = Export(".wav");
        private void MiExportMidi_Click(object sender, RoutedEventArgs e) => _ = Export(".mid");

        private async Task Export(string ext)
        {
            if (_exporting) return;
            var dialog = new SaveFileDialog { Filter = $"{ext.TrimStart('.').ToUpperInvariant()}|*{ext}", DefaultExt = ext, FileName = "My song" + ext, OverwritePrompt = false };
            if (dialog.ShowDialog() != true) return;
            string path = SafeFileOps.UniquePath(dialog.FileName);
            string snapshot = MusicStudioFiles.ToJson(_project);
            string patternId = _pattern.Id;
            _exporting = true;
            using var activity = Log.Activity("music-studio");
            BtnExport.IsEnabled = false;
            Status(Loc.T("Str_Studio_Exporting", "Exporting..."));
            try
            {
                await Task.Run(() =>
                {
                    var copy = MusicStudioFiles.FromJson(snapshot);
                    var pattern = copy.Patterns.FirstOrDefault(x => x.Id == patternId) ?? copy.Patterns[0];
                    if (ext == ".mid") AtomicFile.WriteAllBytes(path, MusicStudioFiles.BuildMidi(copy, pattern));
                    else MusicStudioEngine.Export(copy, pattern, path);
                });
                Status(Loc.F("Str_Studio_Saved", "Saved {0}", path));
            }
            catch (Exception ex)
            {
                Status(Loc.F("Str_Err_CouldntSave", "Couldn't save: {0}", ex.Message));
            }
            finally
            {
                _exporting = false;
                BtnExport.IsEnabled = true;
            }
        }
    }
}
