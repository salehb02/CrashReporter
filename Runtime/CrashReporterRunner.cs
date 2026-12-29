using System.Collections;
using UnityEngine;

namespace CrashReporting
{
    /// <summary>Hidden helper created by <see cref="CrashReporter.Start"/> for the main-thread work.</summary>
    [AddComponentMenu("")]
    internal sealed class CrashReporterRunner : MonoBehaviour
    {
        private const float CheckInterval = 0.5f;

        private float _nextCheck;

        private IEnumerator Start() => CrashReporter.LookForCrashes();

        private void Update()
        {
            if (Time.unscaledTime < _nextCheck)
                return;

            _nextCheck = Time.unscaledTime + CheckInterval;
            CrashReporter.CheckInternet();
            CrashReporter.Flush();
        }

        private void OnApplicationPause(bool paused) => CrashReporter.SetForeground(!paused);
    }
}
