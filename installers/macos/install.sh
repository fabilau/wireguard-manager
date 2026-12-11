#!/usr/bin/env bash
set -euo pipefail

APP_NAME="Wireguard Manager.app"
APP_DST="/Applications/${APP_NAME}"
HELPER_BIN="/Library/PrivilegedHelperTools/de.gx10.wireguard-manager.helper"
PLIST="/Library/LaunchDaemons/de.gx10.wireguard-manager.helper.plist"
SIGN_ID="-"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --uninstall)
      echo "Deinstalliere WireGuard Manager (macOS) …"
      sudo launchctl bootout system "${PLIST}" 2>/dev/null || true
      sudo rm -rf "${APP_DST}" "${HELPER_BIN}" "${PLIST}" /var/run/wireguard-manager
      rm -f "${HOME}/Library/LaunchAgents/de.gx10.wireguard-manager.plist"
      echo "✓ Vollständig entfernt."
      exit 0
      ;;
    --sign)
      SIGN_ID="${2:-"-"}"; shift 2 ;;
    *) shift ;;
  esac
done

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
ARCH="$(uname -m)"
RID="osx-arm64"
[[ "${ARCH}" == "x86_64" ]] && RID="osx-x64"

STAGE="$(mktemp -d)"
trap 'rm -rf "${STAGE}"' EXIT

if [[ -f "${SCRIPT_DIR}/WireguardManager" && -f "${SCRIPT_DIR}/WireguardManager.Helper" ]]; then
  cp -a "${SCRIPT_DIR}/." "${STAGE}/"
elif [[ -f "${REPO_ROOT}/WireguardManager.slnx" ]] && command -v dotnet >/dev/null 2>&1; then
  dotnet publish "${REPO_ROOT}/src/WireguardManager.App/WireguardManager.App.csproj" \
    -c Release -r "${RID}" --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "${STAGE}/app"
  dotnet publish "${REPO_ROOT}/src/WireguardManager.Helper/WireguardManager.Helper.csproj" \
    -c Release -r "${RID}" --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "${STAGE}/helper"
else
  echo "Fehler: Weder vorgebaute Binaries noch .NET 10 SDK gefunden."
  exit 1
fi

BUNDLE="${STAGE}/${APP_NAME}"
mkdir -p "${BUNDLE}/Contents/MacOS" "${BUNDLE}/Contents/Resources"

if [[ -d "${STAGE}/app" ]]; then
  cp -a "${STAGE}/app/." "${BUNDLE}/Contents/MacOS/"
else
  cp -a "${STAGE}/WireguardManager" "${BUNDLE}/Contents/MacOS/"
  cp -a "${STAGE}"/*.dylib "${BUNDLE}/Contents/MacOS/" 2>/dev/null || true
fi

if [[ -f "${REPO_ROOT}/src/WireguardManager.App/Assets/AppIcon.icns" ]]; then
  cp "${REPO_ROOT}/src/WireguardManager.App/Assets/AppIcon.icns" "${BUNDLE}/Contents/Resources/AppIcon.icns"
fi

cat << INFO > "${BUNDLE}/Contents/Info.plist"
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Wireguard Manager</string>
  <key>CFBundleDisplayName</key><string>Wireguard Manager</string>
  <key>CFBundleIdentifier</key><string>de.gx10.wireguard-manager</string>
  <key>CFBundleVersion</key><string>3.0.0</string>
  <key>CFBundleShortVersionString</key><string>3.0.0</string>
  <key>CFBundleExecutable</key><string>WireguardManager</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
INFO

codesign --force --deep --sign "${SIGN_ID}" "${BUNDLE}"
codesign --verify --deep --strict "${BUNDLE}"

HELPER_SRC="${STAGE}/helper/WireguardManager.Helper"
[[ ! -f "${HELPER_SRC}" ]] && HELPER_SRC="${STAGE}/WireguardManager.Helper"

sudo mkdir -p /Library/PrivilegedHelperTools /Library/LaunchDaemons /var/run/wireguard-manager
sudo rm -rf "${APP_DST}"
sudo cp -a "${BUNDLE}" "${APP_DST}"
sudo xattr -dr com.apple.quarantine "${APP_DST}" 2>/dev/null || true
sudo cp "${HELPER_SRC}" "${HELPER_BIN}"
sudo chmod 755 "${HELPER_BIN}"
sudo codesign --force --sign "${SIGN_ID}" "${HELPER_BIN}"

sudo tee "${PLIST}" >/dev/null << DAEMON
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key><string>de.gx10.wireguard-manager.helper</string>
  <key>ProgramArguments</key>
  <array>
    <string>${HELPER_BIN}</string>
  </array>
  <key>RunAtLoad</key><true/>
  <key>KeepAlive</key><true/>
</dict>
</plist>
DAEMON

sudo launchctl bootout system "${PLIST}" 2>/dev/null || true
sudo launchctl bootstrap system "${PLIST}"
echo "✓ Wireguard Manager.app & LaunchDaemon erfolgreich installiert."
