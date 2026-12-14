import Foundation
import Darwin

// ============================================================================
// WireguardManager Privileged Helper Daemon (de.gx10.wireguard-manager.helper)
// Runs as root via launchd (/Library/LaunchDaemons/de.gx10.wireguard-manager.helper.plist).
// Zero /etc/sudoers modifications. Communicates over a root:admin (0660) Unix
// domain socket with strict LOCAL_PEERCRED verification and typed JSON RPC.
// Drives wireguard-go + wg + ifconfig + route + scutil natively (no bash wg-quick).
// ============================================================================

let HELPER_VERSION = "2.0"
let SOCKET_PATH = "/var/run/de.gx10.wireguard-manager.helper.sock"
let WG_RUN_DIR = "/var/run/wireguard"
let STATE_PATH = "/var/run/wireguard/manager-state.json"
let ADMIN_GID: gid_t = 80

struct RouteRecord: Codable {
    var family: String   // "-inet" or "-inet6"
    var kind: String     // "-net" or "-host"
    var target: String
    var gateway: String? // nil => interface route
}

struct TunnelStateRecord: Codable {
    var name: String
    var interfaceName: String
    var configPath: String
    var pid: Int32?
    var routes: [RouteRecord]
    var dnsConfigured: Bool
    var startedAt: TimeInterval
}

struct RequestPayload: Decodable {
    var op: String
    var name: String?
    var configPath: String?
    var wgPath: String?
    var wgGoPath: String?
}

