#!/bin/bash
# Installs Fuzzy Macro Launcher for this user, without a password. Running it again replaces the app and keeps the
# instances.
set -euo pipefail

source=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/app
data=${XDG_DATA_HOME:-$HOME/.local/share}
root=$data/fuzzy-macro-launcher
bin=$HOME/.local/bin

if [ "$(id -u)" = 0 ]; then
  echo "Run this without sudo. The launcher installs for your user account." >&2
  exit 1
fi
if [ ! -f "$source/fuzzy-macro-launcher" ]; then
  echo "Unpack the whole archive first, then run install.sh from inside its folder." >&2
  exit 1
fi
case $(uname -m) in
  x86_64) machine='x86-64' ;;
  aarch64) machine='ARM aarch64' ;;
  *) echo "The launcher needs 64-bit x86 or ARM Linux." >&2; exit 1 ;;
esac
# Byte 18 of a program says which processor it's for.
case $(od -An -tu1 -j18 -N1 "$source/fuzzy-macro-launcher" | tr -d ' ') in
  62) built='x86-64' ;;
  *) built='ARM aarch64' ;;
esac
if [ "$machine" != "$built" ]; then
  echo "This download is for $built, and this computer is $machine. Get the other Linux download." >&2
  exit 1
fi

# Most desktops have these already.
libraries=$(PATH=$PATH:/sbin:/usr/sbin ldconfig -p 2>/dev/null || true)
missing=()
if [ -n "$libraries" ]; then
  for library in libX11.so.6 libICE.so.6 libSM.so.6 libXext.so.6 libXi.so.6 libXrandr.so.2 libXcursor.so.1 libfontconfig.so.1 libssl.so; do
    case $libraries in *"$library"*) ;; *) missing+=("$library") ;; esac
  done
fi

mkdir -p "$root" "$bin"
updating=false
rm -rf "$root/app.new" "$root/app.old"
cp -R "$source" "$root/app.new"
if [ -d "$root/app" ]; then
  updating=true
  mv "$root/app" "$root/app.old"
fi
mv "$root/app.new" "$root/app"
rm -rf "$root/app.old"
ln -sf "$root/app/fuzzy-macro-launcher" "$bin/fuzzy-macro-launcher"

echo "Installed to $root/app"
if [ ${#missing[@]} -gt 0 ]; then
  echo "The launcher also needs these libraries. Install them with your package manager, then run"
  echo "$bin/fuzzy-macro-launcher"
  printf '  %s\n' "${missing[@]}"
elif $updating; then
  echo "If the launcher is open, close it and open it again to use the new version."
elif [ -n "${DISPLAY:-}${WAYLAND_DISPLAY:-}" ]; then
  # Opening it once adds it to the app menu.
  setsid "$root/app/fuzzy-macro-launcher" > /dev/null 2>&1 < /dev/null &
  echo "Opening it now. After this, it's in your app menu."
else
  echo "Open it from a desktop with $bin/fuzzy-macro-launcher"
fi
