using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Controls;
using Smart_Tools.WPF.Models;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Border = System.Windows.Controls.Border;
using Clipboard = System.Windows.Clipboard;
using Cursors = System.Windows.Input.Cursors;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace Smart_Tools.WPF.Views
{
    // The HDR half of the page: the HDR pictures, the readings and verdicts for the chosen screen, and the report.
    public partial class MonitorTestView
    {
        private readonly List<MonitorHdrPatternSurface> _gamutSurfaces = new();
        private List<MonitorHdrInfo> _hdrScreens = new();
        private int _readId;

        private MonitorHdrInfo? SelectedHdr => CmbScreen.SelectedItem is MonitorScreenInfo s
            ? _hdrScreens.FirstOrDefault(h => h.DeviceName == s.DeviceName)
            : null;

        private async Task ReadHdrAsync()
        {
            int id = ++_readId;
            List<MonitorHdrInfo> screens;
            try
            {
                screens = await Task.Run(MonitorHdrManager.ReadScreens);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                Log.Info($"HDR read: {ex.Message}");
                screens = new List<MonitorHdrInfo>();
            }
            if (id != _readId) return;      // a newer reading, or the page was closed
            _hdrScreens = screens;
            RenderReadings();
        }

        // =================================================================
        //  The HDR pictures
        // =================================================================

        private string HdrNameOf(string id) => Str("Str_MonitorHdr_Pat_" + id);

        private string HdrDescOf(string id) => Str("Str_MonitorHdr_PatDesc_" + id);

        private static (string Key, PackIconKind Icon) GroupInfo(MonitorHdrPatternGroup g) => g switch
        {
            MonitorHdrPatternGroup.Gradients => ("Gradients", PackIconKind.GradientHorizontal),
            MonitorHdrPatternGroup.Levels => ("Levels", PackIconKind.ContrastBox),
            _ => ("ColorBrightness", PackIconKind.Palette),
        };

        private void BuildHdrGroups()
        {
            HdrGroups.Children.Clear();
            _gamutSurfaces.Clear();
            foreach (var group in Enum.GetValues<MonitorHdrPatternGroup>())
            {
                var (key, icon) = GroupInfo(group);
                var header = new ContentControl
                {
                    Content = Str("Str_MonitorHdr_Group_" + key),
                    Style = (Style)FindResource("CardHeader"),
                    Tag = icon,
                    Margin = new Thickness(0, 6, 0, 0),
                };
                var note = new TextBlock { Text = Str("Str_MonitorHdr_GroupNote_" + key), FontSize = 11.5, Margin = new Thickness(0, 2, 0, 8), TextWrapping = TextWrapping.Wrap };
                note.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                var wrap = new WrapPanel();

                for (int i = 0; i < MonitorHdrManager.Patterns.Count; i++)
                {
                    var pattern = MonitorHdrManager.Patterns[i];
                    if (pattern.Group == group) wrap.Children.Add(BuildHdrTile(pattern, i));
                }

                HdrGroups.Children.Add(header);
                HdrGroups.Children.Add(note);
                HdrGroups.Children.Add(wrap);
            }
        }

        private Border BuildHdrTile(MonitorHdrPattern pattern, int index)
        {
            var surface = new MonitorHdrPatternSurface
            {
                PatternId = pattern.Id,
                ShowLabels = false,
                WindowPercent = 25,
                Width = 168,
                Height = 94,
                IsHitTestVisible = false,
                ClipToBounds = true,
            };
            if (pattern.Id == "gamut") _gamutSurfaces.Add(surface);

            var thumb = new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = surface, BorderThickness = new Thickness(1) };
            thumb.SetResourceReference(Border.BorderBrushProperty, "CardBorder");

            var caption = new TextBlock { Text = HdrNameOf(pattern.Id), FontSize = 11.5, Margin = new Thickness(2, 5, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 168 };
            caption.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");

            var stack = new StackPanel();
            stack.Children.Add(thumb);
            stack.Children.Add(caption);

            var tile = new Border
            {
                Margin = new Thickness(0, 0, 10, 12),
                Cursor = Cursors.Hand,
                Child = stack,
                Background = System.Windows.Media.Brushes.Transparent,
                Tag = index,
                ToolTip = HdrDescOf(pattern.Id),
            };
            tile.MouseLeftButtonUp += HdrTile_Click;
            return tile;
        }

        private void HdrTile_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is Border { Tag: int index }) LaunchHdr(index);
        }

        private void LaunchHdr(int index)
        {
            if (_testOpen) return;
            if (SelectedHdr is not { } screen)
            {
                ShowStatus(Str("Str_MonitorHdr_NoScreen"), StatusKind.Error);
                return;
            }

            _testOpen = true;
            try
            {
                var window = new MonitorHdrWindow(
                    screen, MonitorHdrManager.Patterns, index, HdrNameOf, HdrDescOf,
                    () => Str("Str_MonitorHdr_Keys"), (int)SliderSlideshow.Value, ChkHints.IsChecked == true);
                window.ShowDialog();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                ShowStatus(string.Format(Str("Str_MonitorHdr_OpenFailed"), ex.Message), StatusKind.Error);
            }
            finally
            {
                _testOpen = false;
                Window.GetWindow(this)?.Activate();
            }
        }

        // =================================================================
        //  The readings
        // =================================================================

        private void RenderReadings()
        {
            ReadingsGrid.Children.Clear();
            ReadingsGrid.RowDefinitions.Clear();
            VerdictPanel.Children.Clear();

            var m = SelectedHdr;
            TxtRates.Text = m is { Rates.Count: > 0 }
                ? string.Format(CultureInfo.CurrentCulture, Str("Str_Monitor_RatesOffered"), m.Width, m.Height, string.Join(", ", m.Rates), m.RefreshHz)
                : string.Empty;
            TxtNoData.Visibility = m != null ? Visibility.Collapsed : Visibility.Visible;
            BtnCopy.IsEnabled = BtnSave.IsEnabled = _hdrScreens.Count > 0;
            if (m == null)
            {
                foreach (var s in _gamutSurfaces) s.Primaries = null;
                return;
            }

            var culture = CultureInfo.CurrentCulture;
            string unknown = Str("Str_MonitorHdr_Unknown");
            string Bits(int b) => b > 0 ? string.Format(culture, "{0}-bit", b) : unknown;

            foreach (var s in _gamutSurfaces) s.Primaries = m.Primaries;

            AddRow("Resolution", string.Format(culture, "{0} × {1} @ {2}", m.Width, m.Height, m.RefreshHz > 0 ? m.RefreshHz + " Hz" : "?"));
            if (m.FriendlyName.Length > 0) AddRow("Monitor", m.FriendlyName);
            AddRow("ScreenSize", m.DiagonalInches > 0 ? string.Format(culture, "{0:0.0} in ({1} × {2} mm)", m.DiagonalInches, m.Panel.WidthMm, m.Panel.HeightMm) : unknown);
            AddRow("Density", m.PixelsPerInch > 0 ? string.Format(culture, Str("Str_MonitorHdr_DensityValue"), m.PixelsPerInch) : unknown);
            AddRow("Connection", m.Connection.Length > 0 ? Str("Str_MonitorHdr_Conn_" + m.Connection) : unknown);
            AddRow("BitDepth", Bits(m.CurrentBits));
            AddRow("PanelMax", Bits(m.PanelMaxBits));
            AddRow("ColorFormat", m.ColorFormat.Length > 0 ? m.ColorFormat : unknown);
            AddRow("Hdr", m.HdrSupported ? Str(m.HdrEnabled ? "Str_MonitorHdr_On" : "Str_MonitorHdr_Off") : Str("Str_MonitorHdr_NotSupported"));
            if (m.HdrSupported && m.PeakNits > 0)
            {
                AddRow("PeakNits", string.Format(culture, "{0:0} nits", m.PeakNits));
                AddRow("FullFrameNits", string.Format(culture, "{0:0} nits", m.FullFrameNits));
                AddRow("MinNits", string.Format(culture, "{0:0.####} nits", m.MinNits));
            }
            if (m.HdrSupported && m.SdrWhiteNits > 0) AddRow("SdrWhite", string.Format(culture, "{0:0} nits", m.SdrWhiteNits));
            foreach (var g in MonitorHdrManager.GamutCoverage(m.Primaries))
                AddRawRow(g.Name, string.Format(culture, Str("Str_MonitorHdr_GamutValue"), g.CoveragePercent, g.SizePercent));

            foreach (var v in MonitorHdrManager.BuildVerdicts(m))
                VerdictPanel.Children.Add(VerdictRow(v));

            UiMotion.FadeIn(ReadingsGrid);
        }

        private void AddRow(string key, string value) => AddRawRow(Str("Str_MonitorHdr_" + key), value);

        private void AddRawRow(string label, string value)
        {
            int row = ReadingsGrid.RowDefinitions.Count;
            ReadingsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, FontSize = 12.5, Margin = new Thickness(0, 3, 0, 3) };
            l.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            var v = new TextBlock { Text = value, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 3, 0, 3), TextWrapping = TextWrapping.Wrap };
            v.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            Grid.SetRow(l, row);
            Grid.SetRow(v, row);
            Grid.SetColumn(v, 1);
            ReadingsGrid.Children.Add(l);
            ReadingsGrid.Children.Add(v);
        }

        private UIElement VerdictRow(MonitorHdrVerdict verdict)
        {
            (PackIconKind icon, string bg, string fg) = verdict.Severity switch
            {
                MonitorHdrSeverity.Good => (PackIconKind.CheckCircleOutline, "StatusSuccessBg", "StatusSuccessFg"),
                MonitorHdrSeverity.Warning => (PackIconKind.AlertOutline, "StatusWarningBg", "StatusWarningFg"),
                _ => (PackIconKind.InformationOutline, "ContentBg", "TextSecondary"),
            };

            var text = new TextBlock { Text = MonitorHdrManager.FormatVerdict(verdict, Text), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            var glyph = new PackIcon { Kind = icon, Width = 18, Height = 18, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            glyph.SetResourceReference(ForegroundProperty, fg);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(text, 1);
            grid.Children.Add(glyph);
            grid.Children.Add(text);

            var border = new Border { Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 6), CornerRadius = new CornerRadius(10), Child = grid };
            border.SetResourceReference(Border.BackgroundProperty, bg);
            return border;
        }

        // =================================================================
        //  Report
        // =================================================================

        private string Text(string key) => Str("Str_MonitorHdr_" + key);

        private string BuildReport() => MonitorHdrManager.BuildReport(_hdrScreens, Text) + ReportExtras();

        /// <summary>What this page found itself: the last refresh measurement and the pixels marked during the tests.</summary>
        private string ReportExtras()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine().AppendLine($"== {Str("Str_Monitor_TabRefresh")} ==");
            sb.AppendLine(_measureSummary ?? Str("Str_Monitor_NotMeasured"));
            sb.AppendLine().AppendLine($"== {Str("Str_Monitor_MarksHeader")} ==");
            sb.AppendLine(_marks.Count > 0 ? MonitorTestManager.FormatMarks(_marks, NameOf) : Str("Str_Monitor_NoMarks"));
            return sb.ToString();
        }

        private void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(BuildReport());
                ShowStatus(Str("Str_MonitorHdr_Copied"), StatusKind.Success);
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                ShowStatus(Str("Str_MonitorHdr_ClipboardBusy"), StatusKind.Error);
            }
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "Text|*.txt",
                FileName = "monitor-report.txt",
            };
            if (dialog.ShowDialog() != true) return;
            try
            {
                AtomicFile.WriteAllText(dialog.FileName, BuildReport());
                ShowStatus(Str("Str_MonitorHdr_Saved"), StatusKind.Success);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowStatus(ex.Message, StatusKind.Error);
            }
        }
    }
}
