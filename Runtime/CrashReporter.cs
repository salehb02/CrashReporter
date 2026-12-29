using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;

namespace CrashReporting
{
    /// <summary>
    /// Reports crashes, freezes, C# errors and problems the player describes, with what happened just before.
    /// <code>
    /// CrashReporter.Start(new CrashReporterOptions { Sink = new MySink() });   // once, before the first scene
    /// CrashReporter.SetUser(userId);
    /// CrashReporter.SetContext("match", matchId);                              // null removes it
    /// CrashReporter.AddEvent("shop", "opened");
    /// CrashReporter.ReportProblem(text);
    /// </code>
    /// A crash is found and sent on the next start. Everything but <see cref="Start"/> and <see cref="ReportProblem"/> is
    /// safe on any thread, and does nothing before <see cref="Start"/>.
    /// </summary>
    public static class CrashReporter
    {
        private const string LogPrefix = "[CrashReporter] ";
        private const string HandledFileName = "handled.txt";
        private const int MaxProblemsPerLaunch = 5;
        private const int MaxProblemLength = 1000;
        private const int MaxKnownErrors = 200;
        private const float MaxExitReadSeconds = 20;

        private static readonly object ErrorLock = new();
        private static readonly HashSet<string> KnownLogs = new();
        private static readonly HashSet<string> KnownErrors = new();
        private static readonly List<CrashReport> Errors = new();

        private static CrashReporterOptions _options;
        private static string _directory;
        private static SessionLog _session;
        private static ReportStore _store;
        private static int _errorCount;
        private static int _loggedErrorCount;
        private static int _problemCount;
        private static NetworkReachability _internet;

        [ThreadStatic] private static bool _isHandlingLog;

        public static bool IsRunning => _session != null;

        // For the editor window
        internal static CrashReporterOptions Options => _options;
        internal static int SessionVersion => _session?.Version ?? 0;
        internal static string DefaultDirectory => Path.Combine(Application.persistentDataPath, "crash-reports");
        internal static SessionRecord GetSession() => _session?.Snapshot();

#if UNITY_EDITOR
        /// <summary>What the sink was given in this run.</summary>
        internal static readonly List<CrashReport> SentReports = new();
#endif

        /// <summary>
        /// Raised on the main thread when reports of earlier crashes were handed to the sink. Never for C# errors or
        /// problem reports.
        /// </summary>
        public static event Action<IReadOnlyList<CrashReport>> CrashesSent;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Stop();
            CrashesSent = null;
        }

        /// <summary>Starts the session log and looks for crashes of earlier runs. Call it as early as possible.</summary>
        public static void Start(CrashReporterOptions options)
        {
            if (IsRunning)
                return;

            _options = options ?? throw new ArgumentNullException(nameof(options));
            var hasReader = AndroidExitReader.TryStart(out var directory, out var processId);
            _directory = options.Directory ?? (hasReader ? directory : DefaultDirectory);
            _store = new ReportStore(_directory);
            _session = SessionLog.Start(_directory, processId, Now);

            SetContext(ReportWriter.AppKey, GetVersion());
            SetContext("scene", SceneManager.GetActiveScene().name);
            SetContext("device", $"{SystemInfo.deviceModel}, {SystemInfo.operatingSystem}, {SystemInfo.systemMemorySize} MB, {GetProcessor()}");
            SetContext("graphics", $"{SystemInfo.graphicsDeviceName}, {SystemInfo.graphicsDeviceType}, {SystemInfo.graphicsDeviceVersion}");
            SetContext("screen", $"{Screen.width}x{Screen.height}");

            _internet = Application.internetReachability;
            SetContext("internet", GetInternetName(_internet));

            Application.logMessageReceivedThreaded += OnLogMessage;
            Application.lowMemory += OnLowMemory;
            Application.quitting += OnQuitting;
            SceneManager.activeSceneChanged += OnSceneChanged;

            // Lifecycle callbacks only exist in play mode, and DontDestroyOnLoad throws outside it
            if (!Application.isPlaying)
                return;

            var runner = new GameObject("[CrashReporter]") { hideFlags = HideFlags.HideInHierarchy };
            UnityEngine.Object.DontDestroyOnLoad(runner);
            runner.AddComponent<CrashReporterRunner>();
        }

