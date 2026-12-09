using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Globalization;
using System.Net;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>A share (0..1) as a star-sized grid column, so a bar can be drawn with two columns.</summary>
    public sealed class StarLengthConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            new GridLength(Math.Max(value is double d ? d : 0, 0.0001), GridUnitType.Star);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    /// <summary>Traceroute - UI only. The tracing is in <see cref="TracerouteManager"/>, the numbers per hop in <see cref="TracerouteMath"/>.</summary>
    public partial class TracerouteView : UserControl
    {
        private readonly List<HopRow> _hops = new();
        private CancellationTokenSource? _cts;

        public TracerouteView() => InitializeComponent();

        /// <summary>Called from MainWindow when the app closes.</summary>
        public void CancelActiveRun() => _cts?.Cancel();

        private void TxtHost_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) BtnTrace_Click(sender, e);
        }

        private async void BtnTrace_Click(object sender, RoutedEventArgs e)
        {
            if (_cts != null) { _cts.Cancel(); return; }   // the button is Stop while a trace runs

            string? host = TracerouteMath.CleanTarget(TxtHost.Text);
            if (host == null) { TxtStatus.Text = Loc.T("Str_Traceroute_BadHost", "Type a host name or an IP address."); return; }
            int maxHops = int.TryParse(TxtMaxHops.Text, out var mh) ? Math.Clamp(mh, 1, 64) : 30;
            int probes = int.TryParse(TxtProbes.Text, out var pr) ? Math.Clamp(pr, 1, 10) : 3;

            _hops.Clear();
            HopList.ItemsSource = null;
            TxtEmpty.Visibility = Visibility.Collapsed;
            BtnCopy.IsEnabled = false;
            SetRunning(true);
            var cts = _cts = new CancellationTokenSource();
            try
            {
                TxtStatus.Text = Loc.F("Str_Traceroute_Resolving", "Looking up {0}...", host);
                IPAddress? address;
                try { address = await TracerouteManager.ResolveAsync(host, cts.Token); }
                catch (Exception ex) when (ex is System.Net.Sockets.SocketException or ArgumentException) { address = null; }   // no such name, or no internet
                if (address == null)
                {
                    TxtStatus.Text = Loc.F("Str_Traceroute_NoAddress", "Could not find \"{0}\". Check the spelling and your internet connection.", host);
                    return;
                }

                TxtStatus.Text = Loc.F("Str_Traceroute_Tracing", "Tracing the route to {0} ({1})...", host, address);
                bool reached = await TracerouteManager.TraceAsync(address, new TracerouteManager.TraceOptions(maxHops, probes, 2000, ChkNames.IsChecked == true), hop =>
                {
                    _hops.Add(hop);
                    HopList.ItemsSource = TracerouteMath.WithBars(_hops).Select(h => Describe(h, host)).ToList();
                }, cts.Token);

                TxtStatus.Text = reached
                    ? Loc.F("Str_Traceroute_Reached", "Reached {0} in {1} steps. A reply takes about {2}: {3}.", host, _hops.Count, _hops[^1].AvgText, SpeedWord(_hops[^1].Speed))
                    : Loc.F("Str_Traceroute_NotReached", "{0} did not answer this test. Many websites ignore it, so the site may still open in your browser.", host);
            }
            catch (OperationCanceledException) { TxtStatus.Text = Loc.T("Str_Traceroute_Stopped", "Stopped."); }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or InvalidOperationException)
            {
                TxtStatus.Text = Loc.F("Str_Traceroute_Failed", "The trace failed: {0}", ex.Message);
            }
            finally
            {
                cts.Dispose();
                _cts = null;
                SetRunning(false);
                BtnCopy.IsEnabled = _hops.Count > 0;
                TxtEmpty.Visibility = _hops.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        /// <summary>Adds the plain-language lines a person reads on each step.</summary>
        private static HopRow Describe(HopRow h, string host)
        {
            string title = h.Kind switch
            {
                HopKind.HomeRouter => Loc.T("Str_Traceroute_KindHome", "Your router"),
                HopKind.LocalNetwork => Loc.T("Str_Traceroute_KindLocal", "Your network or internet provider"),
                HopKind.Destination => Loc.F("Str_Traceroute_KindDestination", "Destination: {0}", host),
                HopKind.Silent => Loc.T("Str_Traceroute_KindSilent", "This step did not answer"),
                _ => Loc.T("Str_Traceroute_KindOnTheWay", "A stop on the internet"),
            };
            string detail = h.NoReply
                ? Loc.T("Str_Traceroute_SilentDetail", "That is normal: some devices stay quiet")
                : h.Name.Length > 0 && h.Name != h.Address ? $"{h.Name}  ·  {h.Address}" : h.Address;
            string missed = h.NoReply || h.Lost == 0 ? "" : Loc.F("Str_Traceroute_Missed", "{0} unanswered", h.LossText);
            return h with { Title = title, Detail = detail, SpeedText = SpeedWord(h.Speed), MissedText = missed };
        }

        private static string SpeedWord(HopSpeed speed) => speed switch
        {
            HopSpeed.Fast => Loc.T("Str_Traceroute_Fast", "Fast"),
            HopSpeed.Ok => Loc.T("Str_Traceroute_Ok", "OK"),
            HopSpeed.Slow => Loc.T("Str_Traceroute_Slow", "Slow"),
            _ => "",
        };

        private void SetRunning(bool running)
        {
            TxtHost.IsEnabled = !running;
            ChkNames.IsEnabled = TxtMaxHops.IsEnabled = TxtProbes.IsEnabled = !running;
            IconTrace.Kind = running ? MaterialDesignThemes.Wpf.PackIconKind.Stop : MaterialDesignThemes.Wpf.PackIconKind.MapMarkerPath;
            TxtTrace.Text = running ? Loc.T("Str_Traceroute_Stop", "Stop") : Loc.T("Str_Traceroute_Trace", "Show route");
        }

        private void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            var lines = _hops.Select(h => $"{h.Ttl,2}  {(h.NoReply ? "*" : h.Address),-40} {h.AvgText,-10} {h.Name}".TrimEnd());
            try { System.Windows.Clipboard.SetText(string.Join(Environment.NewLine, lines)); }
            catch (System.Runtime.InteropServices.ExternalException) { }
        }
    }
}
