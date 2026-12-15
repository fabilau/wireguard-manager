<div align="center">

<img src="docs/images/logo.png" alt="WireGuard Manager Logo" width="128" height="128" />

# WireGuard Manager

**Deine WireGuard-Tunnel. Ein Klick. Drei Plattformen. Null Terminal-Gefrickel.**

Eine moderne, federleichte Desktop-App zur komfortablen Verwaltung mehrerer paralleler WireGuard-Tunnel unter **macOS**, **Windows** und **Linux** – mit System-Tray-Popover, intelligenten Tunnel-Abhängigkeiten, Live-Statistiken und sauberer Hintergrund-Privilegierung ohne `/etc/sudoers`.

[![Platforms](https://img.shields.io/badge/Platforms-macOS%20%7C%20Windows%20%7C%20Linux-2563EB?style=for-the-badge)](README.md#plattform-architektur)
[![Vibe Coded](https://img.shields.io/badge/Vibe--Coded-KI--gest%C3%BCtzt%20entwickelt-8B5CF6?style=for-the-badge)](README.md#transparenzhinweis-vibe-code-software)
[![License: PolyForm Noncommercial 1.0.0](https://img.shields.io/badge/License-PolyForm%20Noncommercial%201.0.0-059669?style=for-the-badge)](LICENSE)

<br />

<img src="docs/images/screenshot-main.png" alt="WireGuard Manager Hauptfenster mit aktiven Tunneln, Abhängigkeiten und Live-Statistiken" width="860" />

</div>

---

> **Hinweis – Vibe-Code-Software:**
> Dieses Projekt ist vollständig als **Vibe-Code-Software** (KI-gestützt im iterativen Prompt-und-Test-Workflow) entstanden. Es wurde für den praktischen Alltag gebaut, ausführlich ausprobiert und offen geteilt – ersetzt aber kein klassisches Enterprise-Sicherheitsaudit. Siehe [Transparenzhinweis: Vibe-Code-Software](#transparenzhinweis-vibe-code-software).

---

## Warum WireGuard Manager?

Standard-WireGuard-Clients zeigen oft nur simple Ein/Aus-Schalter – sobald du mehrere Tunnel gleichzeitig betreibst, Tunnel aufeinander aufbauen oder Konfigurationsdateien sauber pflegen willst, landet man schnell wieder in der Konsole.

**WireGuard Manager** bringt Ruhe und Übersicht in dein VPN-Setup:

- **Sofort griffbereit im System-Tray:** Ein Linksklick öffnet ein schlankes Mini-Fenster direkt an der Menüleiste bzw. Taskleiste – mit flüssiger **38-Slice-Flaschengeist-Animation (Genie-Effekt)**. Bei Fokusverlust gleitet es automatisch wieder zurück; per Klick auf **Abdocken** wechselst du jederzeit ins vollwertige Desktop-Fenster.
- **Mehrere Tunnel gleichzeitig – mit Köpfchen:** Verwalte beliebig viele `.conf`-Profile parallel und definiere **Tunnel-Abhängigkeiten** (inkl. automatischer Zykluserkennung). Startest du einen Tunnel, der einen Basis-Tunnel benötigt, baut WireGuard Manager die Kette automatisch in der richtigen Reihenfolge auf.
- **Echtzeit-Einblick statt Blindflug:** Live-Anzeige für aktive/gesamte Tunnel, RX/TX-Traffic, letzten Handshake, Endpunkt, Interface-Name, `AllowedIPs` sowie integrierter **Log-Viewer**.
- **Verlustfreier Config-Editor & Aliase:** Bearbeite `[Interface]` und beliebig viele `[Peer]`-Abschnitte strukturiert in der Oberfläche. Eigene Optionen (`PostUp`, `PreDown` und beliebige weitere Schlüssel) bleiben beim Speichern vollständig erhalten. Vergib sprechende **Anzeigenamen (Aliase)**, ohne deine `.conf`-Dateinamen zu verändern.
- **Komfortable Sicherheit statt Passwort-Spam:** Kein unsauberes `/etc/sudoers` – ein lokal getrennter, streng getypter Hintergrunddienst übernimmt ausschließlich die nötigen WireGuard-Operationen. Einmalige Sitzungsfreigabe per **Touch ID**, **Windows Hello** oder **Polkit/PAM** genügt.
- **Autostart im Stillen:** Direkt in der Kopfzeile, im Tray-Menü oder in den Einstellungen aktivierbar – startet unauffällig im `--tray`-Modus direkt beim Anmelden.

---

## Einblicke in die Oberfläche

### Kompaktes Tray-Mini-Fenster (Popover-Modus)

Direkt aus dem System-Tray heraus behältst du alle Tunnel, Abhängigkeiten und Live-Traffic im Blick – und wechselst bei Bedarf mit einem Klick auf **Abdocken** in das klassische Desktop-Fenster.

<div align="center">
  <img src="docs/images/screenshot-tray.png" alt="WireGuard Manager im kompakten Tray-Mini-Fenster" width="760" />
</div>

### Verlustfreier Config-Editor & Protokoll-Ansicht

<table>
  <tr>
    <td width="50%" valign="top" align="center">
      <strong>Strukturierter Config-Editor</strong><br />
      <sub><code>[Interface]</code>, <code>[Peer]</code> und eigene Optionen wie <code>PostUp</code> verlustfrei bearbeiten</sub><br /><br />
      <img src="docs/images/screenshot-editor.png" alt="Verlustfreier WireGuard Config-Editor" width="100%" />
    </td>
    <td width="50%" valign="top" align="center">
      <strong>Protokoll &amp; Einstellungen</strong><br />
      <sub>Nachvollziehbare Abhängigkeitsketten, Config-Ordner und Autostart im Griff</sub><br /><br />
      <img src="docs/images/screenshot-logs.png" alt="Protokoll-Viewer und Einstellungen" width="100%" />
    </td>
  </tr>
</table>

---

## Funktionsübersicht

| Funktion | Beschreibung |
| :--- | :--- |
| **Multi-Tunnel-Verwaltung** | Liest alle `*.conf`-Dateien aus dem Standardpfad oder einem frei wählbaren Konfigurationsordner |
| **Tunnel-Abhängigkeiten** | Startet erforderliche Basis-Tunnel automatisch vorab und verhindert Konfigurationszyklen |
| **Aliase (Anzeigenamen)** | Beliebige lesbare Namen pro Tunnel, ohne die zugrunde liegende `.conf`-Datei umzubenennen |
| **Live-Statistiken & Logs** | RX/TX-Datenmengen, letzter Handshake, Endpunkt, Interface, `AllowedIPs` & integrierter Log-Viewer |
| **Dynamischer Config-Editor** | Strukturierte `[Interface]`- & `[Peer]`-Felder inkl. verlustfreier Übernahme benutzerdefinierter Keys |
| **Tray-Popover & Abdocken** | Kompaktes Mini-Fenster am Tray mit Genie-Animation, Auto-Hide bei Fokusverlust & Desktop-Modus |
| **Biometrische / OS-Freigabe** | Einmalige Sitzungsentsperrung via Touch ID (macOS), Windows Hello (Windows) oder Polkit/PAM (Linux) |
| **Autostart beim Login** | Nativ integriert: LaunchAgent (macOS), Registry `HKCU\...\Run` (Windows), XDG Autostart (Linux) |
| **Demo-Modus (`--demo`)** | Vollständiger UI- und Workflow-Test ohne echte Kernel-Tunnel oder Administratorrechte |

---

## Plattform-Architektur

Statt eines behäbigen Electron-Wrappers setzt WireGuard Manager auf schnelle, plattformgerechte Technologien:

- **macOS (`macos-native/`):**
  100 % native **SwiftUI / AppKit**-App mit nativem `NSStatusBar`-Icon, 38-Slice-Genie-Animation, `LocalAuthentication` (**Touch ID**) und eigenem **LaunchDaemon**-Helper über Unix-Socket – extrem leichtgewichtig und komplett ohne .NET-Overhead.
- **Windows & Linux (`src/`):**
  Moderne **.NET 10 + Avalonia UI**-Desktop-App mit identischem Bedienkonzept und getrenntem Hintergrunddienst (`WireguardManager.Helper`):
  - **Windows:** Windows-Dienst + Named Pipe mit strikter ACL + Windows Hello
  - **Linux:** `systemd`-Dienst + Unix-Socket + Polkit/PAM

### Standard-Konfigurationspfade

- **macOS:** `/opt/homebrew/etc/wireguard`
- **Windows:** `C:\ProgramData\WireGuard\Configurations`
- **Linux:** `/etc/wireguard`

*(Alle Pfade lassen sich in den App-Einstellungen oder per `--config-dir` jederzeit anpassen.)*

---

## Installation

### Fertige Releases (empfohlen)

Über die **GitHub Releases** stehen vorgefertigte, eigenständige Pakete inkl. `SHA256SUMS.txt` für alle 6 Zielplattformen bereit:

- **Windows:** `WireguardManager-<tag>-win-x64.zip` · `win-arm64.zip`
- **Linux:** `WireguardManager-<tag>-linux-x64.zip` · `linux-arm64.zip`
- **macOS:** `WireguardManager-<tag>-macos-arm64.zip` (Apple Silicon) · `macos-x64.zip` (Intel)

Nach dem Entpacken genügt das jeweilige Installationsskript (Installation & saubere Deinstallation inklusive):

| Plattform | Installieren | Deinstallieren |
| :--- | :--- | :--- |
| **macOS** | `./installers/macos/install.sh` | `./installers/macos/install.sh --uninstall` |
| **Linux** | `sudo ./installers/linux/install.sh` | `sudo ./installers/linux/install.sh --uninstall` |
| **Windows** | `.\installers\windows\install.ps1` | `.\installers\windows\install.ps1 -Uninstall` |

*(Im entpackten Release-Archiv liegt das passende `install.sh` bzw. `install.ps1` direkt im Wurzelverzeichnis.)*

---

## Entwicklung & Build aus dem Quellcode

### Voraussetzungen

- **Windows / Linux:** [.NET 10 SDK](https://dotnet.microsoft.com/)
- **macOS (native App):** Xcode Command Line Tools (`swiftc`, `codesign`) – kein .NET erforderlich

### Bauen, testen & im Demo-Modus starten

```bash
# Solution bauen & Unit-Tests ausführen
dotnet build WireguardManager.slnx
dotnet test WireguardManager.slnx

# Gefahrlos im Demo-Modus ausprobieren (ohne Kernel-TUN; optional --undocked oder --tray)
dotnet run --project src/WireguardManager.App -- --config-dir ./sample-configs --demo
```

### Self-Contained Release-Builds erstellen

```bash
# Linux (x64 oder arm64)
dotnet publish src/WireguardManager.App -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/linux-x64
dotnet publish src/WireguardManager.Helper -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/linux-x64

# Windows (x64 oder arm64)
dotnet publish src/WireguardManager.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/win-x64
dotnet publish src/WireguardManager.Helper -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/win-x64

# macOS (nativ SwiftUI/AppKit – baut, signiert lokal & installiert)
./installers/macos/install.sh
```

---

## CI & automatische Multi-OS-Releases

In `.github/workflows/` sind zwei Workflows eingerichtet:

- **`ci.yml` (CI – Build & Test):** Baut die gesamte Solution inkl. macOS-Bundle und führt die Unit-Tests bei jedem Push/Pull-Request auf `main` unter **Ubuntu**, **Windows** und **macOS** aus.
- **`release.yml` (Release – Multi-OS Build):** Führt zunächst die Unit-Tests aus, baut anschließend alle 6 Plattform-Archive inkl. Installer und erstellt vollautomatisch ein GitHub Release inklusive `SHA256SUMS.txt`.

Auslösen eines neuen Releases per Tag oder manuell über **Actions → Release (Multi-OS Build) → Run workflow**:

```bash
git tag v3.1.2
git push origin v3.1.2
```

---

## Transparenzhinweis: Vibe-Code-Software

Dieses Projekt ist **Vibe-Code-Software** – entwickelt im engen Zusammenspiel mit KI-Coding-Assistenten durch schrittweises Spezifizieren, Ausprobieren, Testen und Nachschärfen.

Was das für dich bedeutet:

- **Ehrlich & offen:** Architektur, UI-Code, Plattform-Helper und Installer sind überwiegend KI-generiert und anschließend praktisch getestet worden.
- **Keine Garantie / kein formales Audit:** Da WireGuard Manager mit Netzwerkkonfigurationen und einem lokalen privilegierten Hintergrunddienst arbeitet, prüfe den Quellcode bitte eigenverantwortlich, bevor du ihn in sensiblen Umgebungen einsetzt.
- **Nutzung auf eigene Verantwortung:** Die Software wird „wie besehen“ (*as is*) ohne Gewährleistung bereitgestellt. Feedback, Bugreports und Verbesserungen sind dennoch jederzeit willkommen!

---

## Lizenz

Dieses Projekt steht unter der **[PolyForm Noncommercial License 1.0.0](LICENSE)** (`PolyForm-Noncommercial-1.0.0`).

Kurz zusammengefasst *(rechtlich verbindlich ist ausschließlich der vollständige Lizenztext in [`LICENSE`](LICENSE))*:

- **Erlaubt:** Nutzung, Veränderung und Weitergabe für **nicht-kommerzielle Zwecke** – z. B. private Nutzung, Hobby-Projekte, Lernen, Forschung, Bildungseinrichtungen und gemeinnützige Organisationen.
- **Nicht erlaubt:** Kommerzielle Nutzung oder kommerzielle Weiterverwertung ohne gesonderte Erlaubnis.
- **Hinweispflicht & Haftungsausschluss:** Bei Weitergabe müssen die Lizenzbedingungen bzw. der Link zur PolyForm Noncommercial License 1.0.0 beigefügt werden; die Software kommt ohne jegliche Gewährleistung.

Vollständiger Lizenztext: [`LICENSE`](LICENSE) · Offizielle Referenz: <https://polyformproject.org/licenses/noncommercial/1.0.0>
