"""Build a Python runtime for the launcher and record it in runtimes.json.

    python3 runtimes/build.py <runtime-id> [...]

A runtime is Python plus every library Fuzzy Macro needs, packed so the launcher only downloads and
unpacks it. The launcher unpacks it as ~/fuzzy-macro-env, the environment run_macro and
install_dependencies use, so it is laid out like a venv there; the launcher writes its pyvenv.cfg.
Mac runtimes are python.org's framework builds (the same installers install_dependencies.command
uses), moved out of /Library/Frameworks; they build on any Mac, the Intel ones under Rosetta. Windows
runtimes build on Windows from a standalone CPython.

An add-on holds the extra libraries older versions need: easyocr and torch (up to 1.4.1b, on Intel
Macs below macOS 12 and on Windows) and the "legacy" libraries (up to 1.4.0c, on Macs with macOS 10.15
or later). It is built on top of its runtime as published, so publish the runtime first. The launcher
puts it on PYTHONPATH for those versions, when ~/fuzzy-macro-env can't import the add-on's "module"
from runtimes.json.

The library lists copy the macro's install_dependencies scripts. A changed runtime or add-on needs a
new id, with a higher number at its end: launchers replace the ones they installed that have another
id after they update.

The archive lands in dist/, and its size and SHA-256 are written into runtimes.json. Upload it to
the "runtimes" release, then commit runtimes.json.
"""
import hashlib
import json
import os
import platform
import shutil
import subprocess
import sys
import tarfile
import urllib.request
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
BUILD = os.path.join(ROOT, "build", "runtimes")
DIST = os.path.join(ROOT, "dist")
MANIFEST = os.path.join(ROOT, "runtimes.json")
RELEASE_URL = "https://github.com/Fuzzy-Team/Fuzzy-Macro-Launcher/releases/download/runtimes/"

MAC_PYTHON = {
    "3.9": ("https://www.python.org/ftp/python/3.9.13/python-3.9.13-macos11.pkg",
            "351fe18f4fb03be7afac5e4012fc0a51345f43202af43ef620cf1eee5ee36578"),
    "3.8": ("https://www.python.org/ftp/python/3.8.0/python-3.8.0-macosx10.9.pkg",
            "30961fe060da9dc5afdc4e789a57fe9bcc0d20244474e9f095d7bfc89d2e1869"),
    "3.7": ("https://www.python.org/ftp/python/3.7.9/python-3.7.9-macosx10.9.pkg",
            "bf54a14eef23467991e8c7a88c7307762e484c024a94ec1ee292ac1db3d41fc9"),
}
WINDOWS_PYTHON = (
    "https://github.com/astral-sh/python-build-standalone/releases/download/20261201/"
    "cpython-3.12.16%2B20261201-x86_64-pc-windows-msvc-install_only.tar.gz",
    "67d952ecde2c1e0b8d1ccc2912944e44399a7b6d67e5d23184d63c8ae6e8f4fa",
)

# Wheels for Intel Macs on 10.12-11 that PyPI doesn't have. pip checks the sha256 after the #.
WHEELS = "https://github.com/Fuzzy-Team/Fuzzy-Macro-Wheels/releases/download/legacy-macos-3/"
OPENCV_CP38 = WHEELS + "opencv_python-4.11.0.86-cp38-cp38-macosx_10_12_x86_64.whl#sha256=83bc5c4a45b494e6ef33a88dd22c0527df88d05e77e2e66b37bb4038fff3aa55"
OPENCV_CP37 = WHEELS + "opencv_python-4.11.0.86-cp37-cp37m-macosx_10_12_x86_64.whl#sha256=6fa718f43386ab0f9d1435592229bb36b53f701d141b70ff048b706e0dd2a4f6"
AIOHTTP_CP37 = WHEELS + "aiohttp-3.7.4.post0-cp37-cp37m-macosx_10_12_x86_64.whl#sha256=5d232cc01fbe8ae0d69c2680ea32af55e0283abfe2a31ce7d3121d296dacd711"

