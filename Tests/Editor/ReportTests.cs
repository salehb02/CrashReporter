using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace CrashReporting.Tests
{
    public class ReportTests
    {
        private const string UserId = "0b1c2d3e-4f50-4617-8899-001122334455";

        private sealed class Sink : ICrashReportSink
        {
            public readonly List<CrashReport> Reports = new();
            public bool CanSend { get; set; }
            public void Send(CrashReport report) => Reports.Add(report);
        }

        private string _directory;

        [SetUp]
        public void SetUp()
        {
            CrashReporter.Stop();
            _directory = Path.Combine(Path.GetTempPath(), "crash-reporting-tests", Path.GetRandomFileName());
        }

        [TearDown]
        public void TearDown()
        {
            CrashReporter.Stop();

            if (Directory.Exists(_directory))
                Directory.Delete(_directory, true);
        }

        private static SessionRecord Session(int events = 2)
        {
            var lines = new List<string>
            {
                "S\t100000\t42", "C\t100000\tapp\t2.1.2 (114)", "C\t100000\tuser\t" + UserId, "C\t100000\tmatch\tm-1", "H\t100000\ttaher",
            };

            for (var i = 0; i < events; i++)
                lines.Add($"E\t{110000 + i * 1000}\tturn\tnumber {i} of taher");

            return SessionRecord.Parse(lines);
        }

        private static CrashReport WriteNative(SessionRecord session, int maxLength = 8000) => ReportWriter.WriteCrash(new DetectedCrash
        {
            Kind = CrashReportKind.NativeCrash,
            Time = 120000,
            WasVisible = true,
            Session = session,
            Exit = new ExitRecord { Reason = ExitReason.CrashNative, Status = 11, Description = "crash", MemoryKilobytes = 819200 },
        }, NativeTrace.Parse(TraceTests.Tombstone()), null, maxLength);

        [Test]
        public void NativeCrash_HasEverythingADeveloperNeeds()
        {
            var report = WriteNative(Session());

            Assert.AreEqual("CRASH native | SIGSEGV | libunity.so+0x9a3c04 (arm64) | 2.1.2 (114)", report.Title);
            StringAssert.StartsWith("REPORT " + report.Title, report.Details);
            StringAssert.Contains("user: " + UserId, report.Details);
            StringAssert.Contains("match: m-1", report.Details);
            StringAssert.Contains("20.0s after start, on screen", report.Details);
            StringAssert.Contains("SEGV_MAPERR, address 0xdeadbeefcafe, thread UnityMain", report.Details);
            StringAssert.Contains("memory 800 MB", report.Details);
            StringAssert.Contains("build ids: libunity.so=beef01, libil2cpp.so=beef02", report.Details);
            StringAssert.Contains("#2 libil2cpp.so+0x123456 Foo_Bar_m123+12", report.Details);
            StringAssert.Contains("-9.0s turn: number 1 of ***", report.Details);
            Assert.IsTrue(report.IsCrash);
        }

        [Test]
        public void Report_LeavesOutPersonalData()
        {
            var details = WriteNative(Session()).Details;

            StringAssert.DoesNotContain("taher", details);
            StringAssert.DoesNotContain("09121234567", details);
            StringAssert.DoesNotContain("private things", details);
        }

        [Test]
        public void LongReport_FitsAndKeepsTheLastEvents()
        {
            var details = WriteNative(Session(80), 1500).Details;

            Assert.LessOrEqual(details.Length, 1500);
            StringAssert.Contains("number 79 of", details);
            StringAssert.DoesNotContain("number 1 of", details);
        }

        [Test]
        public void LongReport_FitsWithLongLineBreaks()
        {
            const string LINE_BREAK = " || ";
            var stack = string.Join("\n", Enumerable.Repeat("at a.b.C.d(E.java:12)", 400));
            var report = ReportWriter.WriteError(LogType.Exception, "Exception: text", stack, Session(120), 240000, new string[0], 8192, LINE_BREAK.Length);

            Assert.LessOrEqual(report.Details.Replace("\n", LINE_BREAK).Length, 8192);
            StringAssert.EndsWith("number 119 of ***", report.Details);
        }

        [Test]
        public void Report_DescribesTheDevice()
        {
            var sink = new Sink { CanSend = true };
            CrashReporter.Start(new CrashReporterOptions { Sink = sink, Directory = _directory });
            CrashReporter.ReportProblem("text");
            var details = sink.Reports.Single().Details;

            foreach (var key in new[] { "device", "graphics", "screen", "internet" })
                StringAssert.Contains($"\n{key}: ", details);
        }

        [Test]
        public void CrashWithoutSession_StillHasAReport()
        {
            var report = WriteNative(null);

            StringAssert.EndsWith("version unknown", report.Title);
            StringAssert.Contains("no session", report.Details);
        }

        [Test]
        public void SameFreeze_HasTheSameTitle()
        {
            string Title(string description) => ReportWriter.WriteCrash(new DetectedCrash
            {
                Kind = CrashReportKind.Freeze,
                Session = Session(),
                Time = 120000,
                Exit = new ExitRecord { Reason = ExitReason.NotResponding, Description = description },
            }, null, "thread main (Native)", 8000).Title;

            Assert.AreEqual("FREEZE | Input dispatching timed out | 2.1.2 (114)", Title("user request after error: Input dispatching timed out (a1b2 is not responding. Waited 5003ms)"));
            Assert.AreEqual(Title("Input dispatching timed out (x)"), Title("Input dispatching timed out (y)"));
        }

        [TestCase("call 09121234567 now", "call *** now")]
        [TestCase("+98 912 123 4567", "***")]
        [TestCase("۰۹۱۲۱۲۳۴۵۶۷", "***")]
        [TestCase("mail a.b@c.com", "mail ***")]
        [TestCase("mail a.b@mail.site.co.ir.", "mail ***.")]
        [TestCase("OpenGL ES 3.2 V@0502.0 (GIT@193b2ee)", "OpenGL ES 3.2 V@0502.0 (GIT@193b2ee)")]
        [TestCase("token eyJhbGciOi.eyJ1aWQi.sig-x end", "token *** end")]
        [TestCase("got {\"a\":{\"b\":1}} back", "got {...} back")]
        [TestCase("cut {\"a\":{\"b\"", "cut {...}")]
        [TestCase("hi Taher, taheri", "hi ***, taheri")]
        [TestCase("Dictionary {0} and {x}", "Dictionary {0} and {x}")]
        [TestCase("libunity.so+0x9123456789", "libunity.so+0x9123456789")]
        [TestCase("id " + UserId, "id " + UserId)]
        [TestCase("00000000-0000-0000-0000-912123456789", "00000000-0000-0000-0000-912123456789")]
        public void Redactor_HidesPersonalDataOnly(string text, string expected) =>
            Assert.AreEqual(expected, Redactor.Redact(text, new[] { "taher" }));

        [Test]
        public void TopFrame_SkipsLoggingAndEngineCode()
        {
            var ignored = new[] { "UnityEngine.", "Logger." };

            Assert.AreEqual("Shop.Buy", ReportWriter.GetTopFrame("UnityEngine.Debug:LogError (object)\nLogger.ConsoleLogger:LogError (string)\nShop:Buy (string) (at Shop.cs:3)", ignored));
            Assert.AreEqual("Game.Match+<Join>d__4.MoveNext", ReportWriter.GetTopFrame("Game.Match+<Join>d__4.MoveNext () (at <0>:0)\n--- End of stack trace (x) ---", ignored));
            Assert.IsNull(ReportWriter.GetTopFrame("", ignored));
        }

        [Test]
        public void Errors_AreSentOnceEach_AndLoggedOnesLeaveRoomForExceptions()
        {
            var sink = new Sink();
            CrashReporter.Start(new CrashReporterOptions { Sink = sink, Directory = _directory, ShouldReportError = (message, _) => message != "skip" });

            for (var i = 0; i < 20; i++)
            {
                CrashReporter.OnLogMessage($"Item {i} failed", "A:B ()", LogType.Error);
                CrashReporter.OnLogMessage("Logged " + (char)('a' + i), "A:B ()", LogType.Error);
            }

            CrashReporter.OnLogMessage("just a warning", "", LogType.Warning);
            CrashReporter.OnLogMessage("skip", "", LogType.Error);

            // The same message from two places: two errors
            const string MESSAGE = "NullReferenceException: Object reference not set";
            CrashReporter.OnLogMessage(MESSAGE, "Shop.Buy () (at <0>:0)", LogType.Exception);
            CrashReporter.OnLogMessage(MESSAGE, "Shop.Buy () (at <0>:0)", LogType.Exception);
            CrashReporter.OnLogMessage(MESSAGE, "Shop.Sell () (at <0>:0)", LogType.Exception);

            CrashReporter.Flush();
            Assert.IsEmpty(sink.Reports);

            sink.CanSend = true;
            CrashReporter.Flush();
            CrashReporter.Flush();

            var titles = sink.Reports.Select(report => report.Title).ToList();
            Assert.AreEqual(7, titles.Count, string.Join("\n", titles));
            Assert.AreEqual(5, titles.Count(title => title.StartsWith("ERROR logged")));
            Assert.AreEqual(1, titles.Count(title => title.Contains("Item # failed")));
            Assert.AreEqual(1, titles.Count(title => title.StartsWith("ERROR NullReferenceException | Shop.Buy | ")));
            Assert.AreEqual(1, titles.Count(title => title.StartsWith("ERROR NullReferenceException | Shop.Sell | ")));
        }

        [Test]
        public void Problem_WaitsForTheSink_AndHasALimit()
        {
            var sink = new Sink();
            var crashes = 0;
            CrashReporter.CrashesSent += _ => crashes++;
            CrashReporter.Start(new CrashReporterOptions { Sink = sink, Directory = _directory });
            CrashReporter.SetUser(UserId);
            CrashReporter.AddEvent("shop", "opened");

            Assert.IsTrue(CrashReporter.ReportProblem("  صدا قطع شد 09121234567 "));
            Assert.IsEmpty(sink.Reports);

            sink.CanSend = true;
            CrashReporter.Flush();

            var report = sink.Reports.Single();
            Assert.AreSame(report, CrashReporter.SentReports.Single());
            Assert.AreEqual(CrashReportKind.Problem, report.Kind);
            StringAssert.Contains("reason: صدا قطع شد ***", report.Details);
            StringAssert.Contains("user: " + UserId, report.Details);
            StringAssert.Contains("shop: opened", report.Details);
            Assert.AreEqual(0, crashes);

            for (var i = 0; i < 4; i++)
                Assert.IsTrue(CrashReporter.ReportProblem(null));

            Assert.IsFalse(CrashReporter.ReportProblem("one too many"));
        }

        [Test]
        public void NextStart_WritesOneReportPerCrashAndCleansUp()
        {
            var options = new CrashReporterOptions { Directory = _directory };
            var store = new ReportStore(_directory);

            Directory.CreateDirectory(_directory);
            File.WriteAllBytes(Path.Combine(_directory, "trace-42-120000.bin"), TraceTests.Tombstone());
            File.WriteAllLines(Path.Combine(_directory, "exits.txt"), new[] { "42\t5\t11\t100\t120000\t819200\ttrace-42-120000.bin\tcrash" });
            File.WriteAllText(Path.Combine(_directory, "previous.log"), string.Empty);

            CrashReporter.WriteCrashReports(_directory, options, store, Session(), true, 50000);

            Assert.AreEqual("CRASH native | SIGSEGV | libunity.so+0x9a3c04 (arm64) | 2.1.2 (114)", store.TakeAll().Single().Title);
            Assert.AreEqual("120000", File.ReadAllText(Path.Combine(_directory, "handled.txt")));
            CollectionAssert.AreEquivalent(new[] { "handled.txt" }, Directory.GetFiles(_directory).Select(Path.GetFileName));

            // The same exit again on the start after that
            File.WriteAllLines(Path.Combine(_directory, "exits.txt"), new[] { "42\t5\t11\t100\t120000\t819200\t\tcrash" });
            CrashReporter.WriteCrashReports(_directory, options, store, null, true, 120000);
            Assert.IsEmpty(store.TakeAll());
        }
    }
}
