using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WireguardManager.Core;

namespace WireguardManager.App.Dialogs;

public sealed class DependencyDialog : Window
{
    private readonly TunnelEngine _engine;
    private readonly string _tunnelName;
    private readonly HashSet<string> _selected;
    private readonly TextBlock _warningText;

    public DependencyDialog(TunnelEngine engine, string tunnelName)
    {
        _engine = engine;
        _tunnelName = tunnelName;
        var current = engine.GetTunnel(tunnelName);
        _selected = new HashSet<string>(current?.Dependencies ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);

        Title = $"Abhängigkeiten für {engine.DisplayName(tunnelName)}";
        Width = 450;
        Height = 420;
        MinWidth = 380;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#F8FAFC"));

        _warningText = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.Parse("#DC2626")),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        var root = new DockPanel { Margin = new Thickness(18) };

        var topStack = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(topStack, Dock.Top);
        topStack.Children.Add(new TextBlock
        {
            Text = $"Abhängigkeiten für {engine.DisplayName(tunnelName)}",
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#0F172A"))
        });
        topStack.Children.Add(new TextBlock
        {
            Text = $"Wenn {engine.DisplayName(tunnelName)} gestartet wird, müssen diese Tunnel zuerst aktiv sein. Sie werden automatisch geladen, sobald du {engine.DisplayName(tunnelName)} verbindest.",
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.Parse("#475569"))
        });
        topStack.Children.Add(_warningText);
        root.Children.Add(topStack);

        var bottomRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(bottomRow, Dock.Bottom);
        var cancelBtn = new Button { Content = "Abbrechen", Padding = new Thickness(12, 6) };
        cancelBtn.Click += (_, _) => Close(false);

        var applyBtn = new Button
        {
            Content = "Übernehmen",
            Background = new SolidColorBrush(Color.Parse("#0D9488")),
            Foreground = Brushes.White,
            FontWeight = FontWeight.SemiBold,
            Padding = new Thickness(14, 6)
        };
        applyBtn.Click += (_, _) =>
        {
            var (ok, err) = _engine.SetDependencies(_tunnelName, _selected);
            if (!ok)
            {
                _warningText.Text = err ?? "Zyklische Abhängigkeit erkannt.";
                _warningText.IsVisible = true;
                return;
            }
            Close(true);
        };
        Grid.SetColumn(cancelBtn, 0);
        Grid.SetColumn(applyBtn, 2);
        bottomRow.Children.Add(cancelBtn);
        bottomRow.Children.Add(applyBtn);
        root.Children.Add(bottomRow);

        var listStack = new StackPanel { Spacing = 6 };
        var others = _engine.Tunnels
            .Where(t => !string.Equals(t.Name, tunnelName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (others.Count == 0)
        {
            listStack.Children.Add(new TextBlock
            {
                Text = "Keine weiteren Tunnel vorhanden.",
                Foreground = new SolidColorBrush(Color.Parse("#64748B")),
                Margin = new Thickness(8)
            });
        }
        else
        {
            foreach (var other in others)
            {
                var t = other;
                var rowCard = new Border
                {
                    Background = Brushes.White,
                    BorderBrush = new SolidColorBrush(Color.Parse("#E2E8F0")),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 8)
                };

                var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
                var cb = new CheckBox
                {
                    IsChecked = _selected.Contains(t.Name),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                cb.IsCheckedChanged += (_, _) =>
                {
                    if (cb.IsChecked == true) _selected.Add(t.Name);
                    else _selected.Remove(t.Name);

                    var currentMap = _engine.Tunnels.ToDictionary(
                        x => x.Name,
                        x => (IReadOnlyList<string>)x.Dependencies,
                        StringComparer.OrdinalIgnoreCase);
                    bool cycle = DependencyResolver.WouldCreateCycle(_tunnelName, _selected, currentMap);
                    _warningText.Text = "Achtung: Diese Auswahl erzeugt eine zyklische Abhängigkeit.";
                    _warningText.IsVisible = cycle;
                    applyBtn.IsEnabled = !cycle;
                };

                var nameStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                nameStack.Children.Add(new TextBlock
                {
                    Text = _engine.DisplayName(t.Name),
                    FontWeight = FontWeight.Medium,
                    Foreground = new SolidColorBrush(Color.Parse("#0F172A"))
                });
                if (!string.IsNullOrWhiteSpace(t.Alias) && !string.Equals(t.Alias, t.Name, StringComparison.Ordinal))
                {
                    nameStack.Children.Add(new TextBlock
                    {
                        Text = $"{t.Name}.conf",
                        FontSize = 11,
                        Foreground = new SolidColorBrush(Color.Parse("#64748B"))
                    });
                }

                var statusTxt = new TextBlock
                {
                    Text = t.Status.ToGermanLabel(),
                    FontSize = 11.5,
                    Foreground = t.Status == TunnelStatus.Running
                        ? new SolidColorBrush(Color.Parse("#16A34A"))
                        : new SolidColorBrush(Color.Parse("#64748B")),
                    VerticalAlignment = VerticalAlignment.Center
                };

                Grid.SetColumn(cb, 0);
                Grid.SetColumn(nameStack, 1);
                Grid.SetColumn(statusTxt, 2);
                rowGrid.Children.Add(cb);
                rowGrid.Children.Add(nameStack);
                rowGrid.Children.Add(statusTxt);
                rowCard.Child = rowGrid;
                listStack.Children.Add(rowCard);
            }
        }

        root.Children.Add(new ScrollViewer { Content = listStack });
        Content = root;
    }
}

