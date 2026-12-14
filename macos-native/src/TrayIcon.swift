import AppKit

// Menu bar shield icon (template image adapting to light/dark menu bars).
enum TrayIcon {
    static func image(activeCount: Int = 0) -> NSImage {
        let size = NSSize(width: 20, height: 18)
        let img = NSImage(size: size, flipped: false) { rect in
            let ctx = NSGraphicsContext.current!.cgContext
            ctx.setAllowsAntialiasing(true)
            ctx.setStrokeColor(NSColor.black.cgColor)
            ctx.setFillColor(NSColor.black.cgColor)

            let w: CGFloat = 18
            let h = rect.height
            let path = CGMutablePath()
            let topY = h * 0.94
            let midX = w * 0.5
            path.move(to: CGPoint(x: midX, y: topY))
            path.addLine(to: CGPoint(x: w * 0.88, y: h * 0.74))
            path.addLine(to: CGPoint(x: w * 0.88, y: h * 0.46))
            path.addQuadCurve(to: CGPoint(x: midX, y: h * 0.06),
                              control: CGPoint(x: w * 0.88, y: h * 0.20))
            path.addQuadCurve(to: CGPoint(x: w * 0.12, y: h * 0.46),
                              control: CGPoint(x: w * 0.12, y: h * 0.20))
            path.addLine(to: CGPoint(x: w * 0.12, y: h * 0.74))
            path.closeSubpath()

            if activeCount > 0 {
                // Solid active inner shield accent
                ctx.saveGState()
                ctx.addPath(path)
                ctx.setAlpha(0.28)
                ctx.fillPath()
                ctx.restoreGState()
            }

            ctx.addPath(path)
            ctx.setLineWidth(1.6)
            ctx.strokePath()

            ctx.setLineWidth(1.35)
            let barY0 = h * 0.39, barY1 = h * 0.67
            for fx in [0.36, 0.5, 0.64] {
                let x = w * fx
                ctx.move(to: CGPoint(x: x, y: barY0))
                ctx.addLine(to: CGPoint(x: x, y: barY1))
            }
            ctx.strokePath()

            if activeCount > 0 {
                // Small active dot at bottom-right
                let dotRect = CGRect(x: 14.5, y: 1.5, width: 4.5, height: 4.5)
                ctx.fillEllipse(in: dotRect)
            }
            return true
        }
        img.isTemplate = true
        return img
    }

    static func statusImage(active: Bool) -> NSImage {
        let size = NSSize(width: 10, height: 10)
        return NSImage(size: size, flipped: false) { rect in
            let color = active ? NSColor.systemGreen : NSColor.systemGray
            color.setFill()
            NSBezierPath(ovalIn: rect.insetBy(dx: 1, dy: 1)).fill()
            return true
        }
    }
}
