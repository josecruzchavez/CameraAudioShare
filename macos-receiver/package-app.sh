#!/bin/sh
set -eu

swift build -c release
BIN_DIR="$(swift build -c release --show-bin-path)"
VIRTUAL_MICROPHONE_BUILD="build/VirtualMicrophone"
rm -rf "$VIRTUAL_MICROPHONE_BUILD"
cmake -S VirtualMicrophone -B "$VIRTUAL_MICROPHONE_BUILD" -DCMAKE_BUILD_TYPE=Release
cmake --build "$VIRTUAL_MICROPHONE_BUILD" --config Release
VIRTUAL_MICROPHONE_PATH="$VIRTUAL_MICROPHONE_BUILD/GDWVirtualMicrophone.driver"
APP_DIR="build/GDW-CameraAudioShare.app"
MENU_BAR_ASSETS="Resources/Assets.xcassets"
CAMERA_PROJECT="ShareCameraAudioSystemExtensions/ShareCameraAudioSystemExtensions.xcodeproj"
CAMERA_DERIVED_DATA="build/CameraExtensionDerivedData"
CAMERA_SCHEME="ShareCameraAudioSystemExtensions"
HOST_ENTITLEMENTS="ShareCameraAudioSystemExtensions/ShareCameraAudioSystemExtensions/ShareCameraAudioSystemExtensions.entitlements"
HOST_PROVISIONING_PROFILE="${HOST_PROVISIONING_PROFILE:-$HOME/Library/MobileDevice/Provisioning Profiles/GDW_ShareCameraAudio_Receiver_Developer_ID.provisionprofile}"
CAMERA_EXTENSION_ID="com.gdw.sharecameraaudio.receiver.ShareCameraAudioCameraExtension"
SIGNING_MODE="${SIGNING_MODE:-development}"
NOTARY_PROFILE="${NOTARY_PROFILE:-GDWShareCameraAudio}"

if [ "$SIGNING_MODE" != "development" ] && [ "$SIGNING_MODE" != "developer-id" ]; then
    printf '%s\n' "SIGNING_MODE must be 'development' or 'developer-id'." >&2
    exit 1
fi

SIGNING_TEAM="${DEVELOPMENT_TEAM:-}"
if [ -z "$SIGNING_TEAM" ]; then
    BUILD_SETTINGS="$(xcodebuild \
        -project "$CAMERA_PROJECT" \
        -scheme "$CAMERA_SCHEME" \
        -configuration Release \
        -destination 'platform=macOS' \
        -showBuildSettings)"
    SIGNING_TEAM="$(printf '%s\n' "$BUILD_SETTINGS" |
        sed -n 's/^[[:space:]]*DEVELOPMENT_TEAM = //p' |
        head -n 1)"
fi

if [ "$SIGNING_MODE" = "developer-id" ] && [ -z "$SIGNING_TEAM" ]; then
    printf '%s\n' "Developer ID signing requires a DEVELOPMENT_TEAM." >&2
    exit 1
fi

BUILD_CODE_SIGN_STYLE=Automatic
if [ "$SIGNING_MODE" = "developer-id" ]; then
    BUILD_CODE_SIGN_STYLE=Manual
fi

