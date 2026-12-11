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
    private NativeMenu? _trayMenu;
    private MacOsStatusItem? _macStatusItem;
    private WindowIcon? _trayIdleIcon;
    private WindowIcon? _trayActiveIcon;
    private string? _lastTrayMenuSignature;
    private int _lastTrayActiveCount = -1;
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
            desktop.ShutdownRequested += (_, _) => _isQuitting = true;

            _engine = new TunnelEngine(demoMode: Program.StartDemoMode ? true : null);
            _engine.StateChanged += () => Dispatcher.UIThread.Post(OnEngineChanged);

            SetupTrayIcon();

            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _pollTimer.Tick += async (_, _) =>
            {
                try
                {
                    if (_engine is not null)
                        await _engine.PollStatusAsync();
                }
                catch (Exception ex)
                {
                    Program.WriteCrashLog("PollTimer.Tick", ex);
                }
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
                try
                {
                    await _engine.InitializeAsync(autoUnlock: true);
                }
                catch (Exception ex)
                {
                    Program.WriteCrashLog("Engine.InitializeAsync", ex);
                }
            });
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void SetupTrayIcon()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            var idleBytes = LoadAssetBytes("avares://WireguardManager/Assets/tray-idle.png");
            var activeBytes = LoadAssetBytes("avares://WireguardManager/Assets/tray-active.png");
            _macStatusItem = MacOsStatusItem.TryCreate(
                idleBytes,
                activeBytes,
                "WireGuard Manager",
                OnTrayClicked,
                BuildMacTrayMenuEntries);
            if (_macStatusItem is not null)
                return;
        }

        var ext = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "ico" : "png";
        _trayIdleIcon = LoadAssetIcon($"avares://WireguardManager/Assets/tray-idle.{ext}");
        _trayActiveIcon = LoadAssetIcon($"avares://WireguardManager/Assets/tray-active.{ext}");

        // Keep ONE persistent NativeMenu instance bound to TrayIcon.Menu for the entire app lifetime
        // (never reassign TrayIcon.Menu = new NativeMenu(), which throws ArgumentException in Avalonia.Native).
        _trayMenu = new NativeMenu();
        _trayIcon = new TrayIcon
        {
            Icon = _trayIdleIcon,
            ToolTipText = "WireGuard Manager",
            IsVisible = true,
            Menu = _trayMenu
        };
        _trayIcon.Clicked += (_, _) => Dispatcher.UIThread.Post(OnTrayClicked);

        RebuildTrayMenu();

        var icons = new TrayIcons { _trayIcon };
        TrayIcon.SetIcons(this, icons);
    }

    private static byte[]? LoadAssetBytes(string uri)
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri(uri));
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private IReadOnlyList<MacOsStatusItem.MenuEntry> BuildMacTrayMenuEntries()
    {
        var list = new List<MacOsStatusItem.MenuEntry>();
        if (_engine is null) return list;

        var tunnels = _engine.Tunnels;
        int active = _engine.ActiveCount;
        bool miniVisible = _currentWindow is { IsVisible: true } && !_isUndocked;

        list.Add(new($"{active} von {tunnels.Count} Tunnel(n) aktiv", null, IsEnabled: false));
        list.Add(new("", null, IsSeparator: true));

        if (tunnels.Count == 0)
        {
            list.Add(new("Keine Configs gefunden", null, IsEnabled: false));
        }
        else
        {
            foreach (var t in tunnels)
            {
                var captured = t;
                bool running = captured.Status == TunnelStatus.Running;
                list.Add(new($"{(running ? "● " : "○ ")}{_engine.DisplayName(captured.Name)}", () =>
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            if (running) await _engine.StopAsync(captured.Name);
                            else await _engine.StartAsync(captured.Name);
                        }
                        catch (Exception ex) { Program.WriteCrashLog("MacTrayMenu.Toggle", ex); }
                    });
                }));
            }
        }

        list.Add(new("", null, IsSeparator: true));
        list.Add(new(miniVisible ? "Mini-Fenster schließen" : "Mini-Fenster anzeigen", OnTrayClicked));
        list.Add(new(_isUndocked ? "Ins Tray andocken" : "Als Fenster abdocken", () =>
        {
            if (_isUndocked) DockToTray(openImmediately: true, selectedTunnel: _currentWindow?.SelectedTunnelName ?? _lastSelectedTunnel);
            else UndockToWindow(_currentWindow?.SelectedTunnelName ?? _lastSelectedTunnel);
        }));
        list.Add(new("Autostart beim Anmelden", () => _engine.SetAutostart(!_engine.AutostartEnabled), IsChecked: _engine.AutostartEnabled));
        list.Add(new("Verzeichnis neu laden", () =>
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _engine.ReloadAsync();
                    await _engine.PollStatusAsync();
                }
                catch (Exception ex) { Program.WriteCrashLog("MacTrayMenu.Reload", ex); }
            });
        }));
        list.Add(new("", null, IsSeparator: true));
        list.Add(new("Beenden", QuitApplication));
        return list;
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
        if (_engine is null) return;
        int active = _engine.ActiveCount;
        if (active != _lastTrayActiveCount)
        {
            _lastTrayActiveCount = active;
            var tooltip = active > 0
                ? $"WireGuard Manager – {active} Tunnel aktiv"
                : "WireGuard Manager – Kein Tunnel aktiv";
            _macStatusItem?.SetActive(active > 0, tooltip);
            if (_trayIcon is not null)
            {
                _trayIcon.Icon = active > 0 ? (_trayActiveIcon ?? _trayIdleIcon) : _trayIdleIcon;
                _trayIcon.ToolTipText = tooltip;
            }
        }
        RebuildTrayMenu();
    }

    public void RebuildTrayMenu()
    {
        if (_trayIcon is null || _trayMenu is null || _engine is null) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(RebuildTrayMenu);
            return;
        }

        var tunnels = _engine.Tunnels;
        int active = _engine.ActiveCount;
        bool miniVisible = _currentWindow is { IsVisible: true } && !_isUndocked;
        bool autostart = _engine.AutostartEnabled;

        var signature = BuildTrayMenuSignature(tunnels, active, miniVisible, _isUndocked, autostart);
        if (string.Equals(signature, _lastTrayMenuSignature, StringComparison.Ordinal) && _trayMenu.Items.Count > 0)
            return;
        _lastTrayMenuSignature = signature;

        // Mutate the single persistent NativeMenu instance in-place instead of reassigning _trayIcon.Menu.
        _trayMenu.Items.Clear();

        _trayMenu.Items.Add(new NativeMenuItem($"{active} von {tunnels.Count} Tunnel(n) aktiv")
        {
            IsEnabled = false
        });
        _trayMenu.Items.Add(new NativeMenuItemSeparator());

        if (tunnels.Count == 0)
        {
            _trayMenu.Items.Add(new NativeMenuItem("Keine Configs gefunden") { IsEnabled = false });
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
                    try
                    {
                        if (running) await _engine.StopAsync(captured.Name);
                        else await _engine.StartAsync(captured.Name);
                    }
                    catch (Exception ex)
                    {
                        Program.WriteCrashLog("TrayMenu.ToggleTunnel", ex);
                    }
                };
                _trayMenu.Items.Add(item);
            }
        }

        _trayMenu.Items.Add(new NativeMenuItemSeparator());

        var showMini = new NativeMenuItem(miniVisible
            ? "Mini-Fenster schließen"
            : "Mini-Fenster anzeigen");
        showMini.Click += (_, _) => OnTrayClicked();
        _trayMenu.Items.Add(showMini);

        var dockToggle = new NativeMenuItem(_isUndocked ? "Ins Tray andocken" : "Als Fenster abdocken");
        dockToggle.Click += (_, _) =>
        {
            if (_isUndocked) DockToTray(openImmediately: true, selectedTunnel: _currentWindow?.SelectedTunnelName ?? _lastSelectedTunnel);
            else UndockToWindow(_currentWindow?.SelectedTunnelName ?? _lastSelectedTunnel);
        };
        _trayMenu.Items.Add(dockToggle);

        var autostartItem = new NativeMenuItem("Autostart beim Anmelden")
        {
            ToggleType = NativeMenuItemToggleType.CheckBox,
            IsChecked = autostart
        };
        autostartItem.Click += (_, _) =>
        {
            _engine.SetAutostart(!_engine.AutostartEnabled);
            RebuildTrayMenu();
        };
        _trayMenu.Items.Add(autostartItem);

        var reloadItem = new NativeMenuItem("Verzeichnis neu laden");
        reloadItem.Click += async (_, _) =>
        {
            try
            {
                await _engine.ReloadAsync();
                await _engine.PollStatusAsync();
            }
            catch (Exception ex)
            {
                Program.WriteCrashLog("TrayMenu.Reload", ex);
            }
        };
        _trayMenu.Items.Add(reloadItem);

        _trayMenu.Items.Add(new NativeMenuItemSeparator());

        var quitItem = new NativeMenuItem("Beenden");
        quitItem.Click += (_, _) => QuitApplication();
        _trayMenu.Items.Add(quitItem);
    }

    private string BuildTrayMenuSignature(
        IReadOnlyList<TunnelInfo> tunnels,
        int active,
        bool miniVisible,
        bool isUndocked,
        bool autostart)
    {
        var sb = new System.Text.StringBuilder(128);
        sb.Append(active).Append('|').Append(tunnels.Count).Append('|')
          .Append(miniVisible ? '1' : '0').Append('|')
          .Append(isUndocked ? '1' : '0').Append('|')
          .Append(autostart ? '1' : '0');
        foreach (var t in tunnels)
        {
            sb.Append(';').Append(t.Name).Append('=')
              .Append(_engine?.DisplayName(t.Name)).Append(':')
              .Append((int)t.Status);
        }
        return sb.ToString();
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
        MacOsStatusItem.ActivateApplication();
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

        var realAnchor = _macStatusItem?.TryGetAnchorPixelPoint(scaling);
        if (realAnchor is { } macPt && macPt.X > 0)
        {
            anchorX = macPt.X;
            anchorY = Math.Max(bounds.Y + 4, macPt.Y);
            // Position mini window cleanly under the real macOS status bar icon (clamped to working area)
            int maxX = Math.Max(work.X + margin, work.Right - winW - margin);
            targetX = Math.Clamp(anchorX - winW / 2, work.X + margin, maxX);
        }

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
        MacOsStatusItem.ActivateApplication();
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
            MacOsStatusItem.ActivateApplication();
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

    public void QuitApplication()
    {
        _isQuitting = true;
        _pollTimer?.Stop();
        _autoHideTimer?.Stop();
        _genie.Cancel();
        _macStatusItem?.Dispose();
        _macStatusItem = null;
        if (_trayIcon is not null)
            _trayIcon.IsVisible = false;
        CloseCurrentWindowSilently();
        _desktop?.Shutdown(0);
    }
}
