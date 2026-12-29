using System;
using UnityEngine;

namespace CrashReporting
{
    public sealed class CrashReporterOptions
    {
        public ICrashReportSink Sink { get; set; }

        /// <summary>Longest <see cref="CrashReport.Details"/>, for sinks with a message limit.</summary>
        public int MaxDetailsLength { get; set; } = 8000;

        /// <summary>Characters a line break takes in the sink's message, counted in <see cref="MaxDetailsLength"/>.</summary>
        public int LineBreakLength { get; set; } = 1;

        /// <summary>Different C# errors reported per launch.</summary>
        public int MaxErrorsPerLaunch { get; set; } = 10;

        /// <summary>
        /// How many of <see cref="MaxErrorsPerLaunch"/> may be logged errors (Debug.LogError), so that they can't use up
        /// the limit before an exception happens.
        /// </summary>
        public int MaxLoggedErrorsPerLaunch { get; set; } = 5;

        /// <summary>
        /// Return false to leave out a logged error or exception (message, type). May be called off the main thread.
        /// </summary>
        public Func<string, LogType, bool> ShouldReportError { get; set; }

        /// <summary>Stack frames starting with these don't name an error: the first other frame does.</summary>
        public string[] IgnoredFramePrefixes { get; set; } = { "UnityEngine.", "System.", "Cysharp." };

        /// <summary>
        /// Where the platform doesn't say why the app closed, report a close on screen as
        /// <see cref="CrashReportKind.UnexpectedClose"/>. Off in the editor, where stopping play mode looks like one.
        /// </summary>
        public bool DetectUnexpectedClose { get; set; } = !Application.isEditor;

        /// <summary>Folder for the session log and unsent reports. Null: private storage of the app.</summary>
        public string Directory { get; set; }
    }
}
