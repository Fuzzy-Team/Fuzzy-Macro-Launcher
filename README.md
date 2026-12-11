# Fuzzy Macro Launcher

Installs and runs Fuzzy Macro without setting up Python by hand. Make an instance, pick a version, press Launch. Each instance has its own settings and profiles, so you can keep several versions side by side.

Every instance uses `fuzzy-macro-env` in your home folder, the same Python environment `run_macro` uses. If you already have one, the launcher uses it. If not, it downloads one, and `run_macro` works with it too.

Runs on macOS 10.12 and later (Intel and Apple Silicon) and on 64-bit Windows 10 and 11.

## Building

- Mac app: `macos/build.sh` (needs the Xcode command-line tools).
- Windows app: `dotnet build windows -c Release`.
- Python runtimes and add-ons: `python3 runtimes/build.py <id>`. Mac ones build on a Mac and Windows ones build on Windows. Upload the archive from `dist/` to the `runtimes` release, then commit `runtimes.json`.

Pushing a `v*` tag builds both apps and publishes them as a release.
