#!/bin/sh
set -eu

swift build -c release
BIN_DIR="$(swift build -c release --show-bin-path)"
APP_DIR="build/GDW-ShareCameraAudio.app"
CAMERA_PROJECT="ShareCameraAudioSystemExtensions/ShareCameraAudioSystemExtensions.xcodeproj"
CAMERA_DERIVED_DATA="build/CameraExtensionDerivedData"

xcodebuild \
    -project "$CAMERA_PROJECT" \
    -scheme ShareCameraAudioSystemExtensions \
    -configuration Release \
    -destination 'platform=macOS' \
    -derivedDataPath "$CAMERA_DERIVED_DATA" \
    CODE_SIGNING_ALLOWED=NO \
    build

CAMERA_EXTENSION_DIR="$CAMERA_DERIVED_DATA/Build/Products/Release/ShareCameraAudioSystemExtensions.app/Contents/Library/SystemExtensions"

mkdir -p \
    "$APP_DIR/Contents/MacOS" \
    "$APP_DIR/Contents/Resources" \
    "$APP_DIR/Contents/Library/SystemExtensions"
cp "$BIN_DIR/ShareCameraAudioReceiver" "$APP_DIR/Contents/MacOS/GDW-ShareCameraAudio"
cp Resources/Info.plist "$APP_DIR/Contents/Info.plist"
cp -R "$CAMERA_EXTENSION_DIR/." "$APP_DIR/Contents/Library/SystemExtensions/"
chmod 755 "$APP_DIR/Contents/MacOS/GDW-ShareCameraAudio"
codesign --force --deep --sign - "$APP_DIR"
ditto -c -k --sequesterRsrc --keepParent "$APP_DIR" GDW-ShareCameraAudio-macOS.zip
