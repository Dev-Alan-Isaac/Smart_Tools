using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using Button = System.Windows.Controls.Button;
using DataGrid = System.Windows.Controls.DataGrid;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// The files a tool is about to work on, in a grid inside an in-window modal. A row's buttons take that file out,
    /// or every file of its folder; nothing happens until "Remove". Returns the removed paths, or null when cancelled.
    /// </summary>
    internal static class InputFilesDialog
    {
        private sealed record Row(string Name, string Folder, string Path);

        private const string ActionsXaml = @"
<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
              xmlns:md='http://materialdesigninxaml.net/winfx/xaml/themes'>
  <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' VerticalAlignment='Center'>
    <Button Tag='file' Width='28' Height='28' Padding='0' Margin='2,0' Style='{DynamicResource IconButtonStyle}' ToolTip='{DynamicResource Str_InputFiles_RemoveFileTip}'>
      <md:PackIcon Width='15' Height='15' Kind='Close'/>
    </Button>
    <Button Tag='folder' Width='28' Height='28' Padding='0' Margin='2,0' Style='{DynamicResource IconButtonStyle}' ToolTip='{DynamicResource Str_InputFiles_RemoveFolderTip}'>
      <md:PackIcon Width='15' Height='15' Kind='FolderRemoveOutline'/>
    </Button>
  </StackPanel>
</DataTemplate>";

        public static IReadOnlyCollection<string>? Ask(string title, IEnumerable<string> files)
        {
            var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool applied = false;
            var rows = new ObservableCollection<Row>(files
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(f => new Row(System.IO.Path.GetFileName(f), System.IO.Path.GetDirectoryName(f) ?? "", f))
                .OrderBy(r => r.Folder, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase));

            AppModal.Present(null, close =>
            {
                var stack = new StackPanel();
                stack.Children.Add(AppModal.Heading(title, 4));
                var hint = new TextBlock { Text = AppModal.Text("Str_InputFiles_Hint", "Take out single files, or every file of a folder. Nothing changes until you press Remove."), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 10) };
                hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                stack.Children.Add(hint);

                var grid = new DataGrid
                {
                    ItemsSource = rows,
                    AutoGenerateColumns = false,
                    CanUserAddRows = false,
                    IsReadOnly = true,
                    HeadersVisibility = DataGridHeadersVisibility.Column,
                    SelectionMode = DataGridSelectionMode.Single,
                    MaxHeight = 380,
                    MinRowHeight = 34,
                    FontSize = 12,
                };
                VirtualizingPanel.SetIsVirtualizing(grid, true);
                VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
                grid.Columns.Add(new DataGridTextColumn { Header = AppModal.Text("Str_Common_ColHeaderFileName", "File"), Binding = new System.Windows.Data.Binding(nameof(Row.Name)), Width = new DataGridLength(1.2, DataGridLengthUnitType.Star), MinWidth = 120 });
                grid.Columns.Add(new DataGridTextColumn { Header = AppModal.Text("Str_InputFiles_ColFolder", "Folder"), Binding = new System.Windows.Data.Binding(nameof(Row.Folder)), Width = new DataGridLength(1.8, DataGridLengthUnitType.Star), MinWidth = 120 });
                grid.Columns.Add(new DataGridTemplateColumn { Header = "", CellTemplate = (DataTemplate)XamlReader.Parse(ActionsXaml), Width = DataGridLength.Auto, CanUserSort = false });
                stack.Children.Add(grid);

                var ok = AppModal.MakeButton("", primary: true);
                void Refresh()
                {
                    ok.Content = new TextBlock { Text = removed.Count == 0 ? AppModal.Text("Str_InputFiles_Remove", "Remove") : string.Format(AppModal.Text("Str_InputFiles_RemoveN", "Remove {0}"), removed.Count) };
                    ok.IsEnabled = removed.Count > 0;
                }
                grid.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
                {
                    if (e.OriginalSource is not FrameworkElement { DataContext: Row row } source) return;
                    var button = source as Button ?? (source.TemplatedParent as Button);
                    if (button == null) return;
                    var gone = button.Tag as string == "folder" ? rows.Where(r => string.Equals(r.Folder, row.Folder, StringComparison.OrdinalIgnoreCase)).ToList() : new List<Row> { row };
                    foreach (var r in gone) { removed.Add(r.Path); rows.Remove(r); }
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
            }, 560, 760);
            return applied ? removed : null;
        }
    }
}
