import SwiftUI

struct FieldSpec {
    var key: String
    var label: String
    var multiline: Bool
    var placeholder: String
}

let interfaceFields: [FieldSpec] = [
    FieldSpec(key: "PrivateKey", label: "Private Key", multiline: true, placeholder: "base64 – nur lokal gespeichert"),
    FieldSpec(key: "Address", label: "Address (IPs)", multiline: false, placeholder: "10.0.0.2/24"),
    FieldSpec(key: "DNS", label: "DNS", multiline: false, placeholder: "1.1.1.1, 9.9.9.9"),
    FieldSpec(key: "MTU", label: "MTU", multiline: false, placeholder: "1420"),
    FieldSpec(key: "ListenPort", label: "ListenPort (optional)", multiline: false, placeholder: "51820"),
    FieldSpec(key: "Table", label: "Table", multiline: false, placeholder: "auto"),
]

let peerFields: [FieldSpec] = [
    FieldSpec(key: "PublicKey", label: "Public Key", multiline: false, placeholder: "base64"),
    FieldSpec(key: "PresharedKey", label: "Preshared Key (optional)", multiline: false, placeholder: "—"),
    FieldSpec(key: "Endpoint", label: "Endpoint", multiline: false, placeholder: "host.example.net:51820"),
    FieldSpec(key: "AllowedIPs", label: "AllowedIPs", multiline: false, placeholder: "0.0.0.0/0, ::/0"),
    FieldSpec(key: "PersistentKeepalive", label: "PersistentKeepalive (s)", multiline: false, placeholder: "25"),
]

