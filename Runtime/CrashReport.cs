namespace CrashReporting
{
    public enum CrashReportKind
    {
        /// <summary>A crash in native code (engine, plugins, graphics driver).</summary>
        NativeCrash,

        /// <summary>An uncaught Java exception (Android SDKs).</summary>
        JavaCrash,

        /// <summary>The app stopped responding and was closed (ANR).</summary>
        Freeze,

        /// <summary>The system closed the app on screen because the device ran out of memory.</summary>
        LowMemory,

        /// <summary>The system closed the app on screen for another reason.</summary>
        SystemKill,

        /// <summary>The app closed on screen and the platform doesn't say why.</summary>
        UnexpectedClose,

        /// <summary>A C# exception or logged error. The app kept running.</summary>
        Error,

        /// <summary>A problem the player reported.</summary>
        Problem,
    }

    /// <summary>A finished report, ready for a <see cref="ICrashReportSink"/>.</summary>
    public sealed class CrashReport
    {
        public CrashReport(CrashReportKind kind, string title, string details, bool wasVisible)
        {
            Kind = kind;
            Title = title;
            Details = details;
            WasVisible = wasVisible;
        }

        public CrashReportKind Kind { get; }

        /// <summary>The same text for the same problem in the same build, for counting.</summary>
        public string Title { get; }

        /// <summary>Everything known about it. Starts with the title.</summary>
        public string Details { get; }

        /// <summary>The app was on screen when it happened.</summary>
        public bool WasVisible { get; }

        /// <summary>The app closed (as opposed to an error it survived, or a player's report).</summary>
        public bool IsCrash => Kind != CrashReportKind.Error && Kind != CrashReportKind.Problem;
    }
}