MAC_COMMON = ["numpy<2", "pyautogui", "pillow", "discord-webhook", "pypresence", "fuzzywuzzy",
              "python-Levenshtein", "pyscreeze<0.1.29", "gevent", "eel", "requests", "pynput", "psutil", "certifi",
              "pyobjc-framework-WebKit"]
MAC_PY38 = ["discord.py", "aiohttp==3.10.5", "mss==9.0.1"]
MAC_PY37 = ["discord.py==1.7.3", AIOHTTP_CP37, "mss"]
OCRMAC = ["opencv-python-headless<4.11", "ocrmac", "pyobjc-framework-CoreML", "pyobjc-framework-ColorSync<12.0",
          "pyobjc-framework-ApplicationServices", "pyobjc-framework-ScreenCaptureKit"]
PYOBJC_BELOW_11 = ["numpy<2", "pyobjc-core<11.0", "pyobjc<11.0"]
PYOBJC_BELOW_10 = ["numpy<2", "pyobjc-core<10.0", "pyobjc<10.0", "urllib3<2"]
# Installed with --no-deps on macOS 10.12-10.14 (pyobjc 9.2's ApplicationServices needs CoreText
# but doesn't say so).
OLD_PYOBJC = ["pyobjc-framework-ColorSync<11.0", "pyobjc-framework-ApplicationServices<11.0",
              "pyobjc-framework-CoreText<11.0"]
# ocrmac imports matplotlib whenever it is installed, which slows startup.
MAC_REMOVE = ["matplotlib", "html2image", "httpx", "ImageHash"]

# What versions up to 1.4.0c import at start that the runtimes leave out: the stream server (flask, up
# to 1.3.5) and the inventory check (imagehash, which brings scipy). AI Gather reads its model with
# coremltools in 1.2.1-1.3.5 (it loads torch only to convert models); below macOS 12 those versions use
# opencv, and 1.2.0-1.2.0c install onnxruntime themselves.
LEGACY = ["flask", "imagehash"]
MONTEREY = ["coremltools"]

WINDOWS_COMMON = ["numpy<2", "opencv-python-headless<4.11", "pyautogui", "pydirectinput", "mss", "pillow",
                  "discord-webhook", "discord.py", "aiohttp==3.10.5", "pypresence", "fuzzywuzzy", "python-Levenshtein",
                  "pyscreeze<0.1.29", "gevent", "eel", "requests", "pynput", "psutil", "certifi"]

# The tunnel program streaming uses, at the versions the install_dependencies scripts pick. Older Macs
# can't run the newer ones.
CLOUDFLARED_URL = "https://github.com/cloudflare/cloudflared/releases/download/"
CLOUDFLARED = {
    "macos-arm64": ("2026.12.2/cloudflared-darwin-arm64.tgz", "9a01239dc2fbdb1af4b7ea7230db612069ae2e6a2ca4466ee70e18b04b7156e3"),
    "macos-12": ("2025.2.1/cloudflared-darwin-amd64.tgz", "1ef8e2dab7fe4932a3a72b053b38ea4f1ee63a2941780ecfaf8401218bc38748"),
    "macos-10.12": ("2023.8.2/cloudflared-darwin-amd64.tgz", "154395f8f7da7c3af799f73c07386e16e162152cbb1d8a1e9035db706c03687c"),
    "windows": ("2026.12.2/cloudflared-windows-amd64.exe", "6957105acaf646bd45a85f651057bde93738a7124dc41d6324f8abfe530a7264"),
}

