#!/bin/bash
# Launches the real macro from the installed launcher on an X11 screen and closes it, updates it the way the Remote
# dashboard does, then turns Keep Running on and off. Links drive the launcher, except for the menu. Usage: run-macro.sh <folder for screenshots>. The macro has to be in ~/Downloads, where the launcher finds it.
set -uo pipefail
shots=$(realpath "$1")
root=$HOME/.local/share/fuzzy-macro-launcher
fail() {
  echo "$1" >&2
  import -window root "$shots/macro-failed.png"
  tail -60 "$root"/instances/*/latest.log
  systemctl --user --no-pager status "fuzzy-macro-keep-running-*"
  exit 1
}
# Waits up to $1 seconds for the rest of the line to succeed.
wait_for() {
  local seconds=$1
  shift
  for _ in $(seq "$seconds"); do "$@" > /dev/null 2>&1 && return; sleep 1; done
  return 1
}

fuzzy-macro-launcher > "$shots/macro-launcher.log" 2>&1 &
wait_for 60 compgen -G "$root/instances/*/instance.json" || fail "The launcher didn't find the macro"
sleep 3
name=$(jq -r .name "$root"/instances/*/instance.json)
echo "Found $name"
fuzzy-macro-launcher "fuzzylauncher://launch?instance=$name"
wait_for 900 test -f "$root/running.json" || fail "The macro didn't start"
pid=$(jq .process "$root/running.json")
echo "Started as process $pid"
wait_for 120 pgrep -f -- '--app=http://localhost' || fail "The macro's window didn't open"
sleep 15
kill -0 "$pid" || fail "The macro ended on its own"
import -window root "$shots/macro-running.png"
fuzzy-macro-launcher fuzzylauncher://close
wait_for 60 test ! -f "$root/running.json" || fail "The macro didn't close"
sleep 3
cat "$root"/instances/*/history.json
echo
kill -0 "$pid" 2> /dev/null && fail "The macro is still running"
pgrep -fa -- '--app=http://localhost' && fail "The macro's window is still open"
jq -e '.. | strings | select(. == "closed")' "$root"/instances/*/history.json > /dev/null || fail "The run wasn't recorded as closed"
import -window root "$shots/macro-closed.png"

# An update from the Remote dashboard. The launcher shares updates once the computer has an ID from pairing.
folder=$(basename "$(dirname "$root"/instances/*/instance.json)")
updates=$root/instances/remote-updates.json
printf %032d 0 > "$root/instances/remote-computer-id"
wait_for 30 jq -e --arg folder "$folder" '.updates[$folder]' "$updates" || fail "The launcher didn't share the update"
cat "$updates"
fuzzy-macro-launcher "fuzzylauncher://update-macro?folder=$(jq -rn --arg folder "$folder" '$folder | @uri')"
wait_for 180 jq -e '.last.state == "updated" and .updates == {}' "$updates" || { cat "$updates"; fail "The macro didn't update"; }
cat "$updates"
echo
rm "$root/instances/remote-computer-id"
import -window root "$shots/macro-updated.png"

# Keep Running is in the menu beside the instance's name. Nothing here gives its question the keyboard, so this does.
switch() {
  xdotool mousemove 1137 182 click 1
  sleep 2
  import -window root "$shots/keep-running-$1-menu.png"
  xdotool mousemove 1037 326 click 1
  sleep 2
  import -window root "$shots/keep-running-$1.png"
  xdotool search --onlyvisible --name "$2" windowfocus --sync || fail "Keep Running didn't ask"
  # The question closes as the key goes down, so xdotool can't find it to let the key up.
  xdotool key Return || true
}
unit() { systemctl --user show --property="$1" --value "$service"; }
is_waiting() { test "$(unit SubState)" = auto-restart; }
is_active() { test "$(unit SubState)" = running; }
is_closed() { [[ $(unit SubState) =~ ^(dead|failed)$ ]] && ! pgrep -f -- '--app=http://localhost'; }
kept_runs() { test "$(jq '[.[] | select(.reason == "keepRunning")] | length' "$root"/instances/*/history.json)" = "$1"; }
crash() { pkill -KILL -P "$(unit MainPID)" -f main.py; }

switch on "^Keep .* Running"
wait_for 60 compgen -G "$HOME/.config/autostart/fuzzy-macro-keep-running-*.desktop" || fail "Keep Running didn't turn on"
autostart=$(echo "$HOME"/.config/autostart/fuzzy-macro-keep-running-*.desktop)
service=$(basename "$autostart" .desktop).service
cat "$autostart" "$HOME/.config/systemd/user/$service"
systemd-analyze --user verify "$HOME/.config/systemd/user/$service" || fail "systemd found a problem in the service"
wait_for 30 is_active || fail "systemd didn't start the macro"
wait_for 120 pgrep -f -- '--app=http://localhost' || fail "The kept macro's window didn't open"
wait_for 10 kept_runs 1 || fail "The launcher didn't find the macro systemd started"
import -window root "$shots/keep-running.png"

echo "A crash starts it again"
first=$(unit MainPID)
crash || fail "There was no macro to crash"
wait_for 90 kept_runs 2 || fail "The macro didn't start again after a crash"
test "$(unit MainPID)" != "$first" || fail "The macro never stopped"

echo "A close keeps it closed"
fuzzy-macro-launcher fuzzylauncher://close
wait_for 60 is_closed || fail "The kept macro didn't close"
test -f "$autostart" || fail "Closing the macro turned Keep Running off"

echo "Signing in starts it"
bash -c "$(sed -n 's/^Exec=//p' "$autostart")" || fail "The autostart command failed"
wait_for 30 kept_runs 3 || fail "The autostart command didn't start the macro"

echo "Launching after a crash leaves one macro"
crash || fail "There was no macro to crash"
wait_for 20 is_waiting || fail "systemd isn't waiting to start the macro again"
sleep 3
fuzzy-macro-launcher "fuzzylauncher://launch?instance=$name"
wait_for 60 test -f "$root/running.json" || fail "The macro didn't launch after a crash"
is_waiting && fail "systemd would start a second macro"
fuzzy-macro-launcher fuzzylauncher://close
wait_for 60 test ! -f "$root/running.json" || fail "The macro didn't close"
sleep 3

switch off "^Stop Keeping .* Running"
wait_for 60 test ! -f "$autostart" || fail "Keep Running didn't turn off"
wait_for 10 test ! -f "$HOME/.config/systemd/user/$service" || fail "The service's file is still there"
sleep 2
import -window root "$shots/keep-running-turned-off.png"
jq -c '.[]' "$root"/instances/*/history.json
