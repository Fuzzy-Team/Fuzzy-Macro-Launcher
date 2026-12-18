# Fuzzy Macro Launcher

Installs and runs Fuzzy Macro without setting up Python by hand. Make an instance, pick a version, press Launch. Each instance has its own settings and profiles, so you can keep several versions side by side.

Every instance uses `fuzzy-macro-env` in your home folder, the same Python environment `run_macro` uses. If you already have one, the launcher uses it. If not, it downloads one, and `run_macro` works with it too.

Runs on macOS 10.12 and later (Intel and Apple Silicon) and on 64-bit Windows 10 and 11.

## Download

Get the latest zip from the [releases page](https://github.com/Fuzzy-Team/Fuzzy-Macro-Launcher/releases/latest).

**Mac:** download `Fuzzy-Macro-Launcher-<version>-macOS.zip` and unzip it. Drag Fuzzy Macro Launcher to your Applications folder and open it. The app isn't signed, so macOS blocks it the first time. Go to System Settings, then Privacy & Security, and click Open Anyway. On older macOS versions, right-click the app and choose Open instead.

**Windows:** download `Fuzzy-Macro-Launcher-<version>-Windows.zip` and extract all of it to a folder. Keep the `.exe` and the `.config` file together. Run Fuzzy Macro Launcher.exe. If SmartScreen warns you, click More info, then Run anyway.

## Building

- Mac app: `macos/build.sh` (needs the Xcode command-line tools).
- Windows app: `dotnet build windows -c Release`.
- Python runtimes and add-ons: `python3 runtimes/build.py <id>`. Mac ones build on a Mac and Windows ones build on Windows. Upload the archive from `dist/` to the `runtimes` release, then commit `runtimes.json`.

`compat.json` lists versions of the macro that can't work on a Mac, like 1.4.0 and older on macOS 27.3. The Mac launcher warns before launching one and in Health Check. It reads the copy on `main`, so a new entry reaches people without a launcher release, and the app carries the list it was built with.

Pushing a `v*` tag builds both apps and publishes them as a release.

## Remote control

The app includes the Fuzzy Remote bridge on macOS and Windows. Launch prepares it automatically in the selected Python environment, including after Repair Environment. The first launch needs internet access to download missing cryptography, WebSocket and secure credential storage libraries. Later launches work offline once those libraries are installed. If setup fails, Launch reports an error and can be retried.

To pair an instance, sign in at https://dashboard.fuzzymacro.com and select Pair device. On macOS, run the following command, replacing the path with the Launcher instance folder.

```sh
~/fuzzy-macro-env/bin/python -s -m fuzzy_remote "/path/to/instance"
```

On Windows, use PowerShell.

```powershell
& "$HOME\fuzzy-macro-env\Scripts\python.exe" -s -m fuzzy_remote "C:\path\to\instance"
```

Enter a device name and the one-time code when prompted, then relaunch the instance. Keys stay in macOS Keychain or Windows Credential Manager. Remote controls operate an open Macro instance. Use Revoke on the dashboard to disconnect it.
