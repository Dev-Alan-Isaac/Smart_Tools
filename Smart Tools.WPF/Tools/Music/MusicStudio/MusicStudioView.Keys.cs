using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Engines.Midi;
using Smart_Tools.WPF.Models;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Playing and recording: the two-hand computer layout of MIDI Instruments, and a MIDI keyboard.</summary>
    public partial class MusicStudioView
    {
        private sealed record HeldNote(string Channel, int Note, int Start);

        private readonly Dictionary<object, HeldNote> _held = new();
        private int _octave = 4;
        private bool _spaceAlone;
        private bool _recordUndoTaken;

        private void Root_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.FocusedElement is TextBox or ComboBox or ComboBoxItem) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var mods = Keyboard.Modifiers;
            if (mods.HasFlag(ModifierKeys.Control))
            {
                if (key == Key.Z) { Step(mods.HasFlag(ModifierKeys.Shift) ? _redo : _undo, mods.HasFlag(ModifierKeys.Shift) ? _undo : _redo); e.Handled = true; }
                else if (key == Key.Y) { Step(_redo, _undo); e.Handled = true; }
                return;
            }
            if (mods.HasFlag(ModifierKeys.Alt)) return;

            if (key == Key.Space)
            {
                if (!e.IsRepeat) _spaceAlone = true;
                e.Handled = true;
                return;
            }
            if (key == Key.T || key == Key.Y)
            {
                if (!e.IsRepeat) _octave = Math.Clamp(_octave + (key == Key.Y ? 1 : -1), MidiInstrumentsManager.MinOctave, MidiInstrumentsManager.MaxOctave);
                e.Handled = true;
                return;
            }

            string name = MidiInstrumentsManager.ComputerKeyName(key.ToString(), Keyboard.IsKeyDown(Key.Space));
            if (MidiInstrumentsManager.NoteForComputerKey(name, _octave) is not int note) return;
            e.Handled = true;
            _spaceAlone = false;
            if (e.IsRepeat || _channel == null || _held.ContainsKey(key)) return;
            Press(key, note, 100);
        }

        private void Root_PreviewKeyUp(object sender, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Space)
            {
                if (_spaceAlone && Keyboard.FocusedElement is not (TextBox or ComboBox or ComboBoxItem))
                {
                    TogglePlay();
                    e.Handled = true;
                }
                _spaceAlone = false;
                return;
            }
            if (Lift(key)) e.Handled = true;
        }

        private void Press(object source, int note, int velocity)
        {
            if (_channel == null) return;
            _held[source] = new HeldNote(_channel.Id, note, Recording ? (int)_engine.Position : -1);
            _engine.NoteOn(_channel.Id, note, velocity);
        }

        private bool Recording => ChkRecord.IsChecked == true && _engine.IsPlaying && !SongMode;

        private bool Lift(object source)
        {
            if (!_held.Remove(source, out var held)) return false;
            _engine.NoteOff(held.Channel, held.Note);
            if (held.Start < 0 || !Recording) return true;

            int total = _pattern.Bars * StudioProject.Bar;
            int step = StudioProject.Step;
            int length = (int)_engine.Position - held.Start;
            if (length < 0) length += total;
            int start = (held.Start + step / 2) / step * step % total;
            if (!_recordUndoTaken)
            {
                PushUndo();
                _recordUndoTaken = true;
            }
            _pattern.Notes.Add(new StudioNote { Channel = held.Channel, Key = held.Note, Start = start, Length = Math.Clamp(length, step / 2, total - start) });
            Changed();
            return true;
        }

        private void ReleaseHeld()
        {
            foreach (var held in _held.Values) _engine.NoteOff(held.Channel, held.Note);
            _held.Clear();
            _recordUndoTaken = false;
        }

        // ---------------- MIDI keyboard ----------------

        private void FillInputs()
        {
            _syncing = true;
            var devices = MidiDevices.Inputs();
            var items = new List<object> { Loc.T("Str_Studio_NoMidiKeyboard", "None") };
            items.AddRange(devices);
            CmbInput.ItemsSource = items;
            CmbInput.SelectedItem = devices.FirstOrDefault(d => d.Name == _settings.InputDevice) ?? items[0];
            _syncing = false;
            OpenInput();
        }

        private void CmbInput_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncing) return;
            _settings.InputDevice = (CmbInput.SelectedItem as MidiDeviceInfo)?.Name ?? "";
            JsonSettings.Save(SettingsName, _settings);
            OpenInput();
            Focus();
        }

        private void OpenInput()
        {
            _input?.Dispose();
            _input = null;
            if (CmbInput.SelectedItem is not MidiDeviceInfo device) return;
            try
            {
                var input = WinMmMidiIn.Open(device);
                input.MessageReceived += message => Dispatcher.BeginInvoke(() =>
                {
                    if (!ReferenceEquals(_input, input)) return;
                    int kind = message.Status & 0xF0;
                    object source = "midi:" + message.Data1;
                    if (kind == 0x90 && message.Data2 > 0)
                    {
                        Lift(source);
                        Press(source, message.Data1, message.Data2);
                    }
                    else if (kind is 0x80 or 0x90) Lift(source);
                });
                _input = input;
            }
            catch (MidiDeviceException ex)
            {
                Status(ex.Message);
            }
        }
    }
}
