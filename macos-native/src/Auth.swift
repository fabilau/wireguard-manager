import Foundation
import AppKit
import LocalAuthentication
import Darwin

// ============================================================================
// PrivilegeManager & HelperClient
//
// Zero /etc/sudoers modifications!
// Architecture:
//   1. Native macOS Privileged Helper LaunchDaemon (`de.gx10.wireguard-manager.helper`)
//      installed in /Library/PrivilegedHelperTools/ and loaded via launchd.
//      Listens on /var/run/de.gx10.wireguard-manager.helper.sock (root:admin, 0660)
//      with LOCAL_PEERCRED verification and strict WireGuard-only RPCs.
//   2. Once per app launch, LocalAuthentication (LAContext) unlocks the session
//      using Touch ID, Apple Watch, or macOS password — no repeated prompts
//      when starting or stopping tunnels!
// ============================================================================

let HELPER_SOCKET_PATH = "/var/run/de.gx10.wireguard-manager.helper.sock"
let HELPER_LABEL = "de.gx10.wireguard-manager.helper"
let HELPER_DEST_BIN = "/Library/PrivilegedHelperTools/\(HELPER_LABEL)"
let HELPER_DEST_PLIST = "/Library/LaunchDaemons/\(HELPER_LABEL).plist"

struct HelperRequest: Encodable {
    var op: String
    var name: String? = nil
    var configPath: String? = nil
    var wgPath: String? = nil
    var wgGoPath: String? = nil
}

struct HelperTunnelStatus: Decodable {
    var name: String
    var interfaceName: String
    var running: Bool
    var rx: Int64
    var tx: Int64
    var lastHandshake: Int64
    var endpoint: String?
    var allowedIPs: [String]
    var listenPort: Int?
}

struct HelperResponse: Decodable {
    var ok: Bool
    var version: String?
    var uid: UInt32?
    var wgPath: String?
    var wgGoPath: String?
    var interfaceName: String?
    var message: String?
    var error: String?
    var tunnels: [String: HelperTunnelStatus]?
}

enum HelperClient {
    static func send(_ req: HelperRequest, timeoutSeconds: Int = 20) -> HelperResponse {
        let fd = socket(AF_UNIX, SOCK_STREAM, 0)
        guard fd >= 0 else {
            return HelperResponse(ok: false, version: nil, uid: nil, wgPath: nil, wgGoPath: nil,
                                  interfaceName: nil, message: nil, error: "Socket-Fehler (\(errno))", tunnels: nil)
        }
        defer { Darwin.close(fd) }

        var tv = timeval(tv_sec: timeoutSeconds, tv_usec: 0)
        setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &tv, socklen_t(MemoryLayout<timeval>.size))
        var stv = timeval(tv_sec: 5, tv_usec: 0)
        setsockopt(fd, SOL_SOCKET, SO_SNDTIMEO, &stv, socklen_t(MemoryLayout<timeval>.size))

        var addr = sockaddr_un()
        addr.sun_family = sa_family_t(AF_UNIX)
        let bytes = HELPER_SOCKET_PATH.utf8CString
        withUnsafeMutablePointer(to: &addr.sun_path) { ptr in
            ptr.withMemoryRebound(to: CChar.self, capacity: 104) { dest in
                for i in 0..<min(bytes.count, 103) { dest[i] = bytes[i] }
            }
        }

