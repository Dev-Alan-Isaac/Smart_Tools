using System.Windows;
using System.Windows.Controls;
using MaterialDesignThemes.Wpf;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace Smart_Tools.WPF.Controls
{
    /// <summary>
    /// The x inside a search or name box: shown while the box has text, empties it and puts the cursor back in it.
    /// Goes before the TextBox in the bar's DockPanel: <c>&lt;controls:ClearButton DockPanel.Dock="Right" Box="{Binding ElementName=TxtSearch}" /&gt;</c>
    /// </summary>
    public sealed class ClearButton : Button
    {
        public static readonly DependencyProperty BoxProperty = DependencyProperty.Register(
            nameof(Box), typeof(TextBox), typeof(ClearButton), new PropertyMetadata(null, (d, e) => ((ClearButton)d).Follow(e.OldValue as TextBox, e.NewValue as TextBox)));

        public TextBox? Box
        {
            get => (TextBox?)GetValue(BoxProperty);
            set => SetValue(BoxProperty, value);
        }

        public ClearButton()
        {
            Content = new PackIcon { Kind = PackIconKind.Close, Width = 14, Height = 14 };
            Margin = new Thickness(0, 0, 6, 0);
            VerticalAlignment = VerticalAlignment.Center;
            Focusable = false;
            Visibility = Visibility.Collapsed;
            SetResourceReference(StyleProperty, "RowMoveButtonStyle");
            SetResourceReference(ToolTipProperty, "Str_Common_ClearBox");
            SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty, "Str_Common_ClearBox");
        }

        private void Follow(TextBox? old, TextBox? box)
        {
            if (old != null) old.TextChanged -= Box_TextChanged;
            if (box != null) box.TextChanged += Box_TextChanged;
            ShowIfNeeded();
        }

        private void Box_TextChanged(object sender, TextChangedEventArgs e) => ShowIfNeeded();

        private void ShowIfNeeded() => Visibility = Box is { Text.Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;

        protected override void OnClick()
        {
            base.OnClick();
            if (Box == null) return;
            Box.Clear();
            Box.Focus();
        }
    }
}
