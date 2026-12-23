using MaterialDesignThemes.Wpf;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Border = System.Windows.Controls.Border;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Smart_Tools.WPF.Controls
{
    /// <summary>What a tool's status message says: it decides the colour and the icon.</summary>
    public enum StatusKind { Neutral, Info, Busy, Success, Warning, Error }

    /// <summary>The one look of the tools' status messages.</summary>
    public static class StatusLook
    {
        public static (string Background, string Foreground, PackIconKind Icon) Of(StatusKind kind) => kind switch
        {
            StatusKind.Success => ("StatusSuccessBg", "StatusSuccessFg", PackIconKind.CheckCircleOutline),
            StatusKind.Warning => ("StatusWarningBg", "StatusWarningFg", PackIconKind.AlertOutline),
            StatusKind.Error => ("StatusErrorBg", "StatusErrorFg", PackIconKind.AlertCircleOutline),
            StatusKind.Info => ("StatusInfoBg", "StatusInfoFg", PackIconKind.InformationOutline),
            StatusKind.Busy => ("StatusInfoBg", "StatusInfoFg", PackIconKind.Cached),
            _ => ("RowBg", "TextSecondary", PackIconKind.InformationOutline),
        };

        /// <summary>Fills and shows a coloured banner. The icon is optional.</summary>
        public static void Banner(Border banner, TextBlock label, PackIcon? icon, string text, StatusKind kind)
        {
            var (background, foreground, glyph) = Of(kind);
            banner.SetResourceReference(Border.BackgroundProperty, background);
            label.SetResourceReference(TextBlock.ForegroundProperty, foreground);
            label.Text = text;
            if (icon != null)
            {
                icon.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, foreground);
                icon.Kind = glyph;
            }
            banner.Visibility = Visibility.Visible;
        }

        /// <summary>A short message in a plain pill that <paramref name="timer"/> hides again (errors stay longer).</summary>
        public static void Pill(Border pill, TextBlock label, PackIcon icon, DispatcherTimer timer, string text, StatusKind kind, double seconds, double errorSeconds)
        {
            var (_, foreground, glyph) = Of(kind == StatusKind.Info ? StatusKind.Neutral : kind);
            label.Text = text;
            pill.ToolTip = text;
            label.SetResourceReference(TextBlock.ForegroundProperty, foreground);
            icon.Kind = glyph;
            if (pill.Visibility != Visibility.Visible) UiMotion.FadeVisibility(pill, true);
            else UiMotion.Pop(pill);
            timer.Stop();
            timer.Interval = TimeSpan.FromSeconds(kind == StatusKind.Error ? errorSeconds : seconds);
            timer.Start();
        }
    }
}