        /// <summary>The player's id in the game's backend. Remembered for a crash before the next sign-in.</summary>
        public static void SetUser(string id) => SetContext(SessionRecord.UserKey, id);

        /// <summary>A fact that stays true until it is changed. Part of every report; null removes it.</summary>
        public static void SetContext(string key, string value) => _session?.SetContext(Now, key, value);

        /// <summary>Something that happened. Reports carry the last ones. Don't pass personal data or server payloads.</summary>
        public static void AddEvent(string category, string text) => _session?.AddEvent(Now, category, text);

        /// <summary>A text that must never leave the device, such as the player's name: reports show *** instead.</summary>
        public static void HideText(string text)
        {
            if (!string.IsNullOrWhiteSpace(text))
                _session?.HideText(Now, text.Trim());
        }

        /// <summary>Sends what the player wrote (may be empty) with the same details as a crash.</summary>
        /// <returns>False when the player already sent several in this launch.</returns>
        public static bool ReportProblem(string text)
        {
            if (!IsRunning || _problemCount >= MaxProblemsPerLaunch)
                return false;

            _problemCount++;
            text ??= string.Empty;

            if (text.Length > MaxProblemLength)
                text = text.Substring(0, MaxProblemLength);

            _store.Add(ReportWriter.WriteProblem(text, _session.Snapshot(), Now, _options.MaxDetailsLength, _options.LineBreakLength), Now);
            Flush();
            return true;
        }

        internal static void SetForeground(bool value)
        {
            var session = _session;

            if (session == null)
                return;

            session.SetForeground(Now, value);
            session.AddEvent(Now, "app", value ? "on screen" : "in the background");
        }

        internal static void CheckInternet()
        {
            var internet = Application.internetReachability;

            if (internet == _internet)
                return;

            _internet = internet;
            SetContext("internet", GetInternetName(internet));
            AddEvent("internet", GetInternetName(internet));
        }

        /// <summary>Hands waiting reports to the sink, once it can take them.</summary>
        internal static void Flush()
        {
            var sink = _options?.Sink;

            if (sink == null || (!_store.HasReports && Errors.Count == 0) || !sink.CanSend)
                return;

            var reports = _store.HasReports ? _store.TakeAll() : new List<CrashReport>();

            lock (ErrorLock)
            {
                reports.AddRange(Errors);
                Errors.Clear();
            }

            foreach (var report in reports)
            {
                try
                {
                    sink.Send(report);
#if UNITY_EDITOR
                    SentReports.Add(report);
#endif
                }
                catch (Exception exception)
                {
                    Debug.LogWarning($"{LogPrefix}Couldn't send a report: {exception.Message}");
                }
            }

            var crashes = reports.FindAll(report => report.IsCrash);

            if (crashes.Count > 0)
                CrashesSent?.Invoke(crashes);
        }

