using System;
using System.IO;
using System.Text;

namespace CrashReporting
{
    /// <summary>
    /// Writes the running session to disk as it happens. Every line goes to the system at once, which keeps it when the
    /// process dies (only a power loss can drop it). Thread-safe. When the disk fails it goes on in memory.
    /// </summary>
    internal sealed class SessionLog : IDisposable
    {
        private const string FileName = "session.log";
        private const string RewriteFileName = "session.tmp";
        private const string PreviousFileName = "previous.log";
        private const int MaxTextLength = 300;

        private readonly object _lock = new();
        private readonly SessionRecord _record = new();
        private readonly string _path;
        private readonly string _rewritePath;
        private readonly long _maxFileSize;

        private FileStream _stream;
        private volatile int _version;

        private SessionLog(string directory, long maxFileSize)
        {
            _path = Path.Combine(directory, FileName);
            _rewritePath = Path.Combine(directory, RewriteFileName);
            _maxFileSize = maxFileSize;
        }

        /// <summary>Goes up with every line, so a reader knows when to look again.</summary>
        public int Version => _version;

        /// <summary>Puts the last session's file aside (<see cref="ReadPrevious"/>) and starts a new one.</summary>
        public static SessionLog Start(string directory, int processId, long time, long maxFileSize = 64 * 1024)
        {
            var log = new SessionLog(directory, maxFileSize);

            try
            {
                System.IO.Directory.CreateDirectory(directory);
                var last = File.Exists(log._path) ? log._path : log._rewritePath;

                if (File.Exists(last))
                {
                    var previous = Path.Combine(directory, PreviousFileName);
                    File.Delete(previous);
                    File.Move(last, previous);
                }

                log.Open(FileMode.Create);
            }
            catch (Exception exception) when (IsDiskError(exception))
            {
                log._stream = null;
            }

            log.Write(SessionRecord.StartLine(time, processId));
            return log;
        }

        /// <summary>The last session, or null. Safe off the main thread.</summary>
        public static SessionRecord ReadPrevious(string directory)
        {
            try
            {
                var path = Path.Combine(directory, PreviousFileName);
                return File.Exists(path) ? SessionRecord.Parse(File.ReadLines(path)) : null;
            }
            catch (Exception exception) when (IsDiskError(exception))
            {
                return null;
            }
        }

        /// <summary>The newest session in the folder, also while it is being written. Null if there is none.</summary>
        public static SessionRecord ReadLatest(string directory)
        {
            try
            {
                var path = Path.Combine(directory, FileName);

                if (!File.Exists(path))
                    return null;

                using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                return SessionRecord.Parse(reader.ReadToEnd().Split('\n'));
            }
            catch (Exception exception) when (IsDiskError(exception))
            {
                return null;
            }
        }

        public static void DeletePrevious(string directory)
        {
            try
            {
                File.Delete(Path.Combine(directory, PreviousFileName));
            }
            catch (Exception exception) when (IsDiskError(exception))
            {
                // Overwritten on the next start
            }
        }

        public void AddEvent(long time, string category, string text) =>
            Write(SessionRecord.Event(time, category, Limit(text)));

        public void HideText(long time, string text) => Write(SessionRecord.HiddenText(time, text));

        public void Quit(long time) => Write(SessionRecord.Quit(time));

        public void SetContext(long time, string key, string value)
        {
            lock (_lock)
            {
                value = Limit(value);

                if ((_record.GetContext(key) ?? string.Empty) != value)
                    Write(SessionRecord.ContextChange(time, key, value));
            }
        }

        public void SetForeground(long time, bool value)
        {
            lock (_lock)
            {
                if (_record.IsForeground != value)
                    Write(SessionRecord.Foreground(time, value));
            }
        }

        /// <summary>What the last session knew and this one doesn't yet: who the player is, and their hidden texts.</summary>
        public void InheritPlayer(long time, SessionRecord previous)
        {
            lock (_lock)
            {
                var user = previous.GetContext(SessionRecord.UserKey);

                if (_record.GetContext(SessionRecord.UserKey) == null && user != null)
                    Write(SessionRecord.ContextChange(time, SessionRecord.UserKey, user));

                foreach (var text in previous.HiddenTexts)
                    Write(SessionRecord.HiddenText(time, text));
            }
        }

        /// <summary>A copy of the session so far.</summary>
        public SessionRecord Snapshot()
        {
            lock (_lock)
                return SessionRecord.Parse(_record.ToLines());
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _stream?.Dispose();
                _stream = null;
            }
        }

        private void Write(string line)
        {
            lock (_lock)
            {
                _record.Apply(line);
                _version++;

                if (_stream == null)
                    return;

                try
                {
                    Append(line);

                    if (_stream.Length > _maxFileSize)
                        Rewrite();
                }
                catch (Exception exception) when (IsDiskError(exception))
                {
                    _stream?.Dispose();
                    _stream = null;
                }
            }
        }

        private void Append(string line)
        {
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            _stream.Write(bytes, 0, bytes.Length);
            _stream.Flush();
        }

        // Keeps the file small: writes only what still counts, next to the old file until it is complete
        private void Rewrite()
        {
            File.WriteAllLines(_rewritePath, _record.ToLines());
            _stream.Dispose();
            File.Delete(_path);
            File.Move(_rewritePath, _path);
            Open(FileMode.Append);
        }

        private void Open(FileMode mode)
        {
            _stream = new FileStream(_path, mode, FileAccess.Write, FileShare.Read);
        }

        private static string Limit(string text)
        {
            if (text == null)
                return string.Empty;

            return text.Length <= MaxTextLength ? text : text.Substring(0, MaxTextLength);
        }

        internal static bool IsDiskError(Exception exception) =>
            exception is IOException || exception is UnauthorizedAccessException || exception is ObjectDisposedException;
    }
}