struct TunnelStatusPayload: Encodable {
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

struct ResponsePayload: Encodable {
    var ok: Bool
    var version: String?
    var uid: UInt32?
    var wgPath: String?
    var wgGoPath: String?
    var interfaceName: String?
    var message: String?
    var error: String?
    var tunnels: [String: TunnelStatusPayload]?
}

// MARK: - Subprocess runner

func runTool(_ executable: String, _ args: [String], env extraEnv: [String: String] = [:], stdinText: String? = nil) -> (Int32, String) {
    let p = Process()
    p.executableURL = URL(fileURLWithPath: executable)
    p.arguments = args
    var env = ProcessInfo.processInfo.environment
    env["PATH"] = "/opt/homebrew/bin:/usr/local/bin:/usr/sbin:/sbin:/usr/bin:/bin"
    for (k, v) in extraEnv { env[k] = v }
    p.environment = env

    let outPipe = Pipe()
    p.standardOutput = outPipe
    p.standardError = outPipe

    if let text = stdinText {
        let inPipe = Pipe()
        p.standardInput = inPipe
        if let data = text.data(using: .utf8) {
            inPipe.fileHandleForWriting.write(data)
        }
        try? inPipe.fileHandleForWriting.close()
    }

    do {
        try p.run()
        p.waitUntilExit()
    } catch {
        return (-1, error.localizedDescription)
    }
    let data = outPipe.fileHandleForReading.readDataToEndOfFile()
    let str = String(data: data, encoding: .utf8) ?? ""
    return (p.terminationStatus, str)
}

func resolveBinary(_ binaryName: String, hint: String?) -> String? {
    let fm = FileManager.default
    var candidates: [String] = [
        "/opt/homebrew/bin/" + binaryName,
        "/usr/local/bin/" + binaryName,
        "/Applications/Wireguard Manager.app/Contents/Resources/toolchain/bin/" + binaryName,
        "/Library/PrivilegedHelperTools/toolchain/bin/" + binaryName,
        "/usr/bin/" + binaryName,
        "/sbin/" + binaryName
    ]
    // Accept caller hint ONLY if basename matches exactly and path is clean
    if let h = hint, !h.isEmpty, !h.contains(".."),
       URL(fileURLWithPath: h).lastPathComponent == binaryName {
        candidates.append(h)
    }
    for c in candidates where fm.isExecutableFile(atPath: c) {
        return c
    }
    return nil
}

// MARK: - WireGuard Config Parser & Stripper

struct ParsedWGConfig {
    var wgOnlyText: String
    var addresses: [String]
    var dnsServers: [String]
    var mtu: Int
    var allowedIPs: [String]
    var endpoints: [String]
}

func parseWireGuardConfig(_ raw: String) -> ParsedWGConfig {
    let wgInterfaceKeys: Set<String> = ["privatekey", "listenport", "fwmark"]
    let wgPeerKeys: Set<String> = ["publickey", "presharedkey", "endpoint", "allowedips", "persistentkeepalive"]

    var wgLines: [String] = []
    var addresses: [String] = []
    var dnsServers: [String] = []
    var mtu: Int = 1420
    var allowedIPs: [String] = []
    var endpoints: [String] = []

    var section = ""

    for rawLine in raw.split(separator: "\n", omittingEmptySubsequences: false) {
        let line = rawLine.trimmingCharacters(in: .whitespacesAndNewlines)
        if line.isEmpty || line.hasPrefix("#") || line.hasPrefix(";") { continue }
        if line.hasPrefix("[") && line.hasSuffix("]") {
            let name = String(line.dropFirst().dropLast()).trimmingCharacters(in: .whitespaces)
            section = name.lowercased()
            if section == "interface" {
                wgLines.append("[Interface]")
            } else if section == "peer" {
                wgLines.append("")
                wgLines.append("[Peer]")
            }
            continue
        }
        guard let eq = line.firstIndex(of: "=") else { continue }
        let key = String(line[..<eq]).trimmingCharacters(in: .whitespaces)
        let val = String(line[line.index(after: eq)...]).trimmingCharacters(in: .whitespaces)
        if val.isEmpty { continue }
        let lk = key.lowercased()

        if section == "interface" {
            if wgInterfaceKeys.contains(lk) {
                wgLines.append("\(key) = \(val)")
            } else if lk == "address" {
                let parts = val.split(separator: ",").map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
                addresses.append(contentsOf: parts)
            } else if lk == "dns" {
                let parts = val.split(separator: ",").map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
                dnsServers.append(contentsOf: parts)
            } else if lk == "mtu", let parsedMtu = Int(val), parsedMtu >= 576 && parsedMtu <= 9000 {
                mtu = parsedMtu
            }
        } else if section == "peer" {
            if wgPeerKeys.contains(lk) {
                wgLines.append("\(key) = \(val)")
            }
            if lk == "allowedips" {
                let parts = val.split(separator: ",").map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
                allowedIPs.append(contentsOf: parts)
            } else if lk == "endpoint" {
                endpoints.append(val)
            }
        }
    }

    return ParsedWGConfig(
        wgOnlyText: wgLines.joined(separator: "\n") + "\n",
        addresses: addresses,
        dnsServers: dnsServers,
        mtu: mtu,
        allowedIPs: allowedIPs,
        endpoints: endpoints
    )
}

// MARK: - Networking Helpers

func ipv4ToUInt32(_ ip: String) -> UInt32? {
    var addr = in_addr()
    guard inet_pton(AF_INET, ip, &addr) == 1 else { return nil }
    return UInt32(bigEndian: addr.s_addr)
}

func uint32ToIPv4(_ v: UInt32) -> String {
    var addr = in_addr(s_addr: v.bigEndian)
    var buf = [CChar](repeating: 0, count: Int(INET_ADDRSTRLEN))
    inet_ntop(AF_INET, &addr, &buf, socklen_t(INET_ADDRSTRLEN))
    return String(cString: buf)
}

func canonicalIPv4CIDR(_ cidr: String) -> (ip: String, prefix: Int, network: String)? {
    let parts = cidr.split(separator: "/", maxSplits: 1)
    let ip = String(parts[0])
    let prefix = parts.count > 1 ? (Int(parts[1]) ?? 32) : 32
    guard prefix >= 0 && prefix <= 32, let u = ipv4ToUInt32(ip) else { return nil }
    let mask: UInt32 = prefix == 0 ? 0 : (~UInt32(0) << (32 - prefix))
    let net = uint32ToIPv4(u & mask)
    return (ip, prefix, net)
}

func resolveEndpointIPv4(_ endpoint: String) -> String? {
    // Handle [ipv6]:port or host:port
    if endpoint.hasPrefix("[") { return nil }
    guard let colon = endpoint.lastIndex(of: ":") else { return nil }
    let host = String(endpoint[..<colon])
    if ipv4ToUInt32(host) != nil { return host }

    var hints = addrinfo()
    hints.ai_family = AF_INET
    hints.ai_socktype = SOCK_DGRAM
    var res: UnsafeMutablePointer<addrinfo>? = nil
    guard getaddrinfo(host, nil, &hints, &res) == 0, let first = res else { return nil }
    defer { freeaddrinfo(res) }
    if let sa = first.pointee.ai_addr {
        var sin = sockaddr_in()
        memcpy(&sin, sa, MemoryLayout<sockaddr_in>.size)
        var buf = [CChar](repeating: 0, count: Int(INET_ADDRSTRLEN))
        var addr = sin.sin_addr
        inet_ntop(AF_INET, &addr, &buf, socklen_t(INET_ADDRSTRLEN))
        return String(cString: buf)
    }
    return nil
}

func routeGatewayForIPv4(_ target: String) -> (gateway: String?, interfaceName: String?) {
    let (rc, out) = runTool("/sbin/route", ["-n", "get", target])
    guard rc == 0 else { return (nil, nil) }
    var gw: String? = nil
    var iface: String? = nil
    for line in out.split(separator: "\n") {
        let trimmed = line.trimmingCharacters(in: .whitespaces)
        if trimmed.hasPrefix("gateway:") {
            let val = trimmed.replacingOccurrences(of: "gateway:", with: "").trimmingCharacters(in: .whitespaces)
            if ipv4ToUInt32(val) != nil { gw = val }
        } else if trimmed.hasPrefix("interface:") {
            iface = trimmed.replacingOccurrences(of: "interface:", with: "").trimmingCharacters(in: .whitespaces)
        }
    }
    return (gw, iface)
}

// MARK: - Helper Engine

final class HelperEngine {
    private let queue = DispatchQueue(label: "de.gx10.wireguard-manager.helper.engine")
    private var states: [String: TunnelStateRecord] = [:]

