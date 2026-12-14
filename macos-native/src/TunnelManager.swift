import Foundation
import SwiftUI
import Combine

@MainActor
final class TunnelManager: ObservableObject {
    @Published var tunnels: [Tunnel] = []
    @Published var configDir: String = "/opt/homebrew/etc/wireguard"
    @Published var message: String? = nil
    @Published var logLines: [String] = []

    static let shared = TunnelManager()

    private var pollTimer: Timer?
    private var requested = Set<String>()   // tunnels the user wants running (including dependency requesters)
    private var inFlight = Set<String>()    // tunnels currently executing up/down RPC

    static func defaultConfigDir() -> String {
        if let env = ProcessInfo.processInfo.environment["WGTUNNEL_CONFIG_DIR"], !env.isEmpty { return env }
        if let d = UserDefaults.standard.string(forKey: "configDir"), !d.isEmpty { return d }
        return "/opt/homebrew/etc/wireguard"
    }

    var activeCount: Int {
        tunnels.filter { $0.status == .running }.count
    }

    func begin() {
        configDir = TunnelManager.defaultConfigDir()
        reload()
        pollStatus()
        pollTimer?.invalidate()
        pollTimer = Timer.scheduledTimer(withTimeInterval: 2.0, repeats: true) { [weak self] _ in
            Task { @MainActor in self?.pollStatus() }
        }
    }

    func log(_ s: String) {
        logLines.append("\(Date().formatted(date: .omitted, time: .standard))  \(s)")
        if logLines.count > 500 { logLines.removeFirst(logLines.count - 500) }
    }

    // MARK: - Display name (alias without touching the .conf filename)

    func displayName(for name: String) -> String {
        let alias = UserDefaults.standard.string(forKey: "alias." + name)?
            .trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        return alias.isEmpty ? name : alias
    }

    func setAlias(_ name: String, _ alias: String) {
        let trimmed = alias.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.isEmpty || trimmed == name {
            UserDefaults.standard.removeObject(forKey: "alias." + name)
        } else {
            UserDefaults.standard.set(trimmed, forKey: "alias." + name)
        }
        reload()
    }

    // MARK: - Loading / saving configs

    func reload() {
        let fm = FileManager.default
        let previousByName = Dictionary(uniqueKeysWithValues: tunnels.map { ($0.name, $0) })
        var list: [Tunnel] = []

        if let files = try? fm.contentsOfDirectory(atPath: configDir).sorted() {
            for f in files where f.hasSuffix(".conf") && !f.hasPrefix(".") {
                let full = configDir + "/" + f
                let name = String(f.dropLast(5))
                let text = (try? String(contentsOfFile: full, encoding: .utf8)) ?? ""
                var t = Tunnel(name: name, path: full, config: .parse(text))

                // Preserve live runtime state across reloads
                if let old = previousByName[name] {
                    t.status = old.status
                    t.errorMessage = old.errorMessage
                    t.stats = old.stats
                    t.interfaceName = old.interfaceName
                    t.dependencies = old.dependencies
                }
                if t.dependencies.isEmpty,
                   let saved = UserDefaults.standard.array(forKey: "deps." + name) as? [String] {
                    t.dependencies = saved.filter { $0 != name }
                }
                t.alias = UserDefaults.standard.string(forKey: "alias." + name) ?? ""
                list.append(t)
            }
        }

        let validNames = Set(list.map { $0.name })
        for i in list.indices {
            let selfName = list[i].name
            list[i].dependencies = list[i].dependencies.filter { validNames.contains($0) && $0 != selfName }
        }
        tunnels = list
        if UIModel.shared.selected == nil || !validNames.contains(UIModel.shared.selected ?? "") {
            UIModel.shared.selected = list.first?.name
        }
        AppController.shared.updateTrayBadge(activeCount: activeCount)
    }

    func tunnel(_ name: String) -> Tunnel? {
        tunnels.first { $0.name == name }
    }

    func setDependencies(_ name: String, _ deps: [String]) {
        guard let i = tunnels.firstIndex(where: { $0.name == name }) else { return }
        let cleaned = Array(Set(deps)).filter { $0 != name }.sorted()
        tunnels[i].dependencies = cleaned
        UserDefaults.standard.set(cleaned, forKey: "deps." + name)
    }

    func createConfig(_ name: String) -> Bool {
        let clean = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !clean.isEmpty, !clean.contains("/"), !clean.contains("..") else { return false }
        let path = configDir + "/" + clean + ".conf"
        let cfg = """
        [Interface]
        PrivateKey =
        Address = 10.0.0.2/24
        DNS = 1.1.1.1

        [Peer]
        PublicKey =
        Endpoint = example.net:51820
        AllowedIPs = 0.0.0.0/0, ::/0
        PersistentKeepalive = 25
        """
        do {
            try FileManager.default.createDirectory(atPath: configDir, withIntermediateDirectories: true)
            try cfg.write(toFile: path, atomically: true, encoding: .utf8)
            reload()
            message = "Config \(clean).conf erstellt"
            return true
        } catch {
            message = "Fehler: \(error.localizedDescription)"
            return false
        }
    }

