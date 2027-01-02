#!/bin/bash
# Checks how the launcher replaces ~/fuzzy-macro-env and its add-ons, in a scratch home folder with small
# stand-in runtimes, so the user's own environment and Trash are never touched. Needs the Xcode command-line tools.
set -euo pipefail

HERE="$(cd "$(dirname "$0")" && pwd)"
WORK="$(mktemp -d "${TMPDIR:-/tmp}/fuzzy-environment-test.XXXXXX")"
# TMPDIR ends in a slash, which paths from the launcher don't repeat.
WORK="$(cd "$WORK" && pwd)"
SERVER=
trap '[ -z "$SERVER" ] || { kill "$SERVER"; wait "$SERVER"; } 2>/dev/null || true; rm -rf "$WORK"' EXIT
mkdir -p "$WORK/home" "$WORK/trash" "$WORK/serve" "$WORK/remote" "$WORK/runtime/bin"
touch "$WORK/remote/install.py"

# A runtime whose Python only answers what the launcher asks it. An empty file beside bin makes it fail that.
cat > "$WORK/runtime/bin/python" <<'PYTHON'
#!/bin/sh
here="$(dirname "$0")/.."
case "$*" in
    *install.py*) [ ! -e "$here/noremote" ] ;;
    *"import cv2"*) [ ! -e "$here/broken" ] ;;
    *find_spec*) echo "3.9 False" ;;
esac
PYTHON
chmod +x "$WORK/runtime/bin/python"
for name in good broken noremote; do
    [ "$name" = good ] || touch "$WORK/runtime/$name"
    tar -czf "$WORK/serve/$name.tar.gz" -C "$WORK/runtime" .
    rm -f "$WORK/runtime/$name"
done

# Port 0 picks a free one, which the server prints.
python3 -u -m http.server 0 --bind 127.0.0.1 --directory "$WORK/serve" > "$WORK/server.log" 2>&1 &
SERVER=$!
for _ in $(seq 50); do grep -q "port" "$WORK/server.log" && break; sleep 0.1; done
PORT="$(sed -n 's/.* port \([0-9]*\).*/\1/p' "$WORK/server.log" | head -1)"
[ -n "$PORT" ] || { echo "The test server didn't start." >&2; cat "$WORK/server.log" >&2; exit 1; }

clang -fobjc-arc -Wall -Werror -Wno-deprecated-declarations -Werror=unguarded-availability-new -mmacosx-version-min=11.0 \
    -framework Cocoa -framework IOKit -framework ApplicationServices -framework Carbon \
    "$HERE/../FMKeepAlive.m" "$HERE/../FMPermissions.m" "$HERE/../FMLauncher.m" "$HERE/environment_harness.m" -o "$WORK/environment_harness"
# NSHomeDirectory follows CFFIXED_USER_HOME.
export HOME="$WORK/home" CFFIXED_USER_HOME="$WORK/home" FUZZY_LAUNCHER_MANIFEST="$WORK/manifest.json"
"$WORK/environment_harness" "$WORK" "http://127.0.0.1:$PORT"
