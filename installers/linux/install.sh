#!/usr/bin/env bash
set -euo pipefail

APP_DIR="/opt/wireguard-manager"
SERVICE_NAME="wireguard-manager-helper.service"
SERVICE_FILE="/etc/systemd/system/${SERVICE_NAME}"
DESKTOP_FILE="/usr/share/applications/wireguard-manager.desktop"
ICON_FILE="/usr/share/icons/hicolor/256x256/apps/wireguard-manager.png"
BIN_LINK="/usr/local/bin/wireguard-manager"

if [[ "${1:-}" == "--uninstall" ]]; then
  echo "Deinstalliere WireGuard Manager …"
  systemctl disable --now "${SERVICE_NAME}" 2>/dev/null || true
  rm -f "${SERVICE_FILE}" "${DESKTOP_FILE}" "${ICON_FILE}" "${BIN_LINK}"
  rm -rf "${APP_DIR}" /run/wireguard-manager
  systemctl daemon-reload 2>/dev/null || true
  echo "✓ WireGuard Manager wurde vollständig entfernt."
  exit 0
fi

if [[ $EUID -ne 0 ]]; then
  echo "Bitte mit Root-Rechten ausführen: sudo $0"
  exit 1
fi

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
ARCH="$(uname -m)"
RID="linux-x64"
[[ "${ARCH}" == "aarch64" || "${ARCH}" == "arm64" ]] && RID="linux-arm64"

mkdir -p "${APP_DIR}"

if [[ -f "${SCRIPT_DIR}/WireguardManager" && -f "${SCRIPT_DIR}/WireguardManager.Helper" ]]; then
  echo "Installiere vorgebaute Binaries aus ${SCRIPT_DIR} …"
  cp -a "${SCRIPT_DIR}/." "${APP_DIR}/"
elif [[ -f "${REPO_ROOT}/WireguardManager.slnx" ]] && command -v dotnet >/dev/null 2>&1; then
  echo "Baue Self-Contained-Binaries für ${RID} …"
  dotnet publish "${REPO_ROOT}/src/WireguardManager.App/WireguardManager.App.csproj" \
    -c Release -r "${RID}" --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "${APP_DIR}"
  dotnet publish "${REPO_ROOT}/src/WireguardManager.Helper/WireguardManager.Helper.csproj" \
    -c Release -r "${RID}" --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "${APP_DIR}"
else
  echo "Fehler: Weder vorgebaute Binaries noch .NET 10 SDK gefunden."
  exit 1
fi

chmod 755 "${APP_DIR}/WireguardManager" "${APP_DIR}/WireguardManager.Helper"
ln -sf "${APP_DIR}/WireguardManager" "${BIN_LINK}"

if [[ -f "${REPO_ROOT}/src/WireguardManager.App/Assets/app-icon-256.png" ]]; then
  mkdir -p "$(dirname "${ICON_FILE}")"
  cp "${REPO_ROOT}/src/WireguardManager.App/Assets/app-icon-256.png" "${ICON_FILE}"
elif [[ -f "${APP_DIR}/app-icon-256.png" ]]; then
  mkdir -p "$(dirname "${ICON_FILE}")"
  cp "${APP_DIR}/app-icon-256.png" "${ICON_FILE}"
fi

cat << DESKTOP > "${DESKTOP_FILE}"
[Desktop Entry]
Type=Application
Version=1.0
Name=WireGuard Manager
Comment=WireGuard VPN Manager mit Abhängigkeiten, Live-Statistiken und Tray-Steuerung
Exec=${APP_DIR}/WireguardManager
Icon=wireguard-manager
Terminal=false
Categories=Network;Utility;
StartupNotify=true
DESKTOP

cat << UNIT > "${SERVICE_FILE}"
[Unit]
Description=WireGuard Manager Privileged Helper Daemon
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
ExecStart=${APP_DIR}/WireguardManager.Helper
Restart=on-failure
RestartSec=2
RuntimeDirectory=wireguard-manager
RuntimeDirectoryMode=0755

[Install]
WantedBy=multi-user.target
UNIT

systemctl daemon-reload
systemctl enable --now "${SERVICE_NAME}"

echo "✓ WireGuard Manager & Privileged Helper (systemd) erfolgreich installiert."
echo "  Starten über Anwendungsmenü oder: wireguard-manager"
