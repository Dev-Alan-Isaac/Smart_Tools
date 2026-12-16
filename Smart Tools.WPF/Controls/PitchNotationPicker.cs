using Smart_Tools.WPF.Controllers;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ComboBox = System.Windows.Controls.ComboBox;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Controls
{
    /// <summary>The "Pitch notation" choice shown in the music tools' sidebars. One setting for all of them.</summary>
    public sealed class PitchNotationPicker : StackPanel
    {
        private static readonly (PitchNotationKind Kind, string Key)[] Choices =
        {
            (PitchNotationKind.Letter, "Str_Pitch_Letter"),
            (PitchNotationKind.Scientific, "Str_Pitch_Scientific"),
            (PitchNotationKind.Solfege, "Str_Pitch_Solfege"),
        };

        private readonly ComboBox _combo = new() { Margin = new Thickness(0, 6, 0, 0) };
        private bool _syncing;

        public PitchNotationPicker()
        {
            var label = new TextBlock { FontSize = 12 };
            label.SetResourceReference(TextBlock.TextProperty, "Str_Pitch_Label");
            label.SetResourceReference(TextBlock.ForegroundProperty, "SidebarText");
            Children.Add(label);
            Children.Add(_combo);

            foreach (var (_, key) in Choices)
            {
                var item = new ComboBoxItem();
                item.SetResourceReference(ContentControl.ContentProperty, key);
                _combo.Items.Add(item);
            }
            Sync();

            _combo.SelectionChanged += (_, _) =>
            {
                if (!_syncing && _combo.SelectedIndex >= 0) PitchNotation.Current = Choices[_combo.SelectedIndex].Kind;
            };
            // Hand the keyboard back to the tool, so its computer keys keep playing.
            _combo.DropDownClosed += (_, _) =>
            {
                for (DependencyObject? d = this; d != null; d = VisualTreeHelper.GetParent(d))
                    if (d is UserControl { Focusable: true } view) { view.Focus(); break; }
            };
            Loaded += (_, _) => Sync();
        }

        private void Sync()
        {
            _syncing = true;
            _combo.SelectedIndex = Array.FindIndex(Choices, c => c.Kind == PitchNotation.Current);
            _syncing = false;
        }
    }
}