if [ -n "$SIGNING_TEAM" ]; then
    build_signed_extension() {
        xcodebuild \
        -project "$CAMERA_PROJECT" \
        -scheme "$CAMERA_SCHEME" \
        -configuration Release \
        -destination 'platform=macOS' \
        -derivedDataPath "$CAMERA_DERIVED_DATA" \
        -allowProvisioningUpdates \
        CODE_SIGNING_ALLOWED=YES \
        CODE_SIGN_STYLE="$BUILD_CODE_SIGN_STYLE" \
        DEVELOPMENT_TEAM="$SIGNING_TEAM" \
        "$@" \
        clean build
    }

    if [ "$SIGNING_MODE" = "developer-id" ]; then
        if ! XCODEBUILD_OUTPUT="$(build_signed_extension \
            'CODE_SIGN_IDENTITY=Developer ID Application' \
            ENABLE_HARDENED_RUNTIME=YES \
            CODE_SIGN_INJECT_BASE_ENTITLEMENTS=NO \
            OTHER_CODE_SIGN_FLAGS=--timestamp 2>&1)"; then
            printf '%s\n' "$XCODEBUILD_OUTPUT" >&2
            exit 1
        fi
    elif ! XCODEBUILD_OUTPUT="$(build_signed_extension \
        'PROVISIONING_PROFILE_SPECIFIER=' 2>&1)"; then
        printf '%s\n' "$XCODEBUILD_OUTPUT" >&2
        exit 1
    fi
    printf '%s\n' "$XCODEBUILD_OUTPUT"
    SIGNING_IDENTITY="$(printf '%s\n' "$XCODEBUILD_OUTPUT" |
        awk -v extension="$CAMERA_EXTENSION_ID.systemextension" '
            index($0, extension) && /codesign --force --sign/ {
                for (i = 1; i <= NF; i++) {
                    if ($i == "--sign") {
                        print $(i + 1)
                        exit
                    }
                }
            }')"
    if [ -z "$SIGNING_IDENTITY" ]; then
        printf '%s\n' "Could not read the signing fingerprint used by the camera extension." >&2
        exit 1
    fi
else
    xcodebuild \
        -project "$CAMERA_PROJECT" \
        -scheme "$CAMERA_SCHEME" \
        -configuration Release \
        -destination 'platform=macOS' \
        -derivedDataPath "$CAMERA_DERIVED_DATA" \
        CODE_SIGNING_ALLOWED=NO \
        build
fi

CAMERA_EXTENSION_DIR="$CAMERA_DERIVED_DATA/Build/Products/Release/ShareCameraAudioSystemExtensions.app/Contents/Library/SystemExtensions"
DEVELOPMENT_HOST_PROFILE="$CAMERA_DERIVED_DATA/Build/Products/Release/ShareCameraAudioSystemExtensions.app/Contents/embedded.provisionprofile"

rm -rf "$APP_DIR"
mkdir -p \
    "$APP_DIR/Contents/MacOS" \
    "$APP_DIR/Contents/Resources" \
    "$APP_DIR/Contents/Library/SystemExtensions"
cp "$BIN_DIR/ShareCameraAudioReceiver" "$APP_DIR/Contents/MacOS/GDW-CameraAudioShare"
cp Resources/Info.plist "$APP_DIR/Contents/Info.plist"
cp Resources/GDW-ShareCameraAudio.icns "$APP_DIR/Contents/Resources/"
cp -R "$CAMERA_EXTENSION_DIR/." "$APP_DIR/Contents/Library/SystemExtensions/"
ditto "$VIRTUAL_MICROPHONE_PATH" "$APP_DIR/Contents/Resources/GDWVirtualMicrophone.driver"
cp VirtualMicrophone/THIRD_PARTY_NOTICES.txt "$APP_DIR/Contents/Resources/"
xcrun actool \
    --compile "$APP_DIR/Contents/Resources" \
    --platform macosx \
    --minimum-deployment-target 13.0 \
    --target-device mac \
    "$MENU_BAR_ASSETS"
chmod 755 "$APP_DIR/Contents/MacOS/GDW-CameraAudioShare"

