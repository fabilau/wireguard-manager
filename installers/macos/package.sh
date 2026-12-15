#!/usr/bin/env bash
# ============================================================================
# WireGuard Manager - macOS Native Release Packager
#
# Baut die native SwiftUI/AppKit App + Privileged Helper, packt sie in das
# korrekte .app-Bundle (inkl. Contents/Library/LaunchServices/<helper>),
# signiert und verifiziert alles und erstellt das fertige Release-ZIP.
#
# Verwendung:
#   ./installers/macos/package.sh --version 3.1.2 --arch arm64 --out dist
# ============================================================================
set -euo pipefail

APP_NAME="Wireguard Manager"
BUNDLE_ID="de.gx10.wireguard-manager"
EXEC_NAME="WireguardManager"
HELPER_LABEL="de.gx10.wireguard-manager.helper"

VERSION="3.1.2"
TAG=""
ARCH="$(uname -m)"
OUT_DIR="dist"
SIGN_ID="-"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --version) VERSION="$2"; shift 2 ;;
    --tag)     TAG="$2"; shift 2 ;;
    --arch)    ARCH="$2"; shift 2 ;;
    --out)     OUT_DIR="$2"; shift 2 ;;
    --sign)    SIGN_ID="$2"; shift 2 ;;
    -h|--help)
      sed -n '2,14p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
      exit 0 ;;
    *) echo "Unbekannte Option: $1" >&2; exit 1 ;;
  esac
done

VERSION="${VERSION#v}"
if [[ -z "${TAG}" ]]; then
  TAG="v${VERSION}"
fi

case "${ARCH}" in
  arm64)  SUFFIX="macos-arm64" ;;
  x86_64) SUFFIX="macos-x64" ;;
  *) echo "Unbekannte Architektur: ${ARCH} (erwartet: arm64 oder x86_64)" >&2; exit 1 ;;
esac

command -v swiftc >/dev/null || { echo "Fehler: swiftc fehlt." >&2; exit 1; }
command -v codesign >/dev/null || { echo "Fehler: codesign fehlt." >&2; exit 1; }
command -v zip >/dev/null || { echo "Fehler: zip fehlt." >&2; exit 1; }

WORK_DIR="$(mktemp -d)"
trap 'rm -rf "${WORK_DIR}"' EXIT

STAGE="${WORK_DIR}/stage"
APP="${STAGE}/${APP_NAME}.app"
mkdir -p "${APP}/Contents/MacOS" \
         "${APP}/Contents/Resources" \
         "${APP}/Contents/Library/LaunchServices" \
         "${OUT_DIR}"

echo "-> Kompiliere native macOS-App & Helper (${ARCH}, Version ${VERSION}) ..."
echo "-> $(swiftc --version | head -n 1)"

swiftc -O -parse-as-library -target "${ARCH}-apple-macos14.0" \
  "${REPO_ROOT}/macos-native/helper/HelperMain.swift" \
  -o "${APP}/Contents/Library/LaunchServices/${HELPER_LABEL}"

swiftc -O -parse-as-library -target "${ARCH}-apple-macos14.0" \
  "${REPO_ROOT}/macos-native/src"/*.swift \
  -framework AppKit -framework SwiftUI -framework LocalAuthentication \
  -o "${APP}/Contents/MacOS/${EXEC_NAME}"

cp "${REPO_ROOT}/macos-native/src/AppIcon.icns" "${APP}/Contents/Resources/AppIcon.icns"

cat > "${APP}/Contents/Info.plist" << PLIST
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

chmod 755 "${APP}/Contents/MacOS/${EXEC_NAME}" \
          "${APP}/Contents/Library/LaunchServices/${HELPER_LABEL}"

cp "${REPO_ROOT}/installers/macos/install.sh" "${STAGE}/install.sh"
cp "${REPO_ROOT}/README.md" "${STAGE}/README.md"
if [[ -f "${REPO_ROOT}/LICENSE" ]]; then
  cp "${REPO_ROOT}/LICENSE" "${STAGE}/LICENSE"
fi
printf '%s' "${VERSION}" > "${STAGE}/VERSION"
chmod 755 "${STAGE}/install.sh"

xattr -cr "${STAGE}" 2>/dev/null || true

codesign --force --sign "${SIGN_ID}" --identifier "${HELPER_LABEL}" \
  "${APP}/Contents/Library/LaunchServices/${HELPER_LABEL}"
codesign --force --deep --sign "${SIGN_ID}" "${APP}"
codesign --verify --deep --strict --verbose=2 "${APP}"
codesign --verify --strict --verbose=2 "${APP}/Contents/Library/LaunchServices/${HELPER_LABEL}"

# Smoke-Test des Installers ohne Root auf dem fertigen Staging-Verzeichnis
"${STAGE}/install.sh" --verify-only

OUT_ABS="$(cd "${OUT_DIR}" && pwd)"
ZIP_PATH="${OUT_ABS}/WireguardManager-${TAG}-${SUFFIX}.zip"
rm -f "${ZIP_PATH}"
(cd "${STAGE}" && zip -r -y "${ZIP_PATH}" .)

# Verifiziere Pflichtdateien direkt im fertigen ZIP
ZIP_LIST="$(unzip -Z1 "${ZIP_PATH}")"
for req in \
  "${APP_NAME}.app/Contents/MacOS/${EXEC_NAME}" \
  "${APP_NAME}.app/Contents/Library/LaunchServices/${HELPER_LABEL}" \
  "${APP_NAME}.app/Contents/Resources/AppIcon.icns" \
  "${APP_NAME}.app/Contents/Info.plist" \
  "install.sh" \
  "README.md" \
  "LICENSE" \
  "VERSION"; do
  if ! printf '%s\n' "${ZIP_LIST}" | grep -Fxq "${req}"; then
    echo "FEHLER: Pflichtdatei fehlt im Release-ZIP: ${req}" >&2
    exit 1
  fi
done

echo "OK: Verifiziertes Release-Archiv erstellt: ${ZIP_PATH}"
ls -lh "${ZIP_PATH}"