RUNTIMES = {
    # Apple Silicon, macOS 13+
    "macos-arm64-3": dict(python="3.9", arch="arm64", macos="13.0", constraints=["numpy<2"], cloudflared="macos-arm64",
                          packages=MAC_COMMON + MAC_PY38 + OCRMAC),
    "macos-arm64-legacy-2": dict(base="macos-arm64-3", imports=LEGACY + MONTEREY, packages=LEGACY + MONTEREY),
    # Intel, macOS 12+
    "macos-x86_64-3": dict(python="3.8", arch="x86_64", macos="12.0", constraints=PYOBJC_BELOW_11, cloudflared="macos-12",
                           packages=MAC_COMMON + MAC_PY38 + OCRMAC),
    "macos-x86_64-legacy-2": dict(base="macos-x86_64-3", imports=LEGACY + MONTEREY, packages=LEGACY + MONTEREY),
    # Intel, macOS 10.15-11
    "macos-x86_64-10.15-3": dict(
        python="3.8", arch="x86_64", macos="10.15", constraints=PYOBJC_BELOW_11, cloudflared="macos-12",
        packages=MAC_COMMON + MAC_PY38 + [OPENCV_CP38, "onnxruntime", "pyobjc-framework-ColorSync<12.0",
                                          "pyobjc-framework-ApplicationServices"]),
    "macos-x86_64-10.15-easyocr-2": dict(
        base="macos-x86_64-10.15-3", nodeps=["easyocr"], imports=["torch", "torchvision"],
        packages=["torch", "torchvision>=0.5", "scipy", "shapely", "ninja", "pyclipper", "python-bidi", "scikit-image", "PyYAML"]),
    "macos-x86_64-10.15-legacy-2": dict(base="macos-x86_64-10.15-3", imports=LEGACY, packages=LEGACY),
    # Intel, macOS 10.12-10.14
    "macos-x86_64-10.12-3": dict(
        python="3.7", arch="x86_64", macos="10.12", constraints=PYOBJC_BELOW_10, nodeps=OLD_PYOBJC, cloudflared="macos-10.12",
        packages=MAC_COMMON + MAC_PY37 + ["pyobjc-core<11.0", "pyobjc-framework-Cocoa<11.0", OPENCV_CP37, "onnxruntime"]),
    # easyocr 1.7.1 is the last that works with python-bidi 0.4.2, and torch 1.13.1 the last for Python 3.7.
    "macos-x86_64-10.12-easyocr-2": dict(
        base="macos-x86_64-10.12-3", nodeps=["easyocr==1.7.1"], imports=["torch", "torchvision"],
        packages=["torch==1.13.1", "torchvision==0.14.1", "scipy", "shapely", "pyclipper", "python-bidi==0.4.2", "PyYAML",
                  "ninja", "packaging"]),
    # Windows 10+, 64-bit
    "windows-x64-3": dict(python="3.12", packages=WINDOWS_COMMON + ["onnxruntime-directml"], cloudflared="windows"),
    "windows-x64-easyocr-2": dict(base="windows-x64-3", imports=["torch", "torchvision"],
                                  packages=["torch", "torchvision", "easyocr"]),
}

# Every Python process from a runtime runs this first. The launcher's runtimes don't come with
# python.org's "Install Certificates" step, so point SSL at certifi.
SITECUSTOMIZE = """import os

try:
    import certifi
    os.environ.setdefault("SSL_CERT_FILE", certifi.where())
except ImportError:
    pass
"""

# What install_dependencies.command and run_macro.command use from a venv besides bin/python.
PIP_SCRIPT = """#!/bin/sh
exec "$(dirname "$0")/python" -m pip "$@"
"""
ACTIVATE = """# Use with "source bin/activate".
VIRTUAL_ENV="$HOME/fuzzy-macro-env"
PATH="$VIRTUAL_ENV/bin:$PATH"
export VIRTUAL_ENV PATH
"""

MACHO_MAGIC = {b"\xfe\xed\xfa\xce", b"\xfe\xed\xfa\xcf", b"\xce\xfa\xed\xfe", b"\xcf\xfa\xed\xfe", b"\xca\xfe\xba\xbe"}


def run(*cmd, **kwargs):
    print("+", " ".join(cmd), flush=True)
    subprocess.run(cmd, check=True, **kwargs)


def download(url, sha256, name=None):
    cache = os.path.join(ROOT, "build", "cache")
    os.makedirs(cache, exist_ok=True)
    path = os.path.join(cache, name or url.rsplit("/", 1)[1].replace("%2B", "+"))
    if not os.path.exists(path):
        print("Downloading", url, flush=True)
        with urllib.request.urlopen(url) as response, open(path + ".part", "wb") as f:
            shutil.copyfileobj(response, f)
        os.replace(path + ".part", path)
    if file_sha256(path) != sha256:
        os.remove(path)
        sys.exit(f"{url} does not match its SHA-256")
    return path


