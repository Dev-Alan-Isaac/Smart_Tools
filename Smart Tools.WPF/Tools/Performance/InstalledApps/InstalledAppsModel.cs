using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Smart_Tools.WPF.Models
{
    /// <summary>Where an installed app is listed.</summary>
    public enum InstalledAppKind
    {
        /// <summary>A desktop program from the registry's Uninstall list.</summary>
        Program,

        /// <summary>A Microsoft Store / packaged (MSIX) app for the current user.</summary>
        StoreApp,
    }

    public enum InstalledAppScope { CurrentUser, AllUsers, AllUsers32 }

    /// <summary>One installed program or Store app. Plain data, filled by <c>InstalledAppsManager</c>.</summary>
    public sealed class InstalledApp : INotifyPropertyChanged
    {
        private long? _sizeBytes;
        private bool _isBusy;
        private string _state = "";

        public InstalledAppKind Kind { get; init; }
        public InstalledAppScope Scope { get; init; }

        public string Name { get; init; } = "";
        public string Publisher { get; init; } = "";
        public string Version { get; init; } = "";
        public DateTime? InstallDate { get; init; }
        public string InstallLocation { get; init; } = "";
        public string UninstallCommand { get; init; } = "";
        public string Website { get; init; } = "";

        /// <summary>Registry: the Uninstall subkey path (under its hive). Store: the package's full name.</summary>
        public string Key { get; init; } = "";

        /// <summary>Store app family name (for its data folder under Packages).</summary>
        public string FamilyName { get; init; } = "";

        /// <summary>The app says it can't be removed (NoRemove, or a Store app that is part of Windows).</summary>
        public bool CannotRemove { get; init; }

        /// <summary>Updates, hotfixes and system components (hidden unless asked for).</summary>
        public bool IsSystemPart { get; init; }

        /// <summary>Size in bytes: the installer's estimate, else measured from the install folder (null = unknown).</summary>
        public long? SizeBytes
        {
            get => _sizeBytes;
            set { if (_sizeBytes != value) { _sizeBytes = value; Raise(); Raise(nameof(SizeText)); } }
        }

        /// <summary>The size was measured from the folder because the installer did not record one.</summary>
        public bool SizeMeasured { get; set; }

        public string SizeText => SizeBytes is long b ? Smart_Tools.WPF.Controllers.ByteFormat.Format(b) : "";

        public string DateText => InstallDate?.ToString("d") ?? "";

        /// <summary>Kind / scope label, set by the view (it knows the language).</summary>
        public string SourceText { get; set; } = "";

        /// <summary>An uninstall is running for this row.</summary>
        public bool IsBusy
        {
            get => _isBusy;
            set { if (_isBusy != value) { _isBusy = value; Raise(); } }
        }

        /// <summary>Short status shown under the name while something happens ("Uninstalling...").</summary>
        public string State
        {
            get => _state;
            set { if (_state != value) { _state = value; Raise(); Raise(nameof(HasState)); } }
        }

        public bool HasState => State.Length > 0;

        public bool CanUninstall => !CannotRemove && (Kind == InstalledAppKind.StoreApp || UninstallCommand.Length > 0);

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>A folder a removed program may have left behind.</summary>
    public sealed class LeftoverFolder : INotifyPropertyChanged
    {
        private bool _isChecked = true;

        public string Path { get; init; } = "";
        public long SizeBytes { get; init; }
        public string SizeText => Smart_Tools.WPF.Controllers.ByteFormat.Format(SizeBytes);

        public bool IsChecked
        {
            get => _isChecked;
            set { if (_isChecked != value) { _isChecked = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked))); } }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>What the tool remembers between runs (how it is set up; never which app was picked).</summary>
    public sealed class InstalledAppsSettings
    {
        public bool ShowPrograms { get; set; } = true;
        public bool ShowStoreApps { get; set; } = true;
        public bool ShowSystemParts { get; set; }
        public bool LookForLeftovers { get; set; } = true;
    }
}
