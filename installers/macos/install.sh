#!/usr/bin/env bash
set -euo pipefail

APP_NAME="Wireguard Manager.app"
APP_DST="/Applications/${APP_NAME}"
HELPER_LABEL="de.gx10.wireguard-manager.helper"
HELPER_BIN="/Library/PrivilegedHelperTools/${HELPER_LABEL}"
PLIST="/Library/LaunchDaemons/${HELPER_LABEL}.plist"
LEGACY_V2_LABEL="de.gx10.wgtunnel.helper"
LEGACY_V2_BIN="/Library/PrivilegedHelperTools/${LEGACY_V2_LABEL}"
LEGACY_V2_PLIST="/Library/LaunchDaemons/${LEGACY_V2_LABEL}.plist"
RUN_DIR="/var/run/wireguard-manager"
EXTRACT_DIR="${RUN_DIR}/bundle-extract"
SOCK_PATH="${RUN_DIR}/helper.sock"
HELPER_LOG="/var/log/wireguard-manager-helper.log"
SIGN_ID="-"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --uninstall)
      echo "Deinstalliere WireGuard Manager (macOS) …"
      sudo launchctl bootout "system/${HELPER_LABEL}" 2>/dev/null || true
      sudo launchctl bootout system "${PLIST}" 2>/dev/null || true
      sudo launchctl bootout "system/${LEGACY_V2_LABEL}" 2>/dev/null || true
      sudo launchctl bootout system "${LEGACY_V2_PLIST}" 2>/dev/null || true
      sudo rm -rf "${APP_DST}" "${HELPER_BIN}" "${PLIST}" "${LEGACY_V2_BIN}" "${LEGACY_V2_PLIST}" "${RUN_DIR}" "${HELPER_LOG}"
      rm -f "${HOME}/Library/LaunchAgents/de.gx10.wireguard-manager.plist"
      echo "✓ Vollständig entfernt."
      exit 0
      ;;
    --sign)
      SIGN_ID="${2:-"-"}"
      shift 2
      ;;
    *)
      shift
      ;;
  esac
done

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." 2>/dev/null && pwd || echo "${SCRIPT_DIR}")"
ARCH="$(uname -m)"
RID="osx-arm64"
[[ "${ARCH}" == "x86_64" ]] && RID="osx-x64"

STAGE="$(mktemp -d)"
trap 'rm -rf "${STAGE}"' EXIT

if [[ -f "${SCRIPT_DIR}/WireguardManager" && -f "${SCRIPT_DIR}/WireguardManager.Helper" ]]; then
  echo "Verwende vorgebaute Binaries aus ${SCRIPT_DIR} …"
  cp -a "${SCRIPT_DIR}/." "${STAGE}/"
elif [[ -f "${REPO_ROOT}/WireguardManager.slnx" ]] && command -v dotnet >/dev/null 2>&1; then
  echo "Baue Self-Contained-Binaries für ${RID} …"
  dotnet publish "${REPO_ROOT}/src/WireguardManager.App/WireguardManager.App.csproj" \
    -c Release -r "${RID}" --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "${STAGE}/app"
  dotnet publish "${REPO_ROOT}/src/WireguardManager.Helper/WireguardManager.Helper.csproj" \
    -c Release -r "${RID}" --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "${STAGE}/helper"
else
  echo "Fehler: Weder vorgebaute Binaries noch .NET 10 SDK gefunden." >&2
  exit 1
fi

# Quarantine- und erweiterte Attribute bereits im Staging entfernen
xattr -dr com.apple.quarantine "${STAGE}" 2>/dev/null || true
xattr -cr "${STAGE}" 2>/dev/null || true

APP_VERSION="3.0.1"
if [[ -f "${STAGE}/VERSION" ]]; then
  APP_VERSION="$(tr -d '[:space:]' < "${STAGE}/VERSION")"
fi

BUNDLE="${STAGE}/${APP_NAME}"
mkdir -p "${BUNDLE}/Contents/MacOS" "${BUNDLE}/Contents/Resources"

if [[ -d "${STAGE}/app" ]]; then
  cp -a "${STAGE}/app/." "${BUNDLE}/Contents/MacOS/"
