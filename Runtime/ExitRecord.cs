using System.Collections.Generic;
using System.Globalization;

namespace CrashReporting
{
    /// <summary>Android's reasons in <c>ApplicationExitInfo</c>.</summary>
    internal enum ExitReason
    {
        Unknown = 0,
        ExitSelf = 1,
        Signaled = 2,
        LowMemory = 3,
        Crash = 4,
        CrashNative = 5,
        NotResponding = 6,
        InitializationFailure = 7,
        PermissionChange = 8,
        ExcessiveResourceUsage = 9,
        UserRequested = 10,
        UserStopped = 11,
        DependencyDied = 12,
        Other = 13,
        Freezer = 14,
        PackageStateChange = 15,
        PackageUpdated = 16,
    }

    /// <summary>How one process of the app ended, as <c>CrashExitReader.java</c> wrote it down.</summary>
    internal sealed class ExitRecord
    {
        private const int ImportanceForeground = 100;

        public int ProcessId { get; set; }
        public ExitReason Reason { get; set; }

        /// <summary>The exit code, or the signal for <see cref="ExitReason.Signaled"/>.</summary>
        public int Status { get; set; }

        public int Importance { get; set; }
        public long Time { get; set; }
        public long MemoryKilobytes { get; set; }
        public string TraceFile { get; set; }
        public string Description { get; set; }

        public bool WasForeground => Importance > 0 && Importance <= ImportanceForeground;

        public static List<ExitRecord> ParseAll(IEnumerable<string> lines)
        {
            var records = new List<ExitRecord>();

            foreach (var line in lines)
            {
                var fields = line.Split('\t');

                if (fields.Length < 8 || !TryParse(fields[0], out var processId) || !TryParse(fields[1], out var reason) ||
                    !TryParse(fields[2], out var status) || !TryParse(fields[3], out var importance) ||
                    !TryParse(fields[4], out var time) || !TryParse(fields[5], out var memory))
                    continue;

                records.Add(new ExitRecord
                {
                    ProcessId = (int)processId,
                    Reason = (ExitReason)reason,
                    Status = (int)status,
                    Importance = (int)importance,
                    Time = time,
                    MemoryKilobytes = memory,
                    TraceFile = fields[6],
                    Description = SessionRecord.Decode(fields[7]),
                });
            }

            return records;
        }

        private static bool TryParse(string text, out long value) =>
            long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }
}