public sealed class RenameDialog : Window
{
    public RenameDialog(TunnelEngine engine, string tunnelName)
    {
        var current = engine.GetTunnel(tunnelName);
        Title = "Tunnel umbenennen";
        Width = 420;
        Height = 200;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#F8FAFC"));

        var stack = new StackPanel { Spacing = 12, Margin = new Thickness(20) };
        stack.Children.Add(new TextBlock
        {
            Text = "Tunnel umbenennen",
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#0F172A"))
        });
        stack.Children.Add(new TextBlock
        {
            Text = $"Der angezeigte Name kann frei gewählt werden – die Datei bleibt {tunnelName}.conf.",
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.Parse("#475569"))
        });

        var box = new TextBox
        {
            Text = string.IsNullOrWhiteSpace(current?.Alias) ? tunnelName : current!.Alias,
            Watermark = "Anzeigename"
        };
        stack.Children.Add(box);

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        var resetBtn = new Button { Content = "Zurücksetzen", Padding = new Thickness(10, 6) };
        resetBtn.Click += (_, _) =>
        {
            engine.SetAlias(tunnelName, "");
            Close(true);
        };
        var cancelBtn = new Button { Content = "Abbrechen", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 6) };
        cancelBtn.Click += (_, _) => Close(false);

        var okBtn = new Button
        {
            Content = "Übernehmen",
            Background = new SolidColorBrush(Color.Parse("#0D9488")),
            Foreground = Brushes.White,
            FontWeight = FontWeight.SemiBold,
            Padding = new Thickness(12, 6)
        };
        okBtn.Click += (_, _) =>
        {
            engine.SetAlias(tunnelName, box.Text ?? "");
            Close(true);
        };

        Grid.SetColumn(resetBtn, 0);
        Grid.SetColumn(cancelBtn, 2);
        Grid.SetColumn(okBtn, 3);
        row.Children.Add(resetBtn);
        row.Children.Add(cancelBtn);
        row.Children.Add(okBtn);
        stack.Children.Add(row);

        Content = stack;
    }
}

public sealed class NewConfigDialog : Window
{
    public string? CreatedName { get; private set; }

    public NewConfigDialog(TunnelEngine engine)
    {
        Title = "Neue WireGuard-Config";
        Width = 390;
        Height = 180;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#F8FAFC"));

        var stack = new StackPanel { Spacing = 12, Margin = new Thickness(20) };
        stack.Children.Add(new TextBlock
        {
            Text = "Neue WireGuard-Config erstellen",
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#0F172A"))
        });

        var box = new TextBox { Watermark = "Name (ohne .conf, z. B. buero)" };
        stack.Children.Add(box);

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var cancelBtn = new Button { Content = "Abbrechen", Padding = new Thickness(12, 6) };
        cancelBtn.Click += (_, _) => Close(false);

        var createBtn = new Button
        {
            Content = "Erstellen",
            Background = new SolidColorBrush(Color.Parse("#0D9488")),
            Foreground = Brushes.White,
            FontWeight = FontWeight.SemiBold,
            Padding = new Thickness(14, 6)
        };
        createBtn.Click += async (_, _) =>
        {
            var raw = (box.Text ?? "").Trim();
            if (string.IsNullOrEmpty(raw)) return;
            createBtn.IsEnabled = false;
            var ok = await engine.CreateConfigAsync(raw);
            if (ok) CreatedName = raw.EndsWith(".conf", StringComparison.OrdinalIgnoreCase) ? raw[..^5] : raw;
            Close(ok);
        };

        Grid.SetColumn(cancelBtn, 0);
        Grid.SetColumn(createBtn, 2);
        row.Children.Add(cancelBtn);
        row.Children.Add(createBtn);
        stack.Children.Add(row);

        Content = stack;
    }
}