        /// <summary>Finds what ended earlier runs and writes it up. The slow parts run off the main thread.</summary>
        internal static IEnumerator LookForCrashes()
        {
            var directory = _directory;
            var options = _options;
            var store = _store;

            var reading = Task.Run(() =>
            {
                store.Load();
                return SessionLog.ReadPrevious(directory);
            });

            while (!reading.IsCompleted)
                yield return null;

            var previous = reading.IsFaulted ? null : reading.Result;

            if (previous != null)
                _session?.InheritPlayer(Now, previous);

            // The first start with the reporter: exits from before it belong to a version that isn't known
            var isFirstStart = !TryReadHandledTime(directory, out var handledUntil);
            var keepsExitReasons = AndroidExitReader.KeepsExitReasons;

            if (isFirstStart)
            {
                handledUntil = Now;
                WriteHandledTime(directory, handledUntil);
            }

            if (keepsExitReasons)
            {
                AndroidExitReader.ReadExits(directory, previous != null ? Math.Min(handledUntil, previous.StartedAt) : handledUntil);
                var giveUpAt = Time.realtimeSinceStartup + MaxExitReadSeconds;

                while (!AndroidExitReader.IsDone && Time.realtimeSinceStartup < giveUpAt)
                    yield return null;
            }

            var writing = Task.Run(() => WriteCrashReports(directory, options, store, previous, keepsExitReasons, handledUntil));

            while (!writing.IsCompleted)
                yield return null;

            if (writing.IsFaulted)
                Debug.LogWarning($"{LogPrefix}Couldn't look for crashes: {writing.Exception?.GetBaseException().Message}");
        }

        /// <summary>Writes a report for every crash since the last start, then forgets the files they came from.</summary>
        internal static void WriteCrashReports(string directory, CrashReporterOptions options, ReportStore store,
            SessionRecord previous, bool keepsExitReasons, long handledUntil)
        {
            var exitsPath = Path.Combine(directory, AndroidExitReader.ExitsFileName);
            List<ExitRecord> exits = null;

            if (keepsExitReasons)
                exits = File.Exists(exitsPath) ? ExitRecord.ParseAll(File.ReadLines(exitsPath)) : new List<ExitRecord>();

            var javaStacks = ReadJavaStacks(directory);

            foreach (var crash in CrashDetector.Detect(previous, exits, javaStacks, handledUntil, options.DetectUnexpectedClose))
            {
                NativeTrace native = null;
                string freeze = null;
                var tracePath = string.IsNullOrEmpty(crash.Exit?.TraceFile) ? null : Path.Combine(directory, crash.Exit.TraceFile);

                if (tracePath != null && File.Exists(tracePath))
                {
                    if (crash.Kind == CrashReportKind.NativeCrash)
                        native = NativeTrace.Parse(File.ReadAllBytes(tracePath));
                    else if (crash.Kind == CrashReportKind.Freeze)
                        freeze = FreezeTrace.Extract(File.ReadLines(tracePath));
                }

                store.Add(ReportWriter.WriteCrash(crash, native, freeze, options.MaxDetailsLength, options.LineBreakLength), crash.Time);
            }

            // After the reports are safe on disk: a crash in between repeats one instead of losing it
            if (exits != null && exits.Count > 0)
            {
                var latest = handledUntil;

                foreach (var exit in exits)
                    latest = Math.Max(latest, exit.Time);

                WriteHandledTime(directory, latest);
            }

            SessionLog.DeletePrevious(directory);
            File.Delete(exitsPath);

            foreach (var file in Directory.GetFiles(directory, "trace-*.bin"))
                File.Delete(file);

            foreach (var file in Directory.GetFiles(directory, AndroidExitReader.JavaCrashPrefix + "*.txt"))
                File.Delete(file);
        }

        /// <summary>Stops and forgets this launch, so tests and play mode start clean.</summary>
        internal static void Stop()
        {
            Application.logMessageReceivedThreaded -= OnLogMessage;
            Application.lowMemory -= OnLowMemory;
            Application.quitting -= OnQuitting;
            SceneManager.activeSceneChanged -= OnSceneChanged;

            _session?.Dispose();
            _session = null;
            _store = null;
            _options = null;
            _errorCount = 0;
            _loggedErrorCount = 0;
            _problemCount = 0;

            lock (ErrorLock)
            {
                KnownLogs.Clear();
                KnownErrors.Clear();
                Errors.Clear();
            }

#if UNITY_EDITOR
            SentReports.Clear();
#endif
        }

