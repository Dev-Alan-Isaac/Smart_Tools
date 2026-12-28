namespace Smart_Tools.WPF.Controllers
{
    /// <summary>The rules for finding a short clip inside a long file.</summary>
    public static class ClipSearch
    {
        /// <summary>The long file must be at least this many times the clip; closer lengths are the normal scan's job.</summary>
        public const double MinLengthRatio = 2;
        public const double MinClipSeconds = 10;

        /// <summary>Share of the clip's sound that must be found in the long file.</summary>
        public const double MinSoundCoverage = 0.6;

        public static bool IsClipLength(double clipSeconds, double longSeconds) =>
            clipSeconds >= MinClipSeconds && longSeconds >= clipSeconds * MinLengthRatio;
    }
}