        let connRes = withUnsafePointer(to: &addr) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                Darwin.connect(fd, sa, socklen_t(MemoryLayout<sockaddr_un>.size))
            }
        }
        guard connRes == 0 else {
            return HelperResponse(ok: false, version: nil, uid: nil, wgPath: nil, wgGoPath: nil,
                                  interfaceName: nil, message: nil,
                                  error: "Privileged Helper ist nicht erreichbar (Daemon nicht aktiv).",
                                  tunnels: nil)
        }

        guard var payload = try? JSONEncoder().encode(req) else {
            return HelperResponse(ok: false, version: nil, uid: nil, wgPath: nil, wgGoPath: nil,
                                  interfaceName: nil, message: nil, error: "JSON-Codierung fehlgeschlagen.", tunnels: nil)
        }
        payload.append(0x0A)

        let wroteAll = payload.withUnsafeBytes { raw -> Bool in
            guard let base = raw.baseAddress else { return false }
            var sent = 0
            while sent < payload.count {
                let n = Darwin.write(fd, base.advanced(by: sent), payload.count - sent)
                if n <= 0 { return false }
                sent += n
            }
            return true
        }
        guard wroteAll else {
            return HelperResponse(ok: false, version: nil, uid: nil, wgPath: nil, wgGoPath: nil,
                                  interfaceName: nil, message: nil, error: "Senden an Helper fehlgeschlagen.", tunnels: nil)
        }

        var responseData = Data()
        var buf = [UInt8](repeating: 0, count: 4096)
        while responseData.count < 262144 {
            let n = Darwin.read(fd, &buf, buf.count)
            if n <= 0 { break }
            responseData.append(buf, count: n)
            if responseData.contains(0x0A) { break }
        }

        guard let resp = try? JSONDecoder().decode(HelperResponse.self, from: responseData) else {
            return HelperResponse(ok: false, version: nil, uid: nil, wgPath: nil, wgGoPath: nil,
                                  interfaceName: nil, message: nil, error: "Ungültige Antwort vom Helper.", tunnels: nil)
        }
        return resp
    }

    static func ping() -> HelperResponse {
        send(HelperRequest(op: "ping"), timeoutSeconds: 3)
    }
}

@MainActor
final class PrivilegeManager: ObservableObject {
    static let shared = PrivilegeManager()

    @Published var helperReady = false
    @Published var sessionUnlocked = false
    @Published var touchIDAvailable = false
    @Published var busy = false
    @Published var lastError: String? = nil
    @Published var helperWgPath: String? = nil
    @Published var helperWgGoPath: String? = nil

    var isReadyForControl: Bool { helperReady && sessionUnlocked }

    private init() {
        refreshBiometricCapability()
    }

    func refreshBiometricCapability() {
        let ctx = LAContext()
        var err: NSError?
        touchIDAvailable = ctx.canEvaluatePolicy(.deviceOwnerAuthenticationWithBiometrics, error: &err)
    }

    func checkHelper() -> Bool {
        let resp = HelperClient.ping()
        helperReady = resp.ok
        helperWgPath = resp.wgPath
        helperWgGoPath = resp.wgGoPath
        if resp.ok { lastError = nil }
        return resp.ok
    }

    // Called once at app launch: verifies helper daemon and performs one-time Touch ID / password unlock.
    func bootstrapAtLaunch() {
        refreshBiometricCapability()
        DispatchQueue.global(qos: .userInitiated).async {
            let ping = HelperClient.ping()
            DispatchQueue.main.async {
                self.helperReady = ping.ok
                self.helperWgPath = ping.wgPath
                self.helperWgGoPath = ping.wgGoPath
                if ping.ok {
                    self.authenticateSessionOnce()
                }
            }
        }
    }

    // Quiet helper probe for --tray (Autostart at login): never pops up Touch ID at login.
    func checkHelperQuietly() {
        refreshBiometricCapability()
        DispatchQueue.global(qos: .userInitiated).async {
            let ping = HelperClient.ping()
            DispatchQueue.main.async {
                self.helperReady = ping.ok
                self.helperWgPath = ping.wgPath
                self.helperWgGoPath = ping.wgGoPath
            }
        }
    }

