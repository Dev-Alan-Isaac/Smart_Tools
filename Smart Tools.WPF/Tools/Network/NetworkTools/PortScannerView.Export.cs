using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Windows;
using MenuItem = System.Windows.Controls.MenuItem;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Port Scanner - the room the scan log takes, and exporting the results as HTML, PDF or text.</summary>
    public partial class PortScannerView
    {
        private const double ConsoleHeight = 210;
        private string _lastTitle = "";

        /// <summary>Folded: the scan log is only its header and the results get the room; open: it takes a short strip at the bottom.</summary>
        private void Results_CollapsedChanged(object? sender, bool collapsed)
        {
            if (ConsoleRow == null) return;
            ConsoleRow.Height = collapsed ? GridLength.Auto : new GridLength(ConsoleHeight);
        }

        /// <summary>Enables the buttons that need results.</summary>
        private void UpdateResultButtons() => BtnExport.IsEnabled = _rows.Count > 0 && _scanCts == null;

        private TableReport BuildReport()
        {
            var rows = _rows.Select(r => new[] { r.Host, r.Label, r.PortText, r.Service, r.LatencyText }).ToList();
            int hosts = _rows.Select(r => r.Address).Distinct().Count();
            int open = _rows.Count(r => r.Port > 0);
            string title = Loc.T("Str_Tool_port-scanner_Name", "Port Scanner") + (_lastTitle.Length > 0 ? " - " + _lastTitle : "");
            string note = Loc.F("Str_PortScanner_ReportNote", "{0} hosts · {1} open ports", hosts, open);
            var headers = new[]
            {
                Loc.T("Str_PortScanner_ColHost", "Host"), Loc.T("Str_PortScanner_ColName", "Adapter / name"), Loc.T("Str_PortScanner_ColPort", "Port"),
                Loc.T("Str_PortScanner_ColService", "Service"), Loc.T("Str_PortScanner_ColAnswer", "Answered in"),
            };
            return new TableReport(title, note, headers, rows, new[] { 0.22, 0.22, 0.10, 0.26, 0.20 });
        }

        private void MenuExport_Click(object sender, RoutedEventArgs e)
        {
            if (_rows.Count == 0 || sender is not MenuItem { Tag: string kind }) return;
            TableReportSaver.Save(Window.GetWindow(this), BuildReport(), kind, "port-scan");
        }
    }
}