struct EditorView: View {
    @EnvironmentObject var mgr: TunnelManager
    @EnvironmentObject var ui: UIModel
    @Environment(\.dismiss) var dismiss
    var name: String

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("Config bearbeiten: \(mgr.displayName(for: name))").font(.headline)
                    Text("\(name).conf").font(.caption).foregroundStyle(.secondary)
                }
                Spacer()
                Button("Abbrechen") { dismiss() }
                Button("Speichern") { save(); dismiss() }
                    .buttonStyle(.borderedProminent)
                    .keyboardShortcut("s", modifiers: .command)
            }
            .padding()
            Divider()

            ScrollView {
                VStack(alignment: .leading, spacing: 16) {
                    sectionCard(title: "Interface", sectionIndex: -1, fields: interfaceFields,
                                values: Binding(get: { ui.iface }, set: { ui.iface = $0 }),
                                canRemoveSection: false, onRemoveSection: nil)

                    ForEach(ui.peers.indices, id: \.self) { pi in
                        sectionCard(title: "Peer \(pi + 1)", sectionIndex: pi, fields: peerFields,
                                    values: Binding(get: { ui.peers[pi] }, set: { ui.peers[pi] = $0 }),
                                    canRemoveSection: ui.peers.count > 1,
                                    onRemoveSection: { ui.peers.remove(at: pi) })
                    }

                    HStack {
                        Button("Peer hinzufügen") { ui.peers.append([:]) }
                        Spacer()
                        Text("Änderungen werden erst mit „Speichern“ übernommen.")
                            .font(.caption).foregroundStyle(.secondary)
                    }
                }
                .padding()
            }
        }
        .frame(minWidth: 560, minHeight: 460)
        .onAppear(perform: load)
    }

    func load() {
        guard let t = mgr.tunnel(name) else { return }
        var i: [String: String] = [:]
        for (k, v) in t.config.interface.entries { i[k] = v }
        ui.iface = i
        ui.peers = t.config.peers.map { p in
            var d: [String: String] = [:]
            for (k, v) in p.entries { d[k] = v }
            return d
        }
        if ui.peers.isEmpty { ui.peers = [[:]] }
        ui.addingFieldSection = nil
        ui.newFieldKey = ""
    }

    func save() {
        var cfg = TunnelConfig()
        var entries: [(String, String)] = []
        for spec in interfaceFields {
            if let v = ui.iface[spec.key]?.trimmingCharacters(in: .whitespaces), !v.isEmpty {
                entries.append((spec.key, v))
            }
        }
        for (k, v) in ui.iface.sorted(by: { $0.key < $1.key })
            where !interfaceFields.contains(where: { $0.key.lowercased() == k.lowercased() }) {
            let trimmed = v.trimmingCharacters(in: .whitespaces)
            if !trimmed.isEmpty { entries.append((k, trimmed)) }
        }
        cfg.interface.entries = entries

        for p in ui.peers {
            var sec = Section(name: "Peer", entries: [])
            for spec in peerFields {
                if let v = p[spec.key]?.trimmingCharacters(in: .whitespaces), !v.isEmpty {
                    sec.entries.append((spec.key, v))
                }
            }
            for (k, v) in p.sorted(by: { $0.key < $1.key })
                where !peerFields.contains(where: { $0.key.lowercased() == k.lowercased() }) {
                let trimmed = v.trimmingCharacters(in: .whitespaces)
                if !trimmed.isEmpty { sec.entries.append((k, trimmed)) }
            }
            if !sec.entries.isEmpty { cfg.peers.append(sec) }
        }
        mgr.saveConfig(name, cfg)
    }

    @ViewBuilder
    func sectionCard(title: String,
                     sectionIndex: Int,
                     fields: [FieldSpec],
                     values: Binding<[String: String]>,
                     canRemoveSection: Bool,
                     onRemoveSection: (() -> Void)?) -> some View {
        GroupBox {
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    Text(title).font(.headline)
                    Spacer()
                    if canRemoveSection, let onRemoveSection {
                        Button("Peer entfernen", role: .destructive) { onRemoveSection() }
                            .font(.caption)
                            .buttonStyle(.borderless)
                    }
                }
                ForEach(fields, id: \.key) { spec in
                    VStack(alignment: .leading, spacing: 3) {
                        Text(spec.label).font(.caption).foregroundStyle(.secondary)
                        if spec.multiline {
                            TextField(spec.placeholder, text: fieldBinding(values, spec.key), axis: .vertical)
                                .lineLimit(1...3)
                                .textFieldStyle(.roundedBorder)
                                .font(.system(.body, design: .monospaced))
                        } else {
                            TextField(spec.placeholder, text: fieldBinding(values, spec.key))
                                .textFieldStyle(.roundedBorder)
                                .font(.system(.body, design: .monospaced))
                        }
                    }
                }
                ForEach(extraKeys(in: values.wrappedValue, known: fields.map(\.key)), id: \.self) { k in
                    VStack(alignment: .leading, spacing: 3) {
                        HStack {
                            Text("Weiteres Feld: \(k)").font(.caption).foregroundStyle(.blue)
                            Spacer()
                            Button {
                                var v = values.wrappedValue
                                v.removeValue(forKey: k)
                                values.wrappedValue = v
                            } label: {
                                Image(systemName: "minus.circle").foregroundStyle(.red)
                            }
                            .buttonStyle(.plain)
                        }
                        TextField("", text: fieldBinding(values, k))
                            .textFieldStyle(.roundedBorder)
                            .font(.system(.body, design: .monospaced))
                    }
                }

                if ui.addingFieldSection == sectionIndex {
                    HStack {
                        TextField("Feldname (z. B. PostUp)", text: Binding(get: { ui.newFieldKey }, set: { ui.newFieldKey = $0 }))
                            .textFieldStyle(.roundedBorder)
                        Button("Hinzufügen") {
                            let k = ui.newFieldKey.trimmingCharacters(in: .whitespacesAndNewlines)
                            if !k.isEmpty {
                                var v = values.wrappedValue
                                if v[k] == nil { v[k] = "" }
                                values.wrappedValue = v
                            }
                            ui.newFieldKey = ""
                            ui.addingFieldSection = nil
                        }
                        .buttonStyle(.borderedProminent)
                        .controlSize(.small)
                        Button("Abbrechen") {
                            ui.newFieldKey = ""
                            ui.addingFieldSection = nil
                        }
                        .controlSize(.small)
                    }
                } else {
                    Button("+ Feld hinzufügen") {
                        ui.newFieldKey = ""
                        ui.addingFieldSection = sectionIndex
                    }
                    .font(.caption)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    func fieldBinding(_ dict: Binding<[String: String]>, _ key: String) -> Binding<String> {
        Binding(
            get: { dict.wrappedValue[key] ?? "" },
            set: { var v = dict.wrappedValue; v[key] = $0; dict.wrappedValue = v }
        )
    }

    func extraKeys(in dict: [String: String], known: [String]) -> [String] {
        dict.keys.filter { k in
            !known.contains(where: { $0.lowercased() == k.lowercased() }) && k.lowercased() != "name"
        }.sorted()
    }
}

struct DependencyView: View {
    @EnvironmentObject var mgr: TunnelManager
    @EnvironmentObject var ui: UIModel
    @Environment(\.dismiss) var dismiss
    var name: String

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Abhängigkeiten für \(mgr.displayName(for: name))")
                .font(.headline)
            Text("Wenn \(mgr.displayName(for: name)) gestartet wird, müssen diese Tunnel zuerst aktiv sein. Sie werden automatisch geladen, sobald du \(mgr.displayName(for: name)) verbindest.")
                .font(.callout)
                .foregroundStyle(.secondary)
            List {
                ForEach(mgr.tunnels.filter { $0.name != name }) { t in
                    let isSelected = ui.depSelected.contains(t.name)
                    let createsCycle = !isSelected && mgr.wouldCreateCycle(name, addingDependency: t.name)
                    Button {
                        guard !createsCycle else { return }
                        if isSelected {
                            ui.depSelected.remove(t.name)
                        } else {
                            ui.depSelected.insert(t.name)
                        }
                    } label: {
                        HStack {
                            Image(systemName: isSelected ? "checkmark.circle.fill" : "circle")
                                .foregroundStyle(isSelected ? .green : Color.secondary)
                            VStack(alignment: .leading, spacing: 1) {
                                Text(mgr.displayName(for: t.name))
                                if !t.alias.isEmpty && t.alias != t.name {
                                    Text("\(t.name).conf").font(.caption2).foregroundStyle(.secondary)
                                }
                            }
                            Spacer()
                            if createsCycle {
                                Text("Zyklus").font(.caption).foregroundStyle(.orange)
                            } else {
                                Text(t.status.rawValue).font(.caption).foregroundStyle(.secondary)
                            }
                        }
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .disabled(createsCycle)
                    .opacity(createsCycle ? 0.5 : 1.0)
                }
            }
            .frame(minHeight: 200)
            HStack {
                Button("Abbrechen") {
                    ui.closeDependencies()
                    dismiss()
                }
                Spacer()
                Button("Übernehmen") {
                    mgr.setDependencies(name, Array(ui.depSelected))
                    ui.closeDependencies()
                    dismiss()
                }
                .buttonStyle(.borderedProminent)
            }
        }
        .padding()
        .frame(minWidth: 420)
    }
}