def file_sha256(path):
    digest = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def pip_install(python, spec, env):
    pip = python + ["-m", "pip"]
    constraints = os.path.join(BUILD, "constraints.txt")
    with open(constraints, "w") as f:
        f.write("\n".join(spec.get("constraints", [])) + "\n")
    run(*pip, "install", "--quiet", "--upgrade", "--constraint", constraints, "pip", "setuptools<82", "wheel", env=env)
    install = pip + ["install", "--quiet", "--prefer-binary", "--no-warn-script-location", "--constraint", constraints]
    if spec.get("nodeps"):
        run(*install, "--no-deps", *spec["nodeps"], env=env)
    run(*install, *spec["packages"], env=env)
    if spec.get("remove"):
        run(*pip, "uninstall", "--quiet", "--yes", *spec["remove"], env=env)


def compileall(python, folder):
    """Compile ahead so the first start is quick. Files that aren't valid Python (test data) are skipped."""
    subprocess.run([*python, "-W", "ignore", "-m", "compileall", "-qq", "-j", "0", "-x", r"[/\\]tests?[/\\]", folder])


def macho_files(root):
    for directory, _, names in os.walk(root):
        for name in names:
            path = os.path.join(directory, name)
            if not os.path.islink(path):
                with open(path, "rb") as f:
                    if f.read(4) in MACHO_MAGIC:
                        yield path


def add_cloudflared(name, folder):
    """Puts cloudflared beside Python, where the macro looks first, and returns its path."""
    url, sha256 = CLOUDFLARED[name]
    # Every Mac download has the same name apart from its folder
    archive = download(CLOUDFLARED_URL + url, sha256, url.replace("/", "-"))
    if archive.endswith(".tgz"):
        with tarfile.open(archive) as tar:
            tar.extract("cloudflared", folder)
        path = os.path.join(folder, "cloudflared")
        os.chmod(path, 0o755)
    else:
        path = os.path.join(folder, "cloudflared.exe")
        shutil.copy2(archive, path)
    return path


