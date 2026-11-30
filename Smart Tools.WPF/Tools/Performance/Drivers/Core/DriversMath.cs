using System.Globalization;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Drivers - pure rules: WMI dates, who made a driver, problem codes, the backup command line.</summary>
    public static class DriversMath
    {
        /// <summary>WMI CIM date "yyyyMMddHHmmss.ffffff+zzz" (only the date part is used). Null when missing or a placeholder.</summary>
        public static DateTime? ParseCimDate(string? text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length < 8) return null;
            if (!DateTime.TryParseExact(text[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return null;
            // Windows' in-box drivers often carry 2006-06-21 as a placeholder date; it is still a real value, keep it.
            return date.Year is >= 1990 and <= 2100 ? date : null;
        }

        /// <summary>Drivers that come with Windows itself (provider Microsoft, or the generic "(Standard ...)" names).</summary>
        public static bool IsFromWindows(string? provider)
        {
            if (string.IsNullOrWhiteSpace(provider)) return false;
            string p = provider.Trim();
            return p.Equals("Microsoft", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("(Standard", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("(Generic", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Whole years since the driver's date (0 for less than a year, null when the date is unknown).</summary>
        public static int? AgeYears(DateTime? date, DateTime today)
        {
            if (date is not DateTime d || d > today) return null;
            int years = today.Year - d.Year;
            if (today < d.AddYears(years)) years--;
            return Math.Max(0, years);
        }

        /// <summary>
        /// The language key and English text for a Device Manager problem code (ConfigManagerErrorCode). 0 = working.
        /// Unknown codes get a generic text with the number.
        /// </summary>
        public static (string Key, string Fallback) ProblemText(int code) => code switch
        {
            0 => ("Str_Drivers_Problem_0", "Working"),
            1 => ("Str_Drivers_Problem_1", "Not set up correctly"),
            3 => ("Str_Drivers_Problem_3", "The driver may be damaged, or Windows is low on memory"),
            10 => ("Str_Drivers_Problem_10", "The device cannot start"),
            12 => ("Str_Drivers_Problem_12", "Not enough free resources for this device"),
            14 => ("Str_Drivers_Problem_14", "Needs a restart to work"),
            18 => ("Str_Drivers_Problem_18", "The driver needs to be installed again"),
            19 => ("Str_Drivers_Problem_19", "Its settings in the registry are damaged"),
            21 => ("Str_Drivers_Problem_21", "Windows is removing this device"),
            22 => ("Str_Drivers_Problem_22", "Turned off"),
            24 => ("Str_Drivers_Problem_24", "Not present, not working, or missing its drivers"),
            28 => ("Str_Drivers_Problem_28", "No driver is installed"),
            29 => ("Str_Drivers_Problem_29", "Turned off in the firmware (BIOS/UEFI)"),
            31 => ("Str_Drivers_Problem_31", "Windows cannot load the driver"),
            32 => ("Str_Drivers_Problem_32", "The driver's service is turned off"),
            37 => ("Str_Drivers_Problem_37", "The driver failed to start"),
            39 => ("Str_Drivers_Problem_39", "The driver is damaged or missing"),
            41 => ("Str_Drivers_Problem_41", "The driver loaded but cannot find the device"),
            43 => ("Str_Drivers_Problem_43", "Windows stopped the device because it reported problems"),
            45 => ("Str_Drivers_Problem_45", "Not connected right now"),
            48 => ("Str_Drivers_Problem_48", "Blocked because it has known problems with Windows"),
            52 => ("Str_Drivers_Problem_52", "Its digital signature could not be checked"),
            _ => ("Str_Drivers_Problem_Other", "Problem code {0}"),
        };

        /// <summary>Code 45 (not connected) and 22 (turned off on purpose) are not faults; every other non-zero code is.</summary>
        public static bool IsFault(int code) => code != 0 && code != 45 && code != 22;

        /// <summary>
        /// pnputil arguments that copy one driver package (oemNN.inf) or every third-party one ("*") into a folder.
        /// Null for anything that is not a plain INF name, so nothing else can reach the command line.
        /// </summary>
        public static string? ExportArguments(string infName, string folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || folder.Contains('"')) return null;
            string inf = infName.Trim();
            bool all = inf == "*";
            bool plain = inf.EndsWith(".inf", StringComparison.OrdinalIgnoreCase) && inf.Length > 4 &&
                         inf[..^4].All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.');
            if (!all && !plain) return null;
            return $"/export-driver {inf} \"{folder.TrimEnd('\\')}\"";
        }

        /// <summary>Only third-party packages (oemNN.inf) can be exported; in-box ones live in Windows itself.</summary>
        public static bool IsOemInf(string? infName) =>
            !string.IsNullOrWhiteSpace(infName) && infName.StartsWith("oem", StringComparison.OrdinalIgnoreCase) &&
            infName.EndsWith(".inf", StringComparison.OrdinalIgnoreCase);
    }
}
