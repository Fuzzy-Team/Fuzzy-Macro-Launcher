# build.py puts this folder on PYTHONPATH while it installs a target's libraries, so pip
# picks the wheels (and builds the source packages) for the target's oldest macOS, not this Mac's.
import os
import platform

_version = os.environ.get("FUZZY_BUILD_MACOS")
if _version:
    _mac_ver = platform.mac_ver
    platform.mac_ver = lambda *args, **kwargs: (_version,) + tuple(_mac_ver(*args, **kwargs)[1:])
