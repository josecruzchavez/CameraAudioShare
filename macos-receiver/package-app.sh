#!/bin/sh
set -eu

swift build -c release
BIN_DIR="$(swift build -c release --show-bin-path)"
APP_DIR="build/GDW-ShareCameraAudio.app"

mkdir -p "$APP_DIR/Contents/MacOS" "$APP_DIR/Contents/Resources"
cp "$BIN_DIR/ShareCameraAudioReceiver" "$APP_DIR/Contents/MacOS/GDW-ShareCameraAudio"
cp Resources/Info.plist "$APP_DIR/Contents/Info.plist"
chmod 755 "$APP_DIR/Contents/MacOS/GDW-ShareCameraAudio"
codesign --force --deep --sign - "$APP_DIR"
ditto -c -k --sequesterRsrc --keepParent "$APP_DIR" GDW-ShareCameraAudio-macOS.zip
