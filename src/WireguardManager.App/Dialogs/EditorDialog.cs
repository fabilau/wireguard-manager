using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WireguardManager.Core;

namespace WireguardManager.App.Dialogs;

public sealed class EditorDialog : Window
{
    private sealed record FieldSpec(string Key, string Label, bool Multiline, string Placeholder);

    private static readonly FieldSpec[] InterfaceFields =
    [
        new("PrivateKey", "Private Key", true, "base64 – nur lokal gespeichert"),
        new("Address", "Address (IPs)", false, "10.0.0.2/24"),
        new("DNS", "DNS", false, "1.1.1.1, 9.9.9.9"),
        new("MTU", "MTU", false, "1420"),
        new("ListenPort", "ListenPort (optional)", false, "51820"),
        new("Table", "Table", false, "auto")
    ];

    private static readonly FieldSpec[] PeerFields =
    [
        new("PublicKey", "Public Key", false, "base64"),
        new("PresharedKey", "Preshared Key (optional)", false, "—"),
        new("Endpoint", "Endpoint", false, "host.example.net:51820"),
        new("AllowedIPs", "AllowedIPs", false, "0.0.0.0/0, ::/0"),
        new("PersistentKeepalive", "PersistentKeepalive (s)", false, "25")
    ];

    private readonly TunnelEngine _engine;
    private readonly string _tunnelName;
    private readonly Dictionary<string, string> _iface = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Dictionary<string, string>> _peers = new();
    private readonly StackPanel _sectionsPanel = new() { Spacing = 14 };
    private int? _addingFieldSection;
    private string _newFieldKey = "";

