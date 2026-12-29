namespace CrashReporting
{
    /// <summary>Where reports go (an analytics SDK, a server). Implemented by the game. Called on the main thread.</summary>
    public interface ICrashReportSink
    {
        /// <summary>Reports wait until this is true. Crash and problem reports wait on disk, errors in memory.</summary>
        bool CanSend { get; }

        /// <summary>Called once per report. It is already gone from disk, so a failed send isn't repeated.</summary>
        void Send(CrashReport report);
    }
}
