"""Install the bundled bridge into the Launcher's selected Python environment."""
import importlib
import os
from pathlib import Path
import subprocess
import sys
import sysconfig
import tempfile


def install():
    source = Path(__file__).resolve().parent
    try:
        for name in ("cryptography.hazmat.primitives.asymmetric.ec",
                     "websocket", "certifi",
                     *(["keyring.backends.macOS"] if sys.platform == "darwin"
                       # keyring's Linux backend imports without the library it needs.
                       else ["keyring.backends.SecretService", "secretstorage"] if sys.platform == "linux"
                       else ["keyring.backends.Windows"])):
            importlib.import_module(name)
    except ImportError:
        subprocess.check_call([
            sys.executable, "-s", "-m", "pip", "install", "--no-input",
            "--disable-pip-version-check", "--only-binary=:all:",
            "--retries", "1", "--timeout", "30",
            "-r", str(source / "requirements.txt"),
        ])
    destination = Path(sysconfig.get_path("purelib")) / "fuzzy_remote.py"
    data = (source / "fuzzy_remote.py").read_bytes()
    if destination.exists() and destination.read_bytes() == data:
        return
    descriptor, temporary = tempfile.mkstemp(dir=str(destination.parent), suffix=".py")
    try:
        with os.fdopen(descriptor, "wb") as output:
            output.write(data)
        os.replace(temporary, str(destination))
    finally:
        if os.path.exists(temporary):
            os.unlink(temporary)


if __name__ == "__main__":
    install()
