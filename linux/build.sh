#!/bin/bash
# Builds dist/Fuzzy-Macro-Launcher-<version>-Linux-{x64,arm64}.tar.gz. Needs the .NET 10 SDK, on Linux or a Mac.
set -euo pipefail
cd "$(dirname "$0")/.."

version=$(tr -d '[:space:]' < linux/VERSION)
mkdir -p dist
for arch in ${1:-x64 arm64}; do
  folder="build/linux-$arch/fuzzy-macro-launcher"
  rm -rf "$folder"
  "${DOTNET:-dotnet}" publish linux -c Release -r "linux-$arch" --self-contained -p:PublishSingleFile=true -o "$folder/app"
  cp linux/install.sh "$folder/"
  chmod 755 "$folder/install.sh" "$folder/app/fuzzy-macro-launcher"
  # A Mac's tar would add its own file attributes.
  COPYFILE_DISABLE=1 tar -czf "dist/Fuzzy-Macro-Launcher-$version-Linux-$arch.tar.gz" -C "build/linux-$arch" fuzzy-macro-launcher
done