    init() {
        try? FileManager.default.createDirectory(atPath: WG_RUN_DIR, withIntermediateDirectories: true)
        loadState()
    }

    private func loadState() {
        guard let data = try? Data(contentsOf: URL(fileURLWithPath: STATE_PATH)),
              let decoded = try? JSONDecoder().decode([String: TunnelStateRecord].self, from: data) else {
            return
        }
        states = decoded
        pruneDeadStates()
    }

    private func saveState() {
        try? FileManager.default.createDirectory(atPath: WG_RUN_DIR, withIntermediateDirectories: true)
        if let data = try? JSONEncoder().encode(states) {
            try? data.write(to: URL(fileURLWithPath: STATE_PATH), options: .atomic)
        }
    }

    private func socketExists(for iface: String) -> Bool {
        FileManager.default.fileExists(atPath: "\(WG_RUN_DIR)/\(iface).sock")
    }

    private func pruneDeadStates() {
        var changed = false
        for (k, rec) in states {
            if !socketExists(for: rec.interfaceName) {
                states.removeValue(forKey: k)
                changed = true
            }
        }
        if changed { saveState() }
    }

    func handle(_ req: RequestPayload) -> ResponsePayload {
        return queue.sync {
            switch req.op {
            case "ping":
                return ResponsePayload(
                    ok: true,
                    version: HELPER_VERSION,
                    uid: getuid(),
                    wgPath: resolveBinary("wg", hint: req.wgPath),
                    wgGoPath: resolveBinary("wireguard-go", hint: req.wgGoPath),
                    message: "Helper bereit"
                )
            case "status":
                return handleStatus(wgHint: req.wgPath)
            case "up":
                return handleUp(req)
            case "down":
                return handleDown(req)
            default:
                return ResponsePayload(ok: false, error: "Unbekannte Operation: \(req.op)")
            }
        }
    }

    private func isValidTunnelName(_ name: String) -> Bool {
        guard !name.isEmpty, name.count <= 64, !name.contains(".."), !name.contains("/") else { return false }
        let allowed = CharacterSet.alphanumerics.union(CharacterSet(charactersIn: "._-"))
        return name.unicodeScalars.allSatisfy { allowed.contains($0) }
    }

