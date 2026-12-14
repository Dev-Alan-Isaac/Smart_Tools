using MaterialDesignThemes.Wpf;
using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;

namespace Smart_Tools.WPF.Controls
{
    /// <summary>"Last results: ... Continue / Discard", a card in the middle of an empty results list when a saved one exists.</summary>
    public sealed class ResumeBar : Border
    {
        private readonly TextBlock _text = new() { FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 14) };
        private readonly Button _continue = new() { Padding = new Thickness(14, 4, 14, 4) };
        private readonly Button _discard = new() { Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 4, 14, 4) };

        public event Action? ContinueClicked;
        public event Action? DiscardClicked;

        public ResumeBar()
        {
            Visibility = Visibility.Collapsed;
            Padding = new Thickness(28, 20, 28, 20);
            Margin = new Thickness(16);
            MaxWidth = 460;
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            VerticalAlignment = VerticalAlignment.Center;
            CornerRadius = new CornerRadius(10);
            SetResourceReference(BackgroundProperty, "StatusInfoBg");

            var icon = new PackIcon { Kind = PackIconKind.History, Width = 32, Height = 32, HorizontalAlignment = System.Windows.HorizontalAlignment.Center };
            icon.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "StatusInfoFg");
            _text.SetResourceReference(TextBlock.ForegroundProperty, "StatusInfoFg");

            _continue.SetResourceReference(StyleProperty, "AccentPrimaryButtonStyle");
            _continue.SetResourceReference(ContentControl.ContentProperty, "Str_Resume_Continue");
            _discard.SetResourceReference(StyleProperty, "NeutralIconButtonStyle");
            _discard.SetResourceReference(ContentControl.ContentProperty, "Str_Resume_Discard");
            _continue.Click += (_, _) => ContinueClicked?.Invoke();
            _discard.Click += (_, _) => DiscardClicked?.Invoke();

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Center };
            buttons.Children.Add(_continue);
            buttons.Children.Add(_discard);
            var column = new StackPanel();
            column.Children.Add(icon);
            column.Children.Add(_text);
            column.Children.Add(buttons);
            Child = column;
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
