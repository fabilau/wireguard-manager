using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace WireguardManager.App;

/// <summary>
/// 38-slice cubic S-curve Genie ("Flaschengeist") funnel animation emerging from
/// or retracting directly into the System Tray icon coordinates.
/// Automatically supports top panels (Linux XFCE/GNOME, macOS) and bottom taskbars (Windows).
/// </summary>
public sealed class GenieAnimator
{
    private Window? _overlayWindow;
    private GenieCanvasControl? _canvas;
    private DispatcherTimer? _timer;

    public bool IsAnimating { get; private set; }

    public void Animate(
        RenderTargetBitmap snapshot,
        PixelRect targetRect,
        PixelPoint trayAnchor,
        bool trayAtTop,
        bool opening,
        double scaling,
        Action onCompleted)
    {
        Cancel();
        IsAnimating = true;

        double invScale = scaling > 0.1 ? 1.0 / scaling : 1.0;

        int padX = (int)Math.Ceiling(24 * scaling);
        int padY = (int)Math.Ceiling(10 * scaling);
        int minX = Math.Min(targetRect.X, trayAnchor.X - padX) - 8;
        int maxX = Math.Max(targetRect.Right, trayAnchor.X + padX) + 8;
        int minY = Math.Min(targetRect.Y, trayAnchor.Y) - padY;
        int maxY = Math.Max(targetRect.Bottom, trayAnchor.Y) + padY;

        int overlayW = Math.Max(64, maxX - minX);
        int overlayH = Math.Max(64, maxY - minY);

        var targetLocal = new Rect(
            (targetRect.X - minX) * invScale,
            (targetRect.Y - minY) * invScale,
            targetRect.Width * invScale,
            targetRect.Height * invScale);

        var anchorLocal = new Point(
            (trayAnchor.X - minX) * invScale,
            (trayAnchor.Y - minY) * invScale);

        var canvas = new GenieCanvasControl
        {
            Snapshot = snapshot,
            TargetRect = targetLocal,
            TrayAnchor = anchorLocal,
            TrayAtTop = trayAtTop,
            Progress = opening ? 0.0 : 1.0
        };

        var overlay = new Window
        {
            SystemDecorations = SystemDecorations.None,
            Background = Brushes.Transparent,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
            ShowInTaskbar = false,
            Topmost = true,
            CanResize = false,
            IsHitTestVisible = false,
            Focusable = false,
            Width = overlayW * invScale,
            Height = overlayH * invScale,
            Position = new PixelPoint(minX, minY),
            Content = canvas
        };

        _overlayWindow = overlay;
        _canvas = canvas;
        overlay.Show();

        const double durationSec = 0.28;
        var start = DateTime.UtcNow;

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) =>
        {
            double elapsed = (DateTime.UtcNow - start).TotalSeconds;
            double t = Math.Clamp(elapsed / durationSec, 0.0, 1.0);
            canvas.Progress = opening ? t : (1.0 - t);
            canvas.InvalidateVisual();

            if (t >= 1.0)
            {
                Cancel();
                onCompleted();
            }
        });
        _timer.Start();
    }

    public void Cancel()
    {
        _timer?.Stop();
        _timer = null;
        if (_overlayWindow is not null)
        {
            try { _overlayWindow.Close(); } catch { }
            _overlayWindow = null;
        }
        _canvas = null;
        IsAnimating = false;
    }

    private sealed class GenieCanvasControl : Control
    {
        public Bitmap? Snapshot { get; set; }
        public Rect TargetRect { get; set; }
        public Point TrayAnchor { get; set; }
        public bool TrayAtTop { get; set; }
        public double Progress { get; set; }

        private static double Clamp01(double x) => Math.Clamp(x, 0.0, 1.0);
        private static double Lerp(double a, double b, double t) => a + (b - a) * t;
        private static double Smoothstep(double e0, double e1, double x)
        {
            double t = Clamp01((x - e0) / Math.Max(0.0001, e1 - e0));
            return t * t * (3.0 - 2.0 * t);
        }
        private static double EaseOutCubic(double x)
        {
            double t = Clamp01(x);
            return 1.0 - Math.Pow(1.0 - t, 3.0);
        }

        public override void Render(DrawingContext ctx)
        {
            base.Render(ctx);
            if (Snapshot is null) return;

            double p = Clamp01(Progress);
            const int slices = 38;
            const double nozzleHalfW = 9.0;

            double imgW = Snapshot.PixelSize.Width;
            double imgH = Snapshot.PixelSize.Height;
            if (imgW <= 0 || imgH <= 0) return;

            // Near edge is the edge closest to the tray icon; far edge emerges first
            double nearTargetY = TrayAtTop ? TargetRect.Top : TargetRect.Bottom;
            double farTargetY = TrayAtTop ? TargetRect.Bottom : TargetRect.Top;

            double farY = Lerp(TrayAnchor.Y, farTargetY, EaseOutCubic(Math.Min(1.0, p * 1.28)));
            double nearY = Lerp(TrayAnchor.Y, nearTargetY, Smoothstep(0.20, 1.0, p));
            double totalSpan = Math.Max(1.0, Math.Abs(farTargetY - TrayAnchor.Y));

            // Glowing teal Genie funnel trail straight into the tray icon
            double trailStrength = Math.Sin(p * Math.PI);
            if (trailStrength > 0.03)
            {
                const int steps = 20;
                var leftPts = new List<Point>(steps + 1);
                var rightPts = new List<Point>(steps + 1);
                for (int s = 0; s <= steps; s++)
                {
                    double u = (double)s / steps;
                    double y = Lerp(farY, TrayAnchor.Y, u);
                    double dist = Clamp01(Math.Abs(y - TrayAnchor.Y) / totalSpan);
                    double spread = Clamp01(Math.Pow(dist, 0.72) * Smoothstep(0.0, 0.82, p) + Smoothstep(0.62, 1.0, p));
                    double xL = Lerp(TrayAnchor.X - nozzleHalfW, TargetRect.Left, spread);
                    double xR = Lerp(TrayAnchor.X + nozzleHalfW, TargetRect.Right, spread);
                    leftPts.Add(new Point(xL, y));
                    rightPts.Add(new Point(xR, y));
                }

                var geo = new StreamGeometry();
                using (var gc = geo.Open())
                {
                    gc.BeginFigure(leftPts[0], isFilled: true);
                    for (int k = 1; k < leftPts.Count; k++) gc.LineTo(leftPts[k]);
                    for (int k = rightPts.Count - 1; k >= 0; k--) gc.LineTo(rightPts[k]);
                    gc.EndFigure(isClosed: true);
                }

                var glowBrush = new SolidColorBrush(Color.FromArgb((byte)(trailStrength * 48), 13, 148, 136));
                ctx.DrawGeometry(glowBrush, null, geo);
            }

            // Draw 38 horizontal warped slices from top (u=0) to bottom (u=1) of the image
            double topEdgeY = TrayAtTop ? nearY : farY;
            double bottomEdgeY = TrayAtTop ? farY : nearY;

            for (int i = 0; i < slices; i++)
            {
                double u0 = (double)i / slices;
                double u1 = (double)(i + 1) / slices;

                double y0 = Lerp(topEdgeY, bottomEdgeY, u0);
                double y1 = Lerp(topEdgeY, bottomEdgeY, u1);
                double midY = (y0 + y1) * 0.5;

                double dist = Clamp01(Math.Abs(midY - TrayAnchor.Y) / totalSpan);
                double spread = Clamp01(Math.Pow(dist, 0.75) * Smoothstep(0.0, 0.85, p) + Smoothstep(0.60, 1.0, p));

                double xL = Lerp(TrayAnchor.X - nozzleHalfW, TargetRect.Left, spread);
                double xR = Lerp(TrayAnchor.X + nozzleHalfW, TargetRect.Right, spread);
                double sliceW = Math.Max(2.0, xR - xL);
                double sliceH = Math.Max(1.5, Math.Abs(y1 - y0) + 0.9);
                double destY = Math.Min(y0, y1);

                double srcY = u0 * imgH;
                double srcH = Math.Max(1.0, (u1 - u0) * imgH);
                var srcRect = new Rect(0, srcY, imgW, Math.Min(srcH, imgH - srcY));
                var dstRect = new Rect(xL, destY, sliceW, sliceH);

                double alpha = Clamp01(Smoothstep(0.0, 0.22, p) * (0.35 + 0.65 * spread));
                using (ctx.PushOpacity(alpha))
                {
                    ctx.DrawImage(Snapshot, srcRect, dstRect);
                }
            }
        }
    }
}
