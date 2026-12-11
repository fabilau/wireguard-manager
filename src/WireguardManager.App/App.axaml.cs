using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using WireguardManager.Core;

namespace WireguardManager.App;

public sealed class App : Application
{
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private TunnelEngine? _engine;
    private TrayIcon? _trayIcon;
    private WindowIcon? _trayIdleIcon;
    private WindowIcon? _trayActiveIcon;
    private MainWindow? _currentWindow;
    private readonly GenieAnimator _genie = new();
    private DispatcherTimer? _pollTimer;
    private DispatcherTimer? _autoHideTimer;

    private bool _isUndocked;
    private bool _isQuitting;
    private bool _suppressDeactivate;
    private DateTime _lastShowUtc = DateTime.MinValue;
    private string? _lastSelectedTunnel;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            _engine = new TunnelEngine(demoMode: Program.StartDemoMode ? true : null);
            _engine.StateChanged += () => Dispatcher.UIThread.Post(OnEngineChanged);

            SetupTrayIcon();

            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _pollTimer.Tick += async (_, _) =>
            {
                if (_engine is not null)
                    await _engine.PollStatusAsync();
            };
            _pollTimer.Start();

            if (Program.StartUndocked)
            {
                UndockToWindow(null);
            }
            else if (Program.StartInTray)
            {
                _isUndocked = false;
                // Stay silently in the System Tray (ideal for OS Autostart)
            }
            else
            {
                DockToTray(openImmediately: true, selectedTunnel: null, animate: false);
            }

            _ = Task.Run(async () =>
            {
                await _engine.InitializeAsync(autoUnlock: true);
            });
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void SetupTrayIcon()
    {
        var ext = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "ico" : "png";
        _trayIdleIcon = LoadAssetIcon($"avares://WireguardManager/Assets/tray-idle.{ext}");
        _trayActiveIcon = LoadAssetIcon($"avares://WireguardManager/Assets/tray-active.{ext}");

        _trayIcon = new TrayIcon
        {
            Icon = _trayIdleIcon,
            ToolTipText = "WireGuard Manager",
            IsVisible = true
        };
        _trayIcon.Clicked += (_, _) => Dispatcher.UIThread.Post(OnTrayClicked);

        RebuildTrayMenu();

        var icons = new TrayIcons { _trayIcon };
        TrayIcon.SetIcons(this, icons);
    }

