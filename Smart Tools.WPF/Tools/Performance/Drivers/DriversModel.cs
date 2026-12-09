namespace Smart_Tools.WPF.Models
{
    /// <summary>One device and the driver it uses (Win32_PnPSignedDriver joined with the device's state).</summary>
    public sealed class DriverInfo
    {
        public string DeviceName { get; init; } = "";
        public string DeviceClass { get; init; } = "";
        public string Provider { get; init; } = "";
        public string Manufacturer { get; init; } = "";
        public string Version { get; init; } = "";
        public DateTime? Date { get; init; }
        public bool IsSigned { get; init; }
        public string Signer { get; init; } = "";
        public string InfName { get; init; } = "";
        public string DeviceId { get; init; } = "";
        public string HardwareId { get; init; } = "";

        /// <summary>Device Manager problem code (0 = working).</summary>
        public int ProblemCode { get; init; }

        public bool IsFromWindows { get; init; }
        public bool HasFault { get; init; }
        public bool IsOem { get; init; }

        public string DateText => Date?.ToString("d") ?? "";

        /// <summary>Texts set by the view (it knows the language).</summary>
        public string ClassText { get; set; } = "";
        public string StateText { get; set; } = "";
        public string SignedText { get; set; } = "";
        /// <summary>Colour of the State badge: "ok", "bad" or "off".</summary>
        public string StateTone { get; set; } = "off";
        /// <summary>Colour of the Signed badge: "ok", "warn" or "none".</summary>
        public string SignedTone { get; set; } = "none";
        public string AgeText { get; set; } = "";
    }

    public enum DriversShow { All, ThirdParty, Problems }

    /// <summary>How the tool is set up (saved in drivers.json).</summary>
    public sealed class DriversSettings
    {
        public DriversShow Show { get; set; } = DriversShow.ThirdParty;
        public bool HideNotConnected { get; set; } = true;
    }
}