    private func handleStatus(wgHint: String?) -> ResponsePayload {
        pruneDeadStates()
        var byIface: [String: TunnelStatusPayload] = [:]

        if let wg = resolveBinary("wg", hint: wgHint) {
            let (rc, out) = runTool(wg, ["show", "all", "dump"])
            if rc == 0 {
                for line in out.split(separator: "\n") {
                    let cols = line.split(separator: "\t", omittingEmptySubsequences: false).map(String.init)
                    guard cols.count >= 5 else { continue }
                    let iface = cols[0]
                    if cols.count == 5 {
                        // Interface line: iface, privkey, pubkey, listen-port, fwmark
                        let port = Int(cols[3])
                        if byIface[iface] == nil {
                            byIface[iface] = TunnelStatusPayload(
                                name: iface,
                                interfaceName: iface,
                                running: true,
                                rx: 0,
                                tx: 0,
                                lastHandshake: 0,
                                endpoint: nil,
                                allowedIPs: [],
                                listenPort: port
                            )
                        } else {
                            byIface[iface]?.listenPort = port
                        }
                    } else if cols.count >= 9 {
                        // Peer line: iface, pubkey, psk, endpoint, allowed-ips, latest-handshake, rx, tx, keepalive
                        var entry = byIface[iface] ?? TunnelStatusPayload(
                            name: iface, interfaceName: iface, running: true,
                            rx: 0, tx: 0, lastHandshake: 0, endpoint: nil, allowedIPs: [], listenPort: nil
                        )
                        if cols[3] != "(none)" && !cols[3].isEmpty {
                            entry.endpoint = cols[3]
                        }
                        if cols[4] != "(none)" && !cols[4].isEmpty {
                            let ips = cols[4].split(separator: ",").map { $0.trimmingCharacters(in: .whitespaces) }
                            entry.allowedIPs.append(contentsOf: ips)
                        }
                        let hs = Int64(cols[5]) ?? 0
                        if hs > entry.lastHandshake { entry.lastHandshake = hs }
                        entry.rx += Int64(cols[6]) ?? 0
                        entry.tx += Int64(cols[7]) ?? 0
                        byIface[iface] = entry
                    }
                }
            }
        }

        var result: [String: TunnelStatusPayload] = [:]
        for (name, rec) in states {
            if var s = byIface[rec.interfaceName] {
                s.name = name
                result[name] = s
            } else if socketExists(for: rec.interfaceName) {
                result[name] = TunnelStatusPayload(
                    name: name, interfaceName: rec.interfaceName, running: true,
                    rx: 0, tx: 0, lastHandshake: 0, endpoint: nil, allowedIPs: [], listenPort: nil
                )
            }
        }

        return ResponsePayload(ok: true, version: HELPER_VERSION, uid: getuid(), tunnels: result)
    }

