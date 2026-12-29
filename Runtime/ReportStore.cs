using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace CrashReporting
{
    /// <summary>Reports waiting to be sent, one file each, so they survive a crash or a start without a sink. Thread-safe.</summary>
    internal sealed class ReportStore
    {
        public const int MaxReports = 5;

        private const string Extension = ".report";

        private readonly object _lock = new();
        private readonly string _directory;

        private int _nextNumber;
        private volatile bool _hasReports;

        public ReportStore(string directory)
        {
            _directory = Path.Combine(directory, "pending");
        }

        /// <summary>Cheap enough for every frame. False until <see cref="Load"/> or <see cref="Add"/> found one.</summary>
        public bool HasReports => _hasReports;

        /// <summary>Looks for reports from earlier runs.</summary>
        public void Load()
        {
            lock (_lock)
                _hasReports = GetFiles().Count > 0;
        }

        /// <summary>Keeps the newest <see cref="MaxReports"/>.</summary>
        public void Add(CrashReport report, long time)
        {
            lock (_lock)
            {
                try
                {
                    System.IO.Directory.CreateDirectory(_directory);
                    var name = time.ToString("D15", CultureInfo.InvariantCulture) + "-" + (_nextNumber++).ToString("D3", CultureInfo.InvariantCulture);

                    File.WriteAllLines(Path.Combine(_directory, name + Extension), new[]
                    {
                        report.Kind.ToString(),
                        report.WasVisible ? "1" : "0",
                        report.Title.Replace('\n', ' '),
                        report.Details,
                    });

                    var files = GetFiles();

                    foreach (var old in files.Take(files.Count - MaxReports))
                        File.Delete(old);

                    _hasReports = true;
                }
                catch (Exception exception) when (SessionLog.IsDiskError(exception))
                {
                    // No room for it: nothing else to do
                }
            }
        }

        /// <summary>
        /// Takes all of them, oldest first. They are deleted before the caller sends them: if sending one crashed the app,
        /// keeping it would crash every start.
        /// </summary>
        public List<CrashReport> TakeAll()
        {
            var reports = new List<CrashReport>();

            lock (_lock)
            {
                foreach (var file in GetFiles())
                {
                    try
                    {
                        var parts = File.ReadAllText(file).Replace("\r", string.Empty).Split(new[] { '\n' }, 4);
                        File.Delete(file);

                        if (parts.Length == 4 && Enum.TryParse(parts[0], out CrashReportKind kind))
                            reports.Add(new CrashReport(kind, parts[2], parts[3].TrimEnd('\n'), parts[1] == "1"));
                    }
                    catch (Exception exception) when (SessionLog.IsDiskError(exception))
                    {
                        // Tried again on the next start
                    }
                }

                _hasReports = false;
            }

            return reports;
        }

        private List<string> GetFiles()
        {
            try
            {
                if (!System.IO.Directory.Exists(_directory))
                    return new List<string>();

                return System.IO.Directory.GetFiles(_directory, "*" + Extension).OrderBy(Path.GetFileName, StringComparer.Ordinal).ToList();
            }
            catch (Exception exception) when (SessionLog.IsDiskError(exception))
            {
                return new List<string>();
            }
        }
    }
}