def build_macos(runtime_id, spec):
    py = spec["python"]
    url, sha256 = MAC_PYTHON[py]
    work = os.path.join(BUILD, runtime_id)
    shutil.rmtree(work, ignore_errors=True)
    expanded = os.path.join(BUILD, "pkg-" + py)
    shutil.rmtree(expanded, ignore_errors=True)
    run("pkgutil", "--expand-full", download(url, sha256), expanded)

    # The archive holds Python.framework/Versions/<py>, so the macro runs from
    # Python.framework/Versions/<py>/Resources/Python.app like a normal python.org install.
    version_dir = os.path.join(work, "Python.framework", "Versions", py)
    shutil.copytree(os.path.join(expanded, "Python_Framework.pkg", "Payload", "Versions", py), version_dir, symlinks=True,
                    ignore=shutil.ignore_patterns("__pycache__", "_CodeSignature"))
    shutil.rmtree(expanded)
    stdlib = os.path.join(version_dir, "lib", "python" + py)
    for name in ("test", "idlelib", "turtledemo"):
        shutil.rmtree(os.path.join(stdlib, name), ignore_errors=True)
    run("chmod", "-R", "u+w", work)

    # Point links into /Library/Frameworks/Python.framework at this copy.
    prefix = "/Library/Frameworks/Python.framework/Versions/{}/".format(py)
    for path in macho_files(work):
        linked = subprocess.run(["otool", "-L", path], stdout=subprocess.PIPE, universal_newlines=True).stdout
        args = []
        for line in linked.splitlines()[1:]:
            dep = line.strip().split(" (")[0]
            if dep.startswith(prefix):
                target = os.path.join(version_dir, dep[len(prefix):])
                args += ["-change", dep, "@loader_path/" + os.path.relpath(target, os.path.dirname(path))]
        if path == os.path.join(version_dir, "Python"):
            args += ["-id", "@loader_path/Python"]
        if args:
            subprocess.run(["install_name_tool", *args, path], check=True, stderr=subprocess.DEVNULL)
    sign_macos(work, version_dir)

    app_python = os.path.join(version_dir, "Resources", "Python.app", "Contents", "MacOS", "Python")
    python = ["arch", "-" + spec["arch"], app_python]
    env = mac_env(spec)
    run(*python, "-m", "ensurepip", "--default-pip", env=env)
    pip_install(python, dict(spec, remove=MAC_REMOVE), env)
    with open(os.path.join(stdlib, "site-packages", "sitecustomize.py"), "w") as f:
        f.write(SITECUSTOMIZE)
    run(*python, "-c", "import cv2, numpy, eel, gevent, mss, pynput, certifi, ssl; print('Imports OK')")

    # The other scripts in bin/ have this build's path in their first line. The interpreter there
    # starts Python.app, found from the Python library beside it.
    bin_dir = os.path.join(version_dir, "bin")
    for name in os.listdir(bin_dir):
        path = os.path.join(bin_dir, name)
        if name != "python" + py:
            shutil.rmtree(path) if os.path.isdir(path) and not os.path.islink(path) else os.remove(path)
    for name in ("python", "python3"):
        os.symlink("python" + py, os.path.join(bin_dir, name))
    for name, text in (("pip", PIP_SCRIPT), ("activate", ACTIVATE)):
        with open(os.path.join(bin_dir, name), "w") as f:
            f.write(text)
    os.chmod(os.path.join(bin_dir, "pip"), 0o755)
    compileall(python, stdlib)
    cloudflared = add_cloudflared(spec["cloudflared"], bin_dir)
    sign_macos(work, version_dir)
    run(cloudflared, "--version")
    check_env(["arch", "-" + spec["arch"], os.path.join(bin_dir, "python")], version_dir, bin_dir)

    archive = os.path.join(DIST, runtime_id + ".tar.gz")
    with tarfile.open(archive, "w:gz") as tar:
        for name in os.listdir(version_dir):
            tar.add(os.path.join(version_dir, name), name)
    return archive


def check_env(python, env_dir, home):
    """Runs the runtime the way it runs as ~/fuzzy-macro-env, with the pyvenv.cfg the launcher writes."""
    cfg = os.path.join(env_dir, "pyvenv.cfg")
    with open(cfg, "w") as f:
        f.write("home = {}\ninclude-system-site-packages = false\n".format(home))
    try:
        run(*python, "-c", "import os, site, sys, cv2, numpy, eel, gevent, mss, pynput; "
            "assert os.path.samefile(sys.prefix, sys.argv[1]) and not site.ENABLE_USER_SITE, (sys.prefix, site.ENABLE_USER_SITE); "
            "print('Environment OK')", env_dir, env=dict(os.environ, PYTHONDONTWRITEBYTECODE="1"))
    finally:
        os.remove(cfg)


def mac_env(spec):
    """pip picks wheels for the runtime's oldest macOS, and builds source packages for it."""
    env = dict(os.environ, FUZZY_BUILD_MACOS=spec["macos"], MACOSX_DEPLOYMENT_TARGET=spec["macos"],
               PYTHONPATH=os.path.join(HERE, "pip_target_macos"), PIP_DISABLE_PIP_VERSION_CHECK="1",
               PYTHONNOUSERSITE="1")
    if spec["arch"] != platform.machine():
        # Under Rosetta, the compiler shims (gcc, cc) fail: Apple's command-line tools have no Intel
        # xcrun. Call clang itself, which builds for Intel from the -arch flag Python passes.
        clang = subprocess.check_output(["xcrun", "-f", "clang"], universal_newlines=True).strip()
        sdk = subprocess.check_output(["xcrun", "--show-sdk-path"], universal_newlines=True).strip()
        env.update(CC=clang, CXX=clang + "++", LDSHARED=clang + " -bundle -undefined dynamic_lookup -arch " + spec["arch"],
                   LDCXXSHARED=clang + "++ -bundle -undefined dynamic_lookup -arch " + spec["arch"], SDKROOT=sdk)
    return env