else
  cp -a "${STAGE}/WireguardManager" "${BUNDLE}/Contents/MacOS/"
  cp -a "${STAGE}"/*.dylib "${BUNDLE}/Contents/MacOS/" 2>/dev/null || true
fi

chmod 755 "${BUNDLE}/Contents/MacOS/WireguardManager"

if [[ -f "${STAGE}/AppIcon.icns" ]]; then
  cp "${STAGE}/AppIcon.icns" "${BUNDLE}/Contents/Resources/AppIcon.icns"
elif [[ -f "${STAGE}/src/WireguardManager.App/Assets/AppIcon.icns" ]]; then
  cp "${STAGE}/src/WireguardManager.App/Assets/AppIcon.icns" "${BUNDLE}/Contents/Resources/AppIcon.icns"
elif [[ -f "${REPO_ROOT}/src/WireguardManager.App/Assets/AppIcon.icns" ]]; then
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
  <key>CFBundleVersion</key><string>${APP_VERSION}</string>
  <key>CFBundleShortVersionString</key><string>${APP_VERSION}</string>
  <key>CFBundleExecutable</key><string>WireguardManager</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
INFO

HELPER_SRC="${STAGE}/helper/WireguardManager.Helper"
[[ ! -f "${HELPER_SRC}" ]] && HELPER_SRC="${STAGE}/WireguardManager.Helper"

echo "Stoppe ggf. laufende ältere Helper-Dienste …"
sudo launchctl bootout "system/${HELPER_LABEL}" 2>/dev/null || true
sudo launchctl bootout system "${PLIST}" 2>/dev/null || true
if [[ -f "${LEGACY_V2_PLIST}" || -f "${LEGACY_V2_BIN}" ]]; then
  sudo launchctl bootout "system/${LEGACY_V2_LABEL}" 2>/dev/null || true
  sudo launchctl bootout system "${LEGACY_V2_PLIST}" 2>/dev/null || true
  sudo rm -f "${LEGACY_V2_PLIST}" "${LEGACY_V2_BIN}"
fi

sudo mkdir -p /Library/PrivilegedHelperTools /Library/LaunchDaemons "${RUN_DIR}"
sudo rm -rf "${EXTRACT_DIR}"
sudo mkdir -p "${EXTRACT_DIR}"
sudo chown root:wheel "${RUN_DIR}" "${EXTRACT_DIR}"
sudo chmod 755 "${RUN_DIR}" "${EXTRACT_DIR}"

echo "Installiere und signiere ${APP_DST} lokal (Signatur: ${SIGN_ID}) …"
sudo rm -rf "${APP_DST}"
sudo cp -a "${BUNDLE}" "${APP_DST}"
sudo xattr -dr com.apple.quarantine "${APP_DST}" 2>/dev/null || true
sudo xattr -cr "${APP_DST}" 2>/dev/null || true

while IFS= read -r -d '' lib; do
  sudo codesign --force --sign "${SIGN_ID}" "${lib}"
done < <(find "${APP_DST}/Contents/MacOS" -type f \( -name "*.dylib" -o -name "*.so" \) -print0)

sudo codesign --force --sign "${SIGN_ID}" --identifier "de.gx10.wireguard-manager" "${APP_DST}/Contents/MacOS/WireguardManager"
sudo codesign --force --deep --sign "${SIGN_ID}" "${APP_DST}"
codesign --verify --deep --strict --verbose=2 "${APP_DST}"

echo "Installiere und signiere Privileged Helper lokal (${HELPER_BIN}) …"
sudo rm -f "${HELPER_BIN}"
sudo cp "${HELPER_SRC}" "${HELPER_BIN}"
sudo chown root:wheel "${HELPER_BIN}"
sudo chmod 755 "${HELPER_BIN}"
sudo xattr -dr com.apple.quarantine "${HELPER_BIN}" 2>/dev/null || true
sudo xattr -cr "${HELPER_BIN}" 2>/dev/null || true

if xattr -p com.apple.quarantine "${HELPER_BIN}" >/dev/null 2>&1; then
  echo "Fehler: com.apple.quarantine konnte nicht von ${HELPER_BIN} entfernt werden." >&2
  exit 1
fi

sudo codesign --force --sign "${SIGN_ID}" --identifier "${HELPER_LABEL}" "${HELPER_BIN}"
codesign --verify --strict --verbose=2 "${HELPER_BIN}"

sudo tee "${PLIST}" >/dev/null << DAEMON
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key><string>${HELPER_LABEL}</string>
  <key>ProgramArguments</key>
  <array>
    <string>${HELPER_BIN}</string>
  </array>
  <key>EnvironmentVariables</key>
  <dict>
    <key>DOTNET_BUNDLE_EXTRACT_BASE_DIR</key><string>${EXTRACT_DIR}</string>
    <key>HOME</key><string>/var/root</string>
    <key>PATH</key><string>/opt/homebrew/bin:/usr/local/bin:/usr/bin:/bin:/usr/sbin:/sbin</string>
  </dict>
  <key>StandardOutPath</key><string>${HELPER_LOG}</string>
  <key>StandardErrorPath</key><string>${HELPER_LOG}</string>
  <key>RunAtLoad</key><true/>
  <key>KeepAlive</key><true/>
  <key>ThrottleInterval</key><integer>10</integer>
</dict>
</plist>
DAEMON

sudo chown root:wheel "${PLIST}"
sudo chmod 644 "${PLIST}"
sudo xattr -dr com.apple.quarantine "${PLIST}" 2>/dev/null || true
sudo xattr -cr "${PLIST}" 2>/dev/null || true

echo "Starte LaunchDaemon ${HELPER_LABEL} …"
sudo rm -f "${SOCK_PATH}"
sudo launchctl bootstrap system "${PLIST}"

HELPER_OK=0
if command -v python3 >/dev/null 2>&1; then
  for _ in $(seq 1 16); do
    if [[ -S "${SOCK_PATH}" ]]; then
      if python3 -c "
import socket, sys
s = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
s.settimeout(1.5)
s.connect('${SOCK_PATH}')
s.sendall(b'{\"op\":\"ping\"}\n')
data = s.recv(4096).decode('utf-8', 'ignore')
sys.exit(0 if '\"ok\":true' in data else 1)
" 2>/dev/null; then
        HELPER_OK=1
        break
      fi
    fi
    sleep 0.5
  done
fi

if [[ "${HELPER_OK}" -eq 1 ]]; then
  echo "✓ Wireguard Manager.app & Privileged Helper (lokal signiert, quarantänefrei) laufen und antworten."
else
  echo "⚠ Warnung: Helper antwortet noch nicht auf ${SOCK_PATH}." >&2
  echo "  Prüfe Log: ${HELPER_LOG}" >&2
  sudo tail -n 20 "${HELPER_LOG}" 2>/dev/null || true
  if ! pgrep -f "${HELPER_BIN}" >/dev/null 2>&1; then
    echo "  Helper läuft nicht – entlade LaunchDaemon, um Neustart-Schleifen zu verhindern." >&2
    sudo launchctl bootout "system/${HELPER_LABEL}" 2>/dev/null || true
    sudo launchctl bootout system "${PLIST}" 2>/dev/null || true
    exit 1
  fi
fi