        // Any thread
        internal static void OnLogMessage(string message, string stack, LogType type)
        {
            if (type == LogType.Log || type == LogType.Warning || _isHandlingLog)
                return;

            var session = _session;
            var options = _options;

            if (session == null || options == null)
                return;

            _isHandlingLog = true;

            try
            {
                message ??= string.Empty;

                // Cheap way out for an error that repeats every frame. With the stack: every NullReferenceException has
                // the same message.
                lock (ErrorLock)
                {
                    if (KnownLogs.Count >= MaxKnownErrors || !KnownLogs.Add(message + "\n" + stack))
                        return;
                }

                if (options.ShouldReportError != null && !options.ShouldReportError(message, type))
                    return;

                var report = ReportWriter.WriteError(type, message, stack, session.Snapshot(), Now, options.IgnoredFramePrefixes, options.MaxDetailsLength, options.LineBreakLength);

                lock (ErrorLock)
                {
                    if (!KnownErrors.Add(report.Title))
                        return;

                    var isLogged = type != LogType.Exception;

                    if (_errorCount < options.MaxErrorsPerLaunch && (!isLogged || _loggedErrorCount < options.MaxLoggedErrorsPerLaunch))
                    {
                        _errorCount++;

                        if (isLogged)
                            _loggedErrorCount++;

                        Errors.Add(report);
                    }
                }

                session.AddEvent(Now, "error", report.Title);
            }
            finally
            {
                _isHandlingLog = false;
            }
        }

        private static void OnLowMemory() => AddEvent("system", $"low memory warning, {GetMemory()}");

        private static void OnQuitting() => _session?.Quit(Now);

        private static void OnSceneChanged(Scene from, Scene to)
        {
            SetContext("scene", to.name);
            AddEvent("scene", $"{to.name}, {GetMemory()}");
        }

        private static string GetMemory()
        {
            const long MEGABYTE = 1024 * 1024;
            return $"memory: engine {Profiler.GetTotalReservedMemoryLong() / MEGABYTE} MB, C# {GC.GetTotalMemory(false) / MEGABYTE} MB";
        }

        private static string GetProcessor()
        {
            var model = SystemInfo.processorModel;
            var isKnown = !string.IsNullOrWhiteSpace(model) && model != SystemInfo.unsupportedIdentifier;
            return $"{(isKnown ? model : SystemInfo.processorType)} x{SystemInfo.processorCount}";
        }

        private static string GetInternetName(NetworkReachability internet) => internet switch
        {
            NetworkReachability.ReachableViaLocalAreaNetwork => "wifi",
            NetworkReachability.ReachableViaCarrierDataNetwork => "mobile data",
            _ => "none",
        };

        private static Dictionary<int, string> ReadJavaStacks(string directory)
        {
            var stacks = new Dictionary<int, string>();

            foreach (var file in Directory.GetFiles(directory, AndroidExitReader.JavaCrashPrefix + "*.txt"))
            {
                var name = Path.GetFileNameWithoutExtension(file).Substring(AndroidExitReader.JavaCrashPrefix.Length);

                if (int.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var processId))
                    stacks[processId] = File.ReadAllText(file);
            }

            return stacks;
        }

        private static bool TryReadHandledTime(string directory, out long time)
        {
            time = 0;

            try
            {
                var path = Path.Combine(directory, HandledFileName);
                return File.Exists(path) && long.TryParse(File.ReadAllText(path), NumberStyles.Integer, CultureInfo.InvariantCulture, out time);
            }
            catch (Exception exception) when (SessionLog.IsDiskError(exception))
            {
                return false;
            }
        }

        private static void WriteHandledTime(string directory, long time)
        {
            try
            {
                File.WriteAllText(Path.Combine(directory, HandledFileName), time.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception exception) when (SessionLog.IsDiskError(exception))
            {
                // Exits are matched by process too, so the worst case is a repeated report
            }
        }

        private static string GetVersion()
        {
            var build = AndroidExitReader.VersionCode;
            return build > 0 ? $"{Application.version} ({build.ToString(CultureInfo.InvariantCulture)})" : Application.version;
        }

        private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }
}