def codesign(files):
    """Ad-hoc sign; Apple Silicon refuses changed binaries with their old signature."""
    for start in range(0, len(files), 200):
        subprocess.run(["codesign", "--force", "--sign", "-", *files[start:start + 200]], check=True,
                       stderr=subprocess.DEVNULL)


def sign_macos(work, version_dir):
    app = os.path.join(version_dir, "Resources", "Python.app")
    codesign([path for path in macho_files(work) if not path.startswith(app + "/")])
    codesign([app])


def build_windows(runtime_id, spec):
    work = os.path.join(BUILD, runtime_id)
    shutil.rmtree(work, ignore_errors=True)
    os.makedirs(work)
    with tarfile.open(download(*WINDOWS_PYTHON)) as tar:
        tar.extractall(work)
    python_dir = os.path.join(work, "python")
    python = [os.path.join(python_dir, "python.exe")]
    pip_install(python, spec, dict(os.environ, PIP_DISABLE_PIP_VERSION_CHECK="1", PYTHONNOUSERSITE="1"))
    with open(os.path.join(python_dir, "Lib", "site-packages", "sitecustomize.py"), "w") as f:
        f.write(SITECUSTOMIZE)
    # onnxruntime and torch need the Visual C++ runtime, which not every PC has. Python looks next
    # to python.exe first, so ship it there.
    system32 = os.path.join(os.environ["SystemRoot"], "System32")
    for name in ("msvcp140.dll", "msvcp140_1.dll", "msvcp140_2.dll", "vcruntime140.dll", "vcruntime140_1.dll",
                 "concrt140.dll"):
        if not os.path.exists(os.path.join(python_dir, name)):
            shutil.copy2(os.path.join(system32, name), python_dir)
    run(*python, "-c", "import cv2, numpy, eel, gevent, mss, pynput, certifi, ssl; print('Imports OK')")
    for name in ("Scripts", "include", "libs"):
        shutil.rmtree(os.path.join(python_dir, name), ignore_errors=True)
    # Scripts\python.exe is a venv's: it reads pyvenv.cfg and starts python.exe from its home.
    scripts = os.path.join(python_dir, "Scripts")
    os.makedirs(scripts)
    shutil.copy2(os.path.join(python_dir, "Lib", "venv", "scripts", "nt", "python.exe"),
                 os.path.join(scripts, "python.exe"))
    run(add_cloudflared(spec["cloudflared"], scripts), "--version")
    compileall(python, os.path.join(python_dir, "Lib"))
    run(*python, "-c", "import onnxruntime as o; assert 'DmlExecutionProvider' in o.get_available_providers()")
    check_env([os.path.join(scripts, "python.exe")], python_dir, python_dir)

    archive = os.path.join(DIST, runtime_id + ".zip")
    pack_zip(python_dir, archive)
    return archive


def pack_zip(folder, archive):
    with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as z:
        for directory, _, names in os.walk(folder):
            for name in names:
                path = os.path.join(directory, name)
                z.write(path, os.path.relpath(path, folder).replace(os.sep, "/"))