    func saveConfig(_ name: String, _ cfg: TunnelConfig) {
        let t = tunnels.first { $0.name == name }
        let path = t?.path ?? (configDir + "/" + name + ".conf")
        do {
            try cfg.serialize().write(toFile: path, atomically: true, encoding: .utf8)
            reload()
            message = "Gespeichert: \(name).conf"
        } catch {
            message = "Fehler beim Speichern: \(error.localizedDescription)"
        }
    }

    // MARK: - Transitive dependency resolution (topological order + cycle protection)

    func orderedPendingDependencies(of name: String) -> [String] {
        guard let root = tunnel(name) else { return [] }
        var needed: [String] = []
        var visited = Set<String>([name])
        var added = Set<String>()

        func visit(_ n: String) {
            guard !visited.contains(n), let dep = tunnel(n) else { return }
            visited.insert(n)
            for d in dep.dependencies { visit(d) }
            if dep.status != .running && !added.contains(n) {
                added.insert(n)
                needed.append(n)
            }
        }
        for d in root.dependencies { visit(d) }
        return needed
    }

    func wouldCreateCycle(_ tunnelName: String, addingDependency dep: String) -> Bool {
        dep == tunnelName || dependsTransitively(dep, on: tunnelName)
    }

    private func dependsTransitively(_ tunnelName: String, on target: String) -> Bool {
        var visited = Set<String>()
        func check(_ cur: String) -> Bool {
            guard !visited.contains(cur), let t = tunnel(cur) else { return false }
            visited.insert(cur)
            if t.dependencies.contains(target) { return true }
            return t.dependencies.contains { check($0) }
        }
        return check(tunnelName)
    }

    // MARK: - Start / Stop via Privileged Helper

    func start(_ name: String) {
        guard let t = tunnel(name), t.status != .running else { return }
        PrivilegeManager.shared.ensureAuthorized { [weak self] ok in
            guard let self else { return }
            guard ok else {
                self.message = PrivilegeManager.shared.lastError ?? "Freigabe erforderlich."
                return
            }
            self.enqueueStart(name)
        }
    }

    private func enqueueStart(_ name: String) {
        guard let idx = tunnels.firstIndex(where: { $0.name == name }) else { return }
        requested.insert(name)
        tunnels[idx].errorMessage = nil

        let pending = orderedPendingDependencies(of: name)
        if !pending.isEmpty {
            let names = pending.map { displayName(for: $0) }.joined(separator: " → ")
            message = "Abhängigkeit wird zuerst geladen: \(names) → danach \(displayName(for: name))"
            log("Start-Kette für \(name): zuerst \(pending.joined(separator: ", "))")
            tunnels[idx].status = .starting
            for d in pending {
                requested.insert(d)
            }
        }
        advanceRequestedQueue()
    }

    private func advanceRequestedQueue() {
        for name in Array(requested) {
            guard let t = tunnel(name) else {
                requested.remove(name)
                continue
            }
            if t.status == .running {
                requested.remove(name)
                continue
            }
            if inFlight.contains(name) { continue }

            let pendingDeps = orderedPendingDependencies(of: name)
            if pendingDeps.isEmpty {
                executeUp(name: name)
            } else {
                // Start the first ready dependency
                if let readyDep = pendingDeps.first(where: { d in
                    !inFlight.contains(d) && orderedPendingDependencies(of: d).isEmpty
                }) {
                    executeUp(name: readyDep)
                }
            }
        }
    }

    func stop(_ name: String) {
        guard tunnel(name) != nil else { return }
        requested.remove(name)
        PrivilegeManager.shared.ensureAuthorized { [weak self] ok in
            guard let self else { return }
            guard ok else {
                self.message = PrivilegeManager.shared.lastError ?? "Freigabe erforderlich."
                return
            }
            self.executeDown(name: name)
        }
    }

    private func bundledBinHint(_ bin: String) -> String? {
        let p = (Bundle.main.resourcePath ?? "") + "/toolchain/bin/" + bin
        return FileManager.default.isExecutableFile(atPath: p) ? p : nil
    }

