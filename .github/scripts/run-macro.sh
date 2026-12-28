#!/bin/bash
# Launches the real macro from the installed launcher on an X11 screen, then closes it, driving the launcher with its
# links. Usage: run-macro.sh <folder for screenshots>. The macro has to be in ~/Downloads, where the launcher finds it.
set -uo pipefail
shots=$(realpath "$1")
root=$HOME/.local/share/fuzzy-macro-launcher
fail() {
  echo "$1" >&2
  import -window root "$shots/macro-failed.png"
  tail -60 "$root"/instances/*/latest.log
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