    private func handleUp(_ req: RequestPayload) -> ResponsePayload {
        guard let name = req.name, isValidTunnelName(name) else {
            return ResponsePayload(ok: false, error: "Ungültiger Tunnelname.")
        }
        guard let configPath = req.configPath,
              configPath.hasSuffix(".conf"),
              !configPath.contains(".."),
              FileManager.default.fileExists(atPath: configPath) else {
            return ResponsePayload(ok: false, error: "Konfigurationsdatei nicht gefunden.")
        }
        guard let wgGo = resolveBinary("wireguard-go", hint: req.wgGoPath) else {
            return ResponsePayload(ok: false, error: "wireguard-go nicht gefunden (bitte `brew install wireguard-go wireguard-tools` ausführen).")
        }
        guard let wg = resolveBinary("wg", hint: req.wgPath) else {
            return ResponsePayload(ok: false, error: "wg nicht gefunden (bitte `brew install wireguard-tools` ausführen).")
        }

        guard let rawConfig = try? String(contentsOfFile: configPath, encoding: .utf8) else {
            return ResponsePayload(ok: false, error: "Konfigurationsdatei konnte nicht gelesen werden.")
        }

        // If already active, stop cleanly first
        if states[name] != nil {
            _ = tearDown(name: name)
        }

        let parsed = parseWireGuardConfig(rawConfig)

        try? FileManager.default.createDirectory(atPath: WG_RUN_DIR, withIntermediateDirectories: true)

        // Write stripped wg-only config (mode 0600)
        let tmpConf = "\(WG_RUN_DIR)/.tmp-\(name)-\(UUID().uuidString).conf"
        defer { try? FileManager.default.removeItem(atPath: tmpConf) }
        do {
            try parsed.wgOnlyText.write(toFile: tmpConf, atomically: true, encoding: .utf8)
            chmod(tmpConf, 0o600)
        } catch {
            return ResponsePayload(ok: false, error: "Temporäre wg-Config fehlgeschlagen: \(error.localizedDescription)")
        }

        // Start wireguard-go utun (daemonizes and writes allocated utunX to nameFile).
        // Redirect stdout/stderr to /dev/null (and a temp log file) so the daemonized child
        // never keeps a Pipe open and blocks waitUntilExit/readDataToEndOfFile.
        let nameFile = "\(WG_RUN_DIR)/\(name).utun"
        let goLogFile = "\(WG_RUN_DIR)/.go-\(name)-\(UUID().uuidString).log"
        try? FileManager.default.removeItem(atPath: nameFile)
        FileManager.default.createFile(atPath: goLogFile, contents: nil)
        defer { try? FileManager.default.removeItem(atPath: goLogFile) }

        let goProc = Process()
        goProc.executableURL = URL(fileURLWithPath: wgGo)
        goProc.arguments = ["utun"]
        var goEnv = ProcessInfo.processInfo.environment
        goEnv["PATH"] = "/opt/homebrew/bin:/usr/local/bin:/usr/sbin:/sbin:/usr/bin:/bin"
        goEnv["WG_TUN_NAME_FILE"] = nameFile
        goEnv["LOG_LEVEL"] = "error"
        goProc.environment = goEnv
        goProc.standardInput = FileHandle.nullDevice
        if let fh = FileHandle(forWritingAtPath: goLogFile) {
            goProc.standardOutput = fh
            goProc.standardError = fh
        } else {
            goProc.standardOutput = FileHandle.nullDevice
            goProc.standardError = FileHandle.nullDevice
        }
        var goRc: Int32 = 0
        var goOut = ""
        do {
            try goProc.run()
            goProc.waitUntilExit()
            goRc = goProc.terminationStatus
            goOut = (try? String(contentsOfFile: goLogFile, encoding: .utf8)) ?? ""
        } catch {
            goRc = -1
            goOut = error.localizedDescription
        }
        if goRc != 0 {
            return ResponsePayload(ok: false, error: "wireguard-go Start fehlgeschlagen (Exit \(goRc)): \(goOut.trimmingCharacters(in: .whitespacesAndNewlines))")
        }

        // Wait for utun name and UAPI socket
        var iface = ""
        for _ in 0..<80 {
            if let txt = try? String(contentsOfFile: nameFile, encoding: .utf8) {
                let trimmed = txt.trimmingCharacters(in: .whitespacesAndNewlines)
                if !trimmed.isEmpty && socketExists(for: trimmed) {
                    iface = trimmed
                    break
                }
            }
            Thread.sleep(forTimeInterval: 0.05)
        }
        guard !iface.isEmpty else {
            return ResponsePayload(ok: false, error: "utun-Interface wurde nicht rechtzeitig erstellt.")
        }

        // Apply wg config via `wg setconf`
        let (wgRc, wgOut) = runTool(wg, ["setconf", iface, tmpConf])
        if wgRc != 0 {
            try? FileManager.default.removeItem(atPath: "\(WG_RUN_DIR)/\(iface).sock")
            try? FileManager.default.removeItem(atPath: nameFile)
            return ResponsePayload(ok: false, error: "wg setconf fehlgeschlagen: \(wgOut.trimmingCharacters(in: .whitespacesAndNewlines))")
        }

        var addedRoutes: [RouteRecord] = []

        // Configure interface addresses
        for addr in parsed.addresses {
            if addr.contains(":") {
                // IPv6
                let parts = addr.split(separator: "/", maxSplits: 1)
                let ip = String(parts[0])
                let prefix = parts.count > 1 ? String(parts[1]) : "128"
                let (r, o) = runTool("/sbin/ifconfig", [iface, "inet6", "\(ip)/\(prefix)", "alias"])
                if r != 0 {
                    cleanupOnFailure(iface: iface, nameFile: nameFile, routes: addedRoutes)
                    return ResponsePayload(ok: false, error: "ifconfig inet6 fehlgeschlagen: \(o.trimmingCharacters(in: .whitespacesAndNewlines))")
                }
            } else if let c = canonicalIPv4CIDR(addr) {
                let (r, o) = runTool("/sbin/ifconfig", [iface, "inet", "\(c.ip)/\(c.prefix)", c.ip, "alias"])
                if r != 0 {
                    cleanupOnFailure(iface: iface, nameFile: nameFile, routes: addedRoutes)
                    return ResponsePayload(ok: false, error: "ifconfig inet fehlgeschlagen: \(o.trimmingCharacters(in: .whitespacesAndNewlines))")
                }
                if c.prefix < 32 {
                    let netTarget = "\(c.network)/\(c.prefix)"
                    let (rr, _) = runTool("/sbin/route", ["-n", "add", "-inet", "-net", netTarget, "-interface", iface])
                    if rr == 0 {
                        addedRoutes.append(RouteRecord(family: "-inet", kind: "-net", target: netTarget, gateway: nil))
                    }
                }
            }
        }

        // Bring interface up with MTU
        let (upRc, upOut) = runTool("/sbin/ifconfig", [iface, "mtu", "\(parsed.mtu)", "up"])
        if upRc != 0 {
            cleanupOnFailure(iface: iface, nameFile: nameFile, routes: addedRoutes)
            return ResponsePayload(ok: false, error: "ifconfig up fehlgeschlagen: \(upOut.trimmingCharacters(in: .whitespacesAndNewlines))")
        }

        // Configure routes for AllowedIPs
        var hasFullIPv4 = false
        for allowed in parsed.allowedIPs {
            if allowed == "0.0.0.0/0" {
                hasFullIPv4 = true
                for ep in parsed.endpoints {
                    if let epIP = resolveEndpointIPv4(ep), !epIP.hasPrefix("127.") {
                        let info = routeGatewayForIPv4(epIP)
                        if let existingIf = info.interfaceName, existingIf.hasPrefix("utun") {
                            // Endpoint already routes via another active WireGuard tunnel (dependency chain!)
                            let (rr, _) = runTool("/sbin/route", ["-n", "add", "-inet", "-host", epIP, "-interface", existingIf])
                            if rr == 0 {
                                addedRoutes.append(RouteRecord(family: "-inet", kind: "-host", target: epIP, gateway: nil))
                            }
                        } else if let gw = info.gateway {
                            let (rr, _) = runTool("/sbin/route", ["-n", "add", "-inet", "-host", epIP, gw])
                            if rr == 0 {
                                addedRoutes.append(RouteRecord(family: "-inet", kind: "-host", target: epIP, gateway: gw))
                            }
                        }
                    }
                }
                for split in ["0.0.0.0/1", "128.0.0.0/1"] {
                    let (rr, _) = runTool("/sbin/route", ["-n", "add", "-inet", "-net", split, "-interface", iface])
                    if rr == 0 {
                        addedRoutes.append(RouteRecord(family: "-inet", kind: "-net", target: split, gateway: nil))
                    }
                }
            } else if allowed == "::/0" {
                for split in ["::/1", "8000::/1"] {
                    let (rr, _) = runTool("/sbin/route", ["-n", "add", "-inet6", "-net", split, "-interface", iface])
                    if rr == 0 {
                        addedRoutes.append(RouteRecord(family: "-inet6", kind: "-net", target: split, gateway: nil))
                    }
                }
            } else if allowed.contains(":") {
                let parts = allowed.split(separator: "/", maxSplits: 1)
                let ip = String(parts[0])
                let prefix = parts.count > 1 ? (Int(parts[1]) ?? 128) : 128
                let kind = (prefix == 128) ? "-host" : "-net"
                let target = (prefix == 128) ? ip : "\(ip)/\(prefix)"
                let (rr, _) = runTool("/sbin/route", ["-n", "add", "-inet6", kind, target, "-interface", iface])
                if rr == 0 {
                    addedRoutes.append(RouteRecord(family: "-inet6", kind: kind, target: target, gateway: nil))
                }
            } else if let c = canonicalIPv4CIDR(allowed) {
                let kind = (c.prefix == 32) ? "-host" : "-net"
                let target = (c.prefix == 32) ? c.ip : "\(c.network)/\(c.prefix)"
                let (rr, _) = runTool("/sbin/route", ["-n", "add", "-inet", kind, target, "-interface", iface])
                if rr == 0 {
                    addedRoutes.append(RouteRecord(family: "-inet", kind: kind, target: target, gateway: nil))
                }
            }
        }

        // Configure DNS cleanly via scutil dynamic store (non-destructive, easy revert)
        var dnsConfigured = false
        if !parsed.dnsServers.isEmpty {
            let ips = parsed.dnsServers.filter { ipv4ToUInt32($0) != nil || $0.contains(":") }
            if !ips.isEmpty {
                let serverList = ips.joined(separator: " ")
                var scScript = "d.init\nd.add ServerAddresses * \(serverList)\n"
                if hasFullIPv4 {
                    scScript += "d.add SupplementalMatchDomains * \"\"\n"
                }
                scScript += "set State:/Network/Service/WireguardManager-\(name)/DNS\nquit\n"
                let (scRc, _) = runTool("/usr/sbin/scutil", [], stdinText: scScript)
                dnsConfigured = (scRc == 0)
            }
        }

        let record = TunnelStateRecord(
            name: name,
            interfaceName: iface,
            configPath: configPath,
            pid: nil,
            routes: addedRoutes,
            dnsConfigured: dnsConfigured,
            startedAt: Date().timeIntervalSince1970
        )
        states[name] = record
        saveState()

        return ResponsePayload(ok: true, interfaceName: iface, message: "Tunnel aktiv auf \(iface)")
    }

