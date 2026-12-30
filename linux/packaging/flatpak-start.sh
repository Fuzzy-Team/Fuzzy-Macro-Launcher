#!/bin/sh
# The macro presses keys, watches other programs and opens Roblox, which the sandbox doesn't allow. So the launcher runs
# on the system itself, from this Flatpak's files. This waits for it, which keeps an update from removing them meanwhile.
files=$(sed -n 's/^app-path=//p' /.flatpak-info)
exec flatpak-spawn --host --directory=/ sh -c '
  # Some desktops do not tell background services where the screen is.
  if [ -z "$DISPLAY$WAYLAND_DISPLAY" ] && command -v systemctl > /dev/null; then
    for line in $(systemctl --user show-environment | grep -E "^(DISPLAY|WAYLAND_DISPLAY|XAUTHORITY|XDG_CURRENT_DESKTOP|XDG_SESSION_TYPE)="); do export "$line"; done
  fi
  exec "$0" "$@"' "$files/app/fuzzy-macro-launcher" "$@"