public sealed class ConfirmDeleteDialog : Window
{
    public ConfirmDeleteDialog(string tunnelName)
    {
        Title = "Config löschen";
        Width = 380;
        Height = 165;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#F8FAFC"));

        var stack = new StackPanel { Spacing = 14, Margin = new Thickness(20) };
        stack.Children.Add(new TextBlock
        {
            Text = $"Config {tunnelName}.conf wirklich löschen?",
            FontSize = 14.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#0F172A")),
            TextWrapping = TextWrapping.Wrap
        });
        stack.Children.Add(new TextBlock
        {
            Text = "Ein aktiver Tunnel wird zuvor getrennt. Die Datei wird dauerhaft entfernt.",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.Parse("#64748B")),
            TextWrapping = TextWrapping.Wrap
        });

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var cancelBtn = new Button { Content = "Abbrechen", Padding = new Thickness(12, 6) };
        cancelBtn.Click += (_, _) => Close(false);

        var delBtn = new Button
        {
            Content = "Löschen",
            Background = new SolidColorBrush(Color.Parse("#DC2626")),
            Foreground = Brushes.White,
            FontWeight = FontWeight.SemiBold,
            Padding = new Thickness(14, 6)
        };
        delBtn.Click += (_, _) => Close(true);

        Grid.SetColumn(cancelBtn, 0);
        Grid.SetColumn(delBtn, 2);
        row.Children.Add(cancelBtn);
        row.Children.Add(delBtn);
        stack.Children.Add(row);

        Content = stack;
    }
}

public sealed class LogViewerDialog : Window
{
    public LogViewerDialog(TunnelEngine engine, Action? onQuit = null)
    {
        Title = "Protokoll & Einstellungen";
        Width = 650;
        Height = 470;
        MinWidth = 520;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#F8FAFC"));

        var root = new DockPanel { Margin = new Thickness(16) };

        // Top Settings Card (Config Dir + Autostart)
        var settingsCard = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.Parse("#E2E8F0")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 12)
        };
        DockPanel.SetDock(settingsCard, Dock.Top);

        var sStack = new StackPanel { Spacing = 8 };
        var topBar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        topBar.Children.Add(new TextBlock
        {
            Text = $"Helper: {(engine.HelperReady ? "Aktiv" : "Inaktiv")}{(engine.IsDemoMode ? " (Demo)" : "")} · Plattform: {RuntimeInformation.OSDescription}",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.Parse("#475569")),
            VerticalAlignment = VerticalAlignment.Center
        });
        var btnBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (onQuit is not null)
        {
            var quitBtn = new Button
            {
                Content = "App beenden",
                Padding = new Thickness(10, 5),
                Foreground = new SolidColorBrush(Color.Parse("#B91C1C"))
            };
            quitBtn.Click += (_, _) =>
            {
                Close();
                onQuit();
            };
            btnBar.Children.Add(quitBtn);
        }
        var closeBtn = new Button { Content = "Schließen", Padding = new Thickness(12, 5) };
        closeBtn.Click += (_, _) => Close();
        btnBar.Children.Add(closeBtn);
        Grid.SetColumn(btnBar, 1);
        topBar.Children.Add(btnBar);
        sStack.Children.Add(topBar);

        // Config Dir Row
        var dirRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        dirRow.Children.Add(new TextBlock
        {
            Text = "Config-Ordner:",
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        var dirBox = new TextBox
        {
            Text = engine.ConfigDir,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace"),
            FontSize = 12,
            Margin = new Thickness(0, 0, 6, 0)
        };
        var saveDirBtn = new Button { Content = "Übernehmen", Padding = new Thickness(10, 5), Margin = new Thickness(0, 0, 6, 0) };
        saveDirBtn.Click += async (_, _) => await engine.SetConfigDirOverrideAsync(dirBox.Text);
        var stdDirBtn = new Button { Content = "Standard", Padding = new Thickness(10, 5) };
        stdDirBtn.Click += async (_, _) =>
        {
            await engine.SetConfigDirOverrideAsync(null);
            dirBox.Text = engine.ConfigDir;
        };
        Grid.SetColumn(dirBox, 1);
        Grid.SetColumn(saveDirBtn, 2);
        Grid.SetColumn(stdDirBtn, 3);
        dirRow.Children.Add(dirBox);
        dirRow.Children.Add(saveDirBtn);
        dirRow.Children.Add(stdDirBtn);
        sStack.Children.Add(dirRow);

        // Autostart Row
        var autoRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var autoCb = new CheckBox
        {
            Content = "Beim Anmelden automatisch im Tray starten (Autostart)",
            IsChecked = engine.AutostartEnabled,
            FontSize = 12.5
        };
        var autoPathTxt = new TextBlock
        {
            Text = engine.AutostartLocation,
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#64748B")),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        autoCb.IsCheckedChanged += (_, _) =>
        {
            bool target = autoCb.IsChecked == true;
            if (target != engine.AutostartEnabled)
                engine.SetAutostart(target);
        };
        Grid.SetColumn(autoCb, 0);
        Grid.SetColumn(autoPathTxt, 1);
        autoRow.Children.Add(autoCb);
        autoRow.Children.Add(autoPathTxt);
        sStack.Children.Add(autoRow);

        settingsCard.Child = sStack;
        root.Children.Add(settingsCard);

        // Logs Card
        var logCard = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.Parse("#E2E8F0")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12)
        };
        var logText = engine.LogLines.Count == 0
            ? "Noch keine Einträge."
            : string.Join(Environment.NewLine, engine.LogLines);

        logCard.Child = new ScrollViewer
        {
            Content = new SelectableTextBlock
            {
                Text = logText,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace"),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.Parse("#1E293B"))
            }
        };

        root.Children.Add(logCard);
        Content = root;
    }
}

