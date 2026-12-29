# Changelog

## 0.2.0

- Editor window (*Tools > DevDude > Crash Reporter*): the session live, the reports as they are sent, the options in use.

## 0.1.0

First version.

- Native crashes, Java crashes and freezes of the last run, found on the next start (`ApplicationExitInfo` on Android 11 and newer, the session log elsewhere).
- C# exceptions of this run, and problem reports players write.
- The session log: context that stays true (`SetContext`) and the last 120 events (`AddEvent`), written to disk as they happen.
- Device, graphics driver, screen, internet connection and memory recorded by the reporter itself.
- Phone numbers, emails, tokens, JSON and the texts given to `HideText` are taken out of every report.
- Reports sized to the sink's message limit, its line breaks included.
- The ProGuard rule for the Android class is added to every build.
