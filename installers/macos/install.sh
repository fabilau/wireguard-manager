#!/usr/bin/env bash
# ============================================================================
# WireGuard Manager - macOS Installer (native SwiftUI/AppKit, v3.1.2)
#
# Installiert die NATIVE macOS-App (kein Avalonia, kein .NET):
#   - /Applications/Wireguard Manager.app
#   - /Library/PrivilegedHelperTools/de.gx10.wireguard-manager.helper
#   - /Library/LaunchDaemons/de.gx10.wireguard-manager.helper.plist
#
# Zwei Betriebsarten:
#   a) Release-ZIP: "Wireguard Manager.app" liegt neben diesem Skript -> wird
#      direkt installiert (kein swiftc noetig).
#   b) Quellcode-Repo: macos-native/src + macos-native/helper werden mit
#      swiftc gebaut und dann installiert.
#
# Eingebaute Erkenntnisse aus v3.0 / v3.1:
#   1. Eine laufende 10-Sekunden-Gatekeeper-Loop wird ZUERST gestoppt
#      (bootout + unload, warten bis launchd abgebaut hat, PIDs killen).
#   2. Helper mit frischem Inode installieren (cat > ziel statt cp), damit
#      com.apple.quarantine / com.apple.provenance gar nicht erst mitkommen.
#   3. App, Helper und Plist von erweiterten Attributen befreien, danach lokal
#      signieren und mit codesign --verify pruefen.
#   4. launchctl enable vor bootstrap (falls der Dienst deaktiviert wurde).
#   5. Socket-Ping ueber /usr/bin/nc -U (kein python3 -> kein Xcode-Popup).
#   6. Antwortet der Helper nicht, wird der LaunchDaemon BEDINGUNGSLOS wieder
#      entladen -> es kann keine 10-Sekunden-Loop zurueckbleiben.
#   7. Fallback: Falls ein flaches Paket die Helper-Binary neben install.sh
#      ablegt, wird sie automatisch ins App-Bundle uebernommen.
#
# Aendert KEINE /etc/sudoers Dateien.
#
# Verwendung:
#   ./install.sh                 # installieren (baut bei Bedarf aus Quellen)
#   ./install.sh --sign "Apple Development: ..."
#   ./install.sh --no-build      # nur vorhandenes Bundle installieren
#   ./install.sh --verify-only   # nur Staging/Signatur pruefen (ohne Root)
#   ./install.sh --uninstall
# ============================================================================
set -euo pipefail

APP_NAME="Wireguard Manager"
BUNDLE_ID="de.gx10.wireguard-manager"
EXEC_NAME="WireguardManager"
HELPER_LABEL="de.gx10.wireguard-manager.helper"
LEGACY_LABELS=("de.gx10.wgtunnel.helper")
DEST_DIR="/Applications"
HELPER_BIN_DEST="/Library/PrivilegedHelperTools/${HELPER_LABEL}"
HELPER_PLIST_DEST="/Library/LaunchDaemons/${HELPER_LABEL}.plist"
HELPER_SOCKET="/var/run/${HELPER_LABEL}.sock"
HELPER_LOG="/var/log/wireguard-manager-helper.log"
VERSION="3.1.2"
SIGN_ID="-"
UNINSTALL=0
NO_BUILD=0
VERIFY_ONLY=0

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." 2>/dev/null && pwd || echo "${SCRIPT_DIR}")"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --uninstall)   UNINSTALL=1; shift ;;
    --no-build)    NO_BUILD=1; shift ;;
    --verify-only) VERIFY_ONLY=1; shift ;;
    --sign)        SIGN_ID="${2:--}"; shift 2 ;;
    -h|--help)
      sed -n '2,42p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
      exit 0 ;;
    *) echo "Unbekannte Option: $1" >&2; exit 1 ;;
  esac
done

# Fuehrt ein Shell-Skript mit Root-Rechten aus.
# WICHTIG: Das Skript wird in eine temporaere Datei geschrieben und nur der PFAD
# an osascript uebergeben. Wuerde der Skripttext direkt in der osascript-
# Kommandozeile stehen, wuerden die pkill-Muster im Skript (z. B.
# "WireguardManager") den eigenen osascript-Prozess treffen und ihn abschiessen
# (SIGTERM/SIGKILL) - genau das liess die Installation vorher scheitern.
run_as_root() {
  local script="$1"
  local tmp rc
  tmp="$(mktemp /tmp/wgm-install.XXXXXXXX.sh)"
  printf '%s\n' "${script}" > "${tmp}"
  chmod 700 "${tmp}"
  rc=0
  if [[ ${EUID} -eq 0 ]]; then
    bash "${tmp}" || rc=$?
  elif sudo -n true 2>/dev/null; then
    sudo bash "${tmp}" || rc=$?
  else
    osascript -e "do shell script \"/bin/bash ${tmp}\" with administrator privileges" || rc=$?
  fi
  rm -f "${tmp}"
  return ${rc}
}

