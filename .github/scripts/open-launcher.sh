#!/bin/bash
# Opens the installed launcher on X11, on Wayland through XWayland, and on Wayland alone, and checks that its window
# shows. Usage: open-launcher.sh <folder for screenshots> <command>...
# Needs xvfb, xdotool, ImageMagick, sway, grim and Xwayland.
set -uo pipefail

# The launcher's processes, however it was started.
launchers() {
  local each
  for each in /proc/[0-9]*; do
    [[ $(readlink "$each/exe") == */fuzzy-macro-launcher ]] && echo "${each#/proc/}"
  done
}

if [ "${1:-}" = --inside ]; then
  # On the screen now.
  session=$2 shots=$3
  shift 3
  sleep "${SETTLE:-0}"
  "$@" > "$shots/$session.log" 2>&1 &
  found=
  for _ in $(seq 60); do
    if [ "$session" = x11 ]; then
      xdotool search --name '^Fuzzy Macro Launcher$' > /dev/null 2>&1 && found=x11
    else
      found=$(swaymsg -t get_tree | jq -r '.. | objects | select(.name? == "Fuzzy Macro Launcher" and .shell?) | .shell' | head -1)
    fi
    [ -n "$found" ] && break
    sleep 1
  done
  sleep 5
  if [ "$session" = x11 ]; then import -window root "$shots/$session.png"; else grim "$shots/$session.png"; fi
  if [ -z "$found" ]; then
    # Whether the launcher never showed its window, or the screen lost it.
    echo "Windows: $(xdotool search --name '^Fuzzy Macro Launcher$' 2>&1 | xargs), visible: $(xdotool search --onlyvisible --name '^Fuzzy Macro Launcher$' 2>&1 | xargs)" >> "$shots/$session.log"
    [ "$session" = x11 ] || swaymsg -t get_tree >> "$shots/$session.log"
  fi
  # A launcher that crashed after opening doesn't count.
  [ -n "$(launchers)" ] || found=
  echo "$found" > "$shots/$session.txt"
  kill $(launchers)
  sleep 2
  [ "$session" = x11 ] || swaymsg exit
  exit 0
fi

shots=$1
shift
mkdir -p "$shots"
shots=$(realpath "$shots")
self=$(realpath "$0")
export XDG_RUNTIME_DIR=$(mktemp -d)
export WLR_BACKENDS=headless WLR_RENDERER=pixman WLR_LIBINPUT_NO_DEVICES=1
status=0
for session in ${SESSIONS:-x11 xwayland wayland}; do
  unset DISPLAY WAYLAND_DISPLAY
  if [ "$session" = x11 ]; then
    timeout 120 xvfb-run -a -s '-screen 0 1280x800x24' dbus-run-session -- "$self" --inside x11 "$shots" "$@"
    want=x11
  else
    config=$XDG_RUNTIME_DIR/$session.conf
    [ "$session" = xwayland ] && { echo 'xwayland force'; want=xwayland; } > "$config" || { echo 'xwayland disable' > "$config"; want=xdg_shell; }
    printf 'output HEADLESS-1 resolution 1280x800\nexec dbus-run-session -- %q --inside %q %q' "$self" "$session" "$shots" >> "$config"
    printf ' %q' "$@" >> "$config"
    echo >> "$config"
    timeout 120 sway -c "$config" > "$shots/$session-sway.log" 2>&1
  fi
  found=$(cat "$shots/$session.txt" 2>/dev/null)
  echo "$session: window ${found:-not found}"
  if [ "$found" != "$want" ]; then
    status=1
    for log in "$shots/$session"*.log; do tail -n 40 "$log"; done
  fi
done
exit $status
