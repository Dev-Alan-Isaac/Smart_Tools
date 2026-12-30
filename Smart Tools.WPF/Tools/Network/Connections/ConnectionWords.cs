using Smart_Tools.WPF.Models;
using System.Globalization;
using System.Windows.Data;

namespace Smart_Tools.WPF.Views
{
    /// <summary>A remote port as what it is normally used for ("Secure website"), or "Port 5938" when it has no usual use.</summary>
    public sealed class PortUseConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not int port || port <= 0) return "";
            return PortUses.Of(port) switch
            {
                PortUse.SecureWeb => Loc.T("Str_Connections_UseSecureWeb", "Secure website"),
                PortUse.Web => Loc.T("Str_Connections_UseWeb", "Website (not encrypted)"),
                PortUse.Dns => Loc.T("Str_Connections_UseDns", "Finding addresses (DNS)"),
                PortUse.Mail => Loc.T("Str_Connections_UseMail", "Email"),
                PortUse.Push => Loc.T("Str_Connections_UsePush", "Chat and notifications"),
                PortUse.RemoteDesktop => Loc.T("Str_Connections_UseRemoteDesktop", "Remote Desktop"),
                PortUse.Ssh => Loc.T("Str_Connections_UseSsh", "Remote control (SSH)"),
                PortUse.FileTransfer => Loc.T("Str_Connections_UseFileTransfer", "File transfer (FTP)"),
                PortUse.Clock => Loc.T("Str_Connections_UseClock", "Clock sync"),
                PortUse.Calls => Loc.T("Str_Connections_UseCalls", "Calls and video"),
                PortUse.Devices => Loc.T("Str_Connections_UseDevices", "Smart devices"),
                PortUse.Database => Loc.T("Str_Connections_UseDatabase", "Database"),
                PortUse.FileSharing => Loc.T("Str_Connections_UseFileSharing", "File sharing"),
                _ => Loc.F("Str_Connections_UsePort", "Port {0}", port),
            };
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    /// <summary>Windows' name for a connection's state in everyday words.</summary>
    public sealed class ConnectionStateConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value as string switch
        {
            "Established" => Loc.T("Str_Connections_StateConnected", "Connected"),
            "SynSent" or "SynReceived" => Loc.T("Str_Connections_StateOpening", "Connecting"),
            "Listen" => Loc.T("Str_Connections_StateListening", "Waiting"),
            "FinWait1" or "FinWait2" or "CloseWait" or "Closing" or "LastAck" => Loc.T("Str_Connections_StateClosing", "Closing"),
            "TimeWait" or "Closed" or "DeleteTcb" => Loc.T("Str_Connections_StateClosed", "Closed"),
            string other => other,
            null => "",
        };

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
