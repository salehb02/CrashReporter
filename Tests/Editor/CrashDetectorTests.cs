using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace CrashReporting.Tests
{
    public class CrashDetectorTests
    {
        private const int Foreground = 100;
        private const int Cached = 400;

        private static readonly Dictionary<int, string> NoJavaStacks = new();

        private static SessionRecord Session(bool onScreen = true, bool quit = false)
        {
            var lines = new List<string> { "S\t1000\t42", "E\t2000\tscene\tGame" };

            if (!onScreen)
                lines.Add("F\t2100\t0");

            if (quit)
                lines.Add("Q\t2200");

            return SessionRecord.Parse(lines);
        }

        private static ExitRecord Exit(ExitReason reason, int status = 0, int importance = Foreground, long time = 3000, int processId = 42) =>
            new() { Reason = reason, Status = status, Importance = importance, Time = time, ProcessId = processId };

        private static List<DetectedCrash> Detect(SessionRecord session, params ExitRecord[] exits) =>
            CrashDetector.Detect(session, exits, NoJavaStacks, 0, true);

        [TestCase((int)ExitReason.CrashNative, 11, CrashReportKind.NativeCrash)]
        [TestCase((int)ExitReason.Crash, 0, CrashReportKind.JavaCrash)]
        [TestCase((int)ExitReason.NotResponding, 0, CrashReportKind.Freeze)]
        [TestCase((int)ExitReason.Signaled, 6, CrashReportKind.NativeCrash)]
        [TestCase((int)ExitReason.Signaled, 9, CrashReportKind.SystemKill)]
        [TestCase((int)ExitReason.LowMemory, 0, CrashReportKind.LowMemory)]
        [TestCase((int)ExitReason.ExitSelf, 1, CrashReportKind.UnexpectedClose)]
        public void ExitOnScreen_IsReported(int reason, int status, CrashReportKind expected)
        {
            var crash = Detect(Session(), Exit((ExitReason)reason, status)).Single();

            Assert.AreEqual(expected, crash.Kind);
            Assert.AreEqual(3000, crash.Time);
            Assert.IsTrue(crash.WasVisible);
            Assert.NotNull(crash.Session);
        }

        [TestCase((int)ExitReason.UserRequested)]
        [TestCase((int)ExitReason.UserStopped)]
        [TestCase((int)ExitReason.PackageUpdated)]
        [TestCase((int)ExitReason.PermissionChange)]
        public void OrdinaryExit_IsNotReported(int reason) => Assert.IsEmpty(Detect(Session(), Exit((ExitReason)reason)));

        [TestCase((int)ExitReason.LowMemory, 0)]
        [TestCase((int)ExitReason.Signaled, 9)]
        [TestCase((int)ExitReason.Other, 0)]
        [TestCase((int)ExitReason.ExitSelf, 0)]
        public void ClosedInTheBackgroundOrByQuitting_IsNotReported(int reason, int status)
        {
            // Swiped away from the recent apps, or the system made room
            Assert.IsEmpty(Detect(Session(onScreen: false), Exit((ExitReason)reason, status, Cached)));
            Assert.IsEmpty(Detect(Session(onScreen: false), Exit((ExitReason)reason, status)));
            Assert.IsEmpty(Detect(Session(quit: true), Exit((ExitReason)reason, status)));
        }

        [Test]
        public void CrashInTheBackground_IsReportedAsNotVisible() =>
            Assert.IsFalse(Detect(Session(onScreen: false), Exit(ExitReason.CrashNative, 11, Cached)).Single().WasVisible);

        [Test]
        public void HandledExits_AreNotRepeated_ButTheLastSessionAlwaysCounts()
        {
            var old = Exit(ExitReason.CrashNative, 11, time: 500, processId: 7);
            var fresh = Exit(ExitReason.CrashNative, 11, time: 3000);

            // The clock was moved back: the last session's crash is "older" than what was handled
            var crashes = CrashDetector.Detect(Session(), new[] { old, fresh }, NoJavaStacks, 90000, true);

            Assert.AreEqual(42, crashes.Single().Exit.ProcessId);
        }

        [Test]
        public void CrashBeforeTheReporterStarted_HasNoSession()
        {
            var crash = Detect(Session(), Exit(ExitReason.UserRequested), Exit(ExitReason.CrashNative, 11, time: 4000, processId: 50)).Single();

            Assert.IsNull(crash.Session);
            Assert.IsTrue(crash.WasVisible);
        }

        [Test]
        public void WithoutExitReasons_OnlyAnOpenSessionOnScreenCounts()
        {
            List<DetectedCrash> Run(SessionRecord session, bool detect = true) => CrashDetector.Detect(session, null, NoJavaStacks, 0, detect);

            Assert.AreEqual(CrashReportKind.UnexpectedClose, Run(Session()).Single().Kind);
            Assert.IsEmpty(Run(Session(onScreen: false)));
            Assert.IsEmpty(Run(Session(quit: true)));
            Assert.IsEmpty(Run(Session(), detect: false));
            Assert.IsEmpty(Run(null));
        }

        [Test]
        public void WithExitReasons_ASessionWithoutOneIsNotGuessed() => Assert.IsEmpty(Detect(Session()));

        [Test]
        public void JavaStack_IsFoundWithAndWithoutExitReasons()
        {
            var stacks = new Dictionary<int, string> { [42] = "thread main\njava.lang.Error: x" };

            Assert.NotNull(CrashDetector.Detect(Session(), new[] { Exit(ExitReason.Crash) }, stacks, 0, true).Single().JavaStack);

            var old = CrashDetector.Detect(Session(onScreen: false), null, stacks, 0, true).Single();
            Assert.AreEqual(CrashReportKind.JavaCrash, old.Kind);
            Assert.NotNull(old.JavaStack);
        }

        [Test]
        public void ExitLines_AreParsed_AndBrokenOnesSkipped()
        {
            var exits = ExitRecord.ParseAll(new[] { "42\t5\t11\t100\t3000\t524288\ttrace-42-3000.bin\tcrash\\nline 2", "broken", "" });

            var exit = exits.Single();
            Assert.AreEqual(ExitReason.CrashNative, exit.Reason);
            Assert.AreEqual(11, exit.Status);
            Assert.AreEqual(524288, exit.MemoryKilobytes);
            Assert.AreEqual("trace-42-3000.bin", exit.TraceFile);
            Assert.AreEqual("crash\nline 2", exit.Description);
        }
    }
}
