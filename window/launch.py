"""Select the launcher's window for this Python process only."""
import hashlib
import os
from pathlib import Path
import platform
import plistlib
import shutil
import subprocess
import sys
import tempfile
import urllib.request
import zipfile

VERSION = "45.8.2"
DIGESTS = {
    "darwin-arm64": "4b70082b29acbb746d1a0d4f20290ca7f988f2c07a29a2082b2b3b88bac79b1e",
    "darwin-x64": "5f24b6b10fdc4c40ca1ff4927cc4f7f29a3743f63230a4970d10c282f5b8ab2f",
    "win32-x64": "995589212d0daceb6e37e828dcc565765c343aba9bf2b7acbc4f912c8b1be3b3",
}


def name_mac_app(folder):
    app = folder / "Fuzzy Macro.app"
    (folder / "Electron.app").rename(app)
    contents = app / "Contents"
    info = contents / "Info.plist"
    metadata = plistlib.loads(info.read_bytes())
    metadata.update(CFBundleName="Fuzzy Macro", CFBundleDisplayName="Fuzzy Macro",
                    CFBundleExecutable="Fuzzy Macro", CFBundleIdentifier="com.fuzzyteam.fuzzymacrolauncher.window",
                    CFBundleIconFile="AppIcon")
    (contents / "MacOS/Electron").rename(contents / "MacOS/Fuzzy Macro")
    info.write_bytes(plistlib.dumps(metadata))
    icon = Path(__file__).resolve().parents[1] / "AppIcon.icns"
    shutil.copyfile(icon, contents / "Resources/AppIcon.icns")
    os.utime(app)  # The download dates everything 1980, so macOS could keep showing an older icon.


def runtime(root):
    mac = sys.platform == "darwin"
    if mac and int(platform.mac_ver()[0].split(".")[0]) < 13:
        raise OSError("The launcher window needs macOS 13 or later")
    target = sys.platform + ("-arm64" if mac and platform.machine() == "arm64" else "-x64")
    folder = root / ("electron-" + VERSION + "-" + target)
    binary = Path("Fuzzy Macro.app/Contents/MacOS/Fuzzy Macro" if mac else "electron.exe")
    if (folder / binary).is_file():
        return str(folder / binary)

    # Leave any running copy of the original runtime untouched.
    if mac and (folder / "Electron.app").is_dir():
        with tempfile.TemporaryDirectory(dir=folder) as temp:
            staging = Path(temp)
            subprocess.run(["/usr/bin/ditto", str(folder / "Electron.app"), str(staging / "Electron.app")], check=True)
            name_mac_app(staging)
            try:
                (staging / "Fuzzy Macro.app").rename(folder / "Fuzzy Macro.app")
            except OSError:
                if not (folder / binary).is_file():
                    raise
        return str(folder / binary)

    print("Downloading the launcher window for the first time…", flush=True)
    url = f"https://github.com/electron/electron/releases/download/v{VERSION}/electron-v{VERSION}-{target}.zip"
    root.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=root) as temp:
        archive = Path(temp) / "runtime.zip"
        digest = hashlib.sha256()
        with urllib.request.urlopen(url, timeout=30) as response, archive.open("wb") as output:
            for block in iter(lambda: response.read(1024 * 1024), b""):
                digest.update(block)
                output.write(block)
        if digest.hexdigest() != DIGESTS[target]:
            raise OSError("The window download failed verification")
        staging = Path(temp) / "runtime"
        if mac:
            subprocess.run(["/usr/bin/ditto", "-xk", str(archive), str(staging)], check=True)
            name_mac_app(staging)
        else:
            with zipfile.ZipFile(archive) as package:
                package.extractall(staging)
        if not (staging / binary).is_file():
            raise OSError("The window download is incomplete")
        try:
            staging.rename(folder)
        except OSError:
            if not (folder / binary).is_file():  # Another instance may have finished first.
                raise
    return str(folder / binary)


def attach():
    import modules.misc.appBrowser as browser
    from urllib.parse import urlsplit

    original = browser.command
    script = Path(__file__).with_name("window.js")
    if not script.is_file():
        raise OSError("Missing launcher window script")
    root = Path(os.environ["FUZZY_WINDOW_ROOT"])
    executable = runtime(root)

    def command(path, url):
        if path != executable:
            return original(path, url)
        page = urlsplit(url)
        profile = root / ("mini" if page.path == "/mini.html" else "main") / str(page.port)
        return [path, str(script), "--user-data-dir=" + str(profile), "--fuzzy-url=" + url]

    if sys.platform == "darwin":
        # The window has its own Dock icon, so Python doesn't need one.
        import AppKit
        AppKit.NSApplication.sharedApplication().setActivationPolicy_(AppKit.NSApplicationActivationPolicyAccessory)
    os.environ.pop("ELECTRON_RUN_AS_NODE", None)
    browser.find = lambda: executable
    browser.command = command


try:
    attach()
except Exception as error:
    print(f"Launcher window unavailable ({error}). Using the usual browser.")
