# Fuzzy Macro Launcher

Two native launchers share one product: `macos/` (Objective-C, AppKit) and `windows/` (C#, WinForms).

## Keep the launchers in sync

A feature, fix, or behavior change in one launcher must land in the other in the same change. This covers the layout, the wording of states and messages, what the buttons do, and the update, repair, log, and debug-export flows.

- Match the user-visible behavior. Use each platform's own controls and conventions.
- If something can't work on one platform, say so in the PR and leave that platform's behavior unchanged. Don't add a stub.
- You can't build `windows/` on a Mac. Check it through the Windows build workflow, and say in the PR when it hasn't been run.
- On the Linux branch, `linux/` (C#, Avalonia) is a third launcher. Port changes from `main` to it when you merge `main` in. Its engine and flows follow `windows/` closely, so compare against those files.
- Shared data (`runtimes.json`, `VERSION`) is read by both. Change it with both in mind.

## Pull requests

- When a PR makes the docs at fuzzymacro.com/docs out of date, also open a PR updating them in [Fuzzy-Macro-Docs](https://github.com/Fuzzy-Team/Fuzzy-Macro-Docs).
