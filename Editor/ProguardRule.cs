using System.IO;
using UnityEditor.Android;
using UnityEngine;

namespace CrashReporting.Editor
{
    /// <summary>
    /// Keeps the reporter's Java class in minified builds: C# finds it by name, which R8 can't see. Unity generates
    /// unityLibrary/proguard-unity.txt for every build and passes it on to the app's minification.
    /// </summary>
    internal sealed class ProguardRule : IPostGenerateGradleAndroidProject
    {
        private const string FileName = "proguard-unity.txt";
        private const string Rule = "-keep class com.crashreporting.** { *; }";

        public int callbackOrder => 0;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            var file = Path.Combine(path, FileName);

            // Not worth failing a build: the reporter still works without its Java class, with less detail
            if (!File.Exists(file))
            {
                Debug.LogWarning($"[CrashReporter] {file} doesn't exist. Add '{Rule}' to the project's ProGuard rules.");
                return;
            }

            if (!File.ReadAllText(file).Contains(Rule))
                File.AppendAllText(file, $"\n# Crash Reporter\n{Rule}\n");
        }
    }
}