def build_addon(addon_id, spec):
    """Installs the add-on's libraries into a copy of the published runtime and packs only what they add."""
    base = manifest_entry(spec["base"])
    if "url" not in base:
        sys.exit(f"Build and publish {spec['base']} first")
    base_spec = RUNTIMES[spec["base"]]
    windows = addon_id.startswith("windows-")
    work = os.path.join(BUILD, addon_id)
    shutil.rmtree(work, ignore_errors=True)
    runtime = os.path.join(work, "runtime")
    addon = os.path.join(work, "addon")
    os.makedirs(runtime)
    os.makedirs(addon)
    local = os.path.join(DIST, os.path.basename(base["url"]))
    archive = local if os.path.exists(local) and file_sha256(local) == base["sha256"] else download(base["url"], base["sha256"])
    if windows:
        with zipfile.ZipFile(archive) as z:
            z.extractall(runtime)
        python = [os.path.join(runtime, "python.exe")]
        env = dict(os.environ, PIP_DISABLE_PIP_VERSION_CHECK="1", PYTHONNOUSERSITE="1")
    else:
        run("tar", "-xzf", archive, "-C", runtime)
        python = ["arch", "-" + base_spec["arch"], os.path.join(runtime, "Resources", "Python.app", "Contents", "MacOS", "Python")]
        env = mac_env(base_spec)

    # Pin everything the runtime has, so the add-on only adds libraries and never changes one.
    site = subprocess.check_output([*python, "-c", "import sysconfig; print(sysconfig.get_paths()['purelib'])"],
                                   env=env, universal_newlines=True).strip()
    # pip list gives name==version even for packages installed from a URL, which constraints can't name.
    installed = [*python, "-m", "pip", "list", "--format=freeze"]
    frozen = subprocess.check_output(installed, env=env, universal_newlines=True).splitlines()
    before = set(os.listdir(site))
    pip_install(python, dict(spec, constraints=base_spec.get("constraints", []) + frozen), env)
    after = subprocess.check_output(installed, env=env, universal_newlines=True).splitlines()
    if not set(frozen) <= set(after):
        sys.exit("Installing the add-on changed libraries the runtime already has")
    added = sorted(set(os.listdir(site)) - before)
    # PYTHONPATH folders don't run .pth files.
    if any(name.endswith(".pth") for name in added):
        sys.exit("The add-on has a .pth file, which won't load from PYTHONPATH: " + ", ".join(added))
    for name in added:
        shutil.move(os.path.join(site, name), addon)
    compileall(python, addon)
    if not windows:
        codesign(list(macho_files(addon)))
    run(*python, "-s", "-c", "import {}; print('Imports OK')".format(", ".join(spec["imports"])), env=dict(env, PYTHONPATH=addon))

    if windows:
        archive = os.path.join(DIST, addon_id + ".zip")
        pack_zip(addon, archive)
    else:
        archive = os.path.join(DIST, addon_id + ".tar.gz")
        with tarfile.open(archive, "w:gz") as tar:
            for name in os.listdir(addon):
                tar.add(os.path.join(addon, name), name)
    return archive


def manifest_entries(manifest):
    for platform_entry in manifest["platforms"].values():
        yield platform_entry["runtime"]
        yield from platform_entry.get("addons", [])


def manifest_entry(runtime_id):
    with open(MANIFEST) as f:
        entries = [entry for entry in manifest_entries(json.load(f)) if entry["id"] == runtime_id]
    if not entries:
        sys.exit(f"Add {runtime_id} to runtimes.json first, with its platform and macro versions")
    return entries[0]


def record(runtime_id, archive):
    manifest_entry(runtime_id)
    with open(MANIFEST) as f:
        manifest = json.load(f)
    spec = RUNTIMES[runtime_id]
    for entry in manifest_entries(manifest):
        if entry["id"] == runtime_id:
            # An add-on only loads into an environment with the same Python.
            entry.update(python=RUNTIMES[spec.get("base", runtime_id)]["python"], url=RELEASE_URL + os.path.basename(archive),
                         sha256=file_sha256(archive), size=os.path.getsize(archive))
    with open(MANIFEST, "w") as f:
        json.dump(manifest, f, indent=2)
        f.write("\n")


def main():
    ids = sys.argv[1:]
    unknown = [i for i in ids if i not in RUNTIMES]
    if not ids or unknown:
        sys.exit("usage: build.py <runtime-id> [...]\nRuntimes: " + ", ".join(RUNTIMES))
    os.makedirs(DIST, exist_ok=True)
    os.makedirs(BUILD, exist_ok=True)
    for runtime_id in ids:
        windows = runtime_id.startswith("windows-")
        if windows != (platform.system() == "Windows"):
            sys.exit(f"{runtime_id} builds on {'Windows' if windows else 'macOS'}")
        spec = RUNTIMES[runtime_id]
        archive = (build_addon if "base" in spec else build_windows if windows else build_macos)(runtime_id, spec)
        record(runtime_id, archive)
        print(f"Built {archive} ({os.path.getsize(archive) // (1 << 20)} MB)", flush=True)


if __name__ == "__main__":
    main()
