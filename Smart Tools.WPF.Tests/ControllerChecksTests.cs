using Smart_Tools.WPF.Controllers;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    public class ControllerChecksTests
    {
        // Held right at the edge, let go at t = 0.5 s, swings 15 % past the middle, settles by 0.6 s.
        private static List<(double, double, double)> Flick(double overshoot, bool settles = true)
        {
            var list = new List<(double, double, double)>();
            for (double t = 0; t < 0.5; t += 0.01) list.Add((t, 1.0, 0));
            list.Add((0.5, 0.95, 0));
            list.Add((0.52, 0.3, 0));
            list.Add((0.54, -overshoot, 0));
            list.Add((0.56, -overshoot / 2, 0));
            list.Add((0.58, 0.04, 0));
            for (double t = 0.6; t < 1.2; t += 0.01) list.Add((t, settles ? 0.01 : 0.2, 0));
            return list;
        }

        [Fact]
        public void Snapback_finds_overshoot_and_settle_time()
        {
            var r = ControllerChecks.AnalyzeSnapback(Flick(0.15));
            Assert.NotNull(r);
            Assert.Equal(0.15, r!.Overshoot, 3);
            Assert.Equal(0.5, r.ReleaseTime, 3);
            Assert.InRange(r.SettleSeconds, 0.07, 0.09);
        }

        [Fact]
        public void Snapback_without_overshoot_is_zero()
        {
            var r = ControllerChecks.AnalyzeSnapback(Flick(0));
            Assert.NotNull(r);
            Assert.Equal(0, r!.Overshoot, 3);
        }

        [Fact]
        public void Snapback_needs_a_flick_and_a_settled_stick()
        {
            var still = Enumerable.Range(0, 50).Select(i => (i * 0.01, 0.02, 0.0)).ToList();
            Assert.Null(ControllerChecks.AnalyzeSnapback(still));
            Assert.Null(ControllerChecks.AnalyzeSnapback(Flick(0.1, settles: false)));
        }

        [Fact]
        public void Snapback_compares_with_the_dead_zone()
        {
            var r = ControllerChecks.AnalyzeSnapback(Flick(0.3))!;
            Assert.True(ControllerChecks.OvershootPassesDeadzone(r, 0.24));
            Assert.False(ControllerChecks.OvershootPassesDeadzone(r, 0.35));
        }

        [Fact]
        public void Resting_drift_needs_half_a_second_still_near_the_middle()
        {
            var d = new RestingDrift();
            d.Add(0, 0.05, 0);
            d.Add(0.3, 0.05, 0.003);
            Assert.Null(d.Resting);
            d.Add(0.6, 0.051, 0.0);
            Assert.Equal(0.051, d.Resting!.Value, 3);
            d.Add(0.7, 0.5, 0);   // moved
            Assert.Null(d.Resting);
            d.Add(1.5, 0.5, 0);   // still, but far out: someone is holding it
            Assert.Null(d.Resting);
        }

        [Fact]
        public void Stuck_buttons_show_after_five_seconds_held()
        {
            var s = new StuckButtons();
            Assert.Equal(0UL, s.Update(0, 0b101));
            Assert.Equal(0UL, s.Update(4.9, 0b101));
            Assert.Equal(0b101UL, s.Update(5.0, 0b101));
            Assert.Equal(0b100UL, s.Update(5.1, 0b100));   // button 0 let go
            Assert.Equal(0UL, s.Update(6, 0b001));         // pressed again: counts from now
        }

        [Fact]
        public void Checklist_counts_only_listed_buttons()
        {
            ulong ever = (1UL << 12) | (1UL << 13) | (1UL << 40);
            Assert.Equal(2, ControllerChecks.CountTested(ever, new[] { 12, 13, 14 }));
        }
    }
}
