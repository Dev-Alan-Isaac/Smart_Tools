namespace Smart_Tools.WPF.Controllers
{
    // Mock Data Generator - helpers for the user's saved value lists (edited in Settings,
    // picked on a list column). Pure: no WPF, no storage.
    public static partial class MockDataManager
    {
        public const int MaxListNameLength = 60;

        /// <summary>Why a list can't have this name (null when it can).</summary>
        public static string? ValidateListName(string? name, IEnumerable<string?> otherNames)
        {
            string trimmed = (name ?? "").Trim();
            if (trimmed.Length == 0) return "Give the list a name.";
            if (trimmed.Length > MaxListNameLength) return $"Keep the name under {MaxListNameLength} characters.";
            if (otherNames.Any(n => string.Equals(n?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)))
                return $"There's already a list called \"{trimmed}\".";
            return null;
        }

        /// <summary>Values of a custom list: separated by commas, semicolons or new lines; blanks dropped.</summary>
        public static string[] SplitList(string text) =>
            text.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
