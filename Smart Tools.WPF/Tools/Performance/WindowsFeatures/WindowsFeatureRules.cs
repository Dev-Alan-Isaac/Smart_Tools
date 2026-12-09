namespace Smart_Tools.WPF.Models
{
    /// <summary>One optional Windows feature. InstallState follows Win32_OptionalFeature: 1 on, 2 off, 3 not available on this PC.</summary>
    public sealed class WindowsFeatureInfo
    {
        public string Name { get; init; } = "";
        public int InstallState { get; set; }
        public string Description { get; set; } = "";
        public string StateText { get; set; } = "";
        public bool IsOn => InstallState == 1;
        public bool CanChange => InstallState is 1 or 2;
        public string StateTone => InstallState switch { 1 => "ok", 2 => "off", _ => "warn" };
        /// <summary>Nicer reading of the internal name: "Microsoft-Hyper-V-All" becomes "Microsoft Hyper V All".</summary>
        public string Title => Name.Replace('-', ' ').Replace('.', ' ');
    }

    public static class WindowsFeatureRules
    {
        /// <summary>Names that have a plain-language description in the language files (key Str_Features_D_&lt;index&gt;).</summary>
        public static readonly string[] Known =
        {
            "TelnetClient", "TFTP", "SMB1Protocol", "Microsoft-Hyper-V-All", "VirtualMachinePlatform", "Microsoft-Windows-Subsystem-Linux",
            "Containers-DisposableClientVM", "NetFx3", "MicrosoftWindowsPowerShellV2Root", "Printing-XPSServices-Features",
            "Printing-PrintToPDFServices-Features", "WorkFolders-Client", "MediaPlayback", "Internet-Explorer-Optional-amd64",
            "HypervisorPlatform", "Client-ProjFS", "TIFFIFilter", "SearchEngine-Client-Package", "LegacyComponents", "DirectPlay",
        };

        /// <summary>Index into <see cref="Known"/>, or -1.</summary>
        public static int KnownIndex(string name) => Array.FindIndex(Known, k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Feature names are plain words; anything else never reaches dism.exe.</summary>
        public static bool IsValidName(string? name) =>
            !string.IsNullOrEmpty(name) && name.Length <= 120 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

        public static string[]? Arguments(string name, bool enable)
        {
            if (!IsValidName(name)) return null;
            return enable
                ? new[] { "/Online", "/Enable-Feature", "/FeatureName:" + name, "/All", "/NoRestart" }
                : new[] { "/Online", "/Disable-Feature", "/FeatureName:" + name, "/NoRestart" };
        }

        /// <summary>dism exit codes that mean "done, restart to finish".</summary>
        public static bool NeedsRestart(int exitCode) => exitCode is 3010 or 1641;
    }
}