if [ -n "$SIGNING_TEAM" ]; then
    CAMERA_EXTENSION_PATH="$APP_DIR/Contents/Library/SystemExtensions/$CAMERA_EXTENSION_ID.systemextension"
    codesign --force --timestamp --options runtime --sign "$SIGNING_IDENTITY" \
        "$APP_DIR/Contents/Resources/GDWVirtualMicrophone.driver"
    HOST_SIGNING_ENTITLEMENTS="build/HostEntitlements.plist"
    sed "s|\$(TeamIdentifierPrefix)|${SIGNING_TEAM}.|g" \
        "$HOST_ENTITLEMENTS" > "$HOST_SIGNING_ENTITLEMENTS"
    codesign --verify --strict "$CAMERA_EXTENSION_PATH"
    if [ "$SIGNING_MODE" = "developer-id" ]; then
        if [ ! -f "$HOST_PROVISIONING_PROFILE" ]; then
            printf 'Host provisioning profile not found: %s\n' "$HOST_PROVISIONING_PROFILE" >&2
            exit 1
        fi
        cp "$HOST_PROVISIONING_PROFILE" "$APP_DIR/Contents/embedded.provisionprofile"
        codesign \
            --force \
            --timestamp \
            --options runtime \
            --sign "$SIGNING_IDENTITY" \
            --entitlements "$HOST_SIGNING_ENTITLEMENTS" \
            "$APP_DIR"
    else
        if [ ! -f "$DEVELOPMENT_HOST_PROFILE" ]; then
            printf 'Development host provisioning profile not found: %s\n' "$DEVELOPMENT_HOST_PROFILE" >&2
            exit 1
        fi
        cp "$DEVELOPMENT_HOST_PROFILE" "$APP_DIR/Contents/embedded.provisionprofile"
        codesign \
            --force \
            --sign "$SIGNING_IDENTITY" \
            --entitlements "$HOST_SIGNING_ENTITLEMENTS" \
            "$APP_DIR"
    fi
    codesign --verify --deep --strict "$APP_DIR"
else
    codesign --force --deep --sign - "$APP_DIR/Contents/Resources/GDWVirtualMicrophone.driver"
    codesign --force --deep --sign - "$APP_DIR"
fi

if [ "$SIGNING_MODE" = "developer-id" ]; then
    APP_NOTARIZATION_ZIP="build/GDW-CameraAudioShare-app-notarization.zip"
    rm -f "$APP_NOTARIZATION_ZIP"
    ditto -c -k --sequesterRsrc --keepParent "$APP_DIR" "$APP_NOTARIZATION_ZIP"
    xcrun notarytool submit "$APP_NOTARIZATION_ZIP" \
        --keychain-profile "$NOTARY_PROFILE" \
        --wait
    xcrun stapler staple "$APP_DIR"
    xcrun stapler validate "$APP_DIR"
    spctl --assess --type execute --verbose=4 "$APP_DIR"
    rm -f "$APP_NOTARIZATION_ZIP"
fi

APP_VERSION="$(/usr/libexec/PlistBuddy \
    -c 'Print :CFBundleShortVersionString' \
    "$APP_DIR/Contents/Info.plist")"
PKG_ROOT="build/GDW-CameraAudioShare-pkgroot"
UNSIGNED_PKG="build/GDW-CameraAudioShare-unsigned.pkg"
PKG_PATH="GDW-CameraAudioShare-macOS.pkg"
INSTALLER_SIGNING_IDENTITY="${INSTALLER_SIGNING_IDENTITY:-Developer ID Installer}"

rm -rf "$PKG_ROOT" "$UNSIGNED_PKG" "$PKG_PATH"
mkdir -p \
    "$PKG_ROOT/Applications" \
    "$PKG_ROOT/Library/Audio/Plug-Ins/HAL"
ditto "$APP_DIR" "$PKG_ROOT/Applications/GDW-CameraAudioShare.app"
ditto \
    "$APP_DIR/Contents/Resources/GDWVirtualMicrophone.driver" \
    "$PKG_ROOT/Library/Audio/Plug-Ins/HAL/GDWVirtualMicrophone.driver"

pkgbuild \
    --root "$PKG_ROOT" \
    --identifier "com.gdw.sharecameraaudio.installer" \
    --version "$APP_VERSION" \
    --install-location "/" \
    --ownership recommended \
    "$UNSIGNED_PKG"

if [ "$SIGNING_MODE" = "developer-id" ]; then
    productsign \
        --sign "$INSTALLER_SIGNING_IDENTITY" \
        --timestamp \
        "$UNSIGNED_PKG" \
        "$PKG_PATH"
    xcrun notarytool submit "$PKG_PATH" \
        --keychain-profile "$NOTARY_PROFILE" \
        --wait
    xcrun stapler staple "$PKG_PATH"
    xcrun stapler validate "$PKG_PATH"
    pkgutil --check-signature "$PKG_PATH"
    spctl --assess --type install --verbose=4 "$PKG_PATH"
else
    mv "$UNSIGNED_PKG" "$PKG_PATH"
fi

rm -rf "$PKG_ROOT" "$UNSIGNED_PKG"
