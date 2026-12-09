using MaterialDesignThemes.Wpf;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Border = System.Windows.Controls.Border;
using Brushes = System.Windows.Media.Brushes;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using UserControl = System.Windows.Controls.UserControl;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// The Partitions tab of Drive Health: one card per disk with a bar that shows its partitions in proportion (and any unallocated
    /// space), and under it one row per partition with its size and how full it is. Drawn in code from <see cref="DiskMap"/>s;
    /// colours are theme tokens.
    /// </summary>
    public sealed class PartitionsPanel : UserControl
    {
        private readonly StackPanel _list = new();
        private readonly TextBlock _message = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 380, TextAlignment = TextAlignment.Center };

        public PartitionsPanel()
        {
            _message.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _list };
            Content = new Grid { Children = { scroll, _message } };
            ShowMessage(Loc.T("Str_Part_Reading", "Reading disks..."));
        }

        public void ShowMessage(string text)
        {
            _list.Children.Clear();
            _message.Text = text;
            _message.Visibility = Visibility.Visible;
        }

        public void Show(IReadOnlyList<DiskMap> disks)
        {
            _list.Children.Clear();
            if (disks.Count == 0) { ShowMessage(Loc.T("Str_Part_None", "No disks were found.")); return; }
            _message.Visibility = Visibility.Collapsed;
            foreach (var disk in disks) _list.Children.Add(BuildDisk(disk));
        }

        private static string KeyOf(PartitionKind kind) => kind switch
        {
            PartitionKind.Data => "AccentColor",
            PartitionKind.System => "StatusInfoFg",
            PartitionKind.Recovery => "StatusWarningFg",
            PartitionKind.Free => "CardBorder",
            _ => "TextSecondary",
        };

        private static string NameOf(PartitionKind kind) => kind switch
        {
            PartitionKind.Data => Loc.T("Str_Part_Kind_Data", "Data"),
            PartitionKind.System => Loc.T("Str_Part_Kind_System", "System (boot)"),
            PartitionKind.Reserved => Loc.T("Str_Part_Kind_Reserved", "Reserved"),
            PartitionKind.Recovery => Loc.T("Str_Part_Kind_Recovery", "Recovery"),
            PartitionKind.Free => Loc.T("Str_Part_Kind_Free", "Unallocated"),
            _ => Loc.T("Str_Part_Kind_Other", "Other"),
        };

        private static TextBlock Text(string text, double size, bool bold, string brush)
        {
            var t = new TextBlock { Text = text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return t;
        }

        private static Border BuildDisk(DiskMap disk)
        {
            var card = new Border { Margin = new Thickness(0, 0, 0, 14) };
            card.SetResourceReference(StyleProperty, "CardStyle");
            var stack = new StackPanel();
            card.Child = stack;

            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var info = Text($"{disk.Style} · {ByteFormat.Format(disk.Size)}", 12, true, "TextSecondary");
            DockPanel.SetDock(info, Dock.Right);
            header.Children.Add(info);
            var icon = new PackIcon { Kind = PackIconKind.Harddisk, Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            icon.SetResourceReference(ForegroundProperty, "AccentColor");
            string name = disk.Name.Length > 0 ? disk.Name : Loc.T("Str_Part_Unnamed", "Disk");
            header.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, Text(Loc.F("Str_Part_DiskTitle", "Disk {0} · {1}", disk.Number, name), 14, true, "TextPrimary") } });
            stack.Children.Add(header);

            // the bar: segments in proportion
            var shares = PartitionMath.BarShares(disk.Slices);
            var bar = new Grid { Height = 40, Margin = new Thickness(0, 0, 0, 12) };
            for (int i = 0; i < disk.Slices.Count; i++)
            {
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(shares[i], GridUnitType.Star) });
                var s = disk.Slices[i];
                var seg = new Border { Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0), CornerRadius = new CornerRadius(6), Opacity = s.Kind == PartitionKind.Free ? 0.5 : 0.9, ToolTip = Tip(s) };
                seg.SetResourceReference(Border.BackgroundProperty, KeyOf(s.Kind));
                if (s.Kind != PartitionKind.Free && s.DriveLetter.Length > 0 && shares[i] > 0.05)
                    seg.Child = new TextBlock { Text = s.DriveLetter, Foreground = Brushes.White, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(seg, i);
                bar.Children.Add(seg);
            }
            stack.Children.Add(bar);

            foreach (var s in disk.Slices) stack.Children.Add(BuildRow(s));
            return card;
        }

        private static string Tip(PartitionSlice s)
        {
            string title = s.Kind == PartitionKind.Free ? NameOf(s.Kind) : $"{(s.DriveLetter.Length > 0 ? s.DriveLetter + " " : "")}{s.Label}".Trim();
            if (title.Length == 0) title = NameOf(s.Kind);
            return $"{title}\n{ByteFormat.Format(s.Size)}" + (s.FileSystem.Length > 0 ? $" · {s.FileSystem}" : "");
        }

        private static Grid BuildRow(PartitionSlice s)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 90 });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });

            var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Margin = new Thickness(2, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            dot.SetResourceReference(Border.BackgroundProperty, KeyOf(s.Kind));
            row.Children.Add(dot);

            string title = s.Kind == PartitionKind.Free ? NameOf(s.Kind) : $"{s.DriveLetter} {s.Label}".Trim();
            string sub = s.Kind == PartitionKind.Free ? "" : NameOf(s.Kind) + (s.FileSystem.Length > 0 ? $" · {s.FileSystem}" : "");
            if (title.Length == 0) title = NameOf(s.Kind);
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            names.Children.Add(Text(title, 12.5, true, "TextPrimary"));
            if (sub.Length > 0) names.Children.Add(Text(sub, 11, false, "TextSecondary"));
            Grid.SetColumn(names, 1);
            row.Children.Add(names);

            var size = Text(ByteFormat.Format(s.Size), 12, true, "TextPrimary");
            Grid.SetColumn(size, 2);
            row.Children.Add(size);

            if (s.HasUsage)
            {
                var usage = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var track = new Grid { Height = 6, Margin = new Thickness(0, 0, 0, 3) };
                var back = new Border { CornerRadius = new CornerRadius(3) };
                back.SetResourceReference(Border.BackgroundProperty, "InputBg");
                var fill = new Border { CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
                fill.SetResourceReference(Border.BackgroundProperty, s.UsedFraction > 0.9 ? "StatusErrorFg" : s.UsedFraction > 0.75 ? "StatusWarningFg" : "AccentColor");
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(s.UsedFraction, 0.001), GridUnitType.Star) });
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - s.UsedFraction, 0.001), GridUnitType.Star) });
                Grid.SetColumnSpan(back, 2);
                fill.HorizontalAlignment = HorizontalAlignment.Stretch;
                track.Children.Add(back);
                track.Children.Add(fill);
                usage.Children.Add(track);
                usage.Children.Add(Text(Loc.F("Str_Part_FreeOf", "{0} free of {1}", ByteFormat.Format(s.FreeBytes), ByteFormat.Format(s.TotalBytes)), 11, false, "TextSecondary"));
                Grid.SetColumn(usage, 3);
                row.Children.Add(usage);
            }
            return row;
        }
    }
}
