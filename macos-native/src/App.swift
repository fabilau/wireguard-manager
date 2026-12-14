import SwiftUI
import AppKit

@main
struct WGTunnelApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var appDelegate

    var body: some Scene {
        Settings {
            EmptyView()
        }
    }
}

// ============================================================================
// AppController: Tray Icon, Mini Genie Popover, Focus-Loss Auto-Hide & Undock
// ============================================================================

@MainActor
final class AppController: NSObject, ObservableObject, NSWindowDelegate {
    static let shared = AppController()

    @Published private(set) var isUndocked = false
    @Published private(set) var isMiniVisible = false
    var suppressAutoHide = false

    private var statusItem: NSStatusItem?
    private var miniPanel: GenieTrayPanel?
    private var undockedWindow: NSWindow?
    private let genie = GenieAnimator()
    private var globalClickMonitor: Any?
    private var lastToggleTime: TimeInterval = 0
    // Zeitpunkt des letzten automatischen Ausblendens (Fokusverlust / Klick
    // ausserhalb). Klickt man auf das Tray-Icon, waehrend das Panel offen ist,
    // blendet macOS das Panel per windowDidResignKey zuerst aus und der
    // Status-Item-Klick wuerde es sofort wieder oeffnen - das Panel liesse sich
    // dann nie ueber das Icon schliessen. Innerhalb dieses Fensters wird der
    // Klick deshalb als "schliessen" gewertet.
    private var lastAutoHideTime: TimeInterval = 0

    private let miniSize = NSSize(width: 720, height: 470)
    private let fullSize = NSSize(width: 960, height: 600)

    private override init() {
        super.init()
    }

