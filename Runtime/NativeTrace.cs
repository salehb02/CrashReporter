using System;
using System.Collections.Generic;
using System.Text;

namespace CrashReporting
{
    internal readonly struct NativeFrame
    {
        public NativeFrame(string file, ulong offset, string function, ulong functionOffset, string buildId)
        {
            File = file ?? string.Empty;
            Offset = offset;
            Function = function;
            FunctionOffset = functionOffset;
            BuildId = buildId;
        }

        public string File { get; }

        /// <summary>Address inside the library: what addr2line takes with the build's symbols file.</summary>
        public ulong Offset { get; }

        public string Function { get; }
        public ulong FunctionOffset { get; }
        public string BuildId { get; }

        /// <summary>"libunity.so" from "/data/app/x/base.apk!libunity.so" or "/data/app/x/lib/arm64/libunity.so".</summary>
        public string Library
        {
            get
            {
                var start = Math.Max(File.LastIndexOf('/'), File.LastIndexOf('!')) + 1;
                return start < File.Length ? File.Substring(start) : "?";
            }
        }

        /// <summary>The C library and the Java runtime, where crashes surface but rarely start.</summary>
        public bool IsSystem => File.StartsWith("/apex/", StringComparison.Ordinal) || File.StartsWith("[", StringComparison.Ordinal) ||
                                Library == "libc.so" || Library == "libart.so" || Library == "libc++_shared.so";
    }

    /// <summary>
    /// The part of Android's native crash file that a report needs. Android 12+ keeps it as a protobuf
    /// (system/core/debuggerd/proto/tombstone.proto); it also holds memory and logs, which are never read here.
    /// </summary>
    internal sealed class NativeTrace
    {
        private static readonly string[] Architectures = { "arm32", "arm64", "x86", "x86_64", "riscv64" };

        private readonly List<string> _causes = new();
        private readonly List<NativeFrame> _frames = new();

        public string Architecture { get; private set; } = Architectures[0];
        public string Signal { get; private set; }
        public string SignalCode { get; private set; }
        public ulong? FaultAddress { get; private set; }
        public string AbortMessage { get; private set; }
        public string ThreadName { get; private set; }
        public IReadOnlyList<string> Causes => _causes;
        public IReadOnlyList<NativeFrame> Frames => _frames;

        /// <summary>The first frame outside the system's own libraries, else the first one.</summary>
        public NativeFrame? TopFrame
        {
            get
            {
                foreach (var frame in _frames)
                {
                    if (!frame.IsSystem)
                        return frame;
                }

                return _frames.Count > 0 ? _frames[0] : (NativeFrame?)null;
            }
        }

        /// <returns>Null if this isn't a native crash file. One that was cut short gives what it has.</returns>
        public static NativeTrace Parse(byte[] data)
        {
            var trace = new NativeTrace();
            var threads = new Dictionary<ulong, ProtoReader>();
            ulong crashedThread = 0;

            var reader = new ProtoReader(data, 0, data.Length);

            while (reader.Next())
            {
                switch (reader.Field)
                {
                    case 1:
                        trace.Architecture = reader.Number < (ulong)Architectures.Length ? Architectures[reader.Number] : "?";
                        break;
                    case 6:
                        crashedThread = reader.Number;
                        break;
                    case 10:
                        trace.ReadSignal(reader.Message);
                        break;
                    case 14:
                        trace.AbortMessage = reader.Text;
                        break;
                    case 15:
                        trace.ReadCause(reader.Message);
                        break;
                    case 16:
                        ReadThreadEntry(reader.Message, threads);
                        break;
                }
            }

            if (threads.TryGetValue(crashedThread, out var thread))
                trace.ReadThread(thread);

            return trace.Signal != null || trace._frames.Count > 0 ? trace : null;
        }

