import Foundation
import AppKit
import Darwin

// ============================================================================
// CrashLogger
//
// Erkenntnis aus dem Avalonia-Absturz (v3.0.1, SIGABRT auf dem Main-Thread):
// Ein unbehandelter Fehler darf die App nie stillschweigend beenden. Alles
// landet dauerhaft in ~/Library/Logs/WireguardManager/crash.log, damit die
// Ursache im Nachhinein eindeutig bestimmbar ist.
//
// Wichtig: NSSetUncaughtExceptionHandler und signal() verlangen echte
// C-Funktionszeiger. Closures, die Kontext einfangen, sind hier nicht erlaubt
// (Swift-Fehler: "a C function pointer cannot be formed from a closure that
// captures context"). Deshalb freie Funktionen auf Dateiebene.
// ============================================================================

private var gx10CrashFD: Int32 = -1
private let gx10CrashLock = NSLock()

private func gx10Stamp() -> String {
    let f = DateFormatter()
    f.dateFormat = "yyyy-MM-dd HH:mm:ss.SSS"
    return f.string(from: Date())
}

/// Schreiben ohne Lock - ausschliesslich fuer Signal-Handler (async-signal-safe
/// genug: nur write(2), kein malloc, kein Lock).
private func gx10WriteRawUnlocked(_ text: String) {
    guard gx10CrashFD >= 0 else { return }
    let bytes = Array(text.utf8)
    bytes.withUnsafeBufferPointer { buf in
        guard let base = buf.baseAddress else { return }
        var sent = 0
        while sent < buf.count {
            let n = write(gx10CrashFD, base.advanced(by: sent), buf.count - sent)
            if n <= 0 { break }
            sent += n
        }
    }
}

private func gx10WriteRaw(_ text: String) {
    guard gx10CrashFD >= 0 else { return }
    gx10CrashLock.lock()
    defer { gx10CrashLock.unlock() }
    gx10WriteRawUnlocked(text)
}

private func gx10UncaughtExceptionHandler(_ exception: NSException) {
    var text = "\n[\(gx10Stamp())] UNCAUGHT EXCEPTION \(exception.name.rawValue)\n"
    text += "reason: \(exception.reason ?? "-")\n"
    text += exception.callStackSymbols.joined(separator: "\n")
    text += "\n"
    gx10WriteRaw(text)
}

private func gx10SignalHandler(_ sig: Int32) {
    gx10WriteRawUnlocked("\n[FATAL SIGNAL \(sig)]\n")
    var frames = [UnsafeMutableRawPointer?](repeating: nil, count: 64)
    let n = backtrace(&frames, Int32(frames.count))
    if gx10CrashFD >= 0 {
        backtrace_symbols_fd(&frames, n, gx10CrashFD)
    }
    gx10WriteRawUnlocked("\n")
    signal(sig, SIG_DFL)
    raise(sig)
}

enum CrashLogger {
    static let logDirectory: String = {
        let base = ("~/Library/Logs/WireguardManager" as NSString).expandingTildeInPath
        try? FileManager.default.createDirectory(atPath: base, withIntermediateDirectories: true)
        return base
    }()

    static let crashLogPath: String = logDirectory + "/crash.log"

    static func install() {
        if gx10CrashFD < 0 {
            gx10CrashFD = open(crashLogPath, O_WRONLY | O_CREAT | O_APPEND, 0o644)
        }
        NSSetUncaughtExceptionHandler(gx10UncaughtExceptionHandler)
        for sig in [SIGABRT, SIGSEGV, SIGBUS, SIGILL, SIGFPE, SIGTRAP] {
            signal(sig, gx10SignalHandler)
        }
        log("CrashLogger aktiv (\(crashLogPath))")
    }

    /// Nicht-fatale Fehler und Diagnosen.
    static func log(_ message: String) {
        gx10WriteRaw("[\(gx10Stamp())] \(message)\n")
    }
}