    private func cleanupOnFailure(iface: String, nameFile: String, routes: [RouteRecord]) {
        deleteRoutes(routes, iface: iface)
        try? FileManager.default.removeItem(atPath: "\(WG_RUN_DIR)/\(iface).sock")
        try? FileManager.default.removeItem(atPath: nameFile)
    }

    private func deleteRoutes(_ routes: [RouteRecord], iface: String) {
        for r in routes.reversed() {
            if let gw = r.gateway {
                _ = runTool("/sbin/route", ["-n", "delete", r.family, r.kind, r.target, gw])
            } else {
                _ = runTool("/sbin/route", ["-n", "delete", r.family, r.kind, r.target, "-interface", iface])
            }
        }
    }

    private func tearDown(name: String) -> ResponsePayload {
        guard let rec = states[name] else {
            return ResponsePayload(ok: true, message: "Tunnel war nicht aktiv.")
        }

        if rec.dnsConfigured {
            let scScript = "remove State:/Network/Service/WireguardManager-\(name)/DNS\nquit\n"
            _ = runTool("/usr/sbin/scutil", [], stdinText: scScript)
        }

        deleteRoutes(rec.routes, iface: rec.interfaceName)

        // Removing the UAPI socket signals wireguard-go to shut down cleanly and release utunX
        let sockPath = "\(WG_RUN_DIR)/\(rec.interfaceName).sock"
        try? FileManager.default.removeItem(atPath: sockPath)
        try? FileManager.default.removeItem(atPath: "\(WG_RUN_DIR)/\(name).utun")

        // Give wireguard-go a brief moment to destroy the interface
        for _ in 0..<20 {
            let (rc, _) = runTool("/sbin/ifconfig", [rec.interfaceName])
            if rc != 0 { break }
            Thread.sleep(forTimeInterval: 0.05)
        }

        states.removeValue(forKey: name)
        saveState()
        return ResponsePayload(ok: true, interfaceName: rec.interfaceName, message: "Tunnel getrennt (\(rec.interfaceName))")
    }

