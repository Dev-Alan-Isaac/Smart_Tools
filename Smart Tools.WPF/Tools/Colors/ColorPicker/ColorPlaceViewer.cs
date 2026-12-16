using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Shows a file as text, scrolled to a place where a color is written, with that color highlighted.</summary>
    internal static class ColorPlaceViewer
    {
        private const int LinesAround = 150;
        private const int MaxLineChars = 400;
        private const int CharsBeforeMatch = 70;

        public static void Show(Window? owner, string hex, IReadOnlyList<ColorPlace> places, int index) =>
            AppModal.Present(owner, close => Build(hex, places, index, close), minWidth: 720, maxWidth: 1000);

        internal static (FrameworkElement Content, IInputElement? Focus) Build(string hex, IReadOnlyList<ColorPlace> places, int index, Action close)
        {
            var root = new DockPanel { Width = 860 };

            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(buttons, Dock.Right);
            header.Children.Add(buttons);

            var previous = IconButton(PackIconKind.ChevronLeft, "Str_Color_PlacePrevious");
            var counter = Text(12, "TextSecondary");
            counter.VerticalAlignment = VerticalAlignment.Center;
            counter.MinWidth = 52;
            counter.TextAlignment = TextAlignment.Center;
            var next = IconButton(PackIconKind.ChevronRight, "Str_Color_PlaceNext");
            var folder = IconButton(PackIconKind.FolderOpenOutline, "Str_Color_PlaceShowInFolder");
            folder.Margin = new Thickness(8, 0, 8, 0);
            var closeButton = IconButton(PackIconKind.Close, "Str_Color_PlaceClose");
            closeButton.Click += (_, _) => close();
            foreach (UIElement child in new UIElement[] { previous, counter, next, folder, closeButton }) buttons.Children.Add(child);

            var swatch = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 12, 0) };
            swatch.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
            if (ColorConverter.ConvertFromString(hex) is Color color) swatch.Background = new SolidColorBrush(color);
            DockPanel.SetDock(swatch, Dock.Left);
            header.Children.Add(swatch);

            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var name = Text(14, "TextPrimary");
            name.FontWeight = FontWeights.SemiBold;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var detail = Text(11.5, "TextSecondary");
            detail.TextTrimming = TextTrimming.CharacterEllipsis;
            titles.Children.Add(name);
            titles.Children.Add(detail);
            header.Children.Add(titles);

            var scroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            var frame = new Border { Height = 440, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(4), Child = scroll };
            frame.SetResourceReference(Border.BackgroundProperty, "InputBg");
            frame.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
            root.Children.Add(frame);

            void ShowPlace()
            {
                var place = places[index];
                name.Text = Path.GetFileName(place.Path);
                name.ToolTip = place.Path;
                counter.Text = $"{index + 1} / {places.Count}";
                previous.IsEnabled = next.IsEnabled = places.Count > 1;

                string? text = null;
                try { text = File.ReadAllText(place.Path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

                int at = text == null ? -1 : Locate(text, place);
                if (text == null || at < 0)
                {
                    detail.Text = hex;
                    var message = Text(13, "TextSecondary");
                    message.Margin = new Thickness(16);
                    message.TextWrapping = TextWrapping.Wrap;
                    message.Text = text == null
                        ? Loc.T("Str_Color_PlaceFileGone", "This file can't be opened any more. It may have been moved or deleted.")
                        : Loc.T("Str_Color_PlaceTextGone", "This color is not in the file any more. It was probably edited after the search; press Convert All to search again.");
                    scroll.Content = message;
                    return;
                }

                var (lines, target, line) = BuildLines(text, at, place.Text.Length);
                detail.Text = Loc.F("Str_Color_PlaceDetail", "{0} · line {1}", hex, line);
                scroll.Content = lines;
                scroll.Dispatcher.BeginInvoke(() =>
                {
                    if (!ReferenceEquals(scroll.Content, lines) || !lines.IsAncestorOf(target)) return;
                    double top = target.TransformToAncestor(lines).Transform(new Point()).Y;
                    scroll.ScrollToVerticalOffset(top - scroll.ViewportHeight / 2);
                    scroll.ScrollToHorizontalOffset(0);
                }, DispatcherPriority.Loaded);
            }

            previous.Click += (_, _) => { index = (index + places.Count - 1) % places.Count; ShowPlace(); };
            next.Click += (_, _) => { index = (index + 1) % places.Count; ShowPlace(); };
            folder.Click += (_, _) =>
            {
                string path = places[index].Path;
                if (File.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            };

            ShowPlace();
            return (root, closeButton);
        }

        /// <summary>Where the color is now: its old position if the text is still there, else the nearest copy of it, else -1.</summary>
        private static int Locate(string text, ColorPlace place)
        {
            int length = place.Text.Length;
            int offset = Math.Min(place.Offset, text.Length);
            if (offset + length <= text.Length && string.CompareOrdinal(text, offset, place.Text, 0, length) == 0) return offset;

            int after = text.IndexOf(place.Text, offset, StringComparison.Ordinal);
            int before = text[..offset].LastIndexOf(place.Text, StringComparison.Ordinal);
            if (after < 0) return before;
            if (before < 0) return after;
            return after - offset <= offset - before ? after : before;
        }

        private static (StackPanel Lines, FrameworkElement Target, int Number) BuildLines(string text, int at, int length)
        {
            var starts = new List<int> { 0 };
            for (int i = 0; i < text.Length; i++)
                if (text[i] == '\n') starts.Add(i + 1);
            int hit = starts.BinarySearch(at);
            if (hit < 0) hit = ~hit - 1;

            var panel = new StackPanel();
            FrameworkElement target = panel;
            int last = Math.Min(starts.Count - 1, hit + LinesAround);
            for (int i = Math.Max(0, hit - LinesAround); i <= last; i++)
            {
                int start = starts[i];
                int end = i + 1 < starts.Count ? starts[i + 1] - 1 : text.Length;
                if (end > start && text[end - 1] == '\r') end--;

                var code = Text(12.5, "TextPrimary");
                code.FontFamily = new FontFamily("Consolas");
                if (i == hit)
                {
                    int matchEnd = Math.Min(end, at + length);
                    int from = Math.Max(start, at - CharsBeforeMatch);
                    int to = Math.Min(end, matchEnd + MaxLineChars);
                    code.Inlines.Add(new Run((from > start ? "…" : "") + Clean(text[from..at])));
                    var match = new Run(text[at..matchEnd]) { FontWeight = FontWeights.Bold };
                    match.SetResourceReference(TextElement.BackgroundProperty, "AccentColor");
                    match.SetResourceReference(TextElement.ForegroundProperty, "CardBg");
                    code.Inlines.Add(match);
                    code.Inlines.Add(new Run(Clean(text[matchEnd..to]) + (to < end ? "…" : "")));
                }
                else
                {
                    int to = Math.Min(end, start + MaxLineChars);
                    code.Text = Clean(text[start..to]) + (to < end ? "…" : "");
                }

                var number = Text(12.5, i == hit ? "AccentColor" : "TextSecondary");
                number.FontFamily = code.FontFamily;
                number.Text = (i + 1).ToString();
                number.Width = 52;
                number.TextAlignment = TextAlignment.Right;
                number.Margin = new Thickness(0, 0, 14, 0);

                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(number);
                row.Children.Add(code);
                var line = new Border { Child = row, Padding = new Thickness(0, 1.5, 8, 1.5), CornerRadius = new CornerRadius(5) };
                if (i == hit)
                {
                    line.SetResourceReference(Border.BackgroundProperty, "AccentColorSubtle");
                    target = line;
                }
                panel.Children.Add(line);
            }
            return (panel, target, hit + 1);
        }

        private static string Clean(string s) => s.Replace("\t", "    ");

        private static TextBlock Text(double size, string brush)
        {
            var block = new TextBlock { FontSize = size };
            block.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return block;
        }

        private static Button IconButton(PackIconKind kind, string tooltipKey)
        {
            var button = new Button
            {
                Width = 34,
                Height = 34,
                Padding = new Thickness(0),
                Content = new PackIcon { Kind = kind, Width = 18, Height = 18 },
            };
            button.SetResourceReference(FrameworkElement.StyleProperty, "ListToolButtonStyle");
            button.SetResourceReference(FrameworkElement.ToolTipProperty, tooltipKey);
            return button;
        }
    }
}