        private void ReadSignal(ProtoReader reader)
        {
            ulong address = 0;
            var hasAddress = false;

            while (reader.Next())
            {
                switch (reader.Field)
                {
                    case 1 when Signal == null:
                        Signal = "signal " + reader.Number;
                        break;
                    case 2:
                        Signal = reader.Text;
                        break;
                    case 4:
                        SignalCode = reader.Text;
                        break;
                    case 8:
                        hasAddress = reader.Number != 0;
                        break;
                    case 9:
                        address = reader.Number;
                        break;
                }
            }

            FaultAddress = hasAddress ? address : (ulong?)null;
        }

        private void ReadCause(ProtoReader reader)
        {
            while (reader.Next())
            {
                if (reader.Field == 1)
                    _causes.Add(reader.Text);
            }
        }

        private static void ReadThreadEntry(ProtoReader reader, Dictionary<ulong, ProtoReader> threads)
        {
            ulong id = 0;
            ProtoReader? thread = null;

            while (reader.Next())
            {
                if (reader.Field == 1)
                    id = reader.Number;
                else if (reader.Field == 2)
                    thread = reader.Message;
            }

            if (thread.HasValue)
                threads[id] = thread.Value;
        }

        private void ReadThread(ProtoReader reader)
        {
            while (reader.Next())
            {
                if (reader.Field == 2)
                    ThreadName = reader.Text;
                else if (reader.Field == 4)
                    _frames.Add(ReadFrame(reader.Message));
            }
        }

        private static NativeFrame ReadFrame(ProtoReader reader)
        {
            ulong offset = 0, functionOffset = 0;
            string function = null, file = null, buildId = null;

            while (reader.Next())
            {
                switch (reader.Field)
                {
                    case 1:
                        offset = reader.Number;
                        break;
                    case 4:
                        function = reader.Text;
                        break;
                    case 5:
                        functionOffset = reader.Number;
                        break;
                    case 6:
                        file = reader.Text;
                        break;
                    case 8:
                        buildId = reader.Text;
                        break;
                }
            }

            return new NativeFrame(file, offset, function, functionOffset, buildId);
        }

        /// <summary>Walks the fields of one protobuf message. Stops quietly at the end of cut-off data.</summary>
        private struct ProtoReader
        {
            private readonly byte[] _data;
            private readonly int _end;

            private int _position;
            private int _start;
            private int _length;

            public ProtoReader(byte[] data, int start, int end)
            {
                _data = data;
                _position = start;
                _end = end;
                _start = 0;
                _length = 0;
                Field = 0;
                Number = 0;
            }

            public int Field { get; private set; }

            /// <summary>The value of a number field.</summary>
            public ulong Number { get; private set; }

            /// <summary>The value of a text field.</summary>
            public string Text => Encoding.UTF8.GetString(_data, _start, _length);

            /// <summary>The value of a message field.</summary>
            public ProtoReader Message => new(_data, _start, _start + _length);

            public bool Next()
            {
                if (!TryReadNumber(out var key))
                    return false;

                Field = (int)(key >> 3);
                Number = 0;
                _length = 0;

                switch (key & 7)
                {
                    case 0:
                        if (!TryReadNumber(out var number))
                            return false;

                        Number = number;
                        return true;
                    case 1:
                        return Skip(8);
                    case 2:
                        if (!TryReadNumber(out var length))
                            return false;

                        _start = _position;
                        _length = (int)Math.Min(length, (ulong)(_end - _position));
                        _position += _length;
                        return true;
                    case 5:
                        return Skip(4);
                    default:
                        return false;
                }
            }

            private bool Skip(int count)
            {
                if (_end - _position < count)
                    return false;

                _position += count;
                return true;
            }

            private bool TryReadNumber(out ulong value)
            {
                value = 0;

                for (var shift = 0; shift < 64 && _position < _end; shift += 7)
                {
                    var part = _data[_position++];
                    value |= (ulong)(part & 0x7F) << shift;

                    if ((part & 0x80) == 0)
                        return true;
                }

                return false;
            }
        }
    }
}