public sealed class HelperSetupDialog : Window
{
    public HelperSetupDialog(TunnelEngine engine)
    {
        Title = "Privileged Helper einrichten";
        Width = 540;
        Height = 310;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#F8FAFC"));

        string osCmd = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? @"powershell -ExecutionPolicy Bypass -File .\installers\windows\install.ps1"
            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                ? "chmod +x ./installers/macos/install.sh && ./installers/macos/install.sh"
                : "chmod +x ./installers/linux/install.sh && sudo ./installers/linux/install.sh";

        string mechanism = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? "Windows-Dienst „WireguardManagerHelper“ (Named Pipe mit ACL, kein wiederholtes UAC)"
            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                ? "macOS LaunchDaemon (Unix-Socket mit LOCAL_PEERCRED, ohne sudoers)"
                : "Linux systemd-Dienst (Unix-Socket mit SO_PEERCRED, ohne sudoers)";

        var stack = new StackPanel { Spacing = 12, Margin = new Thickness(20) };
        stack.Children.Add(new TextBlock
        {
            Text = "Privileged Helper Service einrichten",
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#0F172A"))
        });
        stack.Children.Add(new TextBlock
        {
            Text = $"Der WireGuard Manager trennt UI und Netzwerk-Rechte sauber über einen lokalen {mechanism}. Es wird keine sudoers-Datei verändert.",
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.Parse("#475569"))
        });

        var cmdBox = new TextBox
        {
            Text = osCmd,
            IsReadOnly = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace"),
            FontSize = 12
        };
        stack.Children.Add(cmdBox);

        var statusLabel = new TextBlock
        {
            Text = engine.HelperReady ? "Status: Helper ist verbunden und bereit." : "Status: Helper aktuell nicht erreichbar.",
            FontSize = 12,
            Foreground = engine.HelperReady
                ? new SolidColorBrush(Color.Parse("#16A34A"))
                : new SolidColorBrush(Color.Parse("#EA580C"))
        };
        stack.Children.Add(statusLabel);

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 6, 0, 0) };
        var recheckBtn = new Button { Content = "Verbindung erneut prüfen", Padding = new Thickness(12, 6) };
        recheckBtn.Click += async (_, _) =>
        {
            recheckBtn.IsEnabled = false;
            var ok = await engine.CheckHelperAsync();
            statusLabel.Text = ok
                ? "Status: Helper erfolgreich verbunden!"
                : "Status: Helper weiterhin nicht erreichbar.";
            statusLabel.Foreground = ok
                ? new SolidColorBrush(Color.Parse("#16A34A"))
                : new SolidColorBrush(Color.Parse("#DC2626"));
            recheckBtn.IsEnabled = true;
            if (ok) Close(true);
        };

        var closeBtn = new Button
        {
            Content = "Schließen",
            Background = new SolidColorBrush(Color.Parse("#0D9488")),
            Foreground = Brushes.White,
            Padding = new Thickness(14, 6)
        };
        closeBtn.Click += (_, _) => Close(false);

        Grid.SetColumn(recheckBtn, 0);
        Grid.SetColumn(closeBtn, 2);
        row.Children.Add(recheckBtn);
        row.Children.Add(closeBtn);
        stack.Children.Add(row);

        Content = stack;
    }
}
