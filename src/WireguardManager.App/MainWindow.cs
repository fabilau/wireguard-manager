using Avalonia.Automation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using WireguardManager.App.Dialogs;
using WireguardManager.Core;

namespace WireguardManager.App;

public sealed class MainWindow : Window
{
    private readonly TunnelEngine _engine;
    private readonly App _appController;
    private readonly bool _compact;

    private string? _selectedTunnel;
    private int _openModalCount;
    private DispatcherTimer? _toastTimer;
    private string? _lastToast;

    // UI references updated on state change
    private readonly Border _activeBadge = new();
    private readonly TextBlock _activeBadgeText = new();
    private readonly ContentControl _privilegeHost = new();
    private readonly Button _autostartBtn = new();
    private readonly Ellipse _autostartDot = new();
    private readonly TextBlock _autostartLabel = new();
    private readonly StackPanel _sidebarList = new() { Spacing = 4 };
    private readonly ContentControl _detailHost = new();
    private readonly Border _toastOverlay = new();
    private readonly TextBlock _toastText = new();
    private readonly Border _outerChrome;

    public bool HasOpenModal => _openModalCount > 0;
    public string? SelectedTunnelName => _selectedTunnel;

    public MainWindow(TunnelEngine engine, App appController, bool compact, string? initialSelection = null)
    {
        _engine = engine;
        _appController = appController;
        _compact = compact;
        _selectedTunnel = initialSelection;

        Title = "WireGuard Manager";
        Icon = LoadWindowIcon();

        if (compact)
        {
            Width = 760;
            Height = 490;
            CanResize = false;
            SystemDecorations = SystemDecorations.None;
            ShowInTaskbar = false;
            Topmost = true;
            Background = Brushes.Transparent;
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        }
        else
        {
            Width = 940;
            Height = 610;
            MinWidth = 740;
            MinHeight = 480;
            CanResize = true;
            SystemDecorations = SystemDecorations.Full;
            ShowInTaskbar = true;
            Topmost = false;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(Color.Parse("#F8FAFC"));
        }

        _outerChrome = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#F8FAFC")),
            BorderBrush = new SolidColorBrush(Color.Parse(compact ? "#CBD5E1" : "#E2E8F0")),
            BorderThickness = new Thickness(compact ? 1 : 0),
            CornerRadius = new CornerRadius(compact ? 12 : 0),
            ClipToBounds = true,
            Margin = new Thickness(compact ? 4 : 0),
            BoxShadow = compact
                ? new BoxShadows(new BoxShadow
                {
                    OffsetX = 0,
                    OffsetY = 8,
                    Blur = 20,
                    Spread = 0,
                    Color = Color.FromArgb(65, 15, 23, 42)
                })
                : default
        };

        var overlayRoot = new Grid();
        var mainDock = new DockPanel();

        // Top Header Bar
        var header = BuildHeaderBar();
        DockPanel.SetDock(header, Dock.Top);
        mainDock.Children.Add(header);