    private func handleDown(_ req: RequestPayload) -> ResponsePayload {
        guard let name = req.name, isValidTunnelName(name) else {
            return ResponsePayload(ok: false, error: "Ungültiger Tunnelname.")
        }
        return tearDown(name: name)
    }
}

// MARK: - Unix Domain Socket Server

func verifyPeer(_ fd: Int32) -> Bool {
    var cred = xucred()
    var len = socklen_t(MemoryLayout<xucred>.size)
    // SOL_LOCAL = 0, LOCAL_PEERCRED = 0x001 on Darwin
    guard getsockopt(fd, 0, LOCAL_PEERCRED, &cred, &len) == 0 else { return false }
    if cred.cr_uid == 0 { return true }
    let ngroups = Int(min(cred.cr_ngroups, 16))
    return withUnsafePointer(to: cred.cr_groups) { ptr in
        ptr.withMemoryRebound(to: gid_t.self, capacity: 16) { gptr in
            for i in 0..<ngroups {
                if gptr[i] == ADMIN_GID { return true }
            }
            return false
        }
    }
}

func readLine(fd: Int32, maxBytes: Int = 65536) -> Data? {
    var data = Data()
    var buf = [UInt8](repeating: 0, count: 4096)
    while data.count < maxBytes {
        let n = Darwin.read(fd, &buf, buf.count)
        if n <= 0 { break }
        data.append(buf, count: n)
        if data.contains(0x0A) { break }
    }
    return data.isEmpty ? nil : data
}

func writeAll(fd: Int32, data: Data) {
    data.withUnsafeBytes { raw in
        guard let base = raw.baseAddress else { return }
        var sent = 0
        while sent < data.count {
            let n = Darwin.write(fd, base.advanced(by: sent), data.count - sent)
            if n <= 0 { break }
            sent += n
        }
    }
}

@main
struct HelperDaemon {
    static func main() {
        signal(SIGPIPE, SIG_IGN)
        let engine = HelperEngine()

        // Remove stale socket
        unlink(SOCKET_PATH)

        let serverFD = socket(AF_UNIX, SOCK_STREAM, 0)
        guard serverFD >= 0 else {
            fputs("socket() failed: \(errno)\n", stderr)
            exit(1)
        }

        var addr = sockaddr_un()
        addr.sun_family = sa_family_t(AF_UNIX)
        let pathBytes = SOCKET_PATH.utf8CString
        withUnsafeMutablePointer(to: &addr.sun_path) { ptr in
            ptr.withMemoryRebound(to: CChar.self, capacity: 104) { dest in
                for i in 0..<min(pathBytes.count, 103) { dest[i] = pathBytes[i] }
            }
        }

        let bindRes = withUnsafePointer(to: &addr) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                Darwin.bind(serverFD, sa, socklen_t(MemoryLayout<sockaddr_un>.size))
            }
        }
        guard bindRes == 0 else {
            fputs("bind(\(SOCKET_PATH)) failed: \(errno)\n", stderr)
            exit(1)
        }

