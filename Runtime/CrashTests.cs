using System;
using UnityEngine.Diagnostics;

namespace CrashReporting
{
    /// <summary>Causes each kind of problem on purpose. For debug menus only.</summary>
    public static class CrashTests
    {
        public static void NativeCrash() => Utils.ForceCrash(ForcedCrashCategory.AccessViolation);

        public static void NativeAbort() => Utils.ForceCrash(ForcedCrashCategory.Abort);

        public static void JavaCrash() => AndroidExitReader.CrashJava();

        /// <summary>Freezes the app for a minute. Touch the screen and Android offers to close it.</summary>
        public static void Freeze() => AndroidExitReader.Freeze();

        public static void Exception() => throw new InvalidOperationException("C# exception test");
    }
}