# --- Deinstallation ---------------------------------------------------------
if [[ ${UNINSTALL} -eq 1 ]]; then
  echo "-> Entferne ${APP_NAME} und Privileged Helper ..."
  for agent in "${BUNDLE_ID}" "${BUNDLE_ID}.autostart"; do
    /bin/launchctl bootout "gui/$(id -u)/${agent}" 2>/dev/null || true
    rm -f "${HOME}/Library/LaunchAgents/${agent}.plist"
  done
  run_as_root "
    /usr/bin/pkill -f '${APP_NAME}.app/Contents/MacOS/${EXEC_NAME}' 2>/dev/null || true
    /bin/launchctl bootout system/${HELPER_LABEL} 2>/dev/null || true
    /bin/launchctl unload -w '${HELPER_PLIST_DEST}' 2>/dev/null || true
    for old in ${LEGACY_LABELS[*]}; do
      /bin/launchctl bootout system/\$old 2>/dev/null || true
      /bin/launchctl unload -w '/Library/LaunchDaemons/'\$old'.plist' 2>/dev/null || true
    done
    for _ in 1 2 3 4 5 6 7 8 9 10; do
      /bin/launchctl print system/${HELPER_LABEL} >/dev/null 2>&1 || break
      /bin/sleep 0.3
    done
    /usr/bin/pkill -9 -f 'PrivilegedHelperTools/${HELPER_LABEL}' 2>/dev/null || true
    for old in ${LEGACY_LABELS[*]}; do
      /usr/bin/pkill -9 -f 'PrivilegedHelperTools/'\$old 2>/dev/null || true
    done
    /bin/rm -f '${HELPER_PLIST_DEST}' '${HELPER_BIN_DEST}' '${HELPER_SOCKET}'
    for old in ${LEGACY_LABELS[*]}; do
      /bin/rm -f '/Library/LaunchDaemons/'\$old'.plist' '/Library/PrivilegedHelperTools/'\$old '/var/run/'\$old'.sock'
    done
    /bin/rm -rf '${DEST_DIR}/${APP_NAME}.app'
  "
  echo "OK: ${APP_NAME} und Privileged Helper wurden sauber entfernt."
  exit 0
fi

# --- 1. App-Bundle besorgen (vorhanden oder bauen) --------------------------
BUILD_DIR="$(mktemp -d)"
trap 'rm -rf "${BUILD_DIR}"' EXIT
APP_DIR=""

if [[ -d "${SCRIPT_DIR}/${APP_NAME}.app" ]]; then
  echo "-> Verwende mitgeliefertes App-Bundle: ${SCRIPT_DIR}/${APP_NAME}.app"
  APP_DIR="${BUILD_DIR}/${APP_NAME}.app"
  cp -R "${SCRIPT_DIR}/${APP_NAME}.app" "${APP_DIR}"
  if [[ ! -f "${APP_DIR}/Contents/Library/LaunchServices/${HELPER_LABEL}" && -f "${SCRIPT_DIR}/${HELPER_LABEL}" ]]; then
    echo "-> Uebernehme mitgelieferte Helper-Binary neben install.sh in das App-Bundle ..."
    mkdir -p "${APP_DIR}/Contents/Library/LaunchServices"
    cat "${SCRIPT_DIR}/${HELPER_LABEL}" > "${APP_DIR}/Contents/Library/LaunchServices/${HELPER_LABEL}"
    chmod 755 "${APP_DIR}/Contents/Library/LaunchServices/${HELPER_LABEL}"
  fi
  if [[ -f "${SCRIPT_DIR}/VERSION" ]]; then
    VERSION="$(tr -d '[:space:]' < "${SCRIPT_DIR}/VERSION")"
  fi
elif [[ ${NO_BUILD} -eq 1 ]]; then
  echo "Fehler: --no-build gesetzt, aber kein '${APP_NAME}.app' neben dem Skript gefunden." >&2
  exit 1
