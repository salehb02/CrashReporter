using System.IO;
using System.Linq;
using NUnit.Framework;

namespace CrashReporting.Tests
{
    public class SessionLogTests
    {
        private string _directory;

        [SetUp]
        public void SetUp() => _directory = Path.Combine(Path.GetTempPath(), "crash-reporting-tests", Path.GetRandomFileName());

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, true);
        }

        [Test]
        public void NextStart_ReadsWhatTheLastSessionWrote()
        {
            using (var log = SessionLog.Start(_directory, 42, 1000))
            {
                log.SetContext(1100, "match", "abc");
                log.SetContext(1200, "gone", "x");
                log.SetContext(1300, "gone", null);
                log.AddEvent(1400, "shop", "tab\tand\nline \\ end");
                log.HideText(1500, "taher");
                log.SetForeground(1600, false);
            }

            using var next = SessionLog.Start(_directory, 43, 5000);
            var previous = SessionLog.ReadPrevious(_directory);

            Assert.AreEqual(42, previous.ProcessId);
            Assert.AreEqual(1000, previous.StartedAt);
            Assert.AreEqual(1600, previous.LastWriteAt);
            Assert.AreEqual("abc", previous.GetContext("match"));
            Assert.IsNull(previous.GetContext("gone"));
            Assert.AreEqual("tab\tand\nline \\ end", previous.Events.Single().Text);
            Assert.AreEqual("taher", previous.HiddenTexts.Single());
            Assert.IsFalse(previous.IsForeground);
            Assert.IsFalse(previous.EndedCleanly);
        }

        [Test]
        public void WritesReachTheDiskAtOnce()
        {
            // Not disposed first: a crash doesn't close files either
            using var log = SessionLog.Start(_directory, 1, 1000);
            log.AddEvent(1100, "a", "b");

            using var stream = new FileStream(Path.Combine(_directory, "session.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            StringAssert.Contains("E\t1100\ta\tb\n", new StreamReader(stream).ReadToEnd());
        }

        [Test]
        public void Latest_IsReadWhileItIsWritten()
        {
            Assert.IsNull(SessionLog.ReadLatest(_directory));

            using var log = SessionLog.Start(_directory, 1, 1000);
            var version = log.Version;
            log.AddEvent(1100, "a", "b");

            Assert.Greater(log.Version, version);
            Assert.AreEqual("b", SessionLog.ReadLatest(_directory).Events.Single().Text);
        }

        [Test]
        public void CutOffLastLine_IsIgnored()
        {
            var record = SessionRecord.Parse(new[] { "S\t1000\t7", "E\t1100\ta\tb", "E\t11" });

            Assert.AreEqual(7, record.ProcessId);
            Assert.AreEqual(1, record.Events.Count);
        }

        [Test]
        public void LongSession_KeepsTheFileSmallAndTheLastEvents()
        {
            using (var log = SessionLog.Start(_directory, 1, 1000, 8 * 1024))
            {
                log.SetContext(1000, "user", "u1");

                for (var i = 0; i < 2000; i++)
                    log.AddEvent(2000 + i, "tick", i.ToString());

                Assert.Less(new FileInfo(Path.Combine(_directory, "session.log")).Length, 9 * 1024);
            }

            using var next = SessionLog.Start(_directory, 2, 9000);
            var previous = SessionLog.ReadPrevious(_directory);

            Assert.AreEqual("u1", previous.GetContext("user"));
            Assert.AreEqual(SessionRecord.MaxEvents, previous.Events.Count);
            Assert.AreEqual("1999", previous.Events.Last().Text);
        }

        [Test]
        public void InheritPlayer_KeepsTheUserOfThisSession()
        {
            var previous = SessionRecord.Parse(new[] { "S\t1\t1", "C\t2\tuser\told", "H\t3\tname" });

            using var fresh = SessionLog.Start(_directory, 1, 1000);
            fresh.InheritPlayer(1001, previous);
            Assert.AreEqual("old", fresh.Snapshot().GetContext("user"));
            Assert.AreEqual("name", fresh.Snapshot().HiddenTexts.Single());

            fresh.SetContext(1002, "user", "new");
            fresh.InheritPlayer(1003, previous);
            Assert.AreEqual("new", fresh.Snapshot().GetContext("user"));
        }

        [Test]
        public void Store_KeepsTheNewestReportsAndGivesEachOnce()
        {
            var store = new ReportStore(_directory);

            for (var i = 0; i < ReportStore.MaxReports + 2; i++)
                store.Add(new CrashReport(CrashReportKind.NativeCrash, "title " + i, "line 1\nline " + i, i % 2 == 0), 1000 + i);

            var other = new ReportStore(_directory);
            Assert.IsFalse(other.HasReports);
            other.Load();
            Assert.IsTrue(other.HasReports);

            var reports = other.TakeAll();
            Assert.AreEqual(ReportStore.MaxReports, reports.Count);
            Assert.AreEqual("title 2", reports[0].Title);
            Assert.AreEqual("line 1\nline 2", reports[0].Details);
            Assert.IsTrue(reports[0].WasVisible);
            Assert.IsFalse(reports[1].WasVisible);
            Assert.IsFalse(other.HasReports);
            Assert.IsEmpty(other.TakeAll());
        }
    }
}
