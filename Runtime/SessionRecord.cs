using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CrashReporting
{
    internal readonly struct SessionEvent
    {
        public SessionEvent(long time, string category, string text)
        {
            Time = time;
            Category = category;
            Text = text;
        }

        public long Time { get; }
        public string Category { get; }
        public string Text { get; }
    }

    /// <summary>
    /// What is known about one run of the app: its context and last events. Written to disk line by line while the app
    /// runs (<see cref="SessionLog"/>) and read back on the next start, so a crash can't lose it.
    /// </summary>
    internal sealed class SessionRecord
    {
        public const int MaxEvents = 120;
        public const string UserKey = "user";

        private const char Start = 'S';
        private const char ContextLine = 'C';
        private const char HiddenLine = 'H';
        private const char EventLine = 'E';
        private const char ForegroundLine = 'F';
        private const char QuitLine = 'Q';

        private readonly List<KeyValuePair<string, string>> _context = new();
        private readonly List<string> _hiddenTexts = new();
        private readonly Queue<SessionEvent> _events = new();

        public int ProcessId { get; private set; }
        public long StartedAt { get; private set; }

        /// <summary>Time of the last line, so the latest moment the app is known to have run.</summary>
        public long LastWriteAt { get; private set; }

        public bool IsForeground { get; private set; } = true;
        public bool EndedCleanly { get; private set; }

        /// <summary>In the order the keys were first set.</summary>
        public IReadOnlyList<KeyValuePair<string, string>> Context => _context;

        /// <summary>Texts that must not leave the device (names).</summary>
        public IReadOnlyList<string> HiddenTexts => _hiddenTexts;

        public IReadOnlyCollection<SessionEvent> Events => _events;

        public string GetContext(string key)
        {
            var index = _context.FindIndex(pair => pair.Key == key);
            return index >= 0 ? _context[index].Value : null;
        }

        public static string StartLine(long time, int processId) =>
            Encode(Start, time, processId.ToString(CultureInfo.InvariantCulture));

        public static string ContextChange(long time, string key, string value) => Encode(ContextLine, time, key, value ?? string.Empty);
        public static string HiddenText(long time, string text) => Encode(HiddenLine, time, text);
        public static string Event(long time, string category, string text) => Encode(EventLine, time, category, text);
        public static string Foreground(long time, bool value) => Encode(ForegroundLine, time, value ? "1" : "0");
        public static string Quit(long time) => Encode(QuitLine, time);

        public static SessionRecord Parse(IEnumerable<string> lines)
        {
            var record = new SessionRecord();

            foreach (var line in lines)
                record.Apply(line);

            // Without its first line there is no telling when or as which process it ran
            return record.StartedAt > 0 ? record : null;
        }

        /// <summary>Applies one line. Unreadable ones are skipped: a crash can cut the last one short.</summary>
        public void Apply(string line)
        {
            if (string.IsNullOrEmpty(line))
                return;

            var fields = line.Split('\t');

            if (fields.Length < 2 || fields[0].Length != 1 ||
                !long.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var time))
                return;

            switch (fields[0][0])
            {
                case Start when fields.Length >= 3 && int.TryParse(fields[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var processId):
                    ProcessId = processId;
                    StartedAt = time;
                    break;
                case ContextLine when fields.Length >= 4:
                    SetContext(Decode(fields[2]), Decode(fields[3]));
                    break;
                case HiddenLine when fields.Length >= 3:
                    AddHiddenText(Decode(fields[2]));
                    break;
                case EventLine when fields.Length >= 4:
                    _events.Enqueue(new SessionEvent(time, Decode(fields[2]), Decode(fields[3])));

                    while (_events.Count > MaxEvents)
                        _events.Dequeue();

                    break;
                case ForegroundLine when fields.Length >= 3:
                    IsForeground = fields[2] == "1";
                    break;
                case QuitLine:
                    EndedCleanly = true;
                    break;
                default:
                    return;
            }

            LastWriteAt = Math.Max(LastWriteAt, time);
        }

        /// <summary>The lines that recreate this record, without the events and values that were replaced since.</summary>
        public List<string> ToLines()
        {
            var lines = new List<string> { StartLine(StartedAt, ProcessId) };

            foreach (var pair in _context)
                lines.Add(ContextChange(StartedAt, pair.Key, pair.Value));

            foreach (var text in _hiddenTexts)
                lines.Add(HiddenText(StartedAt, text));

            foreach (var item in _events)
                lines.Add(Event(item.Time, item.Category, item.Text));

            lines.Add(Foreground(LastWriteAt, IsForeground));

            if (EndedCleanly)
                lines.Add(Quit(LastWriteAt));

            return lines;
        }

        private void SetContext(string key, string value)
        {
            var index = _context.FindIndex(pair => pair.Key == key);

            if (string.IsNullOrEmpty(value))
            {
                if (index >= 0)
                    _context.RemoveAt(index);

                return;
            }

            var entry = new KeyValuePair<string, string>(key, value);

            if (index >= 0)
                _context[index] = entry;
            else
                _context.Add(entry);
        }

        private void AddHiddenText(string text)
        {
            if (!string.IsNullOrEmpty(text) && !_hiddenTexts.Contains(text))
                _hiddenTexts.Add(text);
        }

        private static string Encode(char type, long time, params string[] fields)
        {
            var line = new StringBuilder();
            line.Append(type).Append('\t').Append(time.ToString(CultureInfo.InvariantCulture));

            foreach (var field in fields)
            {
                line.Append('\t');

                foreach (var character in field ?? string.Empty)
                {
                    switch (character)
                    {
                        case '\\':
                            line.Append("\\\\");
                            break;
                        case '\t':
                            line.Append("\\t");
                            break;
                        case '\n':
                            line.Append("\\n");
                            break;
                        case '\r':
                            break;
                        default:
                            line.Append(character);
                            break;
                    }
                }
            }

            return line.ToString();
        }

        internal static string Decode(string field)
        {
            if (field.IndexOf('\\') < 0)
                return field;

            var text = new StringBuilder(field.Length);

            for (var i = 0; i < field.Length; i++)
            {
                if (field[i] != '\\' || i + 1 >= field.Length)
                {
                    text.Append(field[i]);
                    continue;
                }

                i++;
                text.Append(field[i] == 'n' ? '\n' : field[i] == 't' ? '\t' : field[i]);
            }

            return text.ToString();
        }
    }
}