    // Native Touch ID / Apple Watch / Password unlock (once per app session).
    func authenticateSessionOnce(completion: ((Bool) -> Void)? = nil) {
        if sessionUnlocked {
            completion?(true)
            return
        }
        let ctx = LAContext()
        ctx.localizedCancelTitle = "Später"
        var policyErr: NSError?
        guard ctx.canEvaluatePolicy(.deviceOwnerAuthentication, error: &policyErr) else {
            // Device/VM has no local user authentication policy configured; helper still enforces root:admin peer creds.
            sessionUnlocked = helperReady
            completion?(sessionUnlocked)
            return
        }

        busy = true
        lastError = nil
        AppController.shared.suppressAutoHide = true
        let reason = "WireGuard Manager entsperren, um VPN-Tunnel ohne weitere Passwortabfrage zu steuern"

        ctx.evaluatePolicy(.deviceOwnerAuthentication, localizedReason: reason) { [weak self] success, error in
            DispatchQueue.main.async {
                guard let self else { return }
                self.busy = false
                AppController.shared.suppressAutoHide = false
                if success {
                    self.sessionUnlocked = true
                    self.lastError = nil
                    TunnelManager.shared.log("Sitzung per \(self.touchIDAvailable ? "Touch ID / System-Auth" : "System-Auth") entsperrt.")
                } else {
                    self.sessionUnlocked = false
                    if let laErr = error as? LAError, laErr.code == .userCancel || laErr.code == .appCancel {
                        self.lastError = "Entsperrung abgebrochen – klicke auf „Entsperren“, um Tunnel zu steuern."
                    } else if let error {
                        self.lastError = error.localizedDescription
                    }
                }
                completion?(success)
            }
        }
    }

    // Ensures both the privileged helper daemon and session unlock are active before up/down.
    func ensureAuthorized(completion: @escaping (Bool) -> Void) {
        if helperReady && sessionUnlocked {
            completion(true)
            return
        }

        DispatchQueue.global(qos: .userInitiated).async {
            let ping = HelperClient.ping()
            DispatchQueue.main.async {
                self.helperReady = ping.ok
                self.helperWgPath = ping.wgPath
                self.helperWgGoPath = ping.wgGoPath

                if !ping.ok {
                    self.installHelperDaemon { installed in
                        if installed {
                            // User just authorized installation with Touch ID / Admin password -> session is unlocked!
                            self.sessionUnlocked = true
                            completion(true)
                        } else {
                            completion(false)
                        }
                    }
                    return
                }

                if self.sessionUnlocked {
                    completion(true)
                } else {
                    self.authenticateSessionOnce(completion: completion)
                }
            }
        }
    }

