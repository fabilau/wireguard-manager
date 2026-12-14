import SwiftUI

struct ContentView: View {
    @EnvironmentObject var mgr: TunnelManager
    @EnvironmentObject var ui: UIModel
    @EnvironmentObject var priv: PrivilegeManager
    @EnvironmentObject var app: AppController
    @ObservedObject private var autostart = AutostartManager.shared

    var compact: Bool = true

    private var isActiveContainer: Bool {
        compact ? !app.isUndocked : app.isUndocked
    }

    var body: some View {
        VStack(spacing: 0) {
            headerBar
            Divider()

            HStack(spacing: 0) {
                tunnelSidebar
                    .frame(width: compact ? 235 : 275)
                Divider()
                detailPane
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
        .overlay(alignment: .bottom) {
            if let msg = mgr.message {
                Text(msg)
                    .font(.callout)
                    .padding(.horizontal, 12)
                    .padding(.vertical, 8)
                    .background(RoundedRectangle(cornerRadius: 8).fill(.regularMaterial))
                    .overlay(RoundedRectangle(cornerRadius: 8).strokeBorder(Color.primary.opacity(0.12)))
                    .shadow(radius: 6)
                    .padding(10)
                    .transition(.opacity)
                    .onAppear {
                        DispatchQueue.main.asyncAfter(deadline: .now() + 4.5) {
                            if mgr.message == msg { mgr.message = nil }
                        }
                    }
            }
        }
        .sheet(item: Binding(
            get: { isActiveContainer ? ui.editing : nil },
            set: { if isActiveContainer { ui.editing = $0 } }
        )) { name in
            EditorView(name: name)
        }
        .sheet(item: Binding(
            get: { isActiveContainer ? ui.depEditing : nil },
            set: { if isActiveContainer { if $0 == nil { ui.closeDependencies() } else { ui.depEditing = $0 } } }
        )) { name in
            DependencyView(name: name)
        }
        .sheet(item: Binding(
            get: { isActiveContainer ? ui.renameTarget : nil },
            set: { if isActiveContainer { ui.renameTarget = $0 } }
        )) { name in
            RenameView(name: name)
        }
        .sheet(isPresented: Binding(
            get: { isActiveContainer && ui.showLogs },
            set: { if isActiveContainer { ui.showLogs = $0 } }
        )) {
            LogViewerSheet()
        }
        .sheet(isPresented: Binding(
            get: { isActiveContainer && ui.showNew },
            set: { if isActiveContainer { ui.showNew = $0 } }
        )) {
            VStack(alignment: .leading, spacing: 12) {
                Text("Neue WireGuard-Config").font(.headline)
                TextField("Name (ohne .conf)", text: Binding(get: { ui.newConfigName }, set: { ui.newConfigName = $0 }))
                    .textFieldStyle(.roundedBorder)
                    .frame(width: 260)
                HStack {
                    Button("Abbrechen") { ui.showNew = false; ui.newConfigName = "" }
                    Spacer()
                    Button("Erstellen") {
                        let n = ui.newConfigName.trimmingCharacters(in: .whitespaces)
                        if !n.isEmpty, !n.contains("/") {
                            _ = mgr.createConfig(n)
                            ui.selected = n
                            ui.newConfigName = ""
                            ui.showNew = false
                        }
                    }
                    .buttonStyle(.borderedProminent)
                }
            }
            .padding(20)
            .frame(minWidth: 340)
        }
    }

    // MARK: - Top Header Bar (works in both Mini-Tray and Undocked Window)

    private var headerBar: some View {
        HStack(spacing: 10) {
            HStack(spacing: 6) {
                Image(systemName: "shield.lefthalf.filled")
                    .foregroundStyle(.teal)
                    .font(.system(size: compact ? 14 : 16, weight: .semibold))
                Text("WireGuard Manager")
                    .font(compact ? .headline : .title3.bold())
                Text("\(mgr.activeCount)/\(mgr.tunnels.count) aktiv")
                    .font(.caption.weight(.medium))
                    .padding(.horizontal, 7)
                    .padding(.vertical, 2)
                    .background(mgr.activeCount > 0 ? Color.green.opacity(0.18) : Color.secondary.opacity(0.14), in: Capsule())
                    .foregroundStyle(mgr.activeCount > 0 ? .green : .secondary)
            }

            Spacer()

            privilegePill

            autostartPill

            HStack(spacing: 4) {
                Button { ui.showNew = true } label: { Image(systemName: "plus") }
                    .buttonStyle(.borderless)
                    .help("Neue WireGuard-Config erstellen")

                Button { mgr.reload(); mgr.pollStatus() } label: { Image(systemName: "arrow.clockwise") }
                    .buttonStyle(.borderless)
                    .help("Verzeichnis & Status neu laden")

                Button { ui.showLogs = true } label: { Image(systemName: "doc.text.magnifyingglass") }
                    .buttonStyle(.borderless)
                    .help("Protokoll anzeigen")

                Divider().frame(height: 16).padding(.horizontal, 2)

                if compact {
                    Button { app.undockToWindow() } label: {
                        Label("Abdocken", systemImage: "macwindow.on.rectangle")
                            .font(.caption.weight(.medium))
                    }
                    .buttonStyle(.bordered)
                    .controlSize(.small)
                    .help("Als normales Fenster abdocken (bleibt bei Fokusverlust geöffnet)")
                } else {
                    Button { app.dockToTray(openImmediately: true) } label: {
                        Label("Ins Tray", systemImage: "menubar.arrow.up.rectangle")
                            .font(.caption.weight(.medium))
                    }
                    .buttonStyle(.bordered)
                    .controlSize(.small)
                    .help("Wieder ins Menüleisten-Tray andocken")
                }
            }
        }
        .padding(.horizontal, 12)
        .padding(.vertical, compact ? 8 : 10)
    }

    private var autostartPill: some View {
        Button {
            autostart.toggle()
            if let err = autostart.lastError { mgr.message = err }
        } label: {
            HStack(spacing: 4) {
                Image(systemName: autostart.enabled ? "power.circle.fill" : "power.circle")
                    .font(.system(size: compact ? 11 : 12, weight: .semibold))
                Text("Autostart")
                    .font(.caption.weight(.medium))
            }
            .padding(.horizontal, 7)
            .padding(.vertical, 3)
            .background(autostart.enabled ? Color.accentColor.opacity(0.20) : Color.secondary.opacity(0.12), in: Capsule())
            .foregroundStyle(autostart.enabled ? Color.accentColor : Color.secondary)
        }
        .buttonStyle(.plain)
        .help(autostart.enabled
              ? "Autostart aktiv – startet beim Anmelden im Menüleisten-Tray (klicken zum Deaktivieren)"
              : "Beim Anmelden automatisch im Menüleisten-Tray starten")
    }

    @ViewBuilder
    private var privilegePill: some View {
        if priv.busy {
            HStack(spacing: 4) {
                ProgressView().controlSize(.mini)
                Text("Prüfe …").font(.caption).foregroundStyle(.secondary)
            }
        } else if priv.isReadyForControl {
            Label("Privilegiert", systemImage: "checkmark.shield.fill")
                .font(.caption.weight(.medium))
                .foregroundStyle(.green)
                .padding(.horizontal, 8)
                .padding(.vertical, 3)
                .background(Color.green.opacity(0.14), in: Capsule())
                .help("Privileged Helper aktiv & Sitzung entsperrt – keine Passwortabfrage bei Tunnel-Start")
        } else if priv.helperReady {
            Button {
                priv.authenticateSessionOnce()
            } label: {
                Label(priv.touchIDAvailable ? "Touch ID" : "Entsperren", systemImage: priv.touchIDAvailable ? "touchid" : "lock.open")
                    .font(.caption.weight(.medium))
            }
            .buttonStyle(.bordered)
            .tint(.orange)
            .controlSize(.small)
            .help("Sitzung einmalig per Touch ID oder Passwort entsperren")
        } else {
            Button {
                priv.installHelperDaemon()
            } label: {
                Label("Helper einrichten", systemImage: "wrench.and.screwdriver")
                    .font(.caption.weight(.medium))
            }
            .buttonStyle(.bordered)
            .tint(.orange)
            .controlSize(.small)
            .help("Privileged Helper Daemon einmalig installieren (ohne sudoers)")
        }
    }

    // MARK: - Left Sidebar Tunnel List

    private var tunnelSidebar: some View {
        VStack(spacing: 0) {
            if mgr.tunnels.isEmpty {
                VStack(spacing: 8) {
                    Image(systemName: "network.slash").font(.title2).foregroundStyle(.secondary)
                    Text("Keine .conf Dateien").font(.callout.bold())
                    Text(mgr.configDir).font(.caption2).foregroundStyle(.secondary).multilineTextAlignment(.center)
                }
                .padding()
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                ScrollView {
                    LazyVStack(spacing: 3) {
                        ForEach(mgr.tunnels) { t in
                            TunnelRow(t: t, isSelected: ui.selected == t.name, compact: compact)
                                .contentShape(Rectangle())
                                .onTapGesture { ui.selected = t.name }
                                .contextMenu {
                                    Button(t.status == .running ? "Trennen" : "Verbinden") {
                                        if t.status == .running { mgr.stop(t.name) } else { mgr.start(t.name) }
                                    }
                                    Divider()
                                    Button("Umbenennen …") { startRename(t.name) }
                                    Button("Abhängigkeiten …") { ui.openDependencies(for: t.name, current: t.dependencies) }
                                    Button("Bearbeiten …") { ui.editing = t.name }
                                }
                        }
                    }
                    .padding(6)
                }
            }
        }
    }

    // MARK: - Right Detail Pane

    @ViewBuilder
    private var detailPane: some View {
        if let name = ui.selected, let t = mgr.tunnel(name) {
            TunnelDetailView(t: t, compact: compact)
        } else {
            VStack(spacing: 8) {
                Image(systemName: "shield.lefthalf.filled")
                    .font(.largeTitle)
                    .foregroundStyle(.secondary.opacity(0.5))
                Text("Tunnel auswählen")
                    .foregroundStyle(.secondary)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
    }

    private func startRename(_ name: String) {
        let current = mgr.tunnel(name)?.alias ?? ""
        ui.renameValue = current.isEmpty ? name : current
        ui.renameTarget = name
    }
}

// MARK: - Tunnel Row (with inline quick power toggle)

struct TunnelRow: View {
    @EnvironmentObject var mgr: TunnelManager
    var t: Tunnel
    var isSelected: Bool
    var compact: Bool

    var statusColor: Color {
        switch t.status {
        case .running: return .green
        case .starting, .stopping: return .orange
        case .error: return .red
        case .stopped: return .secondary
        }
    }

    var body: some View {
        HStack(spacing: 8) {
            Circle()
                .fill(statusColor)
                .frame(width: 9, height: 9)

            VStack(alignment: .leading, spacing: 1) {
                HStack(spacing: 4) {
                    Text(mgr.displayName(for: t.name))
                        .font(compact ? .subheadline.weight(.semibold) : .headline)
                        .lineLimit(1)
                    if !t.dependencies.isEmpty {
                        Image(systemName: "arrow.triangle.branch")
                            .font(.caption2)
                            .foregroundStyle(.secondary)
                            .help("Abhängig von: \(t.dependencies.map { mgr.displayName(for: $0) }.joined(separator: ", "))")
                    }
                }
                if !t.alias.isEmpty && t.alias != t.name {
                    Text("\(t.name).conf")
                        .font(.caption2)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
                Text(t.interfaceName ?? t.config.interface["Address"] ?? "—")
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }

            Spacer(minLength: 4)

            Button {
                if t.status == .running { mgr.stop(t.name) } else { mgr.start(t.name) }
            } label: {
                Image(systemName: t.status == .running ? "power.circle.fill" : "power.circle")
                    .font(.system(size: 16))
                    .foregroundStyle(t.status == .running ? .green : .secondary)
            }
            .buttonStyle(.plain)
            .disabled(t.status == .starting || t.status == .stopping)
            .help(t.status == .running ? "Tunnel trennen" : "Tunnel verbinden")
        }
        .padding(.horizontal, 8)
        .padding(.vertical, 6)
        .background(
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .fill(isSelected ? Color.accentColor.opacity(0.16) : Color.clear)
        )
    }
}

// MARK: - Tunnel Detail View

struct TunnelDetailView: View {
    @EnvironmentObject var mgr: TunnelManager
    @EnvironmentObject var ui: UIModel
    var t: Tunnel
    var compact: Bool

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: compact ? 11 : 16) {
                HStack(alignment: .top) {
                    VStack(alignment: .leading, spacing: 2) {
                        Text(mgr.displayName(for: t.name))
                            .font(compact ? .title2.bold() : .largeTitle.bold())
                        HStack(spacing: 8) {
                            Text("Datei: \(t.name).conf")
                                .font(.caption).foregroundStyle(.secondary)
                            if let iface = t.interfaceName {
                                Text("Interface: \(iface)")
                                    .font(.caption.monospaced())
                                    .foregroundStyle(.teal)
                            }
                        }
                    }
                    Spacer()
                    statusBadge
                }

                HStack(spacing: 8) {
                    Button(t.status == .running ? "Trennen" : "Verbinden") {
                        if t.status == .running { mgr.stop(t.name) } else { mgr.start(t.name) }
                    }
                    .buttonStyle(.borderedProminent)
                    .tint(t.status == .running ? .red : .green)
                    .controlSize(compact ? .regular : .large)
                    .disabled(t.status == .starting || t.status == .stopping)

                    Button("Bearbeiten") { ui.editing = t.name }
                        .controlSize(compact ? .small : .regular)
                    Button("Umbenennen") {
                        ui.renameValue = t.alias.isEmpty ? t.name : t.alias
                        ui.renameTarget = t.name
                    }
                    .controlSize(compact ? .small : .regular)
                    Button("Abhängigkeiten") { ui.openDependencies(for: t.name, current: t.dependencies) }
                        .controlSize(compact ? .small : .regular)
                    Button(role: .destructive) { ui.deleting = true } label: {
                        Image(systemName: "trash")
                    }
                    .controlSize(compact ? .small : .regular)
                    .help("Config löschen")
                    Spacer()
                }

                if let err = t.errorMessage {
                    Label(err, systemImage: "exclamationmark.triangle.fill")
                        .font(.callout)
                        .foregroundStyle(.red)
                        .padding(8)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .background(Color.red.opacity(0.1), in: RoundedRectangle(cornerRadius: 8))
                }

                GroupBox("Abhängigkeiten") {
                    VStack(alignment: .leading, spacing: 5) {
                        if t.dependencies.isEmpty {
                            Text("Keine – dieser Tunnel kann allein starten.")
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        } else {
                            ForEach(t.dependencies, id: \.self) { d in
                                HStack(spacing: 6) {
                                    Image(systemName: "arrow.up.right.shield")
                                    Text(mgr.displayName(for: d)).font(.callout.weight(.medium))
                                    if mgr.tunnel(d)?.status == .running {
                                        Image(systemName: "checkmark.circle.fill").foregroundStyle(.green)
                                        Text("(aktiv)").font(.caption).foregroundStyle(.green)
                                    } else {
                                        Image(systemName: "clock.fill").foregroundStyle(.orange)
                                        Text("(wird automatisch zuerst gestartet)")
                                            .font(.caption).foregroundStyle(.orange)
                                    }
                                }
                            }
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }

                GroupBox("Statistiken") {
                    VStack(alignment: .leading, spacing: 8) {
                        if t.status == .running {
                            LazyVGrid(columns: [GridItem(.adaptive(minimum: compact ? 130 : 160))], spacing: 8) {
                                statCard("Empfangen", formatBytes(t.stats.rx), "arrow.down.circle.fill", .blue)
                                statCard("Gesendet", formatBytes(t.stats.tx), "arrow.up.circle.fill", .purple)
                                statCard("Letzter Handshake",
                                         t.stats.lastHandshake?.formatted(date: .omitted, time: .standard) ?? "Ausstehend",
                                         "clock.fill", .green)
                                statCard("Endpunkt",
                                         t.stats.endpoint ?? t.config.peers.first?["Endpoint"] ?? "—",
                                         "network", .teal)
                            }
                            let ips = !t.stats.allowedIPs.isEmpty
                                ? t.stats.allowedIPs.joined(separator: ", ")
                                : (t.config.peers.first?["AllowedIPs"] ?? "")
                            if !ips.isEmpty {
                                Text("AllowedIPs: \(ips)")
                                    .font(.caption.monospaced())
                                    .foregroundStyle(.secondary)
                            }
                        } else {
                            Text(t.status == .stopped ? "Tunnel ist nicht aktiv – keine laufenden Statistiken." : "Status wird aktualisiert …")
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }

                GroupBox("Config (Vorschau)") {
                    Text(t.config.serialize())
                        .font(.system(.caption, design: .monospaced))
                        .textSelection(.enabled)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
            }
            .padding(compact ? 12 : 18)
        }
        .alert("Config \(t.name).conf löschen?", isPresented: Binding(get: { ui.deleting }, set: { ui.deleting = $0 })) {
            Button("Löschen", role: .destructive) {
                try? FileManager.default.removeItem(atPath: t.path)
                if ui.selected == t.name { ui.selected = nil }
                mgr.reload()
            }
            Button("Abbrechen", role: .cancel) {}
        }
    }

    var statusBadge: some View {
        let color: Color = {
            switch t.status {
            case .running: return .green
            case .starting, .stopping: return .orange
            case .error: return .red
            case .stopped: return .secondary
            }
        }()
        return Text(t.status.rawValue)
            .font(compact ? .subheadline.weight(.semibold) : .headline)
            .foregroundStyle(color)
            .padding(.horizontal, 10)
            .padding(.vertical, 4)
            .background(color.opacity(0.16), in: Capsule())
    }

    func statCard(_ title: String, _ value: String, _ icon: String, _ color: Color) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Label(title, systemImage: icon).foregroundStyle(color).font(.caption2)
            Text(value)
                .font(compact ? .callout.bold() : .title3.bold())
                .lineLimit(1)
                .minimumScaleFactor(0.6)
        }
        .padding(8)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(RoundedRectangle(cornerRadius: 8).fill(.quaternary.opacity(0.45)))
    }
}

// MARK: - Rename (Alias) Sheet

struct RenameView: View {
    @EnvironmentObject var mgr: TunnelManager
    @EnvironmentObject var ui: UIModel
    var name: String

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("Tunnel umbenennen").font(.headline)
            Text("Der angezeigte Name kann frei gewählt werden – die Datei bleibt **\(name).conf**.")
                .font(.callout).foregroundStyle(.secondary)
            TextField("Anzeigename", text: Binding(get: { ui.renameValue }, set: { ui.renameValue = $0 }))
                .textFieldStyle(.roundedBorder)
                .frame(minWidth: 300)
            HStack {
                Button("Zurücksetzen") {
                    mgr.setAlias(name, "")
                    ui.renameTarget = nil
                }
                Spacer()
                Button("Abbrechen") { ui.renameTarget = nil }
                Button("Übernehmen") {
                    mgr.setAlias(name, ui.renameValue)
                    ui.renameTarget = nil
                }
                .buttonStyle(.borderedProminent)
            }
        }
        .padding(20)
        .frame(minWidth: 380)
    }
}

// MARK: - Log Viewer Sheet

struct LogViewerSheet: View {
    @EnvironmentObject var mgr: TunnelManager
    @EnvironmentObject var priv: PrivilegeManager
    @Environment(\.dismiss) var dismiss

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text("Protokoll & Diagnose").font(.headline)
                Spacer()
                Text("Helper: \(priv.helperReady ? "Aktiv" : "Inaktiv") · Verzeichnis: \(mgr.configDir)")
                    .font(.caption).foregroundStyle(.secondary)
                Button("App beenden", role: .destructive) { NSApp.terminate(nil) }
                Button("Schließen") { dismiss() }
            }
            Text("Crash-Log: \(CrashLogger.crashLogPath)")
                .font(.caption2).foregroundStyle(.secondary).textSelection(.enabled)
            Divider()
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 4) {
                    if mgr.logLines.isEmpty {
                        Text("Noch keine Einträge.").foregroundStyle(.secondary)
                    } else {
                        ForEach(mgr.logLines.indices, id: \.self) { idx in
                            Text(mgr.logLines[idx])
                                .font(.system(.caption, design: .monospaced))
                                .textSelection(.enabled)
                        }
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
        }
        .padding(16)
        .frame(minWidth: 560, minHeight: 360)
    }
}

extension String: @retroactive Identifiable {
    public var id: String { self }
}
