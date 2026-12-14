import AppKit
import SwiftUI

// ============================================================================
// Genie ("Flaschengeist") Tray Panel & Funnel Animator
//
// - Mini-window opens right below the menu bar Tray Icon.
// - Smooth 36-slice cubic S-curve Genie funnel animation emerging from /
//   retracting straight into the Tray Icon's exact screen coordinates.
// - Auto-hides back into the Tray Icon when focus is lost (unless a sheet or
//   Touch ID/auth prompt is active).
// - "Abdocken" detaches into a persistent, normal macOS desktop window.
// ============================================================================

private func clamp01(_ x: CGFloat) -> CGFloat { max(0, min(1, x)) }
private func lerp(_ a: CGFloat, _ b: CGFloat, _ t: CGFloat) -> CGFloat { a + (b - a) * t }
private func smoothstep(_ e0: CGFloat, _ e1: CGFloat, _ x: CGFloat) -> CGFloat {
    let t = clamp01((x - e0) / max(0.0001, e1 - e0))
    return t * t * (3 - 2 * t)
}
private func easeOutCubic(_ x: CGFloat) -> CGFloat {
    let t = clamp01(x)
    return 1 - pow(1 - t, 3)
}

final class GenieTrayPanel: NSPanel {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }
}

private final class GenieCanvasView: NSView {
    var snapshot: CGImage?
    var progress: CGFloat = 0          // 0 = inside tray icon, 1 = full mini window
    var trayAnchorLocal: CGPoint = .zero
    var targetRectLocal: CGRect = .zero

    override var isOpaque: Bool { false }

    override func draw(_ dirtyRect: NSRect) {
        guard let img = snapshot, let ctx = NSGraphicsContext.current?.cgContext else { return }
        ctx.clear(bounds)
        ctx.interpolationQuality = .high

        let p = clamp01(progress)
        let slices = 38
        let imgW = img.width
        let imgH = img.height
        let nozzleHalfW: CGFloat = 9.0

        // Vertical envelope: bottom extends first from tray icon, top settles cleanly last
        let bottomY = lerp(trayAnchorLocal.y, targetRectLocal.minY, easeOutCubic(min(1, p * 1.28)))
        let topY = lerp(trayAnchorLocal.y, targetRectLocal.maxY, smoothstep(0.20, 1.0, p))
        let totalSpan = max(1, trayAnchorLocal.y - targetRectLocal.minY)

        // Subtle genie glow trail when mid-animation
        let trailStrength = sin(p * .pi)
        if trailStrength > 0.03 {
            let trailPath = CGMutablePath()
            let steps = 20
            var leftPts: [CGPoint] = []
            var rightPts: [CGPoint] = []
            for s in 0...steps {
                let u = CGFloat(s) / CGFloat(steps)
                let y = lerp(bottomY, trayAnchorLocal.y, u)
                let dist = clamp01((trayAnchorLocal.y - y) / totalSpan)
                let spread = clamp01(pow(dist, 0.72) * smoothstep(0.0, 0.82, p) + smoothstep(0.62, 1.0, p))
                let xL = lerp(trayAnchorLocal.x - nozzleHalfW, targetRectLocal.minX, spread)
                let xR = lerp(trayAnchorLocal.x + nozzleHalfW, targetRectLocal.maxX, spread)
                leftPts.append(CGPoint(x: xL, y: y))
                rightPts.append(CGPoint(x: xR, y: y))
            }
            if let first = leftPts.first {
                trailPath.move(to: first)
                for pt in leftPts.dropFirst() { trailPath.addLine(to: pt) }
                for pt in rightPts.reversed() { trailPath.addLine(to: pt) }
                trailPath.closeSubpath()
                ctx.saveGState()
                ctx.addPath(trailPath)
                ctx.setFillColor(NSColor.controlAccentColor.withAlphaComponent(0.14 * trailStrength).cgColor)
                ctx.fillPath()
                ctx.restoreGState()
            }
        }

        // Draw horizontal warped slices from bottom (i=0) to top (i=slices-1)
        for i in 0..<slices {
            let u0 = CGFloat(i) / CGFloat(slices)
            let u1 = CGFloat(i + 1) / CGFloat(slices)
            let y0 = lerp(bottomY, topY, u0)
            let y1 = lerp(bottomY, topY, u1)
            let midY = (y0 + y1) * 0.5

            let dist = clamp01((trayAnchorLocal.y - midY) / totalSpan)
            // Smooth genie S-curve funnel narrowing straight into the tray icon
            let spread = clamp01(pow(dist, 0.75) * smoothstep(0.0, 0.85, p) + smoothstep(0.60, 1.0, p))

            let xL = lerp(trayAnchorLocal.x - nozzleHalfW, targetRectLocal.minX, spread)
            let xR = lerp(trayAnchorLocal.x + nozzleHalfW, targetRectLocal.maxX, spread)
            let sliceW = max(2, xR - xL)
            let sliceH = max(1.5, (y1 - y0) + 0.9)

            // CGImage origin is top-left, AppKit view origin is bottom-left
            let cropY = Int((1.0 - u1) * CGFloat(imgH))
            let cropH = max(1, Int(ceil(CGFloat(imgH) / CGFloat(slices))) + 1)
            let safeY = max(0, min(imgH - 1, cropY))
            let safeH = min(cropH, imgH - safeY)
            guard let sub = img.cropping(to: CGRect(x: 0, y: safeY, width: imgW, height: safeH)) else { continue }

            let alpha = clamp01(smoothstep(0.0, 0.22, p) * (0.35 + 0.65 * spread))
            ctx.saveGState()
            ctx.setAlpha(alpha)
            ctx.draw(sub, in: CGRect(x: xL, y: y0, width: sliceW, height: sliceH))
            ctx.restoreGState()
        }
    }
}

