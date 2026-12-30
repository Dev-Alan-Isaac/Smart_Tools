using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using RadioButton = System.Windows.Controls.RadioButton;

namespace Smart_Tools.WPF.Controls
{
    /// <summary>
    /// A <see cref="SettingRow"/> whose control is a set of buttons, one chosen: <c>Options="500:½ s;1000:1 s;0:@Str_Key"</c>
    /// (value:label, a label starting with @ is a language key). <see cref="Chosen"/> is raised only for the user's click.
    /// </summary>
    public sealed class ChoiceRow : SettingRow
    {
        private readonly UniformGrid _grid = new() { Rows = 1 };
        private readonly string _group = "ChoiceRow" + Guid.NewGuid().ToString("N");
        private string _options = "";

        public event Action<string>? Chosen;

        public double OptionWidth { get; set; } = 84;

        public string Options
        {
            get => _options;
            set { _options = value; Build(); }
        }

        /// <summary>The style's key is the base type's, so this row looks like any other.</summary>
        public ChoiceRow()
        {
            SetResourceReference(StyleProperty, typeof(SettingRow));
            Content = _grid;
        }

        public void Select(string value)
        {
            foreach (RadioButton button in _grid.Children) button.IsChecked = (string)button.Tag == value;
        }

        private void Build()
        {
            _grid.Children.Clear();
            foreach (string option in _options.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                int colon = option.IndexOf(':');
                string value = option[..colon], label = option[(colon + 1)..];
                var button = new RadioButton { Tag = value, GroupName = _group, Margin = new Thickness(_grid.Children.Count == 0 ? 0 : 4, 0, 0, 0), MinWidth = OptionWidth };
                button.SetResourceReference(StyleProperty, "ModeToggleButtonStyle");
                if (label.StartsWith('@')) button.SetResourceReference(ContentProperty, label[1..]);
                else button.Content = label;
                button.Click += (_, _) => Chosen?.Invoke(value);
                _grid.Children.Add(button);
            }
        }
    }
}