        // Only root and admin group (gid 80) may connect
        chown(SOCKET_PATH, 0, ADMIN_GID)
        chmod(SOCKET_PATH, 0o660)

        guard Darwin.listen(serverFD, 16) == 0 else {
            fputs("listen() failed: \(errno)\n", stderr)
            exit(1)
        }

        fputs("WireguardManager Helper v\(HELPER_VERSION) listening on \(SOCKET_PATH)\n", stdout)
        fflush(stdout)

        let clientQueue = DispatchQueue(label: "de.gx10.wireguard-manager.helper.clients", attributes: .concurrent)

        while true {
            let clientFD = Darwin.accept(serverFD, nil, nil)
            if clientFD < 0 {
                if errno == EINTR { continue }
                Thread.sleep(forTimeInterval: 0.05)
                continue
            }
            clientQueue.async {
                defer { Darwin.close(clientFD) }
                // Set read/write timeout (15s)
                var tv = timeval(tv_sec: 15, tv_usec: 0)
                setsockopt(clientFD, SOL_SOCKET, SO_RCVTIMEO, &tv, socklen_t(MemoryLayout<timeval>.size))
                setsockopt(clientFD, SOL_SOCKET, SO_SNDTIMEO, &tv, socklen_t(MemoryLayout<timeval>.size))

                guard verifyPeer(clientFD) else {
                    let resp = ResponsePayload(ok: false, error: "Zugriff verweigert (Admin-Gruppe erforderlich).")
                    if var d = try? JSONEncoder().encode(resp) { d.append(0x0A); writeAll(fd: clientFD, data: d) }
                    return
                }

                guard let reqData = readLine(fd: clientFD) else { return }
                let resp: ResponsePayload
                if let req = try? JSONDecoder().decode(RequestPayload.self, from: reqData) {
                    resp = engine.handle(req)
                } else {
                    resp = ResponsePayload(ok: false, error: "Ungültige JSON-Anfrage.")
                }
                if var d = try? JSONEncoder().encode(resp) {
                    d.append(0x0A)
                    writeAll(fd: clientFD, data: d)
                }
            }
        }
    }
}