    // One-time installation of the native macOS LaunchDaemon Privileged Helper.
    // NEVER touches /etc/sudoers!
    //
    // Erkenntnisse aus v3.0 (Avalonia) sind hier fest eingebaut:
    //   1. Der Helper wird mit frischem Inode installiert (cat > ziel statt cp),
    //      damit com.apple.quarantine / com.apple.provenance gar nicht erst
    //      mitkommen. Sonst blockiert Gatekeeper den Start und launchd startet
    //      ihn wegen KeepAlive alle 10 Sekunden neu (Endlos-Dialog).
    //   2. Helper und LaunchDaemon-Plist werden explizit von erweiterten
    //      Attributen befreit und der Helper lokal (ad-hoc) signiert + verifiziert.
    //   3. launchctl enable vor bootstrap (falls der Dienst deaktiviert wurde).
    //   4. Antwortet der Helper nicht, wird der LaunchDaemon BEDINGUNGSLOS
    //      wieder entladen -> es kann keine 10-Sekunden-Loop zurueckbleiben.
    func installHelperDaemon(completion: ((Bool) -> Void)? = nil) {
        let bundledHelper = Bundle.main.bundlePath + "/Contents/Library/LaunchServices/\(HELPER_LABEL)"
        guard FileManager.default.isExecutableFile(atPath: bundledHelper) else {
            lastError = "Helper-Binary im App-Bundle nicht gefunden. Bitte install.sh ausführen."
            completion?(false)
            return
        }

        busy = true
        lastError = nil
        AppController.shared.suppressAutoHide = true

        let plistContent = """
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
          <key>Label</key><string>\(HELPER_LABEL)</string>
          <key>ProgramArguments</key>
          <array>
            <string>\(HELPER_DEST_BIN)</string>
          </array>
          <key>RunAtLoad</key><true/>
          <key>KeepAlive</key><true/>
          <key>ThrottleInterval</key><integer>5</integer>
          <key>StandardOutPath</key><string>/var/log/wireguard-manager-helper.log</string>
          <key>StandardErrorPath</key><string>/var/log/wireguard-manager-helper.log</string>
        </dict>
        </plist>
        """

        let tmpPlist = NSTemporaryDirectory() + "\(HELPER_LABEL)-\(ProcessInfo.processInfo.processIdentifier).plist"
        do {
            try plistContent.write(toFile: tmpPlist, atomically: true, encoding: .utf8)
        } catch {
            busy = false
            AppController.shared.suppressAutoHide = false
            lastError = error.localizedDescription
            completion?(false)
            return
        }

        let installScript = """
        set -e
        /bin/mkdir -p /Library/PrivilegedHelperTools /Library/LaunchDaemons
        /bin/launchctl bootout system/\(HELPER_LABEL) 2>/dev/null || true
        /bin/launchctl unload -w '\(HELPER_DEST_PLIST)' 2>/dev/null || true
        /bin/launchctl bootout system/de.gx10.wgtunnel.helper 2>/dev/null || true
        /bin/launchctl unload -w /Library/LaunchDaemons/de.gx10.wgtunnel.helper.plist 2>/dev/null || true
        /bin/sleep 0.3
        /usr/bin/pkill -f 'PrivilegedHelperTools/\(HELPER_LABEL)' 2>/dev/null || true
        /usr/bin/pkill -f 'PrivilegedHelperTools/de.gx10.wgtunnel.helper' 2>/dev/null || true
        /bin/rm -f /Library/LaunchDaemons/de.gx10.wgtunnel.helper.plist /Library/PrivilegedHelperTools/de.gx10.wgtunnel.helper /var/run/de.gx10.wgtunnel.helper.sock /private/etc/sudoers.d/wireguard-manager /private/etc/sudoers.d/wireguard-manager-* 2>/dev/null || true
        /bin/rm -f '\(HELPER_DEST_BIN)'
        /bin/cat '\(bundledHelper)' > '\(HELPER_DEST_BIN)'
        /usr/bin/xattr -cr '\(HELPER_DEST_BIN)' 2>/dev/null || true
        /usr/sbin/chown root:wheel '\(HELPER_DEST_BIN)'
        /bin/chmod 755 '\(HELPER_DEST_BIN)'
        /usr/bin/codesign --force --sign - --identifier '\(HELPER_LABEL)' '\(HELPER_DEST_BIN)'
        /usr/bin/codesign --verify --strict '\(HELPER_DEST_BIN)'
        /bin/cp '\(tmpPlist)' '\(HELPER_DEST_PLIST)'
        /usr/bin/xattr -cr '\(HELPER_DEST_PLIST)' 2>/dev/null || true
        /usr/sbin/chown root:wheel '\(HELPER_DEST_PLIST)'
        /bin/chmod 644 '\(HELPER_DEST_PLIST)'
        /bin/launchctl enable system/\(HELPER_LABEL) 2>/dev/null || true
        /bin/launchctl bootstrap system '\(HELPER_DEST_PLIST)'
        /bin/launchctl kickstart -k system/\(HELPER_LABEL)
        """

        runPrivileged(installScript) { [weak self] status, errMsg in
            guard let self else { return }
            guard status == 0 else {
                let msg = errMsg.isEmpty ? "Helper-Einrichtung abgebrochen oder fehlgeschlagen." : errMsg
                DispatchQueue.main.async { self.finishHelperInstall(ok: false, error: msg, completion: completion) }
                return
            }
            DispatchQueue.global(qos: .userInitiated).async {
                var ok = false
                for _ in 0..<40 {
                    if HelperClient.ping().ok { ok = true; break }
                    Thread.sleep(forTimeInterval: 0.2)
                }
                if ok {
                    DispatchQueue.main.async { self.finishHelperInstall(ok: true, error: nil, completion: completion) }
                    return
                }
                // Anti-Loop: Dienst bedingungslos wieder entladen
                let rollback = """
                /bin/launchctl bootout system/\(HELPER_LABEL) 2>/dev/null || true
                /bin/launchctl unload -w '\(HELPER_DEST_PLIST)' 2>/dev/null || true
                """
                self.runPrivileged(rollback) { _, _ in
                    let tail = PrivilegeManager.helperLogTail()
                    let msg = "Helper antwortet nicht auf \(HELPER_SOCKET_PATH). LaunchDaemon wurde wieder entladen (keine 10s-Loop)."
                        + (tail.isEmpty ? "" : "\n\(tail)")
                    DispatchQueue.main.async { self.finishHelperInstall(ok: false, error: msg, completion: completion) }
                }
            }
        }
    }