@MainActor
final class GenieAnimator {
    private var overlayWindow: NSWindow?
    private var canvasView: GenieCanvasView?
    private var timer: Timer?
    private(set) var isAnimating = false

    func animate(snapshot: CGImage,
                 targetFrame: NSRect,
                 trayAnchor: NSPoint,
                 opening: Bool,
                 duration: TimeInterval = 0.30,
                 completion: @escaping () -> Void) {
        cancel()
        isAnimating = true

        let minX = min(targetFrame.minX, trayAnchor.x - 24) - 8
        let maxX = max(targetFrame.maxX, trayAnchor.x + 24) + 8
        let minY = targetFrame.minY - 8
        let maxY = max(targetFrame.maxY, trayAnchor.y) + 4
        let overlayFrame = NSRect(x: minX, y: minY, width: maxX - minX, height: maxY - minY)

        let win = NSWindow(contentRect: overlayFrame,
                           styleMask: [.borderless],
                           backing: .buffered,
                           defer: false)
        win.isOpaque = false
        win.backgroundColor = .clear
        win.hasShadow = false
        win.ignoresMouseEvents = true
        win.level = .popUpMenu
        win.collectionBehavior = [.canJoinAllSpaces, .transient]

        let view = GenieCanvasView(frame: NSRect(origin: .zero, size: overlayFrame.size))
        view.snapshot = snapshot
        view.trayAnchorLocal = CGPoint(x: trayAnchor.x - overlayFrame.minX,
                                       y: trayAnchor.y - overlayFrame.minY)
        view.targetRectLocal = CGRect(x: targetFrame.minX - overlayFrame.minX,
                                      y: targetFrame.minY - overlayFrame.minY,
                                      width: targetFrame.width,
                                      height: targetFrame.height)
        view.progress = opening ? 0.0 : 1.0
        win.contentView = view
        win.orderFrontRegardless()

        overlayWindow = win
        canvasView = view

        let startTime = CACurrentMediaTime()
        timer = Timer.scheduledTimer(withTimeInterval: 1.0 / 60.0, repeats: true) { [weak self] _ in
            Task { @MainActor in
                guard let self else { return }
                let elapsed = CACurrentMediaTime() - startTime
                let raw = CGFloat(min(1.0, elapsed / max(0.05, duration)))
                let p = opening ? raw : (1.0 - raw)
                self.canvasView?.progress = p
                self.canvasView?.setNeedsDisplay(self.canvasView?.bounds ?? .zero)

                if raw >= 1.0 {
                    self.cancel()
                    completion()
                }
            }
        }
        if let timer { RunLoop.main.add(timer, forMode: .common) }
    }

    func cancel() {
        timer?.invalidate()
        timer = nil
        overlayWindow?.orderOut(nil)
        overlayWindow = nil
        canvasView = nil
        isAnimating = false
    }
}
