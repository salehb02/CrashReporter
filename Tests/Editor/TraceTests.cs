using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;

namespace CrashReporting.Tests
{
    public class TraceTests
    {
        /// <summary>Writes protobuf messages like Android's debuggerd does.</summary>
        internal sealed class Proto
        {
            private readonly List<byte> _bytes = new();

            public Proto Number(int field, ulong value)
            {
                WriteNumber((ulong)field << 3);
                WriteNumber(value);
                return this;
            }

            public Proto Text(int field, string value) => Bytes(field, Encoding.UTF8.GetBytes(value));
            public Proto Message(int field, Proto value) => Bytes(field, value.ToArray());

            public Proto Fixed64(int field)
            {
                WriteNumber(((ulong)field << 3) | 1);
                _bytes.AddRange(new byte[8]);
                return this;
            }

            public byte[] ToArray() => _bytes.ToArray();

            private Proto Bytes(int field, byte[] value)
            {
                WriteNumber(((ulong)field << 3) | 2);
                WriteNumber((ulong)value.Length);
                _bytes.AddRange(value);
                return this;
            }

            private void WriteNumber(ulong value)
            {
                for (; value >= 0x80; value >>= 7)
                    _bytes.Add((byte)(value | 0x80));

                _bytes.Add((byte)value);
            }
        }

        private static Proto Frame(ulong offset, string file, string function = "", ulong functionOffset = 0, string buildId = "") =>
            new Proto().Number(1, offset).Number(2, 0x7000000000 + offset).Text(4, function).Number(5, functionOffset).Text(6, file).Text(8, buildId);

        internal static byte[] Tombstone()
        {
            var crashed = new Proto().Number(1, 101).Text(2, "UnityMain")
                .Message(3, new Proto().Text(1, "x0").Number(2, ulong.MaxValue))
                .Message(4, Frame(0x5a1c, "/apex/com.android.runtime/lib64/bionic/libc.so", "abort", 164, "aaaa"))
                .Message(4, Frame(0x9a3c04, "/data/app/~~x==/com.game/split_config.arm64_v8a.apk!libunity.so", buildId: "beef01"))
                .Message(4, Frame(0x123456, "/data/app/~~x==/com.game/lib/arm64/libil2cpp.so", "Foo_Bar_m123", 12, "beef02"));

            return new Proto()
                .Number(1, 1).Text(2, "Redmi/fingerprint").Number(5, 100).Number(6, 101)
                .Message(10, new Proto().Number(1, 11).Text(2, "SIGSEGV").Number(3, 1).Text(4, "SEGV_MAPERR").Number(8, 1).Number(9, 0xdeadbeefcafe))
                .Text(14, "call to 09121234567 failed")
                .Message(15, new Proto().Text(1, "null pointer dereference"))
                .Message(16, new Proto().Number(1, 100).Message(2, new Proto().Number(1, 100).Text(2, "main").Message(4, Frame(1, "/system/lib64/libutils.so"))))
                .Message(16, new Proto().Number(1, 101).Message(2, crashed))
                .Fixed64(99)
                .Message(18, new Proto().Text(1, "main log with private things"))
                .ToArray();
        }

        [Test]
        public void NativeTrace_ReadsTheCrashedThread()
        {
            var trace = NativeTrace.Parse(Tombstone());

            Assert.AreEqual("arm64", trace.Architecture);
            Assert.AreEqual("SIGSEGV", trace.Signal);
            Assert.AreEqual("SEGV_MAPERR", trace.SignalCode);
            Assert.AreEqual(0xdeadbeefcafe, trace.FaultAddress);
            Assert.AreEqual("UnityMain", trace.ThreadName);
            Assert.AreEqual("null pointer dereference", trace.Causes.Single());
            CollectionAssert.AreEqual(new[] { "libc.so", "libunity.so", "libil2cpp.so" }, trace.Frames.Select(frame => frame.Library));
            Assert.AreEqual("libunity.so", trace.TopFrame.Value.Library);
            Assert.AreEqual(0x9a3c04, trace.TopFrame.Value.Offset);
        }

        [Test]
        public void NativeTrace_SurvivesAnyCutOffOrForeignFile()
        {
            var data = Tombstone();

            for (var length = 0; length < data.Length; length++)
                Assert.DoesNotThrow(() => NativeTrace.Parse(data.Take(length).ToArray()));

            var random = new Random(1);
            var noise = new byte[4096];

            for (var i = 0; i < 200; i++)
            {
                random.NextBytes(noise);
                Assert.DoesNotThrow(() => NativeTrace.Parse(noise));
            }

            Assert.IsNull(NativeTrace.Parse(Array.Empty<byte>()));
        }

        [Test]
        public void FreezeTrace_KeepsOnlyTheThreadsThatMatter()
        {
            var text = FreezeTrace.Extract(new[]
            {
                "----- pid 1234 at 2026-12-29 10:00:00 -----",
                "Cmd line: com.game",
                "\"Signal Catcher\" daemon prio=10 tid=2 Runnable",
                "  native: #00 pc 0000000000000001  /apex/libart.so (nope+1)",
                "",
                "\"main\" prio=5 tid=1 Sleeping",
                "  | group=\"main\" sCount=1",
                "  at java.lang.Thread.sleep(Native method)",
                "",
                "\"UnityMain\" prio=5 tid=20 Native",
                "  | group=\"main\" sCount=1",
                "  native: #00 pc 00000000009a3c04  /data/app/~~x==/base.apk!libunity.so (offset 1000) (???)",
                "",
                "\"other\" prio=5 tid=21 Waiting",
                "  at com.sdk.Secret.run(Secret.java:1)",
            });

            Assert.AreEqual("thread main (Sleeping)\nat java.lang.Thread.sleep(Native method)\n" +
                            "thread UnityMain (Native)\nlibunity.so+0x9a3c04 (offset 1000) (???)", text);
        }

        [Test]
        public void JavaTrace_NamesTheInnermostExceptionAndTheFirstAppFrame()
        {
            const string STACK = "thread main\njava.lang.RuntimeException: outer: text\n\tat android.os.Handler.dispatchMessage(Handler.java:1)\n" +
                                 "\tat com.outer.A.b(A.java:2)\nCaused by: java.lang.NullPointerException: x\n\tat java.util.List.get(List.java:3)\n" +
                                 "\tat com.ads.Player.show(Unknown Source:4)\n\t... 9 more";

            Assert.AreEqual("java.lang.NullPointerException | com.ads.Player.show", JavaTrace.GetSubject(STACK));
            Assert.AreEqual("java.lang.StackOverflowError", JavaTrace.GetSubject("thread main\njava.lang.StackOverflowError\n\tat java.lang.X.y(X.java)"));
            Assert.IsNull(JavaTrace.GetSubject("thread main"));
        }
    }
}
