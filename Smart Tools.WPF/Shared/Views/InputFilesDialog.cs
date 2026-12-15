using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using ListBox = System.Windows.Controls.ListBox;
using Orientation = System.Windows.Controls.Orientation;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// The files a tool is about to work on, grouped by folder, in an in-window modal. A file (or a whole folder's files)
    /// can be taken out one by one; nothing happens until "Remove". Returns the removed paths, or null when cancelled.
    /// </summary>
    internal static class InputFilesDialog
    {
        private sealed class Entry : INotifyPropertyChanged
        {
            private string _sub = "";
            public string Name { get; init; } = "";
            public string Path { get; init; } = "";
            public string Folder { get; init; } = "";
            public bool IsHeader { get; init; }
            public Thickness Indent => IsHeader ? new Thickness(2, 6, 2, 2) : new Thickness(26, 1, 2, 1);
            public string Sub
            {
                get => _sub;
                set { _sub = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Sub))); }
            }
            public event PropertyChangedEventHandler? PropertyChanged;
        }

        private const string RowXaml = @"
<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
              xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
              xmlns:md='http://materialdesigninxaml.net/winfx/xaml/themes'>
  <Grid Margin='{Binding Indent}' Background='Transparent' ToolTip='{Binding Path}'>
    <Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
    <md:PackIcon x:Name='Ic' Width='16' Height='16' Margin='0,0,8,0' VerticalAlignment='Center' Kind='FileOutline' Foreground='{DynamicResource TextSecondary}'/>
    <StackPanel Grid.Column='1' VerticalAlignment='Center'>
      <TextBlock x:Name='Nm' Text='{Binding Name}' FontSize='12' TextTrimming='CharacterEllipsis' Foreground='{DynamicResource TextPrimary}'/>
      <TextBlock x:Name='Sb' Text='{Binding Sub}' FontSize='11' TextTrimming='CharacterEllipsis' Foreground='{DynamicResource TextSecondary}' Visibility='Collapsed'/>
    </StackPanel>
    <Button Grid.Column='2' Width='26' Height='26' Padding='0' Margin='6,0,0,0' Tag='{Binding}' Style='{DynamicResource IconButtonStyle}'>
      <md:PackIcon Width='13' Height='13' Kind='Close'/>
    </Button>
  </Grid>
  <DataTemplate.Triggers>
    <DataTrigger Binding='{Binding IsHeader}' Value='True'>
      <Setter TargetName='Ic' Property='Kind' Value='Folder'/>
      <Setter TargetName='Ic' Property='Foreground' Value='{DynamicResource AccentColor}'/>
      <Setter TargetName='Nm' Property='FontWeight' Value='SemiBold'/>
      <Setter TargetName='Sb' Property='Visibility' Value='Visible'/>
    </DataTrigger>
  </DataTemplate.Triggers>
</DataTemplate>";

        public static IReadOnlyCollection<string>? Ask(string title, IEnumerable<string> files)
        {
            var all = files.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool applied = false;
            var entries = new ObservableCollection<Entry>();
            var headers = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

            foreach (var group in all.GroupBy(f => System.IO.Path.GetDirectoryName(f) ?? "", StringComparer.OrdinalIgnoreCase)
                         .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
            {
                string name = System.IO.Path.GetFileName(group.Key.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : group.Key;
                var header = new Entry { Name = name, Path = group.Key, Folder = group.Key, IsHeader = true };
                headers[group.Key] = header;
                entries.Add(header);
                foreach (string file in group.OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase))
                    entries.Add(new Entry { Name = System.IO.Path.GetFileName(file), Path = file, Folder = group.Key });
            }

            AppModal.Present(null, close =>
            {
                var stack = new StackPanel();
                stack.Children.Add(AppModal.Heading(title, 4));
                var hint = new TextBlock { Text = AppModal.Text("Str_InputFiles_Hint", "Take out single files, or every file of a folder. Nothing changes until you press Remove."), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 10) };
                hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                stack.Children.Add(hint);

                var list = new ListBox { MaxHeight = 380, ItemsSource = entries, ItemTemplate = (DataTemplate)XamlReader.Parse(RowXaml), HorizontalContentAlignment = HorizontalAlignment.Stretch, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent };
                ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
                VirtualizingPanel.SetIsVirtualizing(list, true);
                stack.Children.Add(list);

                var ok = AppModal.MakeButton("", primary: true);
                void Refresh()
                {
                    foreach (var h in headers.Values)
                    {
                        int left = entries.Count(e => !e.IsHeader && e.Folder == h.Folder);
                        h.Sub = Loc.N(left, "Str_VideoEditor_FilesOne", "{0} file", "Str_VideoEditor_FilesMany", "{0} files", left);
                    }
                    ok.Content = new TextBlock { Text = removed.Count == 0 ? AppModal.Text("Str_InputFiles_Remove", "Remove") : string.Format(AppModal.Text("Str_InputFiles_RemoveN", "Remove {0}"), removed.Count) };
                    ok.IsEnabled = removed.Count > 0;
                }
                list.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
                {
                    if ((e.OriginalSource as FrameworkElement)?.DataContext is not Entry entry) return;
                    if (entry.IsHeader)
                    {
                        foreach (var f in entries.Where(x => !x.IsHeader && x.Folder == entry.Folder).ToList()) { removed.Add(f.Path); entries.Remove(f); }
                        entries.Remove(entry);
                    }
                    else
                    {
                        removed.Add(entry.Path);
                        entries.Remove(entry);
                        if (!entries.Any(x => !x.IsHeader && x.Folder == entry.Folder)) entries.Remove(headers[entry.Folder]);
                    }
                    e.Handled = true;
                    Refresh();
                }));
                Refresh();

                ok.Click += (_, _) => { applied = true; close(); };
                var cancel = AppModal.MakeButton(AppModal.Text("Str_Vault_Cancel", "Cancel"), primary: false);
                cancel.Click += (_, _) => close();
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
                buttons.Children.Add(cancel);
                buttons.Children.Add(ok);
                stack.Children.Add(buttons);

                AppModal.CancelOnEscape(stack, close);
                return (stack, null);
            }, 460, 640);
            return applied ? removed : null;
        }
    }
}