    private static WindowIcon? LoadAssetIcon(string uri)
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri(uri));
            return new WindowIcon(stream);
        }
        catch
        {
            return null;
        }
    }

    private void OnEngineChanged()
    {
        if (_engine is null || _trayIcon is null) return;
        int active = _engine.ActiveCount;
        _trayIcon.Icon = active > 0 ? (_trayActiveIcon ?? _trayIdleIcon) : _trayIdleIcon;
        _trayIcon.ToolTipText = active > 0
            ? $"WireGuard Manager – {active} Tunnel aktiv"
            : "WireGuard Manager – Kein Tunnel aktiv";
        RebuildTrayMenu();
    }

    public void RebuildTrayMenu()
    {
        if (_trayIcon is null || _engine is null) return;

        var menu = new NativeMenu();
        var tunnels = _engine.Tunnels;
        int active = _engine.ActiveCount;

        menu.Items.Add(new NativeMenuItem($"{active} von {tunnels.Count} Tunnel(n) aktiv")
        {
            IsEnabled = false
        });
        menu.Items.Add(new NativeMenuItemSeparator());

        if (tunnels.Count == 0)
        {
            menu.Items.Add(new NativeMenuItem("Keine Configs gefunden") { IsEnabled = false });
        }
        else
        {
            foreach (var t in tunnels)
            {
                var captured = t;
                bool running = captured.Status == TunnelStatus.Running;
                var item = new NativeMenuItem($"{(running ? "● " : "○ ")}{_engine.DisplayName(captured.Name)}");
                item.Click += async (_, _) =>
                {
                    if (running) await _engine.StopAsync(captured.Name);
                    else await _engine.StartAsync(captured.Name);
                };
                menu.Items.Add(item);
            }
        }

        menu.Items.Add(new NativeMenuItemSeparator());

        var showMini = new NativeMenuItem(_currentWindow is { IsVisible: true } && !_isUndocked
            ? "Mini-Fenster schließen"
            : "Mini-Fenster anzeigen");
        showMini.Click += (_, _) => OnTrayClicked();
        menu.Items.Add(showMini);

        var dockToggle = new NativeMenuItem(_isUndocked ? "Ins Tray andocken" : "Als Fenster abdocken");
        dockToggle.Click += (_, _) =>
        {
            if (_isUndocked) DockToTray(openImmediately: true, selectedTunnel: _currentWindow?.SelectedTunnelName ?? _lastSelectedTunnel);
            else UndockToWindow(_currentWindow?.SelectedTunnelName ?? _lastSelectedTunnel);
        };
        menu.Items.Add(dockToggle);

        var autostartItem = new NativeMenuItem("Autostart beim Anmelden")
        {
            ToggleType = NativeMenuItemToggleType.CheckBox,
            IsChecked = _engine.AutostartEnabled
        };
        autostartItem.Click += (_, _) =>
        {
            _engine.SetAutostart(!_engine.AutostartEnabled);
            RebuildTrayMenu();
        };
        menu.Items.Add(autostartItem);

        var reloadItem = new NativeMenuItem("Verzeichnis neu laden");
        reloadItem.Click += async (_, _) =>
        {
            await _engine.ReloadAsync();
            await _engine.PollStatusAsync();
        };
        menu.Items.Add(reloadItem);

        menu.Items.Add(new NativeMenuItemSeparator());

        var quitItem = new NativeMenuItem("Beenden");
        quitItem.Click += (_, _) => QuitApplication();
        menu.Items.Add(quitItem);

        _trayIcon.Menu = menu;
    }

    private void OnTrayClicked()
    {
        if (_genie.IsAnimating) return;

        if (_isUndocked && _currentWindow is not null)
        {
            if (!_currentWindow.IsVisible)
                _currentWindow.Show();
            _currentWindow.WindowState = WindowState.Normal;
            _currentWindow.Activate();
            return;
        }

        if (_currentWindow is { IsVisible: true })
        {
            HideMiniWithGenie();
        }
        else
        {
            ShowMiniWithGenie();
        }
    }

    public void UndockToWindow(string? selectedTunnel)
    {
        if (_engine is null) return;
        _autoHideTimer?.Stop();
        _genie.Cancel();
        _lastSelectedTunnel = selectedTunnel ?? _currentWindow?.SelectedTunnelName ?? _lastSelectedTunnel;
        CloseCurrentWindowSilently();

        _isUndocked = true;
        var win = new MainWindow(_engine, this, compact: false, initialSelection: _lastSelectedTunnel);
        win.Closing += (_, e) =>
        {
            if (!_isQuitting)
            {
                // Closing undocked window keeps app alive in the tray
                e.Cancel = true;
                _lastSelectedTunnel = win.SelectedTunnelName;
                win.Hide();
            }
        };
        _currentWindow = win;
        if (_desktop is not null) _desktop.MainWindow = win;
        win.Show();
        win.Activate();
        RebuildTrayMenu();
    }

    public void DockToTray(bool openImmediately, string? selectedTunnel = null, bool animate = true)
    {
        if (_engine is null) return;
        _autoHideTimer?.Stop();
        _genie.Cancel();
        _lastSelectedTunnel = selectedTunnel ?? _currentWindow?.SelectedTunnelName ?? _lastSelectedTunnel;
        CloseCurrentWindowSilently();

        _isUndocked = false;
        if (openImmediately)
        {
            if (animate) ShowMiniWithGenie();
            else ShowMiniImmediate();
        }
        RebuildTrayMenu();
    }

    private MainWindow EnsureMiniWindow()
    {
        if (_currentWindow is not null && !_isUndocked)
            return _currentWindow;

        var win = new MainWindow(_engine!, this, compact: true, initialSelection: _lastSelectedTunnel);
        win.Deactivated += (_, _) => OnMiniWindowDeactivated();
        _currentWindow = win;
        if (_desktop is not null) _desktop.MainWindow = win;
        return win;
    }

    private (PixelRect TargetRect, PixelPoint TrayAnchor, bool TrayAtTop, double Scaling) ComputeTrayPlacement(Window win)
    {
        var screen = win.Screens.Primary ?? win.Screens.All.FirstOrDefault();
        double scaling = screen?.Scaling ?? 1.0;
        var work = screen?.WorkingArea ?? new PixelRect(0, 0, 1280, 720);
        var bounds = screen?.Bounds ?? work;

        int winW = (int)Math.Round(win.Width * scaling);
        int winH = (int)Math.Round(win.Height * scaling);
        int margin = (int)Math.Round(10 * scaling);

        // Windows taskbar is usually at the bottom; Linux/macOS top panels are usually at the top
        bool trayAtTop = !RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            int topInset = work.Y - bounds.Y;
            int bottomInset = bounds.Bottom - work.Bottom;
            if (bottomInset > topInset && bottomInset > 20)
                trayAtTop = false;
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            int topInset = work.Y - bounds.Y;
            int bottomInset = bounds.Bottom - work.Bottom;
            if (topInset > bottomInset && topInset > 20)
                trayAtTop = true;
        }

        int targetX = Math.Max(work.X + margin, work.Right - winW - margin);
        int targetY = trayAtTop
            ? work.Y + margin
            : Math.Max(work.Y + margin, work.Bottom - winH - margin);

        int anchorX = Math.Clamp(work.Right - (int)Math.Round(72 * scaling), targetX + 40, targetX + winW - 20);
        int anchorY = trayAtTop
            ? Math.Max(bounds.Y + 4, work.Y - (int)Math.Round(6 * scaling))
            : Math.Min(bounds.Bottom - 4, work.Bottom + (int)Math.Round(6 * scaling));

        return (new PixelRect(targetX, targetY, winW, winH), new PixelPoint(anchorX, anchorY), trayAtTop, scaling);
    }

    private void ShowMiniImmediate()
    {
        var win = EnsureMiniWindow();
        var (targetRect, _, _, _) = ComputeTrayPlacement(win);
        win.Position = new PixelPoint(targetRect.X, targetRect.Y);
        _suppressDeactivate = true;
        _lastShowUtc = DateTime.UtcNow;
        win.Show();
        win.Activate();
        DispatcherTimer.RunOnce(() => _suppressDeactivate = false, TimeSpan.FromMilliseconds(350));
        RebuildTrayMenu();
    }

    private void ShowMiniWithGenie()
    {
        var win = EnsureMiniWindow();
        var (targetRect, trayAnchor, trayAtTop, scaling) = ComputeTrayPlacement(win);
        win.Position = new PixelPoint(targetRect.X, targetRect.Y);

        var snapshot = CaptureWindowSnapshot(win, scaling);
        if (snapshot is null)
        {
            ShowMiniImmediate();
            return;
        }

        _suppressDeactivate = true;
        _genie.Animate(snapshot, targetRect, trayAnchor, trayAtTop, opening: true, scaling, () =>
        {
            win.Position = new PixelPoint(targetRect.X, targetRect.Y);
            _lastShowUtc = DateTime.UtcNow;
            win.Show();
            win.Activate();
            DispatcherTimer.RunOnce(() => _suppressDeactivate = false, TimeSpan.FromMilliseconds(350));
            RebuildTrayMenu();
        });
    }

    private void HideMiniWithGenie()
    {
        if (_currentWindow is null || _isUndocked || !_currentWindow.IsVisible)
            return;

        var win = _currentWindow;
        _lastSelectedTunnel = win.SelectedTunnelName;
        var (targetRect, trayAnchor, trayAtTop, scaling) = ComputeTrayPlacement(win);
        targetRect = new PixelRect(win.Position.X, win.Position.Y, targetRect.Width, targetRect.Height);

        var snapshot = CaptureWindowSnapshot(win, scaling);
        win.Hide();

        if (snapshot is not null)
        {
            _genie.Animate(snapshot, targetRect, trayAnchor, trayAtTop, opening: false, scaling, () =>
            {
                RebuildTrayMenu();
            });
        }
        else
        {
            RebuildTrayMenu();
        }
    }

    private void OnMiniWindowDeactivated()
    {
        if (_isUndocked || _suppressDeactivate || _genie.IsAnimating) return;
        if (_currentWindow is null || !_currentWindow.IsVisible || _currentWindow.HasOpenModal) return;
        if ((DateTime.UtcNow - _lastShowUtc).TotalMilliseconds < 350) return;

        _autoHideTimer?.Stop();
        _autoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        _autoHideTimer.Tick += (_, _) =>
        {
            _autoHideTimer?.Stop();
            if (_currentWindow is null || _isUndocked || _currentWindow.HasOpenModal || _currentWindow.IsActive)
                return;
            HideMiniWithGenie();
        };
        _autoHideTimer.Start();
    }

    private static RenderTargetBitmap? CaptureWindowSnapshot(Window win, double scaling)
    {
        try
        {
            int pxW = Math.Max(1, (int)Math.Round(win.Width * scaling));
            int pxH = Math.Max(1, (int)Math.Round(win.Height * scaling));
            win.Measure(new Size(win.Width, win.Height));
            win.Arrange(new Rect(0, 0, win.Width, win.Height));
            var rtb = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(96 * scaling, 96 * scaling));
            rtb.Render(win);
            return rtb;
        }
        catch
        {
            return null;
        }
    }

    private void CloseCurrentWindowSilently()
    {
        if (_currentWindow is null) return;
        var old = _currentWindow;
        _currentWindow = null;
        bool prevQuit = _isQuitting;
        _isQuitting = true;
        try { old.Close(); } catch { }
        _isQuitting = prevQuit;
    }

    private void QuitApplication()
    {
        _isQuitting = true;
        _pollTimer?.Stop();
        _autoHideTimer?.Stop();
        _genie.Cancel();
        if (_trayIcon is not null)
            _trayIcon.IsVisible = false;
        CloseCurrentWindowSilently();
        _desktop?.Shutdown(0);
    }
}