    private func finishHelperInstall(ok: Bool, error: String?, completion: ((Bool) -> Void)?) {
        busy = false
        AppController.shared.suppressAutoHide = false
        helperReady = ok
        if ok {
            sessionUnlocked = true
            lastError = nil
            TunnelManager.shared.log("Privileged Helper LaunchDaemon eingerichtet (quarantänefrei, lokal signiert).")
        } else {
            lastError = error
        }
        completion?(ok)
    }

    nonisolated private static func helperLogTail() -> String {
        guard let text = try? String(contentsOfFile: "/var/log/wireguard-manager-helper.log", encoding: .utf8) else { return "" }
        let lines = text.split(separator: "\n").suffix(12)
        return lines.isEmpty ? "" : "Log:\n" + lines.joined(separator: "\n")
    }

    // Führt ein Shell-Skript mit Administrator-Rechten aus (osascript, kein sudoers).
    //
    // WICHTIG (Erkenntnis aus v3.0): Das Skript wird in eine temporäre Datei
    // geschrieben und osascript bekommt nur den PFAD. Stünde der Skripttext
    // direkt in der osascript-Kommandozeile, würden die pkill-Muster im Skript
    // (z. B. "PrivilegedHelperTools/de.gx10.wireguard-manager.helper") den
    // eigenen osascript-/sh-Prozess treffen und abschießen - die Installation
    // brach dann mitten drin ab (Helper-Binary kopiert, LaunchDaemon fehlt).
    nonisolated private func runPrivileged(_ script: String, completion: @escaping (Int32, String) -> Void) {
        let tmpPath = NSTemporaryDirectory() + "wgm-privileged-\(UUID().uuidString).sh"
        do {
            try script.write(toFile: tmpPath, atomically: true, encoding: .utf8)
            try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: tmpPath)
        } catch {
            completion(-1, error.localizedDescription)
            return
        }
        let appleScript = "do shell script \"/bin/bash \(tmpPath)\" with administrator privileges"
        DispatchQueue.global(qos: .userInitiated).async {
            let p = Process()
            p.executableURL = URL(fileURLWithPath: "/usr/bin/osascript")
            p.arguments = ["-e", appleScript]
            let errPipe = Pipe()
            p.standardError = errPipe
            do { try p.run(); p.waitUntilExit() } catch {
                try? FileManager.default.removeItem(atPath: tmpPath)
                completion(-1, error.localizedDescription)
                return
            }
            let errMsg = String(data: errPipe.fileHandleForReading.readDataToEndOfFile(), encoding: .utf8)?
                .trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            try? FileManager.default.removeItem(atPath: tmpPath)
            completion(p.terminationStatus, errMsg)
        }
    }
}
