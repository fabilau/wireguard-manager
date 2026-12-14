import Foundation
import AppKit
import Combine

// ============================================================================
// AutostartManager
//
// Startet die App beim Anmelden unauffällig im Menüleisten-Tray (--tray).
// Nutzt einen per-User LaunchAgent in ~/Library/LaunchAgents — kein root,
// keine /etc/sudoers-Änderung, KeepAlive=false (kann niemals loopen) und
// ruft KEIN launchctl bootstrap auf (startet beim Einschalten keine zweite
// Instanz neben der laufenden App).
// ============================================================================

@MainActor
final class AutostartManager: ObservableObject {
    static let shared = AutostartManager()

    static let label = "de.gx10.wireguard-manager"
    private static let legacyLabel = "de.gx10.wireguard-manager.autostart"

    @Published private(set) var enabled: Bool = false
    @Published var lastError: String? = nil

    var plistPath: String {
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        return home + "/Library/LaunchAgents/" + AutostartManager.label + ".plist"
    }

    private var legacyPlistPath: String {
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        return home + "/Library/LaunchAgents/" + AutostartManager.legacyLabel + ".plist"
    }

    private init() {
        refresh()
    }

    func refresh() {
        enabled = FileManager.default.fileExists(atPath: plistPath)
    }

    private func executablePath() -> String {
        if let exe = Bundle.main.executablePath, !exe.isEmpty {
            return exe
        }
        return CommandLine.arguments[0]
    }

    func toggle() {
        setEnabled(!enabled)
    }

    func setEnabled(_ on: Bool) {
        if on { enable() } else { disable() }
    }

    func enable() {
        lastError = nil
        let exe = executablePath()
        let dir = (plistPath as NSString).deletingLastPathComponent
        do {
            try FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: true)
        } catch {
            lastError = "LaunchAgents-Ordner nicht anlegbar: \(error.localizedDescription)"
            return
        }

        // Clean up legacy autostart plist if present
        if FileManager.default.fileExists(atPath: legacyPlistPath) {
            _ = runTool("/bin/launchctl", ["bootout", "gui/\(getuid())/\(AutostartManager.legacyLabel)"])
            try? FileManager.default.removeItem(atPath: legacyPlistPath)
        }

        let escapedExe = exe
            .replacingOccurrences(of: "&", with: "&amp;")
            .replacingOccurrences(of: "<", with: "&lt;")
            .replacingOccurrences(of: ">", with: "&gt;")

        let plist = """
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
          <key>Label</key><string>\(AutostartManager.label)</string>
          <key>ProgramArguments</key>
          <array>
            <string>\(escapedExe)</string>
            <string>--tray</string>
          </array>
          <key>RunAtLoad</key><true/>
          <key>KeepAlive</key><false/>
          <key>ProcessType</key><string>Interactive</string>
          <key>LimitLoadToSessionType</key><string>Aqua</string>
        </dict>
        </plist>
        """

        do {
            try plist.write(toFile: plistPath, atomically: true, encoding: .utf8)
        } catch {
            lastError = "Autostart-Datei nicht schreibbar: \(error.localizedDescription)"
            return
        }

        // Validate plist before enabling so a broken file can never affect login.
        let lint = runTool("/usr/bin/plutil", ["-lint", plistPath])
        if lint != 0 {
            try? FileManager.default.removeItem(atPath: plistPath)
            lastError = "Autostart-Plist ungültig (plutil -lint fehlgeschlagen)."
            refresh()
            return
        }

        // Enable in GUI domain for next login WITHOUT bootstrap (which would launch a duplicate now).
        _ = runTool("/bin/launchctl", ["enable", "gui/\(getuid())/\(AutostartManager.label)"])
        refresh()
        if enabled {
            TunnelManager.shared.log("Autostart aktiviert (\(plistPath)).")
        } else {
            lastError = "Autostart konnte nicht aktiviert werden."
        }
    }

    func disable() {
        lastError = nil
        _ = runTool("/bin/launchctl", ["bootout", "gui/\(getuid())/\(AutostartManager.label)"])
        _ = runTool("/bin/launchctl", ["disable", "gui/\(getuid())/\(AutostartManager.label)"])
        try? FileManager.default.removeItem(atPath: plistPath)
        if FileManager.default.fileExists(atPath: legacyPlistPath) {
            _ = runTool("/bin/launchctl", ["bootout", "gui/\(getuid())/\(AutostartManager.legacyLabel)"])
            try? FileManager.default.removeItem(atPath: legacyPlistPath)
        }
        refresh()
        TunnelManager.shared.log("Autostart deaktiviert.")
    }

    @discardableResult
    private func runTool(_ exe: String, _ args: [String]) -> Int32 {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: exe)
        p.arguments = args
        p.standardOutput = FileHandle.nullDevice
        p.standardError = FileHandle.nullDevice
        do {
            try p.run()
            p.waitUntilExit()
            return p.terminationStatus
        } catch {
            return -1
        }
    }
}
