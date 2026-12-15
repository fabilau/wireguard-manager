<div align="center">

<img src="docs/images/logo.png" alt="WireGuard Manager Logo" width="128" height="128" />

# WireGuard Manager

**Your WireGuard tunnels. One click. Three platforms. Zero terminal hassle.**

A modern, lightweight desktop application for effortlessly managing multiple concurrent WireGuard tunnels on **macOS**, **Windows**, and **Linux** — featuring a system-tray popover, smart tunnel dependency chains, real-time traffic statistics, and clean background privilege separation without `/etc/sudoers`.

[![Platforms](https://img.shields.io/badge/Platforms-macOS%20%7C%20Windows%20%7C%20Linux-2563EB?style=for-the-badge)](#platform-architecture)
[![Vibe Coded](https://img.shields.io/badge/Vibe--Coded-AI--Assisted%20Development-8B5CF6?style=for-the-badge)](#transparency-notice-vibe-code-software)
[![License: PolyForm Noncommercial 1.0.0](https://img.shields.io/badge/License-PolyForm%20Noncommercial%201.0.0-059669?style=for-the-badge)](LICENSE)

<br />

<img src="docs/images/screenshot-main.png" alt="WireGuard Manager main window showing active tunnels, dependencies, and live traffic statistics" width="860" />

</div>

---

> **Notice — Vibe-Code Software:**
> This project was created entirely as **Vibe-Code software** (built with AI assistance in an iterative prompt-and-test workflow). It was crafted for practical everyday use, tested thoroughly across platforms, and shared openly — however, it does not replace a formal enterprise security audit. See [Transparency Notice: Vibe-Code Software](#transparency-notice-vibe-code-software).

---

## Why WireGuard Manager?

Standard WireGuard clients often give you little more than a bare on/off switch — the moment you run multiple tunnels simultaneously, chain tunnels that depend on one another, or maintain custom configuration keys, you end up right back in the terminal.

**WireGuard Manager** brings calm, clarity, and speed to your VPN setup:

- **Always at your fingertips in the system tray:** A single left-click opens a sleek mini window anchored right to your menu bar or taskbar — complete with a smooth **38-slice Genie animation**. It glides back out of the way automatically when focus is lost, and you can switch to the full desktop window anytime with one click on **Undock**.
- **Multiple tunnels at once — with intelligence:** Manage as many `.conf` profiles in parallel as you need and define **tunnel dependencies** (with automatic cycle detection). When you start a tunnel that relies on a base tunnel, WireGuard Manager automatically brings up the entire chain in the right order.
- **Real-time visibility instead of guesswork:** Live overview of active/total tunnels, RX/TX transfer counters, latest handshake, endpoint, interface name, `AllowedIPs`, plus a built-in **Log Viewer**.
- **Lossless Config Editor & Aliases:** Edit `[Interface]` and any number of `[Peer]` sections cleanly in the UI. Custom options (`PostUp`, `PreDown`, and any other unknown keys) are preserved losslessly on save. Assign friendly **display names (aliases)** without renaming your underlying `.conf` files.
- **Effortless security without password spam:** No messy `/etc/sudoers` edits — a locally isolated, strictly typed background helper handles only the required WireGuard operations. A single session unlock via **Touch ID**, **Windows Hello**, or **Polkit/PAM** is all it takes.
- **Silent autostart on login:** Toggleable directly from the header bar, tray menu, or settings — launches unobtrusively in `--tray` mode when you sign in.

---

## Interface Preview

### Compact Tray Mini Window (Popover Mode)

Keep every tunnel, dependency chain, and live traffic counter right in view from your system tray — and switch into the full desktop window whenever you want with a single click.

<div align="center">
  <img src="docs/images/screenshot-tray.png" alt="WireGuard Manager compact tray mini window" width="760" />
</div>

### Lossless Config Editor & Log Viewer

<table>
  <tr>
    <td width="50%" valign="top" align="center">
      <strong>Structured Config Editor</strong><br />
      <sub>Edit <code>[Interface]</code>, <code>[Peer]</code>, and custom options such as <code>PostUp</code> without losing keys</sub><br /><br />
      <img src="docs/images/screenshot-editor.png" alt="Lossless WireGuard Config Editor" width="100%" />
    </td>
    <td width="50%" valign="top" align="center">
      <strong>Logs &amp; Settings</strong><br />
      <sub>Inspect dependency chain activity, config directories, and autostart in one place</sub><br /><br />
      <img src="docs/images/screenshot-logs.png" alt="Log Viewer and Settings" width="100%" />
    </td>
  </tr>
</table>

---

## Feature Overview

| Feature | Description |
| :--- | :--- |
| **Multi-Tunnel Management** | Reads all `*.conf` profiles from the platform default path or any custom configuration directory |
| **Tunnel Dependencies** | Automatically starts required base tunnels first and blocks circular dependency graphs |
| **Display Aliases** | Assign human-friendly names to any tunnel without touching the underlying `.conf` filename |
| **Live Stats & Log Viewer** | Real-time RX/TX traffic, latest handshake, endpoint, interface name, `AllowedIPs`, and audit logs |
| **Dynamic Config Editor** | Structured `[Interface]` & `[Peer]` forms that losslessly preserve custom and unknown keys |
| **Tray Popover & Undock** | Compact tray mini window with Genie animation, focus-loss auto-hide, and full desktop window mode |
| **Biometric / OS Unlock** | One-time session unlock via Touch ID (macOS), Windows Hello (Windows), or Polkit/PAM (Linux) |
| **Native Login Autostart** | LaunchAgent (macOS), `HKCU\...\Run` Registry entry (Windows), and XDG Autostart (Linux) |
| **Demo Mode (`--demo`)** | Full UI and workflow walkthrough without real kernel tunnels or administrator privileges |

---

## Platform Architecture

Instead of wrapping a heavy browser in Electron, WireGuard Manager uses fast, platform-appropriate native technologies:

- **macOS (`macos-native/`):**
  100% native **SwiftUI / AppKit** application with a native `NSStatusBar` icon, 38-slice Genie animation, `LocalAuthentication` (**Touch ID**), and a dedicated **LaunchDaemon** helper communicating over a Unix domain socket — ultra-lightweight with zero .NET overhead.
- **Windows & Linux (`src/`):**
  Modern **.NET 10 + Avalonia UI** desktop application sharing the same clean workflow and an isolated background helper (`WireguardManager.Helper`):
  - **Windows:** Windows Service + ACL-restricted Named Pipe + Windows Hello
  - **Linux:** `systemd` service + Unix domain socket + Polkit/PAM

### Default Configuration Directories

- **macOS:** `/opt/homebrew/etc/wireguard`
- **Windows:** `C:\ProgramData\WireGuard\Configurations`
- **Linux:** `/etc/wireguard`

*(All paths can be customized anytime in the application settings or via `--config-dir`.)*

---

## Installation

### Pre-Built Releases (Recommended)

Ready-to-run, self-contained packages including `SHA256SUMS.txt` are built automatically for all 6 target platforms via **GitHub Releases** (and as downloadable CI artifacts on every `main` build):

- **Windows:** `WireguardManager-<tag>-win-x64.zip` · `win-arm64.zip`
- **Linux:** `WireguardManager-<tag>-linux-x64.zip` · `linux-arm64.zip`
- **macOS:** `WireguardManager-<tag>-macos-arm64.zip` (Apple Silicon) · `macos-x64.zip` (Intel)

After extracting the archive, run the included install script (clean uninstallation is built in):

| Platform | Install | Uninstall |
| :--- | :--- | :--- |
| **macOS** | `./installers/macos/install.sh` | `./installers/macos/install.sh --uninstall` |
| **Linux** | `sudo ./installers/linux/install.sh` | `sudo ./installers/linux/install.sh --uninstall` |
| **Windows** | `.\installers\windows\install.ps1` | `.\installers\windows\install.ps1 -Uninstall` |

*(Inside an extracted release archive, `install.sh` or `install.ps1` is located directly in the archive root.)*

---

## Development & Building from Source

### Prerequisites

- **Windows / Linux:** [.NET 10 SDK](https://dotnet.microsoft.com/)
- **macOS (native app):** Xcode Command Line Tools (`swiftc`, `codesign`) — no .NET SDK required

### Build, Test & Run in Demo Mode

```bash
# Build the solution & run unit tests
dotnet build WireguardManager.slnx
dotnet test WireguardManager.slnx

# Try safely in Demo Mode (no kernel tunnels; optionally add --undocked or --tray)
dotnet run --project src/WireguardManager.App -- --config-dir ./sample-configs --demo
```

### Build Self-Contained Release Packages

```bash
# Linux (x64 or arm64)
dotnet publish src/WireguardManager.App -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/linux-x64
dotnet publish src/WireguardManager.Helper -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/linux-x64

# Windows (x64 or arm64)
dotnet publish src/WireguardManager.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/win-x64
dotnet publish src/WireguardManager.Helper -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/win-x64

# macOS (native SwiftUI/AppKit — compiles, ad-hoc signs & installs)
./installers/macos/install.sh
```

---

## CI & Automated Multi-OS Releases

Two GitHub Actions workflows in `.github/workflows/` build and verify every platform automatically:

- **`ci.yml` (CI – Build, Test & Package All Platforms):** On every push or pull request to `main` (and via manual dispatch), builds and runs unit tests on **Ubuntu**, **Windows**, and **macOS**, then compiles, packages, and uploads build artifacts for all **6 target platforms** (`win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `macos-arm64`, `macos-x64`).
- **`release.yml` (Release – Multi-OS Build):** Runs unit tests, builds and verifies all 6 platform archives (including installers and license), generates `SHA256SUMS.txt`, and publishes a GitHub Release automatically.

Trigger a new release by pushing a version tag or running **Actions → Release (Multi-OS Build) → Run workflow**:

```bash
git tag v3.1.2
git push origin v3.1.2
```

---

## Transparency Notice: Vibe-Code Software

This project is **Vibe-Code software** — created in close collaboration with AI coding assistants through iterative specification, hands-on testing, and refinement.

What that means for you:

- **Open and transparent:** Architecture, UI code, platform helpers, and installers were largely AI-generated and then verified in real desktop environments.
- **No warranty / no formal security audit:** Because WireGuard Manager handles network configurations and runs a local privileged background helper, please review the source code yourself before deploying it in security-sensitive environments.
- **Use at your own risk:** This software is provided *"as is"* without warranties of any kind. Feedback, bug reports, and improvements are always welcome!

---

## License

This project is licensed under the **[PolyForm Noncommercial License 1.0.0](LICENSE)** (`PolyForm-Noncommercial-1.0.0`).

In short *(only the full text in [`LICENSE`](LICENSE) is legally binding)*:

- **Permitted:** Using, modifying, and redistributing the software for **noncommercial purposes** — such as personal use, hobby projects, learning, research, educational institutions, and charitable organizations.
- **Not permitted:** Commercial use or commercial redistribution without separate permission.
- **Required notices & no warranty:** Redistributions must retain the license notice or link to the PolyForm Noncommercial License 1.0.0, and the software comes with no warranty.

Full license text: [`LICENSE`](LICENSE) · Official reference: <https://polyformproject.org/licenses/noncommercial/1.0.0>
