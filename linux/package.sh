#!/bin/bash
# Makes the .deb, .rpm, Arch, AppImage and Flatpak packages in dist/ from linux/build.sh's output. Runs on Linux, and
# needs nfpm, mksquashfs, flatpak and curl.
set -euo pipefail
cd "$(dirname "$0")/.."

VERSION=$(tr -d '[:space:]' < linux/VERSION)
id=com.fuzzymacro.Launcher
export VERSION ARCH APP STAGE

for arch in ${1:-x64 arm64}; do
  APP=build/linux-$arch/fuzzy-macro-launcher/app
  STAGE=build/linux-$arch/packages
  name=dist/Fuzzy-Macro-Launcher-$VERSION-Linux-$arch
  if [ "$arch" = x64 ]; then
    ARCH=amd64 machine=x86_64 runtime=2fca8b443c92510f1483a883f60061ad09b46b978b2631c807cd873a47ec260d
  else
    ARCH=arm64 machine=aarch64 runtime=00cbdfcf917cc6c0ff6d3347d59e0ca1f7f45a6df1a428a0d6d8a78664d87444
  fi
  rm -rf "$STAGE"
  mkdir -p "$STAGE"

  # Each package says which one it is, so the launcher knows how to update.
  for kind in deb rpm pacman; do
    echo "$kind" > "$STAGE/package"
    case $kind in
      deb) packager=deb file=$name.deb ;;
      rpm) packager=rpm file=$name.rpm ;;
      pacman) packager=archlinux file=$name.pkg.tar.zst ;;
    esac
    nfpm package --config linux/packaging/nfpm.yaml --packager "$packager" --target "$file"
  done

  # An AppImage is a small program that mounts and runs the files after it.
  image=$STAGE/appimage
  mkdir "$image"
  cp -R "$APP" "$image/app"
  echo appimage > "$image/app/package"
  ln -s app/fuzzy-macro-launcher "$image/AppRun"
  cp linux/packaging/fuzzy-macro-launcher.desktop "$image/"
  cp assets/icon.png "$image/fuzzy-macro-launcher.png"
  ln -s fuzzy-macro-launcher.png "$image/.DirIcon"
  curl -fsSL "https://github.com/AppImage/type2-runtime/releases/download/20251108/runtime-$machine" -o "$STAGE/runtime"
  echo "$runtime  $STAGE/runtime" | sha256sum --check --quiet
  mksquashfs "$image" "$STAGE/files.squashfs" -root-owned -noappend -comp zstd -quiet -no-progress
  cat "$STAGE/runtime" "$STAGE/files.squashfs" > "$name.AppImage"
  chmod 755 "$name.AppImage"

  flatpak=$STAGE/flatpak
  mkdir -p "$flatpak/files/bin" "$flatpak/export/share/applications" "$flatpak/export/share/icons/hicolor/256x256/apps"
  cp -R "$APP" "$flatpak/files/app"
  echo flatpak > "$flatpak/files/app/package"
  install -m 755 linux/packaging/flatpak-start.sh "$flatpak/files/bin/fuzzy-macro-launcher"
  sed "s/^Icon=.*/Icon=$id/; s/^Exec=.*/Exec=flatpak run --command=fuzzy-macro-launcher $id %u/" linux/packaging/fuzzy-macro-launcher.desktop > "$flatpak/export/share/applications/$id.desktop"
  cp assets/icon.png "$flatpak/export/share/icons/hicolor/256x256/apps/$id.png"
  cat > "$flatpak/metadata" <<METADATA
[Application]
name=$id
runtime=org.freedesktop.Platform/$machine/25.08
sdk=org.freedesktop.Sdk/$machine/25.08
command=fuzzy-macro-launcher

[Session Bus Policy]
org.freedesktop.Flatpak=talk
METADATA
  flatpak build-export --arch="$machine" --disable-sandbox "$STAGE/repo" "$flatpak" stable
  flatpak build-bundle --arch="$machine" --runtime-repo=https://dl.flathub.org/repo/flathub.flatpakrepo "$STAGE/repo" "$name.flatpak" "$id" stable
done
