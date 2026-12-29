using System;
using UnityEngine;

namespace CrashReporting
{
    /// <summary>Calls <c>CrashExitReader.java</c>. Does nothing outside Android devices.</summary>
    internal static class AndroidExitReader
    {
        public const string ExitsFileName = "exits.txt";
        public const string JavaCrashPrefix = "java-crash-";

#if UNITY_ANDROID && !UNITY_EDITOR
        private const string ClassName = "com.crashreporting.CrashExitReader";

        private static AndroidJavaClass _reader;
        private static AndroidJavaObject _activity;

        /// <summary>
        /// Starts recording uncaught Java exceptions. False when that isn't possible (then there is no folder or
        /// process id either).
        /// </summary>
        public static bool TryStart(out string directory, out int processId)
        {
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                _activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                _reader = new AndroidJavaClass(ClassName);
                directory = _reader.CallStatic<string>("start", _activity);
                processId = _reader.CallStatic<int>("getProcessId");
                return !string.IsNullOrEmpty(directory);
            }
            catch (Exception exception) when (exception is AndroidJavaException || exception is NullReferenceException)
            {
                Debug.LogWarning($"[CrashReporter] {ClassName} isn't in the build, so reports have less detail: {exception.Message}");
                _reader = null;
                directory = null;
                processId = 0;
                return false;
            }
        }

        /// <summary>The build number; 0 when it isn't known.</summary>
        public static int VersionCode => _reader?.CallStatic<int>("getVersionCode", _activity) ?? 0;

        /// <summary>Whether this Android version remembers why the app closed (11 and up).</summary>
        public static bool KeepsExitReasons => _reader != null && _reader.CallStatic<bool>("keepsExitReasons");

        /// <summary>Writes the exits after <paramref name="since"/> to disk, on a thread of its own. Ends with <see cref="IsDone"/>.</summary>
        public static void ReadExits(string directory, long since) => _reader?.CallStatic("readExits", _activity, directory, since);

        public static bool IsDone => _reader == null || _reader.CallStatic<bool>("isDone");

        public static void CrashJava() => _reader?.CallStatic("crash");

        public static void Freeze() => _reader?.CallStatic("freeze");
#else
        public static bool TryStart(out string directory, out int processId)
        {
            directory = null;
            processId = 0;
            return false;
        }

        public static int VersionCode => 0;

        public static bool KeepsExitReasons => false;

        public static void ReadExits(string directory, long since)
        {
        }

        public static bool IsDone => true;

        public static void CrashJava() => Debug.LogWarning("[CrashReporter] Java crashes only exist on Android devices.");

        public static void Freeze() => Debug.LogWarning("[CrashReporter] The freeze test only works on Android devices.");
#endif
    }
}
