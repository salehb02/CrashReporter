# Crash Reporter

Crash and problem reports for Unity. It has no server and no SDK of its own: the game decides where reports go.

It finds native crashes, Java crashes and freezes of the last run, collects C# exceptions of this run, and takes problem reports the player writes. Every report carries what happened just before.

- Native crashes with the native stack (Android 12 and newer), and freezes with the thread dump.
- The last 120 things that happened before the problem, saved as they happen.
- Works with any backend: write one small class that sends a title and a text.
- Personal data is taken out before a report is written.

Namespace and assembly: `CrashReporting`.

## Contents

- [Install](#install)
- [Setup](#setup)
- [Usage](#usage)
- [Options](#options)
- [Editor window](#editor-window)
- [What a report contains](#what-a-report-contains)
- [How crashes are found](#how-crashes-are-found)
- [Privacy](#privacy)
- [Adding it to a game](#adding-it-to-a-game)
- [Tests](#tests)

## Install

In *Package Manager > + > Install package from git URL*, enter `https://github.com/salehb02/CrashReporter.git`, or add it to `Packages/manifest.json`:

```json
"com.salehb02.crash-reporter": "https://github.com/salehb02/CrashReporter.git"
```

Unity 6000.3 or newer. Nothing to set up for Android: the Java class and its ProGuard rule are added to every build.

Update it with *Package Manager > Crash Reporter > Update*.

## Setup

1. Write a sink: where reports go.

```csharp
public sealed class MySink : ICrashReportSink
{
    // Reports wait on disk (C# errors in memory) until this is true
    public bool CanSend => Backend.IsReady;

    // Main thread. Title is the same for the same problem, Details is the whole report
    public void Send(CrashReport report) => Backend.Send(report.Title, report.Details);
}
```

2. Start it as early as possible:

```csharp
[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
private static void StartReporter() => CrashReporter.Start(new CrashReporterOptions { Sink = new MySink() });
```

`UnityEngine` has a `CrashReport` class too. Where both namespaces are used, add `using CrashReport = CrashReporting.CrashReport;`.

## Usage

```csharp
CrashReporter.SetUser(userId);                  // who; remembered for a crash before the next sign-in
CrashReporter.SetContext("match", matchId);     // true until changed; null removes it
CrashReporter.AddEvent("shop", "opened");       // something that happened; reports carry the last ones
CrashReporter.HideText(playerName);             // shown as *** in every report
bool sent = CrashReporter.ReportProblem(text);  // from the player; false after 5 in one launch
CrashReporter.CrashesSent += crashes => { };    // crashes of earlier runs were handed to the sink
```

Everything but `Start` and `ReportProblem` can be called from any thread, and does nothing before `Start`.

**`AddEvent` and `SetContext` send nothing.** They write to a file on the device, which goes out inside a report when something goes wrong. The file keeps the last 120 events; the oldest drop out first, so use `SetContext` for what must be in every report. Don't put personal data or server payloads in either.

## Options

`CrashReporterOptions`:

| Option | Default | Meaning |
|---|---|---|
| `Sink` | | Where reports go. |
| `MaxDetailsLength` | 8000 | Longest `Details`, for a sink with a message limit. The stack may take 60%, the last events get the rest. |
| `LineBreakLength` | 1 | Characters a line break takes in the sink's message, if it writes them differently. Counted in the limit. |
| `MaxErrorsPerLaunch` | 10 | Different C# errors reported per launch. |
| `MaxLoggedErrorsPerLaunch` | 5 | How many of them may be `Debug.LogError`. 0: exceptions only; logged errors still show among the last events. |
| `ShouldReportError` | | Filter for C# errors (message, type). |
| `IgnoredFramePrefixes` | `UnityEngine.`, `System.`, `Cysharp.` | Stack frames that don't name an error. Add the game's logger. |
| `DetectUnexpectedClose` | on, off in the editor | Report a close on screen where the platform doesn't say why. |
| `Directory` | private storage | Folder for the session log and unsent reports. |

## Editor window

*Tools > DevDude > Crash Reporter*. In play mode it follows the running session; afterwards it shows the last run.

| Tab | Shows |
|---|---|
| Live | The context and the last events as they happen. Search filters the events, *Follow* keeps the newest in view. |
| Reports | What a problem report would say now, and every report of this run as the sink got it, with its length against the limit. |
| Options | The options in use. They are set in code, where the game calls `CrashReporter.Start`. |

*Test* sends a problem report or causes a C# exception. Crashes and freezes need a device ([`CrashTests`](Runtime/CrashTests.cs)).

## What a report contains

- **Title**, the same for the same problem in the same build, so the sink can count it: `CRASH native | SIGSEGV | libunity.so+0x9a3c04 (arm64) | 2.1.2 (114)`.
- **Details**: the title, when it happened, the context, the reason, the stack and the last events.

| Title starts with | Meaning |
|---|---|
| `CRASH native` | Crash in native code: signal, library, address |
| `CRASH java` | Uncaught Java exception |
| `FREEZE` | Android closed the app because it didn't respond |
| `LOW MEMORY`, `KILLED by the system`, `CLOSED itself` | The app disappeared while it was on screen |
| `CLOSED unexpectedly` | The same where the platform doesn't say why |
| `ERROR <exception>`, `ERROR logged` | C# exception, `Debug.LogError` |
| `PROBLEM reported by a player` | `ReportProblem` |

The reporter records this by itself: version and build number, scene, device and processor, graphics card and driver version, screen size, internet connection, going to the background and back, low memory warnings, and the memory in use at each scene change.

Native addresses need the symbols of that exact build (`llvm-addr2line -f -C -e <library> <address>`), Java names its `mapping.txt` (`retrace`). Keep both for every release.

## How crashes are found

| Platform | How |
|---|---|
| Android 12+ | `ApplicationExitInfo`: the reason the app closed, with the native stack or the freeze's thread dump |
| Android 11 | The same reasons, but the system keeps no native stack |
| Android 8–10, iOS | The session log: it says the game was on screen and never closed properly (`CLOSED unexpectedly`) |
| Java crashes, every Android version | An uncaught-exception handler that saves the stack, then calls the handler that was there before |

A run writes its context and events to `session.log` as they happen, so they survive a crash. The next start reads it, writes the reports to `pending/` and sends them. Reports are deleted just before they are sent, so a report can't crash every start.

Not reported: closing from recent apps, updates, and the system closing the game in the background. The first start with the reporter only marks where it begins.

It runs next to Crashlytics: both handlers get a Java crash.

## Privacy

Every text is cleaned before it is written to a report: phone numbers (Persian digits too), emails, access tokens, JSON bodies, and everything given to `HideText`. Files are in the app's private storage and are not backed up.

## Adding it to a game

1. **Sink.** For GameAnalytics, whose messages are dropped above 8192 characters:

```csharp
public sealed class GameAnalyticsCrashSink : ICrashReportSink
{
    public const int MAX_MESSAGE_LENGTH = 8192;   // MaxDetailsLength
    public const string LINE_BREAK = " || ";      // LineBreakLength = LINE_BREAK.Length

    public bool CanSend => GameAnalytics.Initialized;

    public void Send(CrashReport report)
    {
        var severity = report.IsCrash ? GAErrorSeverity.Critical : report.Kind == CrashReportKind.Error ? GAErrorSeverity.Error : GAErrorSeverity.Info;
        GameAnalytics.NewErrorEvent(severity, ToMessage(report.Title));
        GameAnalytics.NewErrorEvent(severity, ToMessage(report.Details));
    }

    private static string ToMessage(string text) => text.Replace('"', '\'').Replace("\r", string.Empty).Replace("\n", LINE_BREAK);
}
```

   Turn off *Submit Errors* in the GameAnalytics settings, or every C# error is sent twice.

2. **Player.** `SetUser` where the session is set, `HideText` for the name, username and phone number once the profile has loaded.
3. **Toast.** `CrashesSent`, for crashes with `WasVisible`.
4. **Problem popup.** A text box and a button calling `ReportProblem`.
5. **Events and context.** The more that explains a crash, the better: popups, matches and moves, matchmaking, voice, ads, purchases, downloads, boot steps, connection losses, failed server calls (name and status only).
6. **Debug menu.** `CrashTests` causes each kind of problem on a device.

## Tests

`Tests/Editor/` (`CrashReporting.Tests`, EditMode). Add the package to the manifest's `testables` to run them in a game.
