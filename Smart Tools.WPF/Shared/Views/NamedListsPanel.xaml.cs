using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Modules;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>
    /// A Settings page for lists the user names and fills with values. A tool's page is a subclass that says which lists,
    /// how typed text becomes values, and where its texts are (language keys starting with <see cref="Keys"/>).
    /// Every change saves at once.
    /// </summary>
    public abstract partial class NamedListsPanel : UserControl
    {
        /// <summary>A change was made; the host saves it and shows its "Saved" pill.</summary>
        public event Action? SettingChanged;

        // ---- what a tool's page decides

        /// <summary>Start of the page's language keys, e.g. "Str_Lists_Mock_".</summary>
        protected abstract string Keys { get; }

        protected abstract string ToolId { get; }

        protected abstract IList Items { get; }

        /// <summary>Makes a list with this name and puts it in its place.</summary>
        protected abstract NamedItem Add(string name);

        protected abstract void MoveItem(int from, int to);

        protected abstract void ResetItems();

        protected virtual IReadOnlyList<string> Parse(string typed) => [];

        protected abstract string? NameProblem(string name, IEnumerable<string> otherNames);

        /// <summary>What is wrong with each list besides its name ("" = nothing).</summary>
        protected virtual IReadOnlyList<string>? ListWarnings() => null;

        /// <summary>A remark beside one value of a list ("" = none).</summary>
        protected virtual string NoteFor(NamedList list, string value) => "";

        /// <summary>What stands in the place of the values, for a page whose items are not lists.</summary>
        protected virtual FrameworkElement? Editor => null;

        /// <summary>An item was picked; the page's own editor shows it.</summary>
        protected virtual void OnPicked(NamedItem item) { }

        /// <summary>Where to go on typing after an item was added.</summary>
        protected virtual void FocusEditor() => TxtNewValues.Focus();

        // ----

        private sealed class ValueRow(int index, string text) : INotifyPropertyChanged
        {
            private string _note = "";

            public int Index => index;
            public int Number => index + 1;
            public string Text { get; set; } = text;

            public string Note
            {
                get => _note;
                set
                {
                    if (_note == value) return;
                    _note = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Note)));
                }
            }

            public event PropertyChangedEventHandler? PropertyChanged;
        }

        protected NamedListsPanel()
        {
            InitializeComponent();
            TxtIntro.SetResourceReference(TextBlock.TextProperty, Keys + "Intro");
            TxtListsTitle.SetResourceReference(TextBlock.TextProperty, Keys + "Title");
            TxtNoLists.SetResourceReference(TextBlock.TextProperty, Keys + "None");
            TxtNewList.SetResourceReference(TagProperty, Keys + "New");
            BtnAddList.SetResourceReference(ToolTipProperty, Keys + "AddTip");
            BtnReset.SetResourceReference(ToolTipProperty, Keys + "ResetTip");
            BtnRemoveList.SetResourceReference(ToolTipProperty, Keys + "RemoveTip");
            BtnUp.SetResourceReference(ToolTipProperty, Keys + "UpTip");
            if (Editor != null)
            {
                PanelValues.Visibility = Visibility.Collapsed;
                EditorHost.Child = Editor;
            }
            else
            {
                TxtAddTitle.SetResourceReference(TextBlock.TextProperty, Keys + "AddTitle");
                TxtValuesTitle.SetResourceReference(TextBlock.TextProperty, Keys + "ValuesTitle");
                TxtNoValues.SetResourceReference(TextBlock.TextProperty, Keys + "NoValues");
                TxtNewValues.SetResourceReference(TagProperty, Keys + "AddHint");
            }

            Lists.ItemsSource = Items;
            Lists.SelectedIndex = 0;
            ShowList();
        }

        /// <summary>Called each time the page opens.</summary>
        public void Load()
        {
            if (Picked == null) Lists.SelectedIndex = 0;
            ShowAddInfo();   // these texts follow the language
            ShowWarnings();
        }

        private NamedItem? Picked => Lists.SelectedItem as NamedItem;

        private NamedList? PickedValues => Lists.SelectedItem as NamedList;

        private IEnumerable<string> NamesExcept(NamedItem? list) => Items.Cast<NamedItem>().Where(l => !ReferenceEquals(l, list)).Select(l => l.Name);

        protected void Changed()
        {
            ShowWarnings();
            SettingChanged?.Invoke();
        }

        protected void ShowWarnings()
        {
            var warnings = ListWarnings();
            for (int i = 0; i < Items.Count; i++)
            {
                var item = (NamedItem)Items[i]!;
                string? nameProblem = NameProblem(item.Name, NamesExcept(item));
                item.Warning = nameProblem ?? warnings?[i] ?? "";
                if (!ReferenceEquals(item, Picked)) continue;
                // A page's own editor says itself what is wrong, next to the box it is about.
                TxtNameProblem.Text = Editor == null ? item.Warning : nameProblem ?? "";
                TxtNameProblem.Visibility = TxtNameProblem.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            if (PickedValues is { } picked)
                foreach (var row in Values.Items.Cast<ValueRow>()) row.Note = NoteFor(picked, row.Text);
        }

        // ---- the lists

        private void Lists_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowList();

        private void ShowList()
        {
            var list = Picked;
            PanelNone.Visibility = list == null ? Visibility.Visible : Visibility.Collapsed;
            PanelList.Visibility = list != null ? Visibility.Visible : Visibility.Collapsed;
            PanelList.DataContext = list;
            TxtNewValues.Text = "";
            if (list == null) return;
            ShowPlace();
            if (Editor != null) OnPicked(list);
            else ShowValues(toTop: true);
            ShowWarnings();
        }

        private void ShowPlace()
        {
            BtnUp.IsEnabled = Neighbour(-1) >= 0;
            BtnDown.IsEnabled = Neighbour(+1) >= 0;
        }

        /// <summary>The place of the next row on screen above (-1) or below (+1) the picked one; -1 when there is none.</summary>
        private int Neighbour(int step)
        {
            if (Lists.SelectedIndex < 0) return -1;
            for (int i = Lists.SelectedIndex + step; i >= 0 && i < Items.Count; i += step)
                if (((NamedItem)Items[i]!).Shown) return i;
            return -1;
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e) => Search();

        private void TxtSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            TxtSearch.Text = "";
            e.Handled = true;
        }

        /// <summary>Shows the rows that have the text in their name or in what they hold, and picks the first one if the picked one is hidden.</summary>
        private void Search()
        {
            string text = TxtSearch.Text.Trim();
            var all = Items.Cast<NamedItem>().ToList();
            foreach (var item in all) item.Shown = text.Length == 0 || item.Matches(text);
            TxtNoneFound.Visibility = all.Count > 0 && !all.Any(i => i.Shown) ? Visibility.Visible : Visibility.Collapsed;
            if (Picked is not { Shown: true } && all.Find(i => i.Shown) is { } first) Lists.SelectedItem = first;
            if (Picked is { Shown: true } picked) Lists.ScrollIntoView(picked);
            ShowPlace();
        }

        private void TxtNewList_TextChanged(object sender, TextChangedEventArgs e)
        {
            string? problem = TxtNewList.Text.Length == 0 ? null : NameProblem(TxtNewList.Text, NamesExcept(null));
            BtnAddList.IsEnabled = TxtNewList.Text.Trim().Length > 0 && problem == null;
            TxtNewListProblem.Text = problem ?? "";
            TxtNewListProblem.Visibility = problem != null ? Visibility.Visible : Visibility.Collapsed;
        }

        private void TxtNewList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) TxtNewList.Text = "";
            else if (e.Key == Key.Enter && BtnAddList.IsEnabled) AddList();
            else return;
            e.Handled = true;
        }

        private void BtnAddList_Click(object sender, RoutedEventArgs e) => AddList();

        private void AddList()
        {
            var list = Add(TxtNewList.Text.Trim());
            TxtNewList.Text = "";
            TxtSearch.Text = "";
            Lists.SelectedItem = list;
            Lists.ScrollIntoView(list);
            Changed();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, FocusEditor);   // next step: what goes in it
        }

        private void Name_TextChanged(object sender, TextChangedEventArgs e) => ShowWarnings();

        private void Name_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (((FrameworkElement)sender).DataContext is not NamedItem list) return;
            if (list.Name != list.Name.Trim()) list.Name = list.Name.Trim();
            AppSettingsStore.Save();
        }

        private void BtnUp_Click(object sender, RoutedEventArgs e) => Move(-1);

        private void BtnDown_Click(object sender, RoutedEventArgs e) => Move(+1);

        private void Move(int delta)
        {
            int index = Lists.SelectedIndex, target = Neighbour(delta);
            if (index < 0 || target < 0) return;
            MoveItem(index, target);
            Lists.SelectedIndex = target;
            Lists.ScrollIntoView(Lists.SelectedItem);
            ShowPlace();
            Changed();
        }

        private bool Ask(string text) =>
            AppModal.Show(text, Loc.T($"Str_Tool_{ToolId}_Name", ToolId), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

        private void BtnRemoveList_Click(object sender, RoutedEventArgs e)
        {
            if (Picked is not { } list) return;
            if (AppSettingsStore.ConfirmBeforeDeleting && !Ask(Loc.F(Keys + "RemoveConfirm", "Remove \"{0}\"?", list.Name))) return;
            int index = Lists.SelectedIndex;
            Items.Remove(list);
            Lists.SelectedIndex = Math.Min(index, Items.Count - 1);
            Search();   // the one after it may be hidden
            Changed();
        }

        private void BtnReset_Click(object sender, RoutedEventArgs e)
        {
            if (!Ask(Loc.T(Keys + "ResetConfirm", "Put back the built-in ones?"))) return;
            TxtSearch.Text = "";
            ResetItems();
            Lists.SelectedIndex = 0;
            Changed();
        }

        // ---- the values of the picked list

        private void ShowValues(bool toTop = false)
        {
            var values = PickedValues?.ValueList ?? [];
            double offset = toTop ? 0 : Scroller?.VerticalOffset ?? 0;
            Values.ItemsSource = values.Select((text, i) => new ValueRow(i, text)).ToList();
            TxtNoValues.Visibility = values.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Values.UpdateLayout();
            Scroller?.ScrollToVerticalOffset(offset);
        }

        private ScrollViewer? Scroller =>
            VisualTreeHelper.GetChildrenCount(Values) > 0 && VisualTreeHelper.GetChild(Values, 0) is Border { Child: ScrollViewer viewer } ? viewer : null;

        private void TxtNewValues_TextChanged(object sender, TextChangedEventArgs e) => ShowAddInfo();

        /// <summary>How to add while the box is empty; what pressing Add will do once something is typed.</summary>
        private void ShowAddInfo()
        {
            if (Editor != null) return;
            var typed = Parse(TxtNewValues.Text);
            int added = PickedValues == null ? 0 : NamedValues.Add(PickedValues.ValueList, typed).Added;
            BtnAddValues.IsEnabled = added > 0;
            if (typed.Count == 0)
            {
                TxtAddInfo.Text = Loc.T(Keys + (TxtNewValues.Text.Trim().Length == 0 ? "AddHelp" : "NotOne"), "");
                return;
            }
            string will = Loc.N(added, Keys + "WillAddOne", "Adds 1.", Keys + "WillAddMany", "Adds {0}.", added);
            int repeated = typed.Count - added;
            TxtAddInfo.Text = repeated == 0 ? will : will + " " + Loc.F("Str_Lists_Repeated", "Already in the list or typed twice: {0}.", repeated);
        }

        private void TxtNewValues_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) TxtNewValues.Text = "";
            else if (e.Key == Key.Enter && Keyboard.Modifiers != ModifierKeys.Shift) AddValues();
            else return;
            e.Handled = true;
        }

        private void BtnAddValues_Click(object sender, RoutedEventArgs e)
        {
            AddValues();
            TxtNewValues.Focus();
        }

        private void AddValues()
        {
            if (PickedValues is not { } list || !BtnAddValues.IsEnabled) return;
            list.SetValues(NamedValues.Add(list.ValueList, Parse(TxtNewValues.Text)).Values);
            TxtNewValues.Text = "";
            ShowValues();
            Values.ScrollIntoView(Values.Items[^1]);
            Changed();
        }

        private void BtnRemoveValue_Click(object sender, RoutedEventArgs e)
        {
            if (PickedValues is not { } list || ((FrameworkElement)sender).DataContext is not ValueRow row) return;
            var values = list.ValueList.ToList();
            // An edit that just split a value in two has moved the places; the rows are drawn again a moment later.
            int index = values.Count == Values.Items.Count ? row.Index : values.IndexOf(row.Text);
            if (index < 0) return;
            values.RemoveAt(index);
            list.SetValues(values);
            ShowValues();
            ShowAddInfo();
            Changed();
        }

        private void Value_KeyDown(object sender, KeyEventArgs e)
        {
            var box = (TextBox)sender;
            if (e.Key == Key.Escape) box.Text = (box.DataContext as ValueRow)?.Text ?? "";
            else if (e.Key != Key.Enter) return;
            e.Handled = true;
            TxtNewValues.Focus();   // leaving the box saves it
        }

        private void Value_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            var box = (TextBox)sender;
            if (PickedValues is not { } list || box.DataContext is not ValueRow row || box.Text.Trim() == row.Text) return;
            var before = list.ValueList;
            var after = NamedValues.Replace(before, row.Index, Parse(box.Text));
            if (after.SequenceEqual(before))
            {
                box.Text = row.Text;   // emptied, not a value, or already in the list. The x button removes one.
                return;
            }
            list.SetValues(after);
            if (after.Count == Values.Items.Count) box.Text = row.Text = after[row.Index];   // the rows stay, so a click on one still counts
            else Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { ShowValues(); ShowWarnings(); });
            ShowAddInfo();
            Changed();
        }
    }

    /// <summary>Settings page of the Mock Data Generator: the user's own lists of values.</summary>
    public sealed class MockListsPanel : NamedListsPanel
    {
        private static ObservableCollection<MockDataList> All => AppSettingsStore.MockLists;

        protected override string Keys => "Str_Lists_Mock_";
        protected override string ToolId => "mock-data";
        protected override IList Items => All;
        protected override void MoveItem(int from, int to) => All.Move(from, to);
        protected override void ResetItems() => AppSettingsStore.ResetMockLists();
        protected override IReadOnlyList<string> Parse(string typed) => MockDataManager.SplitList(typed);
        protected override string? NameProblem(string name, IEnumerable<string> otherNames) => MockDataManager.ValidateListName(name, otherNames);

        protected override NamedItem Add(string name)
        {
            var list = new MockDataList { Name = name };
            All.Add(list);
            return list;
        }
    }

    /// <summary>Settings page of Organize Files: the categories and the file extensions that belong to each. The first one that lists an extension gets it.</summary>
    public sealed class CategoriesPanel : NamedListsPanel
    {
        private static ObservableCollection<FileCategory> All => AppSettingsStore.FileCategories;

        protected override string Keys => "Str_Lists_Category_";
        protected override string ToolId => "organize-files";
        protected override IList Items => All;
        protected override void MoveItem(int from, int to) => All.Move(from, to);
        protected override void ResetItems() => AppSettingsStore.ResetCategories();
        protected override IReadOnlyList<string> Parse(string typed) => SettingsManager.ParseExtensions(typed);
        protected override string? NameProblem(string name, IEnumerable<string> otherNames) => SettingsManager.ValidateCategoryName(name, otherNames);
        protected override IReadOnlyList<string> ListWarnings() => SettingsManager.CategoryWarnings(All.Select(c => (c.Name, c.Extensions)).ToList());

        protected override string NoteFor(NamedList list, string value) =>
            All.TakeWhile(c => !ReferenceEquals(c, list)).FirstOrDefault(c => c.ValueList.Contains(value)) is { } first
                ? Loc.F("Str_Lists_Category_Taken", "Goes to {0}, which is higher up", first.Name) : "";

        protected override NamedItem Add(string name)
        {
            var category = new FileCategory { Name = name };
            int other = All.ToList().FindIndex(c => string.Equals(c.Name.Trim(), "Other", StringComparison.OrdinalIgnoreCase));
            All.Insert(other >= 0 ? other : All.Count, category);   // above "Other", so it gets a chance before the catch-all
            return category;
        }
    }
}
