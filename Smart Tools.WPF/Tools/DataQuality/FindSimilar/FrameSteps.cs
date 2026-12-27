namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Two videos are compared at the coarser of their sampling steps. The steps need not divide evenly
    /// (2 s against 3 s): the finer video then gives the frame nearest each time.
    /// </summary>
    public static class FrameSteps
    {
        /// <summary>How many starting frames to try on a video sampled every <paramref name="own"/> seconds.</summary>
        public static int Phases(int own, int step) => (step + own - 1) / own;

        /// <summary>The frames of a video (one every <paramref name="own"/> seconds) read every <paramref name="step"/> seconds from <paramref name="phase"/>.</summary>
        public static IEnumerable<int> Indices(int count, int phase, int own, int step)
        {
            for (int n = 0; ; n++)
            {
                int i = phase + (n * step + own / 2) / own;
                if (i >= count) yield break;
                yield return i;
            }
        }
    }
}