        // Main Split View (Sidebar + Detail)
        var splitGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions($"{(compact ? 240 : 275)},1,*")
        };

        var sidebarBorder = new Border
        {
            Background = Brushes.White,
            Child = new ScrollViewer
            {
                Content = _sidebarList,
                Padding = new Thickness(8)
            }
        };

        var verticalDivider = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#E2E8F0"))
        };

        _detailHost.HorizontalAlignment = HorizontalAlignment.Stretch;
        _detailHost.VerticalAlignment = VerticalAlignment.Stretch;

        Grid.SetColumn(sidebarBorder, 0);
        Grid.SetColumn(verticalDivider, 1);
        Grid.SetColumn(_detailHost, 2);
        splitGrid.Children.Add(sidebarBorder);
        splitGrid.Children.Add(verticalDivider);
        splitGrid.Children.Add(_detailHost);
        mainDock.Children.Add(splitGrid);

        overlayRoot.Children.Add(mainDock);

        // Bottom Toast Pill
        _toastText.FontSize = 12.5;
        _toastText.Foreground = Brushes.White;
        _toastText.TextWrapping = TextWrapping.Wrap;
        _toastOverlay.Background = new SolidColorBrush(Color.FromArgb(230, 15, 23, 42));
        _toastOverlay.CornerRadius = new CornerRadius(8);
        _toastOverlay.Padding = new Thickness(14, 8);
        _toastOverlay.Margin = new Thickness(16, 0, 16, 14);
        _toastOverlay.HorizontalAlignment = HorizontalAlignment.Center;
        _toastOverlay.VerticalAlignment = VerticalAlignment.Bottom;
        _toastOverlay.IsVisible = false;
        _toastOverlay.IsHitTestVisible = false;
        _toastOverlay.Child = _toastText;
        overlayRoot.Children.Add(_toastOverlay);

        _outerChrome.Child = overlayRoot;
        Content = _outerChrome;

        _engine.StateChanged += OnEngineStateChanged;
        Closed += (_, _) =>
        {
            _engine.StateChanged -= OnEngineStateChanged;
            _toastTimer?.Stop();
        };

        RefreshUi();
    }

    private static WindowIcon? LoadWindowIcon()
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://WireguardManager/Assets/app-icon-64.png"));
            return new WindowIcon(stream);
        }
        catch
        {
            return null;
        }
    }

    private static Bitmap? LoadBitmapAsset(string uri)
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri(uri));
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    private Control BuildHeaderBar()
    {
        var bar = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.Parse("#E2E8F0")),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, _compact ? 8 : 10)
        };

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto")
        };

        // Left: App Icon + Title + Active Count Pill
        var leftStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };

        var iconBmp = LoadBitmapAsset("avares://WireguardManager/Assets/app-icon-32.png");
        if (iconBmp is not null)
        {
            leftStack.Children.Add(new Image
            {
                Source = iconBmp,
                Width = _compact ? 20 : 24,
                Height = _compact ? 20 : 24,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        leftStack.Children.Add(new TextBlock
        {
            Text = "WireGuard Manager",
            FontSize = _compact ? 14 : 16,
            FontWeight = FontWeight.Bold,
            Foreground = new SolidColorBrush(Color.Parse("#0F172A")),
            VerticalAlignment = VerticalAlignment.Center
        });

        _activeBadgeText.FontSize = 11.5;
        _activeBadgeText.FontWeight = FontWeight.SemiBold;
        _activeBadge.CornerRadius = new CornerRadius(10);
        _activeBadge.Padding = new Thickness(8, 2);
        _activeBadge.VerticalAlignment = VerticalAlignment.Center;
        _activeBadge.Child = _activeBadgeText;
        leftStack.Children.Add(_activeBadge);

        // Right: Privilege Pill + Autostart Toggle + Icon buttons + Undock/Dock
        var rightStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        _privilegeHost.VerticalAlignment = VerticalAlignment.Center;
        rightStack.Children.Add(_privilegeHost);

        // Autostart Pill Toggle
        _autostartDot.Width = 7;
        _autostartDot.Height = 7;
        _autostartDot.VerticalAlignment = VerticalAlignment.Center;
        _autostartLabel.FontSize = 11.5;
        _autostartLabel.FontWeight = FontWeight.Medium;
        _autostartLabel.VerticalAlignment = VerticalAlignment.Center;

        var autoContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        autoContent.Children.Add(_autostartDot);
        autoContent.Children.Add(_autostartLabel);

        _autostartBtn.Content = autoContent;
        _autostartBtn.Padding = new Thickness(8, 4);
        _autostartBtn.CornerRadius = new CornerRadius(12);
        _autostartBtn.BorderThickness = new Thickness(1);
        _autostartBtn.Click += (_, _) =>
        {
            bool next = !_engine.AutostartEnabled;
            _engine.SetAutostart(next);
            _appController.RebuildTrayMenu();
        };
        rightStack.Children.Add(_autostartBtn);

        var newBtn = MakeToolbarIconButton("+", "Neue WireGuard-Config erstellen");
        newBtn.Click += async (_, _) => await OpenNewConfigDialogAsync();
        rightStack.Children.Add(newBtn);

        var reloadBtn = MakeToolbarIconButton("↻", "Verzeichnis & Status neu laden");
        reloadBtn.Click += async (_, _) =>
        {
            await _engine.ReloadAsync();
            await _engine.PollStatusAsync();
        };
        rightStack.Children.Add(reloadBtn);

        var logBtn = MakeToolbarIconButton("≡", "Protokoll & Einstellungen");
        logBtn.Click += async (_, _) => await OpenModalAsync(new LogViewerDialog(_engine, _appController.QuitApplication));
        rightStack.Children.Add(logBtn);

        rightStack.Children.Add(new Border
        {
            Width = 1,
            Height = 18,
            Background = new SolidColorBrush(Color.Parse("#CBD5E1")),
            Margin = new Thickness(2, 0)
        });

        var dockToggleBtn = new Button
        {
            Content = _compact ? "↗ Abdocken" : "↙ Ins Tray",
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            Padding = new Thickness(10, 4),
            Background = new SolidColorBrush(Color.Parse("#F1F5F9")),
            BorderBrush = new SolidColorBrush(Color.Parse("#CBD5E1")),
            BorderThickness = new Thickness(1)
        };
        ToolTip.SetTip(dockToggleBtn, _compact
            ? "Als normales Fenster abdocken (bleibt bei Fokusverlust geöffnet)"
            : "Wieder ins Tray-Mini-Fenster andocken");
        dockToggleBtn.Click += (_, _) =>
        {
            if (_compact) _appController.UndockToWindow(_selectedTunnel);
            else _appController.DockToTray(openImmediately: true, selectedTunnel: _selectedTunnel);
        };
        rightStack.Children.Add(dockToggleBtn);

        Grid.SetColumn(leftStack, 0);
        Grid.SetColumn(rightStack, 2);
        row.Children.Add(leftStack);
        row.Children.Add(rightStack);
        bar.Child = row;

        if (_compact)
        {
            // Allow dragging the mini popover by its header if needed
            bar.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source == bar)
                    BeginMoveDrag(e);
            };
        }

        return bar;
    }

    private static Button MakeToolbarIconButton(string text, string tooltip)
    {
        var btn = new Button
        {
            Content = text,
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            Width = 28,
            Height = 28,
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0)
        };
        ToolTip.SetTip(btn, tooltip);
        return btn;
    }

    private void OnEngineStateChanged()
    {
        Dispatcher.UIThread.Post(RefreshUi);
    }

    public void RefreshUi()
    {
        var tunnels = _engine.Tunnels;
        if (_selectedTunnel is null && tunnels.Count > 0)
            _selectedTunnel = tunnels[0].Name;
        else if (_selectedTunnel is not null && tunnels.All(t => !string.Equals(t.Name, _selectedTunnel, StringComparison.OrdinalIgnoreCase)))
            _selectedTunnel = tunnels.FirstOrDefault()?.Name;

        // Active Badge
        int active = _engine.ActiveCount;
        _activeBadgeText.Text = $"{active}/{tunnels.Count} aktiv";
        _activeBadgeText.Foreground = active > 0
            ? new SolidColorBrush(Color.Parse("#15803D"))
            : new SolidColorBrush(Color.Parse("#64748B"));
        _activeBadge.Background = active > 0
            ? new SolidColorBrush(Color.Parse("#DCFCE7"))
            : new SolidColorBrush(Color.Parse("#F1F5F9"));

        // Privilege Pill
        _privilegeHost.Content = BuildPrivilegePill();

        // Autostart Pill
        bool autoOn = _engine.AutostartEnabled;
        _autostartDot.Fill = new SolidColorBrush(Color.Parse(autoOn ? "#16A34A" : "#94A3B8"));
        _autostartLabel.Text = autoOn ? "Autostart: An" : "Autostart: Aus";
        AutomationProperties.SetName(_autostartBtn, _autostartLabel.Text);
        _autostartLabel.Foreground = new SolidColorBrush(Color.Parse(autoOn ? "#15803D" : "#475569"));
        _autostartBtn.Background = new SolidColorBrush(Color.Parse(autoOn ? "#DCFCE7" : "#F8FAFC"));
        _autostartBtn.BorderBrush = new SolidColorBrush(Color.Parse(autoOn ? "#86EFAC" : "#CBD5E1"));
        ToolTip.SetTip(_autostartBtn, autoOn
            ? $"Autostart aktiv ({_engine.AutostartLocation}) – klicken zum Deaktivieren"
            : $"Beim Anmelden automatisch im Tray starten ({_engine.AutostartLocation})");

        // Sidebar
        RebuildSidebar(tunnels);

        // Detail Pane
        var selected = _engine.GetTunnel(_selectedTunnel);
        _detailHost.Content = selected is null ? BuildEmptyDetail() : BuildDetailPane(selected);

        // Toast
        var msg = _engine.Message;
        if (!string.IsNullOrWhiteSpace(msg))
        {
            _toastText.Text = msg;
            _toastOverlay.IsVisible = true;
            if (!string.Equals(msg, _lastToast, StringComparison.Ordinal))
            {
                _lastToast = msg;
                _toastTimer?.Stop();
                _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
                var captured = msg;
                _toastTimer.Tick += (_, _) =>
                {
                    _toastTimer?.Stop();
                    _engine.ClearToastIfMatch(captured);
                };
                _toastTimer.Start();
            }
        }
        else
        {
            _toastOverlay.IsVisible = false;
            _lastToast = null;
        }
    }

    private Control BuildPrivilegePill()
    {
        if (_engine.Busy)
        {
            return new Border
            {
                Background = new SolidColorBrush(Color.Parse("#F1F5F9")),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(9, 4),
                Child = new TextBlock { Text = "Prüfe …", FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#64748B")) }
            };
        }

        if (_engine.IsReadyForControl)
        {
            var pill = new Border
            {
                Background = new SolidColorBrush(Color.Parse(_engine.IsDemoMode ? "#CCFBF1" : "#DCFCE7")),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(9, 4),
                Child = new TextBlock
                {
                    Text = _engine.IsDemoMode ? "✓ Demo-Modus" : "✓ Privilegiert",
                    FontSize = 11.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(Color.Parse(_engine.IsDemoMode ? "#0F766E" : "#15803D"))
                }
            };
            ToolTip.SetTip(pill, _engine.IsDemoMode
                ? "Demo-Backend aktiv (ohne Kernel-TUN)"
                : "Privileged Helper aktiv & Sitzung entsperrt – keine Passwortabfrage beim Tunnel-Start");
            return pill;
        }

        if (_engine.HelperReady)
        {
            var btn = new Button
            {
                Content = $"🔓 {PlatformAuthenticator.AuthMethodLabel}",
                FontSize = 11.5,
                FontWeight = FontWeight.SemiBold,
                Padding = new Thickness(9, 4),
                CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(Color.Parse("#FFEDD5")),
                Foreground = new SolidColorBrush(Color.Parse("#C2410C")),
                BorderBrush = new SolidColorBrush(Color.Parse("#FDBA74")),
                BorderThickness = new Thickness(1)
            };
            btn.Click += async (_, _) => await _engine.AuthenticateSessionOnceAsync();
            return btn;
        }

        var setupBtn = new Button
        {
            Content = "⚙ Helper einrichten",
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Padding = new Thickness(9, 4),
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.Parse("#FFEDD5")),
            Foreground = new SolidColorBrush(Color.Parse("#C2410C")),
            BorderBrush = new SolidColorBrush(Color.Parse("#FDBA74")),
            BorderThickness = new Thickness(1)
        };
        ToolTip.SetTip(setupBtn, PlatformAuthenticator.HelperSetupHint);
        setupBtn.Click += async (_, _) => await OpenModalAsync(new HelperSetupDialog(_engine));
        return setupBtn;
    }

    private void RebuildSidebar(IReadOnlyList<TunnelInfo> tunnels)
    {
        _sidebarList.Children.Clear();

        if (tunnels.Count == 0)
        {
            var empty = new StackPanel
            {
                Spacing = 8,
                Margin = new Thickness(12, 36, 12, 12),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            empty.Children.Add(new TextBlock
            {
                Text = "Keine .conf Dateien",
                FontWeight = FontWeight.SemiBold,
                FontSize = 13.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = new SolidColorBrush(Color.Parse("#334155"))
            });
            empty.Children.Add(new TextBlock
            {
                Text = _engine.ConfigDir,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Foreground = new SolidColorBrush(Color.Parse("#64748B"))
            });
            var createFirstBtn = new Button
            {
                Content = "+ Erste Config anlegen",
                HorizontalAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(10, 5),
                FontSize = 12
            };
            createFirstBtn.Click += async (_, _) => await OpenNewConfigDialogAsync();
            empty.Children.Add(createFirstBtn);
            _sidebarList.Children.Add(empty);
            return;
        }

        foreach (var tunnel in tunnels)
        {
            var t = tunnel;
            bool isSelected = string.Equals(_selectedTunnel, t.Name, StringComparison.OrdinalIgnoreCase);

            var rowCard = new Border
            {
                Background = isSelected
                    ? new SolidColorBrush(Color.Parse("#E0F2FE"))
                    : Brushes.Transparent,
                BorderBrush = isSelected
                    ? new SolidColorBrush(Color.Parse("#7DD3FC"))
                    : Brushes.Transparent,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 7),
                Cursor = new Cursor(StandardCursorType.Hand)
            };

            var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

            var dot = new Ellipse
            {
                Width = 9,
                Height = 9,
                Fill = StatusBrush(t.Status),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };

            var textStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            nameRow.Children.Add(new TextBlock
            {
                Text = _engine.DisplayName(t.Name),
                FontSize = _compact ? 13 : 13.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(Color.Parse("#0F172A")),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (t.Dependencies.Count > 0)
            {
                var depIcon = new TextBlock
                {
                    Text = "⎇",
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.Parse("#0D9488")),
                    VerticalAlignment = VerticalAlignment.Center
                };
                ToolTip.SetTip(depIcon, "Abhängig von: " + string.Join(", ", t.Dependencies.Select(_engine.DisplayName)));
                nameRow.Children.Add(depIcon);
            }
            textStack.Children.Add(nameRow);

            if (!string.IsNullOrWhiteSpace(t.Alias) && !string.Equals(t.Alias, t.Name, StringComparison.Ordinal))
            {
                textStack.Children.Add(new TextBlock
                {
                    Text = $"{t.Name}.conf",
                    FontSize = 10.5,
                    Foreground = new SolidColorBrush(Color.Parse("#64748B")),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            textStack.Children.Add(new TextBlock
            {
                Text = t.InterfaceName ?? t.Config.Interface["Address"] ?? "—",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.Parse("#64748B")),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            bool isRunning = t.Status == TunnelStatus.Running;
            bool isBusy = t.Status is TunnelStatus.Starting or TunnelStatus.Stopping;
            var powerBtn = new Button
            {
                Content = isRunning ? "●" : "○",
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(14),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                IsEnabled = !isBusy,
                Background = isRunning
                    ? new SolidColorBrush(Color.Parse("#DCFCE7"))
                    : new SolidColorBrush(Color.Parse("#F1F5F9")),
                Foreground = isRunning
                    ? new SolidColorBrush(Color.Parse("#16A34A"))
                    : new SolidColorBrush(Color.Parse("#64748B")),
                BorderThickness = new Thickness(0),
                Margin = new Thickness(6, 0, 0, 0)
            };
            ToolTip.SetTip(powerBtn, isRunning ? "Tunnel trennen" : "Tunnel verbinden");
            powerBtn.Click += async (_, e) =>
            {
                e.Handled = true;
                if (isRunning) await _engine.StopAsync(t.Name);
                else await _engine.StartAsync(t.Name);
            };

            Grid.SetColumn(dot, 0);
            Grid.SetColumn(textStack, 1);
            Grid.SetColumn(powerBtn, 2);
            rowGrid.Children.Add(dot);
            rowGrid.Children.Add(textStack);
            rowGrid.Children.Add(powerBtn);
            rowCard.Child = rowGrid;

            rowCard.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(rowCard).Properties.IsLeftButtonPressed)
                {
                    _selectedTunnel = t.Name;
                    RefreshUi();
                }
            };

            // Right-click Context Menu
            var ctx = new ContextMenu();
            var toggleItem = new MenuItem { Header = isRunning ? "Trennen" : "Verbinden" };
            toggleItem.Click += async (_, _) =>
            {
                if (isRunning) await _engine.StopAsync(t.Name);
                else await _engine.StartAsync(t.Name);
            };
            var renameItem = new MenuItem { Header = "Umbenennen …" };
            renameItem.Click += async (_, _) => await OpenModalAsync(new RenameDialog(_engine, t.Name));
            var depItem = new MenuItem { Header = "Abhängigkeiten …" };
            depItem.Click += async (_, _) => await OpenModalAsync(new DependencyDialog(_engine, t.Name));
            var editItem = new MenuItem { Header = "Bearbeiten …" };
            editItem.Click += async (_, _) => await OpenModalAsync(new EditorDialog(_engine, t.Name));
            var delItem = new MenuItem { Header = "Löschen …" };
            delItem.Click += async (_, _) => await ConfirmAndDeleteAsync(t.Name);

            ctx.Items.Add(toggleItem);
            ctx.Items.Add(new Separator());
            ctx.Items.Add(renameItem);
            ctx.Items.Add(depItem);
            ctx.Items.Add(editItem);
            ctx.Items.Add(new Separator());
            ctx.Items.Add(delItem);
            rowCard.ContextMenu = ctx;

            _sidebarList.Children.Add(rowCard);
        }
    }

    private Control BuildEmptyDetail()
    {
        var stack = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var iconBmp = LoadBitmapAsset("avares://WireguardManager/Assets/app-icon-64.png");
        if (iconBmp is not null)
        {
            stack.Children.Add(new Image
            {
                Source = iconBmp,
                Width = 48,
                Height = 48,
                Opacity = 0.55,
                HorizontalAlignment = HorizontalAlignment.Center
            });
        }
        stack.Children.Add(new TextBlock
        {
            Text = "Tunnel auswählen",
            FontSize = 14,
            Foreground = new SolidColorBrush(Color.Parse("#64748B")),
            HorizontalAlignment = HorizontalAlignment.Center
        });
        return stack;
    }

    private Control BuildDetailPane(TunnelInfo t)
    {
        var stack = new StackPanel
        {
            Spacing = _compact ? 11 : 15,
            Margin = new Thickness(_compact ? 14 : 20)
        };

        // Top Title + Status Badge
        var topRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var titleCol = new StackPanel { Spacing = 3 };
        titleCol.Children.Add(new TextBlock
        {
            Text = _engine.DisplayName(t.Name),
            FontSize = _compact ? 20 : 25,
            FontWeight = FontWeight.Bold,
            Foreground = new SolidColorBrush(Color.Parse("#0F172A"))
        });

        var subRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        subRow.Children.Add(new TextBlock
        {
            Text = $"Datei: {t.Name}.conf",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.Parse("#64748B"))
        });
        if (!string.IsNullOrWhiteSpace(t.InterfaceName))
        {
            subRow.Children.Add(new TextBlock
            {
                Text = $"Interface: {t.InterfaceName}",
                FontSize = 12,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace"),
                Foreground = new SolidColorBrush(Color.Parse("#0D9488"))
            });
        }
        titleCol.Children.Add(subRow);

        var statusBadge = new Border
        {
            Background = StatusBgBrush(t.Status),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 5),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = t.Status.ToGermanLabel(),
                FontSize = _compact ? 12.5 : 13.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = StatusBrush(t.Status)
            }
        };
        Grid.SetColumn(titleCol, 0);
        Grid.SetColumn(statusBadge, 1);
        topRow.Children.Add(titleCol);
        topRow.Children.Add(statusBadge);
        stack.Children.Add(topRow);

        // Action Buttons Row
        var actions = new WrapPanel { Orientation = Orientation.Horizontal };
        bool isRunning = t.Status == TunnelStatus.Running;
        bool isBusy = t.Status is TunnelStatus.Starting or TunnelStatus.Stopping;

        var primaryBtn = new Button
        {
            Content = isRunning ? "Trennen" : "Verbinden",
            Background = new SolidColorBrush(Color.Parse(isRunning ? "#DC2626" : "#16A34A")),
            Foreground = Brushes.White,
            FontWeight = FontWeight.SemiBold,
            Padding = new Thickness(14, _compact ? 6 : 8),
            Margin = new Thickness(0, 0, 8, 4),
            IsEnabled = !isBusy
        };
        primaryBtn.Click += async (_, _) =>
        {
            if (isRunning) await _engine.StopAsync(t.Name);
            else await _engine.StartAsync(t.Name);
        };

        var editBtn = MakeSecondaryButton("Bearbeiten");
        editBtn.Click += async (_, _) => await OpenModalAsync(new EditorDialog(_engine, t.Name));

        var renameBtn = MakeSecondaryButton("Umbenennen");
        renameBtn.Click += async (_, _) => await OpenModalAsync(new RenameDialog(_engine, t.Name));

        var depBtn = MakeSecondaryButton("Abhängigkeiten");
        depBtn.Click += async (_, _) => await OpenModalAsync(new DependencyDialog(_engine, t.Name));

        var delBtn = MakeSecondaryButton("🗑");
        ToolTip.SetTip(delBtn, "Config löschen");
        delBtn.Click += async (_, _) => await ConfirmAndDeleteAsync(t.Name);

        actions.Children.Add(primaryBtn);
        actions.Children.Add(editBtn);
        actions.Children.Add(renameBtn);
        actions.Children.Add(depBtn);
        actions.Children.Add(delBtn);
        stack.Children.Add(actions);

        // Error Banner
        if (!string.IsNullOrWhiteSpace(t.ErrorMessage))
        {
            stack.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#FEE2E2")),
                BorderBrush = new SolidColorBrush(Color.Parse("#FCA5A5")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8),
                Child = new TextBlock
                {
                    Text = $"⚠ {t.ErrorMessage}",
                    FontSize = 12.5,
                    Foreground = new SolidColorBrush(Color.Parse("#B91C1C")),
                    TextWrapping = TextWrapping.Wrap
                }
            });
        }

        // Dependencies Group Card
        var depBody = new StackPanel { Spacing = 5 };
        if (t.Dependencies.Count == 0)
        {
            depBody.Children.Add(new TextBlock
            {
                Text = "Keine – dieser Tunnel kann allein starten.",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.Parse("#64748B"))
            });
        }
        else
        {
            foreach (var dep in t.Dependencies)
            {
                bool depRunning = _engine.GetTunnel(dep)?.Status == TunnelStatus.Running;
                var dRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                dRow.Children.Add(new TextBlock
                {
                    Text = "⎇",
                    Foreground = new SolidColorBrush(Color.Parse("#0D9488")),
                    FontSize = 12.5
                });
                dRow.Children.Add(new TextBlock
                {
                    Text = _engine.DisplayName(dep),
                    FontWeight = FontWeight.SemiBold,
                    FontSize = 12.5,
                    Foreground = new SolidColorBrush(Color.Parse("#0F172A"))
                });
                dRow.Children.Add(new TextBlock
                {
                    Text = depRunning ? "✓ (aktiv)" : "⏱ (wird automatisch zuerst gestartet)",
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.Parse(depRunning ? "#16A34A" : "#EA580C"))
                });
                depBody.Children.Add(dRow);
            }
        }
        stack.Children.Add(BuildGroupCard("Abhängigkeiten", depBody));

        // Statistics Group Card
        var statsBody = new StackPanel { Spacing = 8 };
        if (t.Status == TunnelStatus.Running)
        {
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,8,*"),
                RowDefinitions = new RowDefinitions("Auto,8,Auto")
            };

            var rxCard = BuildStatTile("↓ Empfangen", ByteFormatter.FormatBytes(t.Stats.Rx), "#2563EB");
            var txCard = BuildStatTile("↑ Gesendet", ByteFormatter.FormatBytes(t.Stats.Tx), "#7C3AED");
            var hsCard = BuildStatTile("⏱ Letzter Handshake",
                t.Stats.LastHandshake?.ToString("HH:mm:ss") ?? "Ausstehend", "#16A34A");
            var epCard = BuildStatTile("🌐 Endpunkt",
                t.Stats.Endpoint ?? t.Config.Peers.FirstOrDefault()?["Endpoint"] ?? "—", "#0D9488");

            Grid.SetColumn(rxCard, 0); Grid.SetRow(rxCard, 0);
            Grid.SetColumn(txCard, 2); Grid.SetRow(txCard, 0);
            Grid.SetColumn(hsCard, 0); Grid.SetRow(hsCard, 2);
            Grid.SetColumn(epCard, 2); Grid.SetRow(epCard, 2);
            grid.Children.Add(rxCard);
            grid.Children.Add(txCard);
            grid.Children.Add(hsCard);
            grid.Children.Add(epCard);
            statsBody.Children.Add(grid);

            var ips = t.Stats.AllowedIPs.Count > 0
                ? string.Join(", ", t.Stats.AllowedIPs)
                : (t.Config.Peers.FirstOrDefault()?["AllowedIPs"] ?? "");
            if (!string.IsNullOrWhiteSpace(ips))
            {
                statsBody.Children.Add(new TextBlock
                {
                    Text = $"AllowedIPs: {ips}",
                    FontSize = 11.5,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace"),
                    Foreground = new SolidColorBrush(Color.Parse("#64748B")),
                    TextWrapping = TextWrapping.Wrap
                });
            }
        }
        else
        {
            statsBody.Children.Add(new TextBlock
            {
                Text = t.Status == TunnelStatus.Stopped
                    ? "Tunnel ist nicht aktiv – keine laufenden Statistiken."
                    : "Status wird aktualisiert …",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.Parse("#64748B"))
            });
        }
        stack.Children.Add(BuildGroupCard("Statistiken", statsBody));

        // Config Preview Group Card
        var preview = new SelectableTextBlock
        {
            Text = t.Config.Serialize().TrimEnd(),
            FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace"),
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.Parse("#1E293B")),
            TextWrapping = TextWrapping.Wrap
        };
        stack.Children.Add(BuildGroupCard("Config (Vorschau)", preview));

        return new ScrollViewer { Content = stack };
    }

    private Button MakeSecondaryButton(string text)
    {
        return new Button
        {
            Content = text,
            FontSize = _compact ? 12 : 12.5,
            Padding = new Thickness(10, _compact ? 5 : 7),
            Margin = new Thickness(0, 0, 6, 4),
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.Parse("#CBD5E1")),
            BorderThickness = new Thickness(1)
        };
    }

    private static Control BuildGroupCard(string title, Control body)
    {
        var card = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.Parse("#E2E8F0")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12)
        };
        var s = new StackPanel { Spacing = 8 };
        s.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#475569"))
        });
        s.Children.Add(body);
        card.Child = s;
        return card;
    }

    private Control BuildStatTile(string title, string value, string accentHex)
    {
        return new Border
        {
            Background = new SolidColorBrush(Color.Parse("#F8FAFC")),
            BorderBrush = new SolidColorBrush(Color.Parse("#E2E8F0")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8),
            Child = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    new TextBlock
                    {
                        Text = title,
                        FontSize = 11,
                        FontWeight = FontWeight.Medium,
                        Foreground = new SolidColorBrush(Color.Parse(accentHex))
                    },
                    new TextBlock
                    {
                        Text = value,
                        FontSize = _compact ? 13.5 : 15,
                        FontWeight = FontWeight.Bold,
                        Foreground = new SolidColorBrush(Color.Parse("#0F172A")),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    }
                }
            }
        };
    }

    private static IBrush StatusBrush(TunnelStatus status) => status switch
    {
        TunnelStatus.Running => new SolidColorBrush(Color.Parse("#16A34A")),
        TunnelStatus.Starting or TunnelStatus.Stopping => new SolidColorBrush(Color.Parse("#EA580C")),
        TunnelStatus.Error => new SolidColorBrush(Color.Parse("#DC2626")),
        _ => new SolidColorBrush(Color.Parse("#64748B"))
    };

    private static IBrush StatusBgBrush(TunnelStatus status) => status switch
    {
        TunnelStatus.Running => new SolidColorBrush(Color.Parse("#DCFCE7")),
        TunnelStatus.Starting or TunnelStatus.Stopping => new SolidColorBrush(Color.Parse("#FFEDD5")),
        TunnelStatus.Error => new SolidColorBrush(Color.Parse("#FEE2E2")),
        _ => new SolidColorBrush(Color.Parse("#F1F5F9"))
    };

    private async Task OpenNewConfigDialogAsync()
    {
        var dlg = new NewConfigDialog(_engine);
        await OpenModalAsync(dlg);
        if (!string.IsNullOrWhiteSpace(dlg.CreatedName))
        {
            _selectedTunnel = dlg.CreatedName;
            RefreshUi();
        }
    }

    private async Task ConfirmAndDeleteAsync(string name)
    {
        var dlg = new ConfirmDeleteDialog(name);
        var confirmed = await OpenModalAsync<bool>(dlg);
        if (confirmed)
        {
            await _engine.DeleteConfigAsync(name);
            if (string.Equals(_selectedTunnel, name, StringComparison.OrdinalIgnoreCase))
                _selectedTunnel = _engine.Tunnels.FirstOrDefault()?.Name;
            RefreshUi();
        }
    }

    private async Task OpenModalAsync(Window dialog)
    {
        _openModalCount++;
        try
        {
            await dialog.ShowDialog(this);
        }
        finally
        {
            _openModalCount = Math.Max(0, _openModalCount - 1);
            RefreshUi();
        }
    }

    private async Task<T?> OpenModalAsync<T>(Window dialog)
    {
        _openModalCount++;
        try
        {
            return await dialog.ShowDialog<T>(this);
        }
        finally
        {
            _openModalCount = Math.Max(0, _openModalCount - 1);
            RefreshUi();
        }
    }
}