    public EditorDialog(TunnelEngine engine, string tunnelName)
    {
        _engine = engine;
        _tunnelName = tunnelName;

        Title = $"Config bearbeiten: {engine.DisplayName(tunnelName)}";
        Width = 620;
        Height = 580;
        MinWidth = 520;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#F8FAFC"));

        LoadFromEngine();

        var root = new DockPanel();

        // Top Header
        var header = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.Parse("#E2E8F0")),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(16, 12)
        };
        DockPanel.SetDock(header, Dock.Top);

        var headerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        var titleStack = new StackPanel { Spacing = 2 };
        titleStack.Children.Add(new TextBlock
        {
            Text = $"Config bearbeiten: {_engine.DisplayName(_tunnelName)}",
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#0F172A"))
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = $"{_tunnelName}.conf",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.Parse("#64748B"))
        });

        var cancelBtn = new Button { Content = "Abbrechen", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 6) };
        cancelBtn.Click += (_, _) => Close(false);

        var saveBtn = new Button
        {
            Content = "Speichern",
            Background = new SolidColorBrush(Color.Parse("#0D9488")),
            Foreground = Brushes.White,
            FontWeight = FontWeight.SemiBold,
            Padding = new Thickness(14, 6)
        };
        saveBtn.Click += async (_, _) =>
        {
            saveBtn.IsEnabled = false;
            var cfg = BuildConfig();
            var ok = await _engine.SaveConfigAsync(_tunnelName, cfg);
            Close(ok);
        };

        Grid.SetColumn(titleStack, 0);
        Grid.SetColumn(cancelBtn, 1);
        Grid.SetColumn(saveBtn, 2);
        headerGrid.Children.Add(titleStack);
        headerGrid.Children.Add(cancelBtn);
        headerGrid.Children.Add(saveBtn);
        header.Child = headerGrid;
        root.Children.Add(header);

        // Scrollable Body
        var bodyWrapper = new StackPanel { Spacing = 14, Margin = new Thickness(16) };
        bodyWrapper.Children.Add(_sectionsPanel);

        var footerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var addPeerBtn = new Button { Content = "+ Peer hinzufügen", Padding = new Thickness(12, 6) };
        addPeerBtn.Click += (_, _) =>
        {
            _peers.Add(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
            RebuildSections();
        };
        var hint = new TextBlock
        {
            Text = "Änderungen werden erst mit „Speichern“ übernommen.",
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.Parse("#64748B")),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Grid.SetColumn(addPeerBtn, 0);
        Grid.SetColumn(hint, 1);
        footerRow.Children.Add(addPeerBtn);
        footerRow.Children.Add(hint);
        bodyWrapper.Children.Add(footerRow);

        root.Children.Add(new ScrollViewer { Content = bodyWrapper });
        Content = root;

        RebuildSections();
    }

    private void LoadFromEngine()
    {
        var t = _engine.GetTunnel(_tunnelName);
        if (t is null) return;

        foreach (var e in t.Config.Interface.Entries)
            _iface[e.Key] = e.Value;

        foreach (var p in t.Config.Peers)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in p.Entries)
                dict[e.Key] = e.Value;
            _peers.Add(dict);
        }

        if (_peers.Count == 0)
            _peers.Add(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
    }

    private TunnelConfig BuildConfig()
    {
        var cfg = new TunnelConfig();

        foreach (var spec in InterfaceFields)
        {
            if (_iface.TryGetValue(spec.Key, out var v) && !string.IsNullOrWhiteSpace(v))
                cfg.Interface.Entries.Add(new ConfigEntry(spec.Key, v.Trim()));
        }

        var knownIface = new HashSet<string>(InterfaceFields.Select(f => f.Key), StringComparer.OrdinalIgnoreCase);
        foreach (var kv in _iface.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!knownIface.Contains(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                cfg.Interface.Entries.Add(new ConfigEntry(kv.Key, kv.Value.Trim()));
        }

        var knownPeer = new HashSet<string>(PeerFields.Select(f => f.Key), StringComparer.OrdinalIgnoreCase);
        foreach (var peerDict in _peers)
        {
            var sec = new ConfigSection("Peer");
            foreach (var spec in PeerFields)
            {
                if (peerDict.TryGetValue(spec.Key, out var v) && !string.IsNullOrWhiteSpace(v))
                    sec.Entries.Add(new ConfigEntry(spec.Key, v.Trim()));
            }
            foreach (var kv in peerDict.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (!knownPeer.Contains(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                    sec.Entries.Add(new ConfigEntry(kv.Key, kv.Value.Trim()));
            }
            if (sec.Entries.Count > 0)
                cfg.Peers.Add(sec);
        }

        return cfg;
    }

    private void RebuildSections()
    {
        _sectionsPanel.Children.Clear();
        _sectionsPanel.Children.Add(BuildSectionCard("Interface", -1, InterfaceFields, _iface, false, null));

        for (int i = 0; i < _peers.Count; i++)
        {
            int idx = i;
            _sectionsPanel.Children.Add(BuildSectionCard(
                $"Peer {idx + 1}",
                idx,
                PeerFields,
                _peers[idx],
                _peers.Count > 1,
                () =>
                {
                    _peers.RemoveAt(idx);
                    if (_addingFieldSection == idx) _addingFieldSection = null;
                    RebuildSections();
                }));
        }
    }

    private Control BuildSectionCard(
        string title,
        int sectionIndex,
        FieldSpec[] knownFields,
        Dictionary<string, string> values,
        bool canRemove,
        Action? onRemove)
    {
        var card = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.Parse("#E2E8F0")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14)
        };

        var stack = new StackPanel { Spacing = 9 };

        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        titleRow.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#0F172A"))
        });

        if (canRemove && onRemove is not null)
        {
            var rmBtn = new Button
            {
                Content = "Peer entfernen",
                Foreground = new SolidColorBrush(Color.Parse("#DC2626")),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontSize = 12,
                Padding = new Thickness(6, 2)
            };
            rmBtn.Click += (_, _) => onRemove();
            Grid.SetColumn(rmBtn, 1);
            titleRow.Children.Add(rmBtn);
        }
        stack.Children.Add(titleRow);

        foreach (var spec in knownFields)
        {
            var fieldBox = new StackPanel { Spacing = 3 };
            fieldBox.Children.Add(new TextBlock
            {
                Text = spec.Label,
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.Parse("#475569"))
            });

            var tb = new TextBox
            {
                Text = values.TryGetValue(spec.Key, out var cur) ? cur : "",
                Watermark = spec.Placeholder,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, JetBrains Mono, DejaVu Sans Mono, monospace"),
                FontSize = 12.5,
                AcceptsReturn = false,
                TextWrapping = spec.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap
            };
            tb.TextChanged += (_, _) => values[spec.Key] = tb.Text ?? "";
            fieldBox.Children.Add(tb);
            stack.Children.Add(fieldBox);
        }

        // Dynamic unknown/extra fields
        var knownSet = new HashSet<string>(knownFields.Select(f => f.Key), StringComparer.OrdinalIgnoreCase);
        var extraKeys = values.Keys
            .Where(k => !knownSet.Contains(k) && !string.Equals(k, "name", StringComparison.OrdinalIgnoreCase))
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var extraKey in extraKeys)
        {
            var k = extraKey;
            var extraBox = new StackPanel { Spacing = 3 };
            var extraHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            extraHeader.Children.Add(new TextBlock
            {
                Text = $"Weiteres Feld: {k}",
                FontSize = 11.5,
                FontWeight = FontWeight.Medium,
                Foreground = new SolidColorBrush(Color.Parse("#0284C7"))
            });
            var delFieldBtn = new Button
            {
                Content = "Entfernen",
                Foreground = new SolidColorBrush(Color.Parse("#DC2626")),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontSize = 11,
                Padding = new Thickness(4, 0)
            };
            delFieldBtn.Click += (_, _) =>
            {
                values.Remove(k);
                RebuildSections();
            };
            Grid.SetColumn(delFieldBtn, 1);
            extraHeader.Children.Add(delFieldBtn);

            var tb = new TextBox
            {
                Text = values.TryGetValue(k, out var val) ? val : "",
                FontFamily = new FontFamily("Cascadia Mono, Consolas, JetBrains Mono, DejaVu Sans Mono, monospace"),
                FontSize = 12.5
            };
            tb.TextChanged += (_, _) => values[k] = tb.Text ?? "";

            extraBox.Children.Add(extraHeader);
            extraBox.Children.Add(tb);
            stack.Children.Add(extraBox);
        }

        if (_addingFieldSection == sectionIndex)
        {
            var addRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 4, 0, 0) };
            var keyBox = new TextBox
            {
                Text = _newFieldKey,
                Watermark = "Feldname (z. B. PostUp, PreDown, FwMark)",
                Margin = new Thickness(0, 0, 8, 0)
            };
            keyBox.TextChanged += (_, _) => _newFieldKey = keyBox.Text ?? "";

            var okBtn = new Button
            {
                Content = "Hinzufügen",
                Background = new SolidColorBrush(Color.Parse("#0D9488")),
                Foreground = Brushes.White,
                Margin = new Thickness(0, 0, 6, 0),
                Padding = new Thickness(10, 5)
            };
            okBtn.Click += (_, _) =>
            {
                var k = _newFieldKey.Trim();
                if (!string.IsNullOrEmpty(k) && !values.ContainsKey(k))
                    values[k] = "";
                _newFieldKey = "";
                _addingFieldSection = null;
                RebuildSections();
            };

            var cancelFieldBtn = new Button { Content = "Abbrechen", Padding = new Thickness(10, 5) };
            cancelFieldBtn.Click += (_, _) =>
            {
                _newFieldKey = "";
                _addingFieldSection = null;
                RebuildSections();
            };

            Grid.SetColumn(keyBox, 0);
            Grid.SetColumn(okBtn, 1);
            Grid.SetColumn(cancelFieldBtn, 2);
            addRow.Children.Add(keyBox);
            addRow.Children.Add(okBtn);
            addRow.Children.Add(cancelFieldBtn);
            stack.Children.Add(addRow);
        }
        else
        {
            var addFieldBtn = new Button
            {
                Content = "+ Feld hinzufügen",
                FontSize = 12,
                Padding = new Thickness(10, 4),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            addFieldBtn.Click += (_, _) =>
            {
                _newFieldKey = "";
                _addingFieldSection = sectionIndex;
                RebuildSections();
            };
            stack.Children.Add(addFieldBtn);
        }

        card.Child = stack;
        return card;
    }
}
