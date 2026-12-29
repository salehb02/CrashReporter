using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace CrashReporting
{
    /// <summary>Picks the threads that matter out of Android's freeze (ANR) file, which lists every thread of the app.</summary>
    internal static class FreezeTrace
    {
        private const int MaxFramesPerThread = 25;

        private static readonly string[] Threads = { "main", "UnityMain", "UnityGfxDeviceW" };
        private static readonly Regex State = new(@"^""(?<name>[^""]+)"".*?(?<state>\w+)\s*$", RegexOptions.CultureInvariant);
        private static readonly Regex NativeFrame = new(@"^native: #\d+ pc (?<offset>[0-9a-fA-F]+)\s+(?<file>\S+)(?<function>.*)$", RegexOptions.CultureInvariant);

        public static string Extract(IEnumerable<string> lines)
        {
            var result = new StringBuilder();
            var isWanted = false;
            var frames = 0;

            foreach (var raw in lines)
            {
                var line = raw.Trim();

                if (line.StartsWith("\"", StringComparison.Ordinal))
                {
                    var match = State.Match(line);
                    isWanted = match.Success && Array.IndexOf(Threads, match.Groups["name"].Value) >= 0;
                    frames = 0;

                    if (isWanted)
                        result.Append("thread ").Append(match.Groups["name"].Value).Append(" (").Append(match.Groups["state"].Value).Append(")\n");

                    continue;
                }

                if (!isWanted || line.Length == 0 || line[0] == '|')
                    continue;

                if (frames++ < MaxFramesPerThread)
                    result.Append(Shorten(line)).Append('\n');
            }

            return result.ToString().TrimEnd('\n');
        }

        private static string Shorten(string line)
        {
            var match = NativeFrame.Match(line);

            if (!match.Success)
                return line;

            var file = match.Groups["file"].Value;
            var name = file.Substring(Math.Max(file.LastIndexOf('/'), file.LastIndexOf('!')) + 1);
            return name + "+0x" + match.Groups["offset"].Value.TrimStart('0').ToLowerInvariant() + match.Groups["function"].Value;
        }
    }

    /// <summary>Names a Java stack: the innermost exception and the first frame outside the platform.</summary>
    internal static class JavaTrace
    {
        private const string CausedBy = "Caused by: ";

        private static readonly string[] PlatformPrefixes =
        {
            "java.", "javax.", "jdk.", "sun.", "android.", "androidx.", "com.android.", "dalvik.", "libcore.", "kotlin.", "kotlinx.",
        };

        public static string GetSubject(string stack)
        {
            string exception = null;
            string frame = null;

            foreach (var raw in stack.Split('\n'))
            {
                var line = raw.Trim();

                if (line.StartsWith(CausedBy, StringComparison.Ordinal))
                {
                    exception = GetExceptionName(line.Substring(CausedBy.Length));
                    frame = null;
                }
                else if (exception == null && line.Length > 0 && !line.StartsWith("thread ", StringComparison.Ordinal))
                {
                    exception = GetExceptionName(line);
                }
                else if (frame == null && line.StartsWith("at ", StringComparison.Ordinal) && !IsPlatform(line.Substring(3)))
                {
                    var end = line.IndexOf('(');
                    frame = end > 3 ? line.Substring(3, end - 3) : line.Substring(3);
                }
            }

            if (exception == null)
                return null;

            return frame == null ? exception : exception + " | " + frame;
        }

        private static string GetExceptionName(string line)
        {
            var end = line.IndexOf(':');
            return end > 0 ? line.Substring(0, end) : line;
        }

        private static bool IsPlatform(string frame) =>
            Array.Exists(PlatformPrefixes, prefix => frame.StartsWith(prefix, StringComparison.Ordinal));
    }
}
