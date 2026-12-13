using MaterialDesignThemes.Wpf;
using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;

namespace Smart_Tools.WPF.Controls
{
    /// <summary>"Last results: ... Continue / Discard", shown over an empty results list when a saved one exists.</summary>
    public sealed class ResumeBar : Border
    {
        private readonly TextBlock _text = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        private readonly Button _continue = new() { Margin = new Thickness(12, 0, 0, 0), Padding = new Thickness(14, 4, 14, 4) };
        private readonly Button _discard = new() { Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 4, 14, 4) };

        public event Action? ContinueClicked;
        public event Action? DiscardClicked;

        public ResumeBar()
        {
            Visibility = Visibility.Collapsed;
            Padding = new Thickness(14, 10, 14, 10);
            CornerRadius = new CornerRadius(10);
            SetResourceReference(BackgroundProperty, "StatusInfoBg");

            var icon = new PackIcon { Kind = PackIconKind.History, Width = 20, Height = 20, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            icon.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "StatusInfoFg");
            _text.SetResourceReference(TextBlock.ForegroundProperty, "StatusInfoFg");

            _continue.SetResourceReference(StyleProperty, "AccentPrimaryButtonStyle");
            _continue.SetResourceReference(ContentControl.ContentProperty, "Str_Resume_Continue");
            _discard.SetResourceReference(StyleProperty, "NeutralIconButtonStyle");
            _discard.SetResourceReference(ContentControl.ContentProperty, "Str_Resume_Discard");
            _continue.Click += (_, _) => ContinueClicked?.Invoke();
            _discard.Click += (_, _) => DiscardClicked?.Invoke();

            var row = new DockPanel();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(_continue);
            buttons.Children.Add(_discard);
            DockPanel.SetDock(icon, Dock.Left);
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(icon);
            row.Children.Add(buttons);
            row.Children.Add(_text);
            Child = row;
        }

        public void Show(string text)
        {
            _text.Text = text;
            _continue.IsEnabled = _discard.IsEnabled = true;
            Visibility = Visibility.Visible;
        }

        public void Busy() => _continue.IsEnabled = _discard.IsEnabled = false;

        public void Hide() => Visibility = Visibility.Collapsed;
    }
}
