#!/bin/sh
set -eu

APP_PATH="${APP_PATH:-/Applications/GDW-CamaraAudioShareReceiver.app}"
DRIVER_SOURCE="$APP_PATH/Contents/Resources/GDWVirtualMicrophone.driver"
DRIVER_DESTINATION="/Library/Audio/Plug-Ins/HAL/GDWVirtualMicrophone.driver"

if [ ! -d "$DRIVER_SOURCE" ]; then
    printf 'Virtual microphone driver not found: %s\n' "$DRIVER_SOURCE" >&2
    exit 1
fi

sudo -A mkdir -p "/Library/Audio/Plug-Ins/HAL"
sudo -A ditto "$DRIVER_SOURCE" "$DRIVER_DESTINATION"
codesign --verify --deep --strict "$DRIVER_DESTINATION"
printf '%s\n' "Installed GDW Virtual Microphone. Restart Core Audio or restart the Mac to make it appear in audio apps."
