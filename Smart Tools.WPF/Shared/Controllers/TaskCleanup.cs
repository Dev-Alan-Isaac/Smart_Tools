namespace Smart_Tools.WPF.Controllers
{
    public static class TaskCleanup
    {
        /// <summary>
        /// Awaits the work and then always runs <paramref name="cleanup"/>, also when it failed or was cancelled, so a
        /// tool can't stay on "busy". The error itself still goes to the caller.
        /// </summary>
        public static async Task<T> ThenAlways<T>(this Task<T> work, Action cleanup)
        {
            try { return await work; }
            finally { cleanup(); }
        }
    }
}
