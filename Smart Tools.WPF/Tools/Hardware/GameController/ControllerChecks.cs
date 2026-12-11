namespace Smart_Tools.WPF.Controllers
{
    /// <summary>What the snapback test found: how far the stick flew past the middle after being let go, and how long it took to settle.</summary>
    public sealed record SnapbackResult(double Overshoot, double SettleSeconds, double ReleaseTime);

    /// <summary>
    /// The newer Game Controller checks, kept free of WPF and Windows so they can be tested:
    /// the snapback test, the resting-drift readout, the stuck-button timer and the button checklist.
    /// </summary>
    public static class ControllerChecks
    {
        /// <summary>A stick at least this far out counts as pushed to the edge before it is let go.</summary>
        public const double EdgeRadius = 0.8;

        /// <summary>Inside this the stick counts as back in the middle.</summary>
        public const double SettledRadius = 0.06;

        /// <summary>How long after the release an opposite swing still counts as overshoot.</summary>
        public const double OvershootWindow = 0.5;

        /// <summary>
        /// One flick: the stick held at the edge and let go. Finds the last moment it was at the edge (the release), the farthest
        /// it then swung to the opposite side (as a share of full travel), and the time until it stayed inside
        /// <see cref="SettledRadius"/>. Null when there was no flick, or the stick had not come back by the end of the readings.
        /// </summary>
        public static SnapbackResult? AnalyzeSnapback(IReadOnlyList<(double Time, double X, double Y)> samples)
        {
            if (samples.Count < 8) return null;

            int release = -1;
            for (int i = samples.Count - 1; i >= 0; i--)
            {
                if (Magnitude(samples[i].X, samples[i].Y) >= EdgeRadius) { release = i; break; }
            }
            if (release < 0 || samples.Count - release < 5) return null;

            var at = samples[release];
            double m = Magnitude(at.X, at.Y);
            double dx = at.X / m, dy = at.Y / m;

            double overshoot = 0;
            for (int j = release + 1; j < samples.Count && samples[j].Time - at.Time <= OvershootWindow; j++)
            {
                double past = -(samples[j].X * dx + samples[j].Y * dy);   // along the opposite direction
                if (past > overshoot) overshoot = past;
            }

            // Settled = from here on it never leaves the middle again.
            int lastOut = -1;
            for (int j = samples.Count - 1; j > release; j--)
            {
                if (Magnitude(samples[j].X, samples[j].Y) > SettledRadius) { lastOut = j; break; }
            }
            if (lastOut == samples.Count - 1) return null;   // still moving when the readings ended
            double settledAt = lastOut < 0 ? samples[release + 1].Time : samples[lastOut + 1].Time;

            return new SnapbackResult(overshoot, Math.Max(0, settledAt - at.Time), at.Time);
        }

        /// <summary>The finished test, put into words by the page: does the swing reach past the dead zone?</summary>
        public static bool OvershootPassesDeadzone(SnapbackResult result, double deadzone) => result.Overshoot > deadzone;

        public static double Magnitude(double x, double y) => Math.Sqrt(x * x + y * y);

        /// <summary>How many of <paramref name="bits"/> have been pressed at least once (in <paramref name="pressedEver"/>).</summary>
        public static int CountTested(ulong pressedEver, IEnumerable<int> bits) =>
            bits.Count(b => b >= 0 && b < 64 && (pressedEver & (1UL << b)) != 0);
    }

    /// <summary>
    /// Where a stick rests while nobody moves it. A reading counts as "resting" once the stick has stayed within
    /// <see cref="StillTolerance"/> of one spot for <see cref="StillSeconds"/> and is near the middle; the readout then
    /// shows how far from the middle it sits. Moving it clears the reading until it is still again.
    /// </summary>
    public sealed class RestingDrift
    {
        public const double StillTolerance = 0.01;
        public const double StillSeconds = 0.5;
        public const double NearMiddle = 0.35;

        private double _anchorX, _anchorY, _since = double.NaN;

        /// <summary>Distance from the middle while resting, or null while the stick moves or sits far out.</summary>
        public double? Resting { get; private set; }

        public void Add(double time, double x, double y)
        {
            if (double.IsNaN(_since) || ControllerChecks.Magnitude(x - _anchorX, y - _anchorY) > StillTolerance)
            {
                _anchorX = x;
                _anchorY = y;
                _since = time;
                Resting = null;
                return;
            }
            double m = ControllerChecks.Magnitude(x, y);
            Resting = time - _since >= StillSeconds && m <= NearMiddle ? m : null;
        }

        public void Reset()
        {
            _since = double.NaN;
            Resting = null;
        }
    }

    /// <summary>
    /// Notices a button that reads as pressed for a long time without a break: either someone is holding it, or it is stuck.
    /// </summary>
    public sealed class StuckButtons
    {
        public const double StuckSeconds = 5;

        private readonly double[] _downSince = Enumerable.Repeat(double.NaN, 64).ToArray();

        /// <summary>Feeds one reading; returns the buttons held for at least <see cref="StuckSeconds"/>.</summary>
        public ulong Update(double time, ulong buttons)
        {
            ulong stuck = 0;
            for (int b = 0; b < 64; b++)
            {
                bool down = (buttons & (1UL << b)) != 0;
                if (!down) { _downSince[b] = double.NaN; continue; }
                if (double.IsNaN(_downSince[b])) _downSince[b] = time;
                if (time - _downSince[b] >= StuckSeconds) stuck |= 1UL << b;
            }
            return stuck;
        }

        public void Reset() => Array.Fill(_downSince, double.NaN);
    }
}