    func start() {
        installTray()
        // Start in sleek menu-bar tray mode (accessory policy) and open the Mini-Window out of the Tray Icon
        NSApp.setActivationPolicy(.accessory)
        TunnelManager.shared.begin()
        // Autostart (LaunchAgent) startet mit --tray: nur Menüleiste, kein Fenster.
        let silentStart = CommandLine.arguments.contains("--tray")
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.15) {
            if !silentStart { self.showMiniWindow(animated: true) }
            // Once visible, run the one-time startup Touch ID / helper check
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.45) {
                PrivilegeManager.shared.bootstrapAtLaunch()
            }
        }
    }

    // MARK: - Tray Icon

    func installTray() {
        guard statusItem == nil else { return }
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        if let button = item.button {
            button.image = TrayIcon.image(activeCount: 0)
            button.toolTip = "WireGuard Manager (Linksklick: Mini-Fenster · Rechtsklick: Menü)"
            button.target = self
            button.action = #selector(trayClicked(_:))
            button.sendAction(on: [.leftMouseUp, .rightMouseUp])
        }
        statusItem = item
    }

    func updateTrayBadge(activeCount: Int) {
        statusItem?.button?.image = TrayIcon.image(activeCount: activeCount)
    }

    private func trayAnchorPoint() -> NSPoint {
        if let button = statusItem?.button, let btnWin = button.window {
            let rectInWin = button.convert(button.bounds, to: nil)
            let rectOnScreen = btnWin.convertToScreen(rectInWin)
            return NSPoint(x: rectOnScreen.midX, y: rectOnScreen.minY)
        }
        let screen = NSScreen.main ?? NSScreen.screens.first
        let vf = screen?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1280, height: 720)
        return NSPoint(x: vf.maxX - 80, y: vf.maxY)
    }

    private func computedMiniFrame() -> NSRect {
        let anchor = trayAnchorPoint()
        let screen = NSScreen.screens.first { $0.frame.contains(NSPoint(x: anchor.x, y: anchor.y - 10)) }
            ?? NSScreen.main ?? NSScreen.screens.first
        let vf = screen?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1280, height: 720)

        // Align panel beneath the tray icon (slightly inset from right edge so it feels attached to the icon)
        var x = anchor.x - miniSize.width * 0.78
        x = max(vf.minX + 12, min(vf.maxX - miniSize.width - 12, x))
        let y = max(vf.minY + 12, anchor.y - 6 - miniSize.height)
        return NSRect(x: x, y: y, width: miniSize.width, height: miniSize.height)
    }

    @objc private func trayClicked(_ sender: Any?) {
        if let event = NSApp.currentEvent, event.type == .rightMouseUp {
            showTrayContextMenu()
            return
        }
        let now = CACurrentMediaTime()
        if now - lastToggleTime < 0.22 { return }
        lastToggleTime = now

        if isUndocked {
            showUndockedWindow()
            return
        }

        if isMiniVisible {
            hideMiniWindow(animated: true)
        } else if now - lastAutoHideTime < 0.45 {
            // Panel wurde gerade durch den Klick auf das Icon ausgeblendet
            // (Fokusverlust) -> Klick bedeutet "schliessen", nicht "oeffnen".
            return
        } else {
            showMiniWindow(animated: true)
        }
    }

    // MARK: - Mini Tray Panel (with Genie Animation + Auto-Hide on Focus Loss)

    private func ensureMiniPanel() -> GenieTrayPanel {
        if let panel = miniPanel { return panel }
        let frame = computedMiniFrame()
        let panel = GenieTrayPanel(
            contentRect: frame,
            styleMask: [.borderless, .nonactivatingPanel, .fullSizeContentView],
            backing: .buffered,
            defer: false
        )
        panel.isFloatingPanel = true
        panel.level = .popUpMenu
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = true
        panel.isMovableByWindowBackground = false
        panel.hidesOnDeactivate = false
        panel.collectionBehavior = [.canJoinAllSpaces, .transient]
        panel.delegate = self

        let rootView = MiniWindowContainer {
            ContentView(compact: true)
                .environmentObject(TunnelManager.shared)
                .environmentObject(UIModel.shared)
                .environmentObject(PrivilegeManager.shared)
                .environmentObject(AppController.shared)
        }
        let hosting = NSHostingController(rootView: rootView)
        hosting.view.wantsLayer = true
        hosting.view.layer?.cornerRadius = 14
        hosting.view.layer?.masksToBounds = true
        panel.contentViewController = hosting

        miniPanel = panel
        return panel
    }

    private func capturePanelSnapshot(_ panel: NSWindow) -> CGImage? {
        guard let view = panel.contentView else { return nil }
        view.layoutSubtreeIfNeeded()
        let bounds = view.bounds
        guard bounds.width > 10, bounds.height > 10,
              let rep = view.bitmapImageRepForCachingDisplay(in: bounds) else { return nil }
        view.cacheDisplay(in: bounds, to: rep)
        return rep.cgImage
    }

    func showMiniWindow(animated: Bool = true) {
        if isUndocked {
            dockToTray(openImmediately: true)
            return
        }
        let panel = ensureMiniPanel()
        let targetFrame = computedMiniFrame()
        panel.setFrame(targetFrame, display: true)

        let finishShow = {
            panel.setFrame(targetFrame, display: true)
            panel.alphaValue = 1
            NSApp.activate(ignoringOtherApps: true)
            panel.makeKeyAndOrderFront(nil)
            self.isMiniVisible = true
            self.installOutsideClickMonitor()
        }

        if animated {
            // Render offscreen once so snapshot has real SwiftUI content
            panel.alphaValue = 0.01
            panel.orderFrontRegardless()
            panel.contentView?.layoutSubtreeIfNeeded()
            if let snap = capturePanelSnapshot(panel) {
                panel.orderOut(nil)
                genie.animate(snapshot: snap, targetFrame: targetFrame, trayAnchor: trayAnchorPoint(), opening: true, duration: 0.30) {
                    finishShow()
                }
                return
            }
        }
        finishShow()
    }

    func hideMiniWindow(animated: Bool = true) {
        guard let panel = miniPanel, isMiniVisible || panel.isVisible else { return }
        removeOutsideClickMonitor()
        isMiniVisible = false

        let frame = panel.frame
        if animated, let snap = capturePanelSnapshot(panel) {
            panel.orderOut(nil)
            genie.animate(snapshot: snap, targetFrame: frame, trayAnchor: trayAnchorPoint(), opening: false, duration: 0.27) {
                // Returned cleanly into tray icon
            }
        } else {
            panel.orderOut(nil)
        }
    }

    // Auto-hide when clicking outside or losing focus
    func windowDidResignKey(_ notification: Notification) {
        guard let win = notification.object as? NSWindow, win === miniPanel else { return }
        guard isMiniVisible, !isUndocked, !genie.isAnimating else { return }
        if suppressAutoHide || UIModel.shared.hasActiveModal || win.attachedSheet != nil { return }
        lastAutoHideTime = CACurrentMediaTime()
        hideMiniWindow(animated: true)
    }

    private func installOutsideClickMonitor() {
        removeOutsideClickMonitor()
        globalClickMonitor = NSEvent.addGlobalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown]) { [weak self] _ in
            Task { @MainActor in
                guard let self, self.isMiniVisible, !self.isUndocked, !self.genie.isAnimating else { return }
                if self.suppressAutoHide || UIModel.shared.hasActiveModal { return }
                if let panel = self.miniPanel, panel.attachedSheet != nil { return }
                let mouseLoc = NSEvent.mouseLocation
                // Ignore clicks on the tray icon button itself (handled by trayClicked)
                if let btn = self.statusItem?.button, let bw = btn.window {
                    let btnScreen = bw.convertToScreen(btn.convert(btn.bounds, to: nil))
                    if btnScreen.insetBy(dx: -4, dy: -4).contains(mouseLoc) { return }
                }
                if let panel = self.miniPanel, !panel.frame.contains(mouseLoc) {
                    self.lastAutoHideTime = CACurrentMediaTime()
                    self.hideMiniWindow(animated: true)
                }
            }
        }
    }

    private func removeOutsideClickMonitor() {
        if let mon = globalClickMonitor {
            NSEvent.removeMonitor(mon)
            globalClickMonitor = nil
        }
    }

    // MARK: - Undock (persistent desktop window) / Dock back to Tray

    func undockToWindow() {
        removeOutsideClickMonitor()
        genie.cancel()
        miniPanel?.orderOut(nil)
        isMiniVisible = false
        isUndocked = true

        NSApp.setActivationPolicy(.regular)
        showUndockedWindow()
    }

    private func showUndockedWindow() {
        if undockedWindow == nil {
            let win = NSWindow(
                contentRect: NSRect(x: 0, y: 0, width: fullSize.width, height: fullSize.height),
                styleMask: [.titled, .closable, .miniaturizable, .resizable],
                backing: .buffered,
                defer: false
            )
            win.title = "WireGuard Manager"
            win.minSize = NSSize(width: 780, height: 480)
            win.isReleasedWhenClosed = false
            win.center()
            win.delegate = self

            let root = ContentView(compact: false)
                .environmentObject(TunnelManager.shared)
                .environmentObject(UIModel.shared)
                .environmentObject(PrivilegeManager.shared)
                .environmentObject(AppController.shared)
            win.contentViewController = NSHostingController(rootView: root)
            undockedWindow = win
        }

        NSApp.activate(ignoringOtherApps: true)
        undockedWindow?.makeKeyAndOrderFront(nil)
    }

    func dockToTray(openImmediately: Bool = true) {
        undockedWindow?.orderOut(nil)
        isUndocked = false
        NSApp.setActivationPolicy(.accessory)
        if openImmediately {
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.08) {
                self.showMiniWindow(animated: true)
            }
        }
    }

    func windowWillClose(_ notification: Notification) {
        if let win = notification.object as? NSWindow, win === undockedWindow {
            // Closing the undocked window returns cleanly to Tray mode
            isUndocked = false
            NSApp.setActivationPolicy(.accessory)
        }
    }

    // MARK: - Right-click context menu on Tray Icon

    private func showTrayContextMenu() {
        let menu = NSMenu()
        let mgr = TunnelManager.shared
        let running = mgr.activeCount

        let header = NSMenuItem(title: "WireGuard Manager (\(running)/\(mgr.tunnels.count) aktiv)", action: nil, keyEquivalent: "")
        header.isEnabled = false
        menu.addItem(header)
        menu.addItem(.separator())

        for t in mgr.tunnels {
            let item = NSMenuItem(title: mgr.displayName(for: t.name),
                                  action: #selector(menuToggleTunnel(_:)), keyEquivalent: "")
            item.target = self
            item.representedObject = t.name
            item.state = (t.status == .running) ? .on : .off
            item.image = TrayIcon.statusImage(active: t.status == .running)
            menu.addItem(item)
        }
        if !mgr.tunnels.isEmpty { menu.addItem(.separator()) }

        menu.addItem(makeItem(isUndocked ? "Ins Tray andocken" : "Mini-Fenster öffnen", #selector(menuOpenMini)))
        menu.addItem(makeItem("Als Fenster abdocken", #selector(menuUndock)))
        menu.addItem(makeItem("Verzeichnis neu laden", #selector(menuReload)))
        menu.addItem(.separator())
        let auto = makeItem("Beim Anmelden starten", #selector(menuToggleAutostart))
        auto.state = autostartEnabled ? .on : .off
        menu.addItem(auto)
        menu.addItem(.separator())
        menu.addItem(makeItem("WireGuard Manager beenden", #selector(menuQuit)))

        if let button = statusItem?.button {
            menu.popUp(positioning: nil, at: NSPoint(x: 0, y: button.bounds.height + 4), in: button)
        }
    }

    private func makeItem(_ title: String, _ sel: Selector) -> NSMenuItem {
        let item = NSMenuItem(title: title, action: sel, keyEquivalent: "")
        item.target = self
        return item
    }

    @objc private func menuToggleTunnel(_ sender: NSMenuItem) {
        guard let name = sender.representedObject as? String else { return }
        let mgr = TunnelManager.shared
        if mgr.tunnel(name)?.status == .running { mgr.stop(name) } else { mgr.start(name) }
    }
    @objc private func menuOpenMini() {
        if isUndocked { dockToTray(openImmediately: true) } else { showMiniWindow(animated: true) }
    }
    @objc private func menuUndock() { undockToWindow() }
    @objc private func menuReload() { TunnelManager.shared.reload() }
    @objc private func menuQuit() { NSApp.terminate(nil) }

    // MARK: - Autostart (LaunchAgent mit KeepAlive=false -> kann nicht loopen)

    private var autostartPlistPath: String {
        ("~/Library/LaunchAgents/de.gx10.wireguard-manager.plist" as NSString).expandingTildeInPath
    }

    var autostartEnabled: Bool {
        FileManager.default.fileExists(atPath: autostartPlistPath)
    }

    @objc private func menuToggleAutostart() {
        setAutostart(!autostartEnabled)
    }

    func setAutostart(_ enabled: Bool) {
        let path = autostartPlistPath
        let label = "de.gx10.wireguard-manager"
        if enabled {
            let exec = Bundle.main.bundlePath + "/Contents/MacOS/WireguardManager"
            let plist = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>Label</key><string>\(label)</string>
              <key>ProgramArguments</key>
              <array>
                <string>\(exec)</string>
                <string>--tray</string>
              </array>
              <key>RunAtLoad</key><true/>
              <key>KeepAlive</key><false/>
              <key>ProcessType</key><string>Interactive</string>
            </dict>
            </plist>
            """
            try? FileManager.default.createDirectory(atPath: (path as NSString).deletingLastPathComponent,
                                                     withIntermediateDirectories: true)
            do {
                try plist.write(toFile: path, atomically: true, encoding: .utf8)
                TunnelManager.shared.log("Autostart aktiviert (\(path)).")
            } catch {
                TunnelManager.shared.message = "Autostart konnte nicht gesetzt werden: \(error.localizedDescription)"
                return
            }
            launchctl(["bootout", "gui/\(getuid())/\(label)"])
            launchctl(["bootstrap", "gui/\(getuid())", path])
        } else {
            launchctl(["bootout", "gui/\(getuid())/\(label)"])
            try? FileManager.default.removeItem(atPath: path)
            TunnelManager.shared.log("Autostart deaktiviert.")
        }
    }

    private func launchctl(_ args: [String]) {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/bin/launchctl")
        p.arguments = args
        p.standardOutput = Pipe()
        p.standardError = Pipe()
        try? p.run()
        p.waitUntilExit()
    }
}

// Crisp rounded visual-effect container for the Mini Tray Window
struct MiniWindowContainer<Content: View>: View {
    let content: () -> Content
    var body: some View {
        ZStack {
            VisualEffectBackdrop()
            content()
        }
        .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .strokeBorder(Color.primary.opacity(0.14), lineWidth: 1)
        )
    }
}

struct VisualEffectBackdrop: NSViewRepresentable {
    func makeNSView(context: Context) -> NSVisualEffectView {
        let v = NSVisualEffectView()
        v.material = .popover
        v.blendingMode = .behindWindow
        v.state = .active
        return v
    }
    func updateNSView(_ nsView: NSVisualEffectView, context: Context) {}
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationDidFinishLaunching(_ notification: Notification) {
        // Erkenntnis aus dem Avalonia-Absturz: unbehandelte Fehler und Signale
        // landen dauerhaft in ~/Library/Logs/WireguardManager/crash.log.
        CrashLogger.install()
        Task { @MainActor in
            AppController.shared.start()
        }
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        return false
    }
}
