#!/bin/bash
# Builds dist/Fuzzy-Macro-Launcher-<version>-macOS.dmg and .zip: one app for Intel and Apple Silicon Macs,
# macOS 10.12 and later. Needs the Xcode command-line tools. The app is signed ad hoc.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
HERE="$ROOT/macos"
OUT="$ROOT/build/macos"
VERSION="$(cat "$ROOT/VERSION")"
NAME="Fuzzy Macro Launcher"
APP="$OUT/$NAME.app"

rm -rf "$OUT"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"

# Each CPU gets its own oldest macOS: Apple Silicon starts at 11.
SOURCES=("$HERE/main.m" "$HERE/FMStyle.m" "$HERE/FMPermissions.m" "$HERE/FMKeepAlive.m" "$HERE/FMSetupView.m" "$HERE/FMProfilesView.m" "$HERE/FMSettingsView.m" "$HERE/FMLauncher.m" "$HERE/FMWindowController.m")
FLAGS=(-fobjc-arc -O2 -Wall -Werror -Wno-deprecated-declarations -Werror=unguarded-availability-new -framework Cocoa -framework QuartzCore -framework IOKit -framework ApplicationServices -framework Carbon -weak_framework UserNotifications)
clang -arch x86_64 -mmacosx-version-min=10.12 "${FLAGS[@]}" "${SOURCES[@]}" -o "$OUT/x86_64"
clang -arch arm64 -mmacosx-version-min=11.0 "${FLAGS[@]}" "${SOURCES[@]}" -o "$OUT/arm64"
lipo -create "$OUT/x86_64" "$OUT/arm64" -output "$APP/Contents/MacOS/$NAME"
rm "$OUT/x86_64" "$OUT/arm64"

mkdir -p "$APP/Contents/Resources/window"
cp "$ROOT/window/launch.py" "$ROOT/window/window.js" "$ROOT/assets/icon.png" "$APP/Contents/Resources/window/"
mkdir -p "$APP/Contents/Resources/remote"
cp "$ROOT/remote/"*.py "$ROOT/remote/requirements.txt" "$APP/Contents/Resources/remote/"

mkdir -p "$APP/Contents/Resources/Fonts"
cp "$ROOT"/assets/fonts/*.ttf "$ROOT/assets/fonts/OFL.txt" "$APP/Contents/Resources/Fonts/"
# The warnings the launcher starts with. It fetches the newest list from GitHub when it can.
cp "$ROOT/compat.json" "$APP/Contents/Resources/compat.json"

ICONSET="$OUT/AppIcon.iconset"
mkdir -p "$ICONSET"
for size in 16 32 128 256; do
    sips -z $size $size "$ROOT/assets/icon.png" -s format png --out "$ICONSET/icon_${size}x${size}.png" >/dev/null
    sips -z $((size * 2)) $((size * 2)) "$ROOT/assets/icon.png" -s format png --out "$ICONSET/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/AppIcon.icns"
rm -rf "$ICONSET"

cat > "$APP/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleExecutable</key><string>$NAME</string>
    <key>CFBundleIdentifier</key><string>com.fuzzyteam.fuzzymacrolauncher</string>
    <key>CFBundleName</key><string>$NAME</string>
    <key>CFBundleDisplayName</key><string>$NAME</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleIconFile</key><string>AppIcon</string>
    <key>CFBundleShortVersionString</key><string>$VERSION</string>
    <key>CFBundleVersion</key><string>$VERSION</string>
    <key>LSMinimumSystemVersion</key><string>10.12</string>
    <key>NSHighResolutionCapable</key><true/>
    <!-- fuzzylauncher://start?instance=Main and the like, for Shortcuts and Stream Decks. -->
    <key>CFBundleURLTypes</key>
    <array>
        <dict>
            <key>CFBundleURLName</key><string>Fuzzy Macro Launcher</string>
            <key>CFBundleURLSchemes</key><array><string>fuzzylauncher</string></array>
        </dict>
    </array>
    <key>NSHumanReadableCopyright</key><string>Fuzzy Team</string>
    <!-- macOS asks the app that started the macro for permissions, so this is the launcher. -->
    <key>NSAppleEventsUsageDescription</key><string>Fuzzy Macro opens, closes and arranges Roblox.</string>
</dict>
</plist>
EOF

# An ad hoc signature normally identifies the app by the hash of this exact build, so every rebuild or
# update loses the permissions the user gave it. Naming the app by its identifier keeps them.
codesign --force --sign - --requirements '=designated => identifier "com.fuzzyteam.fuzzymacrolauncher"' "$APP"
codesign --verify --strict "$APP"

mkdir -p "$ROOT/dist"
ZIP="$ROOT/dist/Fuzzy-Macro-Launcher-$VERSION-macOS.zip"
rm -f "$ZIP"
ditto -c -k --keepParent "$APP" "$ZIP"
echo "Built $ZIP"

# The installer: a disk image with the app next to an Applications shortcut to drag it onto.
# The launcher's own updater downloads the zip, so both are published.
DMG="$ROOT/dist/Fuzzy-Macro-Launcher-$VERSION-macOS.dmg"
STAGE="$OUT/dmg"
rm -rf "$STAGE" "$DMG"
mkdir -p "$STAGE"
ditto "$APP" "$STAGE/$NAME.app"
ln -s /Applications "$STAGE/Applications"
hdiutil create -quiet -volname "$NAME" -srcfolder "$STAGE" -fs HFS+ -format UDZO -ov "$DMG"
rm -rf "$STAGE"
echo "Built $DMG"
