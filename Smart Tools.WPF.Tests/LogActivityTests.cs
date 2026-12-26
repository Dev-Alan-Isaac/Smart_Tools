namespace Smart_Tools.WPF.Tests
{
    /// <summary>Marking a run: what KeepAwake follows. Other tests may mark runs at the same time, so only this test's own names are looked at.</summary>
    public class LogActivityTests
    {
        [Fact]
        public void Track_StartsOnce_AndEndsOnce()
        {
            Log.ActivityScope? slot = null;
            Log.Track(ref slot, true, "track-once");
            var first = slot;
            Log.Track(ref slot, true, "track-once");
            Assert.NotNull(first);
            Assert.Same(first, slot);
            Assert.True(Log.HasActivity);
            Assert.Contains("track-once", Log.ActiveSummary());

            Log.Track(ref slot, false);
            Log.Track(ref slot, false);
            Assert.Null(slot);
            Assert.DoesNotContain("track-once", Log.ActiveSummary());
        }

        [Fact]
        public void Changed_IsRaised_AfterTheRunIsListedAndAfterItIsGone()
        {
            var seen = new List<bool>();
            void OnChanged() { lock (seen) seen.Add(Log.HasScreenActivity); }
            Log.ActivityChanged += OnChanged;
            try
            {
                using (var run = Log.Activity("screen-run", needsScreen: true))
                {
                    lock (seen) Assert.True(seen[^1]);
                    run.Update("half way");
                    Assert.True(Log.HasScreenActivity);   // an update keeps the screen flag
                }
                Assert.False(Log.HasScreenActivity);
                lock (seen) Assert.False(seen[^1]);
            }
            finally
            {
                Log.ActivityChanged -= OnChanged;
            }
        }
    }
}
