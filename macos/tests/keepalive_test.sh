#!/bin/bash
# Checks the Keep Running launch agent code against a stand-in launchctl in a scratch folder, so the real
# launchd and the user's ~/Library/LaunchAgents are never touched. Needs the Xcode command-line tools.
set -euo pipefail

HERE="$(cd "$(dirname "$0")" && pwd)"
WORK="$(mktemp -d "${TMPDIR:-/tmp}/fuzzy-keepalive-test.XXXXXX")"
trap 'chmod -R u+w "$WORK" 2>/dev/null; rm -rf "$WORK"' EXIT

# A stand-in for launchctl that only records its calls. It is first on PATH, so nothing can reach the real one.
mkdir -p "$WORK/home" "$WORK/bin"
cat > "$WORK/bin/launchctl" <<EOF
#!/bin/bash
echo "launchctl \$*" >> "$WORK/calls.log"
if [ "\$1" = list ]; then
    [ -z "\${STUB_FAIL_LIST:-}" ] || exit 1
    printf 'PID\tStatus\tLabel\n'
    [ -z "\${STUB_LIST:-}" ] || printf '%s\n' "\$STUB_LIST"
    exit 0
fi
if [ "\$1" = bootout ] && [ -n "\${STUB_FAIL_BOOTOUT:-}" ]; then
    echo "Unload refused" >&2
    exit 5
fi
if [ "\$1" = bootstrap ] && [ -n "\${STUB_FAIL_BOOTSTRAP:-}" ]; then
    echo "Bootstrap failed: 5: Input/output error" >&2
    exit 3
fi
exit 0
EOF
chmod +x "$WORK/bin/launchctl"
: > "$WORK/calls.log"
export PATH="$WORK/bin:/usr/bin:/bin:/usr/sbin:/sbin"
export HOME="$WORK/home"
[ "$(command -v launchctl)" = "$WORK/bin/launchctl" ] || { echo "The stand-in launchctl is not first on PATH, so nothing was run." >&2; exit 1; }
# Root can write read-only folders, so it can't check the refused write.
[ "$(id -u)" != 0 ] || { echo "Run this as a normal user, not as root." >&2; exit 1; }

# The harness gets the stand-in's path directly as well, so it can't fall back to the real one.
clang -fobjc-arc -Wall -Werror -Wno-deprecated-declarations -Werror=unguarded-availability-new -mmacosx-version-min=10.12 \
    -framework Foundation "$HERE/../FMKeepAlive.m" "$HERE/keepalive_harness.m" -o "$WORK/keepalive_harness"
"$WORK/keepalive_harness" "$WORK/bin/launchctl" "$WORK"
