using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Clipboard = System.Windows.Clipboard;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using RadioButton = System.Windows.Controls.RadioButton;

namespace Smart_Tools.WPF.Views
{
    /// <summary>The "Sound tuning" tab: ready-made curves, nine sliders, evening out a measurement.</summary>
    public partial class MicTestView
    {
        private readonly Slider[] _sliders = new Slider[MicAnalysis.BandCount];
        private readonly TextBlock[] _sliderValues = new TextBlock[MicAnalysis.BandCount];
        private readonly double[] _response = new double[MicFrequencyAxis.Points];

        private MicEqPreset _preset;
        private bool _settingSliders;

        private void BuildSliders()
        {
            for (int i = 0; i < MicAnalysis.BandCount; i++)
            {
                var column = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };

                _sliderValues[i] = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, Text = "0" };
                _sliderValues[i].SetResourceReference(TextBlock.ForegroundProperty, "AccentColor");

                // The shared slider only lies flat, so it is turned on its side.
                _sliders[i] = new Slider
                {
                    Width = 130,
                    Minimum = -MicEqualizer.MaxGainDb,
                    Maximum = MicEqualizer.MaxGainDb,
                    TickFrequency = 0.5,
                    IsSnapToTickEnabled = true,
                    LargeChange = 3,
                    Margin = new Thickness(0, 4, 0, 4),
                    LayoutTransform = new RotateTransform(-90),
                    Tag = i,
                };
                _sliders[i].ValueChanged += Slider_ValueChanged;

                var hz = new TextBlock { FontSize = 11, TextAlignment = TextAlignment.Center, Text = HzText(MicAnalysis.BandCentreHz(i)) };
                hz.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");

                column.Children.Add(_sliderValues[i]);
                column.Children.Add(_sliders[i]);
                column.Children.Add(hz);
                column.SetResourceReference(ToolTipProperty, "Str_AudioOut_Band" + i);
                SliderPanel.Children.Add(column);
            }
        }

        private double[] OwnGains()
        {
            var gains = new double[MicAnalysis.BandCount];
            for (int i = 0; i < gains.Length && i < _settings.OwnGains.Length; i++)
                gains[i] = Math.Clamp(_settings.OwnGains[i], -MicEqualizer.MaxGainDb, MicEqualizer.MaxGainDb);
            return gains;
        }

        private double[] CurrentGains() => _preset == MicEqPreset.Own ? OwnGains() : MicEqualizer.Preset(_preset);

        private void ApplyTuningSettings()
        {
            _settings.OwnGains ??= new double[MicAnalysis.BandCount];
            _preset = Enum.TryParse(_settings.Preset, out MicEqPreset preset) ? preset : MicEqPreset.Off;
            RadioUsb.IsChecked = !_settings.Jack;
            RadioJack.IsChecked = _settings.Jack;
            ShowPreset();
        }

        private RadioButton PresetButton(MicEqPreset preset) => preset switch
        {
            MicEqPreset.MoreTreble => RadioEqTreble,
            MicEqPreset.Warmer => RadioEqWarm,
            MicEqPreset.ClearVoice => RadioEqClear,
            MicEqPreset.LessRumble => RadioEqRumble,
            MicEqPreset.Own => RadioEqOwn,
            _ => RadioEqOff,
        };

        /// <summary>Puts the chosen curve on the buttons, sliders, graph and what you hear.</summary>
        private void ShowPreset()
        {
            var gains = CurrentGains();
            _settingSliders = true;
            PresetButton(_preset).IsChecked = true;
            for (int i = 0; i < gains.Length; i++) _sliders[i].Value = gains[i];
            _settingSliders = false;
            ShowGains(gains);
        }

        private void ShowGains(double[] gains)
        {
            for (int i = 0; i < gains.Length; i++)
                _sliderValues[i].Text = gains[i].ToString("+0.#;-0.#;0", CultureInfo.CurrentCulture);
            for (int p = 0; p < _response.Length; p++)
                _response[p] = MicEqualizer.ResponseDb(gains, MicFrequencyAxis.HzAt(p / (_response.Length - 1.0)), MicTestManager.SampleRate);
            Curve.Show(_response);
            _manager.SetEqualizer(gains);
        }

        private void Preset_Checked(object sender, RoutedEventArgs e)
        {
            if (!_viewConstructed || _applying || _settingSliders) return;
            if (!Enum.TryParse((string)((RadioButton)sender).Tag, out MicEqPreset preset)) return;
            _preset = preset;
            _settings.Preset = preset.ToString();
            ShowPreset();
            SaveSettings();
        }

        /// <summary>Moving any slider turns the curve into "my own".</summary>
        private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_viewConstructed || _settingSliders) return;
            var gains = _sliders.Select(s => s.Value).ToArray();
            UseOwn(gains);
        }

        private void UseOwn(double[] gains)
        {
            _settings.OwnGains = gains;
            _preset = MicEqPreset.Own;
            _settings.Preset = _preset.ToString();
            ShowPreset();
            SaveSettings();
        }

        private void BtnEvenVoice_Click(object sender, RoutedEventArgs e) => BeginTake(TakeUse.EvenVoice, EvenSeconds);

        private void BtnEvenPink_Click(object sender, RoutedEventArgs e) => BeginTake(TakeUse.EvenPink, EvenSeconds);

        private void FinishEvenOut(float[] take, MicEqTarget target)
        {
            // For a voice, only the moments with sound count: the pauses between words are the room.
            var average = MicAnalysis.AverageSpectrumDb(take, target == MicEqTarget.Voice ? -50 : -65);
            if (average == null)
            {
                Headline(Str("Str_MicTest_EvenNothing"), error: true);
                return;
            }
            var gains = MicEqualizer.EvenOut(MicAnalysis.BandsDb(average, MicTestManager.SampleRate), target);
            UseOwn(gains);

            var biggest = Enumerable.Range(0, gains.Length)
                .Where(i => Math.Abs(gains[i]) >= 2)
                .OrderByDescending(i => Math.Abs(gains[i]))
                .Take(3)
                .Select(i => $"{RangeName(i)} {gains[i].ToString("+0.#;-0.#", CultureInfo.CurrentCulture)} dB")
                .ToList();
            Headline(Str("Str_MicTest_EvenDone"));
            TxtNowSub.Text = biggest.Count == 0 ? Str("Str_MicTest_EvenAlready") : string.Join(" · ", biggest);
        }

        private void MicType_Checked(object sender, RoutedEventArgs e)
        {
            if (!_viewConstructed || _applying) return;
            _settings.Jack = RadioJack.IsChecked == true;
            SaveSettings();
            ShowGuide();
        }

        private void BtnCopyEq_Click(object sender, RoutedEventArgs e)
        {
            var gains = CurrentGains();
            if (gains.All(g => g == 0))
            {
                ShowStatus(Str("Str_MicTest_TuningOff"), error: false);
                return;
            }
            try
            {
                Clipboard.SetText(MicEqualizer.ToEqualizerApo(gains));
                ShowStatus(Str("Str_MicTest_Copied"), error: false);
            }
            catch (ExternalException ex)
            {
                // Another program is holding the clipboard.
                ShowStatus(ex.Message, error: true);
            }
        }

        private void BtnSoundSettings_Click(object sender, RoutedEventArgs e) => OpenSettings("ms-settings:sound");
    }
}
