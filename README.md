# Fuzzy Macro Launcher

Installs and runs Fuzzy Macro without setting up Python by hand. Make an instance, pick a version, press Launch. Each instance has its own settings and profiles, so you can keep several versions side by side.

Every instance uses `fuzzy-macro-env` in your home folder, the same Python environment `run_macro` uses. If you already have one, the launcher uses it. If not, it downloads one, and `run_macro` works with it too. After the launcher updates, it replaces an environment it downloaded when there's a newer one, and the old one goes to the Trash or Recycle Bin. It waits while a macro is open or Keep Running is on, and leaves an environment you set up with `install_dependencies` alone.

On a Mac, each launch sets the main display to the sRGB color profile and switches the keyboard to ABC, which the macro needs. They stay that way after it closes.

Runs on macOS 10.12 and later (Intel and Apple Silicon) and on 64-bit Windows 10 and 11.

## Download

Get the latest installer from the [releases page](https://github.com/Fuzzy-Team/Fuzzy-Macro-Launcher/releases/latest).

**Mac:** download `Fuzzy-Macro-Launcher-<version>-macOS.dmg`, open it and drag Fuzzy Macro Launcher onto Applications. The app isn't signed, so macOS blocks it the first time. Go to System Settings, then Privacy & Security, and click Open Anyway. On older macOS versions, right-click the app and choose Open instead.

**Windows:** download `Fuzzy-Macro-Launcher-<version>-Windows-Setup.exe` and run it. It installs for your user account and needs no admin rights. If SmartScreen warns you, click More info, then Run anyway.

The releases also have `-macOS.zip` and `-Windows.zip` copies of the app. The launcher uses them to update itself.

## Building

- Mac app: `macos/build.sh` (needs the Xcode command-line tools).
- Windows app: `dotnet build windows -c Release -o build/windows`. The installer is built from that output with [Inno Setup](https://jrsoftware.org/isinfo.php): `ISCC /DAppVersion=<version> windows\installer.iss`.
- Python runtimes and add-ons: `python3 runtimes/build.py <id>`. Mac ones build on a Mac and Windows ones build on Windows. Upload the archive from `dist/` to the `runtimes` release, then commit `runtimes.json`.

`compat.json` lists versions of the macro that can't work on a Mac, like 1.4.0 and older on macOS 27.3. The Mac launcher warns before launching one and in Health Check. It reads the copy on `main`, so a new entry reaches people without a launcher release, and the app carries the list it was built with.

Pushing a `v*` tag builds both apps and publishes them as a release.

## Remote control

The app includes the Fuzzy Remote bridge on macOS and Windows. Launch prepares it automatically in the selected Python environment, including after Repair Environment. The first launch needs internet access to download missing cryptography, WebSocket and secure credential storage libraries. Later launches work offline once those libraries are installed. If setup fails, Launch reports an error and can be retried.

Close the Macro instance, select it in Launcher and choose **More → Pair Remote…**. Click **Open Dashboard**, sign in with Discord and choose **Pair device**. Paste the five-minute code into Launcher, check the device name and click **Pair**. Launch the instance to connect.

Only use codes from your own dashboard. Pairing replaces the key for this instance in Keychain or Credential Manager. Revoke any previous registration on the dashboard to remove it from your device list.

## Privacy

The launcher has no ads, analytics or tracking. It contacts GitHub to check for updates and to download Fuzzy Macro and the files it needs, and may download Python libraries from PyPI. It sends nothing to our server unless you pair Fuzzy Remote. The [privacy policy](https://www.fuzzymacro.com/privacy) has the details.

## License

Fuzzy Macro Launcher is free software under the [GNU General Public License v3.0](LICENSE). Copyright (c) 2026 Fuzzy Team. If you share a modified version, you must share its source code under the same license.

The Poppins fonts in `assets/fonts` keep their own license, the [SIL Open Font License](assets/fonts/OFL.txt).
