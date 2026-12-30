namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// "About how long is left" for a scan stage, from how fast the percentage has been moving lately.
    /// The speed is the average of the last five minutes: files differ a lot in length, so over a shorter time one
    /// long video looks like days. What was already done after the first seconds (files known from an earlier scan)
    /// does not count. Nothing is shown in the first 40 seconds of a stage, while the rate is still noise.
    /// No WPF types, so it is tested directly.
    /// </summary>
    public sealed partial class SimilarEta
    {
        public const long WindowMs = 300_000;
        /// <summary>Nothing is shown until a stage has run this long.</summary>
        public const long MinStageMs = 40_000;
        /// <summary>The start of a stage, where known files go by at once, is left out.</summary>
        public const long SettleMs = 10_000;
        /// <summary>A smaller step back is only two workers reporting out of order.</summary>
        public const double PartRestart = 5;
        /// <summary>Beyond this nothing is shown: such a number only means that hardly anything has been done yet.</summary>
        public static readonly TimeSpan Longest = TimeSpan.FromDays(10);

        private readonly Queue<(long Ms, double Percent)> _samples = new();
        private string _stage = "";
        private long _stageStartMs;
        private double _last;

        /// <summary>Forget everything (a new scan).</summary>
        public void Reset()
        {
            _samples.Clear();
            _stage = "";
        }

        /// <summary>
        /// Feed one progress report. <paramref name="stage"/> names what is running (it restarts the measurement when
        /// it changes, or when the percentage goes back because a part of it starts counting anew), <paramref name="percent"/> is 0-100, <paramref name="nowMs"/> a steady clock in milliseconds.
        /// Returns the time left, or null while there is no believable estimate.
        /// </summary>
        public TimeSpan? Update(string stage, double percent, long nowMs)
        {
            if (!double.IsFinite(percent)) return null;
            if (stage != _stage || percent < _last - PartRestart)
            {
                _stage = stage;
                _stageStartMs = nowMs;
                _samples.Clear();
            }

            _last = Math.Max(percent, _stageStartMs == nowMs ? 0 : _last);
            if (nowMs - _stageStartMs >= SettleMs) _samples.Enqueue((nowMs, percent));
            while (_samples.Count > 1 && nowMs - _samples.Peek().Ms > WindowMs) _samples.Dequeue();

            if (nowMs - _stageStartMs < MinStageMs || percent >= 100) return null;

            var (ms, before) = _samples.Peek();
            double gained = percent - before;
            if (gained <= 0) return null;
            double left = (100 - percent) / gained * (nowMs - ms) / 1000;
            return left <= Longest.TotalSeconds ? TimeSpan.FromSeconds(left) : null;
        }
    }
}
