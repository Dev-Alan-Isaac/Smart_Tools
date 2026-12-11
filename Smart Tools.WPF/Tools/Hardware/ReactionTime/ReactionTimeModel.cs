namespace Smart_Tools.WPF.Models
{
    /// <summary>One timed press, kept between sessions.</summary>
    public sealed record ReactionEntry(DateTime When, double Milliseconds, bool Mouse);

    public sealed class ReactionTimeSettings
    {
        /// <summary>Newest first.</summary>
        public List<ReactionEntry> History { get; set; } = new();
    }
}
