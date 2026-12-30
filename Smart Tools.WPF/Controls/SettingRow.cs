using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using CheckBox = System.Windows.Controls.CheckBox;
using Panel = System.Windows.Controls.Panel;

namespace Smart_Tools.WPF.Controls
{
    /// <summary>
    /// One option on a Settings page: name and explanation on the left, its control (the content) on the right.
    /// <see cref="Stacked"/> puts a wide control under the text instead. Rows after the first draw a hairline above.
    /// A click on the text flips the row's switch. Look: the SettingRow style in Themes/Controls.xaml.
    /// </summary>
    public class SettingRow : ContentControl
    {
        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(SettingRow), new PropertyMetadata("", (d, _) => ((SettingRow)d).NameContent()));
        public static readonly DependencyProperty HintProperty = DependencyProperty.Register(nameof(Hint), typeof(string), typeof(SettingRow), new PropertyMetadata(""));
        public static readonly DependencyProperty StackedProperty = DependencyProperty.Register(nameof(Stacked), typeof(bool), typeof(SettingRow), new PropertyMetadata(false));
        public static readonly DependencyProperty IsFirstProperty = DependencyProperty.Register(nameof(IsFirst), typeof(bool), typeof(SettingRow), new PropertyMetadata(false));

        public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
        public string Hint { get => (string)GetValue(HintProperty); set => SetValue(HintProperty, value); }
        public bool Stacked { get => (bool)GetValue(StackedProperty); set => SetValue(StackedProperty, value); }
        public bool IsFirst { get => (bool)GetValue(IsFirstProperty); set => SetValue(IsFirstProperty, value); }

        public SettingRow()
        {
            Focusable = false;
            IsTabStop = false;
            Loaded += (_, _) => IsFirst = Parent is not Panel panel || ReferenceEquals(panel.Children[0], this);
        }

        protected override void OnContentChanged(object oldContent, object newContent)
        {
            base.OnContentChanged(oldContent, newContent);
            NameContent();
        }

        /// <summary>The switch or box has no label of its own, so screen readers get the row's name.</summary>
        private void NameContent()
        {
            if (Content is UIElement element && !string.IsNullOrEmpty(Title)) AutomationProperties.SetName(element, Title);
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            if (GetTemplateChild("PART_Text") is UIElement text) text.MouseLeftButtonUp += Text_Click;
        }

        private void Text_Click(object sender, MouseButtonEventArgs e)
        {
            if (Content is not CheckBox { IsEnabled: true } box) return;
            box.IsChecked = box.IsChecked != true;
            box.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, box));
            e.Handled = true;
        }
    }
}