    private func executeUp(name: String) {
        guard let i = tunnels.firstIndex(where: { $0.name == name }), !inFlight.contains(name) else { return }
        let confPath = tunnels[i].path
        inFlight.insert(name)
        tunnels[i].status = .starting
        tunnels[i].errorMessage = nil
        log("Starte Tunnel \(name) (\(confPath)) …")

        let req = HelperRequest(
            op: "up",
            name: name,
            configPath: confPath,
            wgPath: bundledBinHint("wg"),
            wgGoPath: bundledBinHint("wireguard-go")
        )

        DispatchQueue.global(qos: .userInitiated).async {
            let resp = HelperClient.send(req, timeoutSeconds: 25)
            DispatchQueue.main.async {
                self.inFlight.remove(name)
                guard let j = self.tunnels.firstIndex(where: { $0.name == name }) else { return }
                if resp.ok {
                    self.tunnels[j].status = .running
                    self.tunnels[j].interfaceName = resp.interfaceName
                    self.tunnels[j].errorMessage = nil
                    self.requested.remove(name)
                    self.log("✓ \(name) aktiv auf \(resp.interfaceName ?? "utun")")
                    self.message = "\(self.displayName(for: name)) verbunden (\(resp.interfaceName ?? "utun"))"
                    self.pollStatus()
                    self.advanceRequestedQueue()
                } else {
                    let err = resp.error ?? "Unbekannter Fehler beim Starten."
                    self.tunnels[j].status = .error
                    self.tunnels[j].errorMessage = err
                    self.requested.remove(name)
                    self.log("✗ \(name) fehlgeschlagen: \(err)")
                    self.message = "\(self.displayName(for: name)): \(err)"

                    // Cancel any waiting tunnels that depend on this failed tunnel
                    for waiter in Array(self.requested) where self.dependsTransitively(waiter, on: name) {
                        self.requested.remove(waiter)
                        if let wi = self.tunnels.firstIndex(where: { $0.name == waiter }) {
                            self.tunnels[wi].status = .error
                            self.tunnels[wi].errorMessage = "Abhängigkeit „\(self.displayName(for: name))“ konnte nicht gestartet werden."
                        }
                    }
                }
                AppController.shared.updateTrayBadge(activeCount: self.activeCount)
            }
        }
    }

    private func executeDown(name: String) {
        guard let i = tunnels.firstIndex(where: { $0.name == name }), !inFlight.contains(name) else { return }
        inFlight.insert(name)
        tunnels[i].status = .stopping
        tunnels[i].errorMessage = nil
        log("Trenne Tunnel \(name) …")

        let req = HelperRequest(op: "down", name: name)
        DispatchQueue.global(qos: .userInitiated).async {
            let resp = HelperClient.send(req, timeoutSeconds: 15)
            DispatchQueue.main.async {
                self.inFlight.remove(name)
                guard let j = self.tunnels.firstIndex(where: { $0.name == name }) else { return }
                if resp.ok {
                    self.tunnels[j].status = .stopped
                    self.tunnels[j].interfaceName = nil
                    self.tunnels[j].stats = TunnelStats()
                    self.log("✓ \(name) getrennt")
                    self.message = "\(self.displayName(for: name)) getrennt"
                } else {
                    self.tunnels[j].status = .error
                    self.tunnels[j].errorMessage = resp.error ?? "Trennen fehlgeschlagen."
                    self.log("✗ \(name) Trennen fehlgeschlagen: \(resp.error ?? "?")")
                }
                AppController.shared.updateTrayBadge(activeCount: self.activeCount)
            }
        }
    }

    // MARK: - Live status & statistics polling via Helper

    func pollStatus() {
        let req = HelperRequest(op: "status", wgPath: bundledBinHint("wg"))
        DispatchQueue.global(qos: .utility).async {
            let resp = HelperClient.send(req, timeoutSeconds: 5)
            DispatchQueue.main.async {
                if PrivilegeManager.shared.helperReady != resp.ok {
                    PrivilegeManager.shared.helperReady = resp.ok
                }
                guard resp.ok, let activeMap = resp.tunnels else { return }

                var anyChanged = false
                for i in self.tunnels.indices {
                    let name = self.tunnels[i].name
                    if self.inFlight.contains(name) { continue }
                    if let live = activeMap[name], live.running {
                        let newStats = TunnelStats(
                            rx: live.rx,
                            tx: live.tx,
                            lastHandshake: live.lastHandshake > 0 ? Date(timeIntervalSince1970: TimeInterval(live.lastHandshake)) : nil,
                            endpoint: live.endpoint,
                            allowedIPs: live.allowedIPs,
                            listenPort: live.listenPort
                        )
                        if self.tunnels[i].status != .running
                            || self.tunnels[i].interfaceName != live.interfaceName
                            || self.tunnels[i].stats != newStats {
                            self.tunnels[i].status = .running
                            self.tunnels[i].interfaceName = live.interfaceName
                            self.tunnels[i].stats = newStats
                            anyChanged = true
                        }
                    } else if self.tunnels[i].status == .running {
                        // Interface disappeared externally
                        self.tunnels[i].status = .stopped
                        self.tunnels[i].interfaceName = nil
                        self.tunnels[i].stats = TunnelStats()
                        anyChanged = true
                    }
                }
                if anyChanged {
                    AppController.shared.updateTrayBadge(activeCount: self.activeCount)
                }
            }
        }
    }
}