else
  SRC_DIR=""
  for cand in "${REPO_ROOT}/macos-native/src" "${SCRIPT_DIR}/src" "${SCRIPT_DIR}/macos-native/src"; do
    if compgen -G "${cand}/*.swift" > /dev/null 2>&1; then SRC_DIR="${cand}"; break; fi
  done
  HELPER_DIR=""
  for cand in "${REPO_ROOT}/macos-native/helper" "${SCRIPT_DIR}/helper" "${SCRIPT_DIR}/macos-native/helper"; do
    if [[ -f "${cand}/HelperMain.swift" ]]; then HELPER_DIR="${cand}"; break; fi
  done
  if [[ -z "${SRC_DIR}" || -z "${HELPER_DIR}" ]]; then
    echo "Fehler: Weder App-Bundle noch Swift-Quellen gefunden." >&2
    exit 1
  fi
  command -v swiftc >/dev/null || { echo "Fehler: swiftc fehlt (xcode-select --install)." >&2; exit 1; }

  echo "-> Baue native App aus ${SRC_DIR} ..."
  APP_DIR="${BUILD_DIR}/${APP_NAME}.app"
  mkdir -p "${APP_DIR}/Contents/MacOS" "${APP_DIR}/Contents/Resources" "${APP_DIR}/Contents/Library/LaunchServices"

  swiftc -O -parse-as-library "${HELPER_DIR}/HelperMain.swift" \
    -o "${APP_DIR}/Contents/Library/LaunchServices/${HELPER_LABEL}"
  swiftc -O -parse-as-library "${SRC_DIR}"/*.swift \
    -framework AppKit -framework SwiftUI -framework LocalAuthentication \
    -o "${APP_DIR}/Contents/MacOS/${EXEC_NAME}"

  if [[ -f "${SRC_DIR}/AppIcon.icns" ]]; then
    cp "${SRC_DIR}/AppIcon.icns" "${APP_DIR}/Contents/Resources/AppIcon.icns"
  fi

  cat > "${APP_DIR}/Contents/Info.plist" << PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>${APP_NAME}</string>
  <key>CFBundleDisplayName</key><string>${APP_NAME}</string>
  <key>CFBundleIdentifier</key><string>${BUNDLE_ID}</string>
  <key>CFBundleVersion</key><string>${VERSION}</string>
  <key>CFBundleShortVersionString</key><string>${VERSION}</string>
  <key>CFBundleExecutable</key><string>${EXEC_NAME}</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>LSUIElement</key><true/>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
PLIST
fi

HELPER_SRC="${APP_DIR}/Contents/Library/LaunchServices/${HELPER_LABEL}"
if [[ ! -f "${HELPER_SRC}" ]]; then
  echo "Fehler: Helper-Binary fehlt im App-Bundle (${HELPER_SRC})." >&2
  exit 1
fi
chmod 755 "${APP_DIR}/Contents/MacOS/${EXEC_NAME}" "${HELPER_SRC}"

# --- 2. Quarantaene/Provenance entfernen + lokal signieren ------------------
echo "-> Entferne erweiterte Attribute und signiere lokal (Identitaet: ${SIGN_ID}) ..."
xattr -cr "${APP_DIR}" 2>/dev/null || true
codesign --force --sign "${SIGN_ID}" --identifier "${HELPER_LABEL}" "${HELPER_SRC}"
codesign --force --deep --sign "${SIGN_ID}" "${APP_DIR}"
codesign --verify --deep --strict "${APP_DIR}" && echo "OK: App-Signatur gueltig."
codesign --verify --strict "${HELPER_SRC}" && echo "OK: Helper-Signatur gueltig."
if xattr -r "${APP_DIR}" 2>/dev/null | grep -q "com.apple.quarantine"; then
  echo "FEHLER: Staging-App-Bundle traegt noch com.apple.quarantine." >&2
  exit 3
fi

if [[ ${VERIFY_ONLY} -eq 1 ]]; then
  echo "OK: --verify-only bestanden (App-Bundle, Helper-Binary, Quarantaene und Signatur verifiziert)."
  exit 0
fi

# --- 3. LaunchDaemon-Plist --------------------------------------------------
PLIST_TMP="${BUILD_DIR}/${HELPER_LABEL}.plist"
cat > "${PLIST_TMP}" << PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key><string>${HELPER_LABEL}</string>
  <key>ProgramArguments</key>
  <array>
    <string>${HELPER_BIN_DEST}</string>
  </array>
  <key>RunAtLoad</key><true/>
  <key>KeepAlive</key><true/>
  <key>ThrottleInterval</key><integer>5</integer>
  <key>StandardOutPath</key><string>${HELPER_LOG}</string>
  <key>StandardErrorPath</key><string>${HELPER_LOG}</string>
</dict>
</plist>
PLIST
xattr -cr "${PLIST_TMP}" 2>/dev/null || true

# --- 4. Laufende Dienste stoppen + Installieren (ein einziger Admin-Dialog) -
echo "-> Stoppe alte Dienste und installiere ${APP_NAME}.app + Privileged Helper ..."
run_as_root "
  set -e
  /usr/bin/pkill -f '${APP_NAME}.app/Contents/MacOS/${EXEC_NAME}' 2>/dev/null || true
  /bin/launchctl bootout system/${HELPER_LABEL} 2>/dev/null || true
  /bin/launchctl unload -w '${HELPER_PLIST_DEST}' 2>/dev/null || true
  for old in ${LEGACY_LABELS[*]}; do
    /bin/launchctl bootout system/\$old 2>/dev/null || true
    /bin/launchctl unload -w '/Library/LaunchDaemons/'\$old'.plist' 2>/dev/null || true
  done
  for _ in 1 2 3 4 5 6 7 8 9 10; do
    /bin/launchctl print system/${HELPER_LABEL} >/dev/null 2>&1 || break
    /bin/sleep 0.3
  done
  /usr/bin/pkill -9 -f 'PrivilegedHelperTools/${HELPER_LABEL}' 2>/dev/null || true
  for old in ${LEGACY_LABELS[*]}; do
    /usr/bin/pkill -9 -f 'PrivilegedHelperTools/'\$old 2>/dev/null || true
  done
  /bin/mkdir -p /Library/PrivilegedHelperTools /Library/LaunchDaemons /var/run/wireguard
  /bin/rm -rf '${DEST_DIR}/${APP_NAME}.app'
  /bin/cp -R '${APP_DIR}' '${DEST_DIR}/'
  /usr/bin/xattr -cr '${DEST_DIR}/${APP_NAME}.app' 2>/dev/null || true
  /bin/rm -f '${HELPER_BIN_DEST}'
  /bin/cat '${HELPER_SRC}' > '${HELPER_BIN_DEST}'
  /usr/bin/xattr -cr '${HELPER_BIN_DEST}' 2>/dev/null || true
  /usr/sbin/chown root:wheel '${HELPER_BIN_DEST}'
  /bin/chmod 755 '${HELPER_BIN_DEST}'
  /bin/cp '${PLIST_TMP}' '${HELPER_PLIST_DEST}'
  /usr/bin/xattr -cr '${HELPER_PLIST_DEST}' 2>/dev/null || true
  /usr/sbin/chown root:wheel '${HELPER_PLIST_DEST}'
  /bin/chmod 644 '${HELPER_PLIST_DEST}'
  /bin/rm -f /private/etc/sudoers.d/wireguard-manager /private/etc/sudoers.d/wireguard-manager-* 2>/dev/null || true
  for old in ${LEGACY_LABELS[*]}; do
    /bin/rm -f '/Library/LaunchDaemons/'\$old'.plist' '/Library/PrivilegedHelperTools/'\$old '/var/run/'\$old'.sock'
  done
  /bin/launchctl enable system/${HELPER_LABEL} 2>/dev/null || true
  /bin/launchctl bootstrap system '${HELPER_PLIST_DEST}'
  /bin/launchctl kickstart -k system/${HELPER_LABEL}
"

# --- 5. Socket-Ping (nc, kein python3) --------------------------------------
helper_answers() {
  local resp
  resp="$(printf '{"op":"ping"}\n' | /usr/bin/nc -U -w 2 "${HELPER_SOCKET}" 2>/dev/null || true)"
  [[ "${resp}" == *'"ok":true'* ]]
}

HELPER_OK=0
for _ in $(seq 1 50); do
  if helper_answers; then HELPER_OK=1; break; fi
  sleep 0.2
done

# --- 6. Bedingungsloses Rollback gegen jede 10s-Loop ------------------------
if [[ ${HELPER_OK} -ne 1 ]]; then
  echo "FEHLER: Helper antwortet nicht auf ${HELPER_SOCKET} - entlade LaunchDaemon wieder." >&2
  run_as_root "
    /bin/launchctl bootout system/${HELPER_LABEL} 2>/dev/null || true
    /bin/launchctl unload -w '${HELPER_PLIST_DEST}' 2>/dev/null || true
  " || true
  echo "--- letzte Zeilen ${HELPER_LOG} ---" >&2
  tail -n 20 "${HELPER_LOG}" 2>/dev/null >&2 || true
  exit 2
fi

# --- 7. Verifikation --------------------------------------------------------
INSTALLED="${DEST_DIR}/${APP_NAME}.app"
codesign --verify --deep --strict "${INSTALLED}" && echo "OK: Installierte App korrekt signiert."
codesign --verify --strict "${HELPER_BIN_DEST}" && echo "OK: Installierter Helper korrekt signiert."
if xattr -r "${INSTALLED}" 2>/dev/null | grep -q "com.apple.quarantine"; then
  echo "FEHLER: App-Bundle traegt noch com.apple.quarantine." >&2
  exit 3
fi
if xattr "${HELPER_BIN_DEST}" 2>/dev/null | grep -q "com.apple.quarantine"; then
  echo "FEHLER: Helper traegt noch com.apple.quarantine." >&2
  exit 3
fi
echo "OK: Helper ohne Quarantaene, LaunchDaemon laeuft (${HELPER_SOCKET})."
echo ""
echo "OK: Installation abgeschlossen (native App, keine /etc/sudoers-Aenderungen)."
echo "  Starten: open \"${INSTALLED}\""
echo "  Hinweis: Fuer echte Tunnel 'brew install wireguard-go wireguard-tools' benoetigen."
