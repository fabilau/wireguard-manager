# WireGuard Manager (Cross-Platform: Windows · Linux · macOS)

Plattformübergreifende Desktop-App (.NET 10 + Avalonia UI) zur komfortablen Verwaltung von WireGuard-Tunneln mit einheitlicher moderner UI für **Windows**, **Linux** und **macOS**.

## Funktionen

- **Mehrere parallele Tunnel:** Liest alle `*.conf`-Dateien aus dem Standardverzeichnis (`/etc/wireguard` unter Linux, `C:\ProgramData\WireGuard\Configurations` unter Windows, `/opt/homebrew/etc/wireguard` unter macOS – oder frei konfigurierbar in den Einstellungen).
- **Tunnel-Abhängigkeiten:** Pro Tunnel lassen sich Abhängigkeiten festlegen (inkl. Zykluserkennung). Beim Verbinden werden erforderliche Basis-Tunnel automatisch zuerst gestartet.
- **Alternative Anzeigenamen (Aliase):** Tunnel können beliebig umbenannt werden, ohne den Dateinamen der `.conf`-Datei zu verändern.
- **Live-Statistiken & Status:** Zeigt aktive/gesamte Tunnel, RX/TX-Traffic, letzten Handshake, Endpunkt, Interface-Namen und `AllowedIPs`.
- **Dynamischer Config-Editor:** Strukturierte Felder für `[Interface]` und beliebig viele `[Peer]`-Abschnitte sowie dynamische **Weitere Felder** (`PostUp`, `PreDown`, benutzerdefinierte Keys) – unbekannte Schlüssel bleiben beim Speichern vollständig erhalten.
- **System-Tray mit Mini-Fenster, Flaschengeist-Animation & Abdocken:**
  - Linksklick auf das Tray-Icon öffnet die kompakte Mini-Ansicht direkt am Tray mit 38-Slice-Flaschengeist-Animation (Genie-Effekt).
  - Bei Fokusverlust fährt das Mini-Fenster automatisch wieder ins Tray zurück.
  - Über **Abdocken** / **Ins Tray** lässt sich jederzeit zwischen normalem Desktop-Fenster und Tray-Popover wechseln.
- **Autostart beim Anmelden:** Direkt in der Kopfzeile, im Tray-Menü und in den Einstellungen schaltbar:
  - **Linux:** XDG Autostart (`~/.config/autostart/wireguard-manager.desktop`)
  - **Windows:** Registry (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run\WireguardManager`)
  - **macOS:** LaunchAgent (`~/Library/LaunchAgents/de.gx10.wireguard-manager.plist`)
- **Saubere Privilegierung ohne `/etc/sudoers`:**
  - Ein eigener lokaler Hintergrunddienst (`WireguardManager.Helper`) kapselt streng getypte WireGuard-Operationen (Linux: `systemd` + Unix-Socket, Windows: Windows-Dienst + Named Pipe ACL, macOS: `LaunchDaemon` + Unix-Socket).
  - Einmalige Sitzungsfreigabe (Windows Hello / Polkit / Touch ID) statt ständiger Passwortabfragen.

## Entwicklung & Build

Voraussetzung: [.NET 10 SDK](https://dotnet.microsoft.com/)

```bash
# Build & Unit-Tests
dotnet build WireguardManager.slnx
dotnet test WireguardManager.slnx

# Starten (optional mit --demo für Testbetrieb ohne Kernel-TUN, --undocked oder --tray)
dotnet run --project src/WireguardManager.App -- --config-dir ./sample-configs --demo
```

### Self-Contained Release-Builds

```bash
# Linux (x64 / arm64)
dotnet publish src/WireguardManager.App -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/linux-x64
dotnet publish src/WireguardManager.Helper -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/linux-x64

# Windows (x64 / arm64)
dotnet publish src/WireguardManager.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/win-x64
dotnet publish src/WireguardManager.Helper -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/win-x64

# macOS (arm64 / x64)
dotnet publish src/WireguardManager.App -c Release -r osx-arm64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/osx-arm64
dotnet publish src/WireguardManager.Helper -c Release -r osx-arm64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/osx-arm64
```

## Installation

- **Linux:** `sudo ./installers/linux/install.sh` (Deinstallation: `sudo ./installers/linux/install.sh --uninstall`)
- **Windows:** PowerShell `.\installers\windows\install.ps1` (Deinstallation: `.\installers\windows\install.ps1 -Uninstall`)
- **macOS:** `./installers/macos/install.sh` (Deinstallation: `./installers/macos/install.sh --uninstall`)
