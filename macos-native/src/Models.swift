import Foundation

// Ordered list of (key, value) pairs preserving unknown keys cleanly.
struct Section {
    var name: String
    var entries: [(String, String)]

    subscript(key: String) -> String? {
        get { entries.first { $0.0.lowercased() == key.lowercased() }?.1 }
        set {
            guard let v = newValue else { return }
            if let i = entries.firstIndex(where: { $0.0.lowercased() == key.lowercased() }) {
                entries[i].1 = v
            } else {
                entries.append((key, v))
            }
        }
    }
}

struct TunnelConfig {
    var interface = Section(name: "Interface", entries: [])
    var peers = [Section]()

    static func parse(_ text: String) -> TunnelConfig {
        var cfg = TunnelConfig()
        var currentName: String? = nil
        var currentEntries: [(String, String)] = []
        var isInterface = false

        func flush() {
            guard let cn = currentName else { return }
            if isInterface {
                cfg.interface = Section(name: "Interface", entries: currentEntries)
            } else {
                cfg.peers.append(Section(name: cn, entries: currentEntries))
            }
            currentName = nil
            currentEntries = []
            isInterface = false
        }

        for raw in text.split(separator: "\n", omittingEmptySubsequences: false) {
            let line = raw.trimmingCharacters(in: .whitespacesAndNewlines)
            if line.isEmpty || line.hasPrefix("#") || line.hasPrefix(";") { continue }
            if line.hasPrefix("[") && line.hasSuffix("]") {
                flush()
                let secName = String(line.dropFirst().dropLast()).trimmingCharacters(in: .whitespaces)
                currentName = secName
                isInterface = secName.lowercased() == "interface"
                continue
            }
            guard currentName != nil else { continue }
            guard let eq = line.firstIndex(of: "=") else { continue }
            let k = String(line[line.startIndex..<eq]).trimmingCharacters(in: .whitespaces)
            let v = String(line[line.index(after: eq)...]).trimmingCharacters(in: .whitespaces)
            currentEntries.append((k, v))
        }
        flush()
        return cfg
    }

    func serialize() -> String {
        var out = "[Interface]\n"
        for (k, v) in interface.entries { out += "\(k) = \(v)\n" }
        for p in peers {
            out += "\n[\(p.name)]\n"
            for (k, v) in p.entries { out += "\(k) = \(v)\n" }
        }
        return out
    }
}

enum TunnelStatus: String {
    case stopped = "Gestoppt"
    case starting = "Startet …"
    case running = "Aktiv"
    case stopping = "Stoppt …"
    case error = "Fehler"
}

struct TunnelStats: Equatable {
    var rx: Int64 = 0
    var tx: Int64 = 0
    var lastHandshake: Date? = nil
    var endpoint: String? = nil
    var allowedIPs: [String] = []
    var listenPort: Int? = nil
}

struct Tunnel: Identifiable {
    var id: String { name }
    var name: String                // filename without .conf (never modified by alias)
    var path: String
    var config: TunnelConfig
    var status: TunnelStatus = .stopped
    var errorMessage: String? = nil
    var stats = TunnelStats()
    var interfaceName: String? = nil
    var dependencies: [String] = [] // tunnel names that must be active first
    var alias: String = ""          // optional alternative display name
}

func formatBytes(_ b: Int64) -> String {
    let f = ByteCountFormatter()
    f.countStyle = .binary
    return f.string(fromByteCount: b)
}
