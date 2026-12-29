using System.Collections.Generic;
using System.Linq;

namespace CrashReporting
{
    /// <summary>One crash found on start, before it is written up.</summary>
    internal sealed class DetectedCrash
    {
        public CrashReportKind Kind { get; set; }
        public long Time { get; set; }
        public bool WasVisible { get; set; }

        /// <summary>The run that crashed; null when it isn't known (it crashed before the reporter started).</summary>
        public SessionRecord Session { get; set; }

        /// <summary>Null where the platform doesn't say why an app closed.</summary>
        public ExitRecord Exit { get; set; }

        /// <summary>The Java stack, when an uncaught Java exception was seen.</summary>
        public string JavaStack { get; set; }
    }

    /// <summary>Decides which past exits were crashes. Everything else is an ordinary way for an app to close.</summary>
    internal static class CrashDetector
    {
        private const int SignalKill = 9;
        private const int SignalTerminate = 15;

        /// <param name="previous">The last session, or null.</param>
        /// <param name="exits">Null where the platform doesn't keep exit reasons (Android 10 and older, iOS).</param>
        /// <param name="javaStacks">Uncaught Java exceptions by process id.</param>
        /// <param name="handledUntil">Exits up to this time were looked at by an earlier start.</param>
        /// <param name="detectUnexpectedClose">See <see cref="CrashReporterOptions.DetectUnexpectedClose"/>.</param>
        public static List<DetectedCrash> Detect(SessionRecord previous, IReadOnlyList<ExitRecord> exits,
            IReadOnlyDictionary<int, string> javaStacks, long handledUntil, bool detectUnexpectedClose)
        {
            var crashes = new List<DetectedCrash>();
            var foundPrevious = false;

            foreach (var exit in (exits ?? new List<ExitRecord>()).OrderBy(exit => exit.Time))
            {
                // Also by process: the device's clock may have been moved back since
                var session = previous != null && exit.ProcessId == previous.ProcessId && exit.Time >= previous.StartedAt ? previous : null;

                if (session == null && exit.Time <= handledUntil)
                    continue;

                foundPrevious |= session != null;

                if (!TryClassify(exit, session, out var kind))
                    continue;

                javaStacks.TryGetValue(exit.ProcessId, out var javaStack);

                crashes.Add(new DetectedCrash
                {
                    Kind = kind,
                    Time = exit.Time,
                    WasVisible = session?.IsForeground ?? exit.WasForeground,
                    Session = session,
                    Exit = exit,
                    JavaStack = kind == CrashReportKind.JavaCrash ? javaStack : null,
                });
            }

            if (previous == null || foundPrevious)
                return crashes;

            // The platform has nothing on the last session: go by what the session wrote down
            if (javaStacks.TryGetValue(previous.ProcessId, out var stack))
                crashes.Add(FromSession(previous, CrashReportKind.JavaCrash, stack));
            else if (exits == null && detectUnexpectedClose && previous.IsForeground && !previous.EndedCleanly)
                crashes.Add(FromSession(previous, CrashReportKind.UnexpectedClose, null));

            return crashes;
        }

        private static DetectedCrash FromSession(SessionRecord session, CrashReportKind kind, string javaStack) => new()
        {
            Kind = kind,
            Time = session.LastWriteAt,
            WasVisible = session.IsForeground,
            Session = session,
            JavaStack = javaStack,
        };

        private static bool TryClassify(ExitRecord exit, SessionRecord session, out CrashReportKind kind)
        {
            // Closing the app from the recent apps, or the system making room, both happen in the background
            var closedOnScreen = session != null && session.IsForeground && !session.EndedCleanly && exit.WasForeground;

            switch (exit.Reason)
            {
                case ExitReason.Crash:
                    kind = CrashReportKind.JavaCrash;
                    return true;
                case ExitReason.CrashNative:
                    kind = CrashReportKind.NativeCrash;
                    return true;
                case ExitReason.NotResponding:
                    kind = CrashReportKind.Freeze;
                    return true;
                case ExitReason.InitializationFailure:
                    kind = CrashReportKind.SystemKill;
                    return true;
                case ExitReason.Signaled when exit.Status != SignalKill && exit.Status != SignalTerminate:
                    // A crash signal the system has no crash report for
                    kind = CrashReportKind.NativeCrash;
                    return true;
                case ExitReason.LowMemory:
                    kind = CrashReportKind.LowMemory;
                    return closedOnScreen;
                case ExitReason.ExitSelf:
                    kind = CrashReportKind.UnexpectedClose;
                    return closedOnScreen;
                case ExitReason.Signaled:
                case ExitReason.ExcessiveResourceUsage:
                case ExitReason.DependencyDied:
                case ExitReason.Other:
                case ExitReason.Unknown:
                    kind = CrashReportKind.SystemKill;
                    return closedOnScreen;
                default:
                    // Stopped by the user, updated, a permission changed
                    kind = default;
                    return false;
            }
        }
    }
}
