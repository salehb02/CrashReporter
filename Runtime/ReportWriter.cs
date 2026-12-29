using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace CrashReporting
{
    /// <summary>Turns what is known about a problem into a <see cref="CrashReport"/>: redacted, and short enough to send.</summary>
    internal static class ReportWriter
    {
        /// <summary>The context entry with the app's version, part of every title.</summary>
        public const string AppKey = "app";

        private const string Separator = " | ";
        private const int MaxNativeFrames = 40;
        private const int MaxReasonLength = 1000;
        private const int MaxTitleTextLength = 80;

        // How much of the report the stack may take; the last events get what is left
        private const float MaxStackShare = 0.6f;

        private static readonly Regex Id = new(@"[0-9a-fA-F]{8}-[0-9a-fA-F-]{27}", RegexOptions.CultureInvariant);
        private static readonly Regex Number = new(@"\d+", RegexOptions.CultureInvariant);

        public static CrashReport WriteCrash(DetectedCrash crash, NativeTrace native, string freeze, int maxLength, int lineBreakLength = 1)
        {
            var hidden = crash.Session?.HiddenTexts;
            var exit = crash.Exit;
            var title = new List<string>();
            var reason = new StringBuilder();
            var stack = string.Empty;

            switch (crash.Kind)
            {
                case CrashReportKind.NativeCrash:
                    title.Add("CRASH native");

                    if (native != null)
                    {
                        title.Add(native.Signal ?? "?");

                        if (native.TopFrame is { } top)
                            title.Add($"{top.Library}+0x{top.Offset:x} ({native.Architecture})");

                        AppendNativeReason(reason, native);
                        stack = WriteNativeStack(native);
                    }
                    else if (exit != null)
                    {
                        title.Add("signal " + exit.Status.ToString(CultureInfo.InvariantCulture));
                        reason.Append("the phone kept no native stack");
                    }

                    break;
                case CrashReportKind.JavaCrash:
                    title.Add("CRASH java");
                    title.Add(crash.JavaStack != null ? JavaTrace.GetSubject(crash.JavaStack) ?? "?" : "no stack");
                    stack = crash.JavaStack ?? string.Empty;
                    break;
                case CrashReportKind.Freeze:
                    title.Add("FREEZE");
                    title.Add(GetFreezeCause(exit?.Description));
                    stack = freeze ?? string.Empty;
                    break;
                case CrashReportKind.LowMemory:
                    title.Add("LOW MEMORY");
                    break;
                case CrashReportKind.UnexpectedClose:
                    title.Add(exit != null ? $"CLOSED itself, code {exit.Status.ToString(CultureInfo.InvariantCulture)}" : "CLOSED unexpectedly");
                    break;
                default:
                    title.Add($"KILLED by the system, {exit?.Reason} {exit?.Status.ToString(CultureInfo.InvariantCulture)}");
                    break;
            }

            if (exit != null)
            {
                AppendPart(reason, exit.Description);

                if (exit.MemoryKilobytes > 0)
                    AppendPart(reason, $"memory {(exit.MemoryKilobytes / 1024).ToString(CultureInfo.InvariantCulture)} MB");
            }

            return Write(crash.Kind, title, reason.ToString(), stack, crash.Session, crash.Time, crash.WasVisible, hidden, maxLength, lineBreakLength);
        }

        public static CrashReport WriteError(LogType type, string message, string stack, SessionRecord session, long time,
            string[] ignoredFramePrefixes, int maxLength, int lineBreakLength = 1)
        {
            message = Redactor.Redact(message, session.HiddenTexts);
            var firstLine = message.Split('\n')[0];
            var title = new List<string>();

            if (type == LogType.Exception)
            {
                var end = firstLine.IndexOf(':');
                title.Add("ERROR " + (end > 0 ? firstLine.Substring(0, end) : firstLine).Trim());
            }
            else
            {
                // Without ids and numbers, so the same message counts as the same error
                title.Add("ERROR logged");
                title.Add(Cut(Number.Replace(Id.Replace(firstLine, "#"), "#"), MaxTitleTextLength));
            }

            var frame = GetTopFrame(stack, ignoredFramePrefixes);

            if (frame != null)
                title.Add(frame);

            return Write(CrashReportKind.Error, title, message, stack ?? string.Empty, session, time, session.IsForeground, session.HiddenTexts, maxLength, lineBreakLength);
        }

        public static CrashReport WriteProblem(string text, SessionRecord session, long time, int maxLength, int lineBreakLength = 1)
        {
            var reason = string.IsNullOrWhiteSpace(text) ? "(no text)" : text.Trim();
            return Write(CrashReportKind.Problem, new List<string> { "PROBLEM reported by a player" }, reason, string.Empty, session, time, true, session.HiddenTexts, maxLength, lineBreakLength);
        }

        private static CrashReport Write(CrashReportKind kind, List<string> titleParts, string reason, string stack,
            SessionRecord session, long time, bool wasVisible, IReadOnlyList<string> hidden, int maxLength, int lineBreakLength)
        {
            titleParts.Add(session?.GetContext(AppKey) ?? "version unknown");
            var title = Redactor.Redact(string.Join(Separator, titleParts), hidden);
            var details = new StringBuilder("REPORT ").Append(title);

            details.Append("\nwhen: ").Append(DateTimeOffset.FromUnixTimeMilliseconds(time).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(" UTC");

            if (session != null)
                details.Append(", ").Append(FormatSeconds(time - session.StartedAt)).Append(" after start");

            details.Append(wasVisible ? ", on screen" : ", in the background");

            if (session == null)
                details.Append("\nno session: it closed before the game started, or in a background process");
            else if (session.EndedCleanly)
                details.Append(", while quitting");

            if (session != null)
            {
                foreach (var pair in session.Context.Where(pair => pair.Key != AppKey))
                    details.Append('\n').Append(pair.Key).Append(": ").Append(Redactor.Redact(pair.Value, hidden));
            }

            if (!string.IsNullOrEmpty(reason))
                details.Append("\nreason: ").Append(Cut(Redactor.Redact(reason, hidden), MaxReasonLength));

            if (!string.IsNullOrEmpty(stack))
                details.Append("\nstack:\n").Append(Cut(Redactor.Redact(stack.TrimEnd(), hidden), (int)(maxLength * MaxStackShare)));

            AppendEvents(details, session, time, hidden, maxLength, lineBreakLength);
            return new CrashReport(kind, title, Cut(details.ToString(), maxLength), wasVisible);
        }

        // As many of the last events as fit, in the order they happened
        private static void AppendEvents(StringBuilder details, SessionRecord session, long time, IReadOnlyList<string> hidden, int maxLength, int lineBreakLength)
        {
            const string HEADER = "\nlast events (seconds before):";

            if (session == null || session.Events.Count == 0)
                return;

            var extraPerLine = lineBreakLength - 1;
            var lineBreaks = details.ToString().Count(character => character == '\n') + 1; // and the header's
            var room = maxLength - details.Length - HEADER.Length - lineBreaks * extraPerLine;
            var lines = new List<string>();

            foreach (var item in session.Events.Reverse())
            {
                var line = $"\n-{FormatSeconds(Math.Max(0, time - item.Time))} {item.Category}: {Redactor.Redact(item.Text, hidden)}";
                room -= line.Length + extraPerLine;

                if (room < 0)
                    break;

                lines.Add(line);
            }

            if (lines.Count == 0)
                return;

            lines.Reverse();
            details.Append(HEADER);

            foreach (var line in lines)
                details.Append(line);
        }

        private static void AppendNativeReason(StringBuilder reason, NativeTrace native)
        {
            AppendPart(reason, native.Signal);
            AppendPart(reason, native.SignalCode);

            if (native.FaultAddress.HasValue)
                AppendPart(reason, "address 0x" + native.FaultAddress.Value.ToString("x", CultureInfo.InvariantCulture));

            if (native.ThreadName != null)
                AppendPart(reason, "thread " + native.ThreadName);

            AppendPart(reason, native.AbortMessage);

            foreach (var cause in native.Causes)
                AppendPart(reason, cause);
        }

        private static string WriteNativeStack(NativeTrace native)
        {
            var stack = new StringBuilder();
            var buildIds = new List<string>();

            for (var i = 0; i < native.Frames.Count && i < MaxNativeFrames; i++)
            {
                var frame = native.Frames[i];
                stack.Append('#').Append(i).Append(' ').Append(frame.Library).Append("+0x").Append(frame.Offset.ToString("x", CultureInfo.InvariantCulture));

                if (!string.IsNullOrEmpty(frame.Function))
                    stack.Append(' ').Append(frame.Function).Append('+').Append(frame.FunctionOffset.ToString(CultureInfo.InvariantCulture));

                stack.Append('\n');

                if (!frame.IsSystem && !string.IsNullOrEmpty(frame.BuildId))
                {
                    var id = frame.Library + "=" + frame.BuildId;

                    if (!buildIds.Contains(id))
                        buildIds.Add(id);
                }
            }

            // First: a long stack is cut at its end, and without these it can't be matched to a symbols file
            return buildIds.Count == 0 ? stack.ToString() : "build ids: " + string.Join(", ", buildIds) + "\n" + stack;
        }

        // "user request after error: Input dispatching timed out (com.x/… is not responding. Waited 5000ms…)": the
        // part in brackets differs each time
        private static string GetFreezeCause(string description)
        {
            if (string.IsNullOrWhiteSpace(description))
                return "no reason given";

            const string PREFIX = "user request after error: ";

            if (description.StartsWith(PREFIX, StringComparison.OrdinalIgnoreCase))
                description = description.Substring(PREFIX.Length);

            var end = description.IndexOf('(');
            return Cut(Number.Replace(end > 0 ? description.Substring(0, end) : description, "#").Trim(), MaxTitleTextLength);
        }

        /// <summary>"Shop.Buy" from "Shop.Buy (System.String sku) (at …)" or "Shop:Buy(String)".</summary>
        internal static string GetTopFrame(string stack, string[] ignoredPrefixes)
        {
            if (string.IsNullOrEmpty(stack))
                return null;

            foreach (var raw in stack.Split('\n'))
            {
                var line = raw.Trim();

                if (line.StartsWith("at ", StringComparison.Ordinal))
                    line = line.Substring(3);

                var end = line.IndexOf('(');

                if (end <= 0 || line.StartsWith("---", StringComparison.Ordinal))
                    continue;

                var name = line.Substring(0, end).Trim().Replace(':', '.');

                if (!Array.Exists(ignoredPrefixes, prefix => name.StartsWith(prefix, StringComparison.Ordinal)))
                    return name;
            }

            return null;
        }

        private static void AppendPart(StringBuilder text, string part)
        {
            if (string.IsNullOrWhiteSpace(part))
                return;

            if (text.Length > 0)
                text.Append(", ");

            text.Append(part.Trim());
        }

        private static string FormatSeconds(long milliseconds)
        {
            var seconds = milliseconds / 1000f;
            return seconds.ToString(Math.Abs(seconds) < 100 ? "0.0" : "0", CultureInfo.InvariantCulture) + "s";
        }

        private static string Cut(string text, int length) => text.Length <= length ? text : text.Substring(0, Math.Max(0, length - 3)) + "...";
    }
}
