using System.Globalization;
using System.Text;

namespace WireguardManager.Core;

public sealed class ConfigEntry
{
    public string Key { get; set; }
    public string Value { get; set; }

    public ConfigEntry(string key, string value)
    {
        Key = key;
        Value = value;
    }
}

public sealed class ConfigSection
{
    public string Name { get; set; }
    public List<ConfigEntry> Entries { get; set; } = new();

    public ConfigSection(string name)
    {
        Name = name;
    }

    public string? this[string key]
    {
        get => Entries.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase))?.Value;
        set
        {
            if (value is null) return;
            var existing = Entries.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
                existing.Value = value;
            else
                Entries.Add(new ConfigEntry(key, value));
        }
    }

    public ConfigSection Clone()
    {
        var copy = new ConfigSection(Name);
        foreach (var e in Entries)
            copy.Entries.Add(new ConfigEntry(e.Key, e.Value));
        return copy;
    }
}

public sealed class TunnelConfig
{
    public ConfigSection Interface { get; set; } = new("Interface");
    public List<ConfigSection> Peers { get; set; } = new();

    public static TunnelConfig Parse(string text)
    {
        var cfg = new TunnelConfig();
        string? currentName = null;
        var currentEntries = new List<ConfigEntry>();
        bool isInterface = false;

        void Flush()
        {
            if (currentName is null) return;
            if (isInterface)
            {
                cfg.Interface = new ConfigSection("Interface") { Entries = currentEntries };
            }
            else
            {
                cfg.Peers.Add(new ConfigSection(currentName) { Entries = currentEntries });
            }
            currentName = null;
            currentEntries = new List<ConfigEntry>();
            isInterface = false;
        }

        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#') || line.StartsWith(';'))
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                Flush();
                var secName = line[1..^1].Trim();
                currentName = secName;
                isInterface = string.Equals(secName, "interface", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (currentName is null) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;

            var k = line[..eq].Trim();
            var v = line[(eq + 1)..].Trim();
            currentEntries.Add(new ConfigEntry(k, v));
        }

        Flush();
        return cfg;
    }

    public string Serialize()
    {
        var sb = new StringBuilder();
        sb.AppendLine("[Interface]");
        foreach (var e in Interface.Entries)
            sb.Append(e.Key).Append(" = ").AppendLine(e.Value);

        foreach (var p in Peers)
        {
            sb.AppendLine();
            sb.Append('[').Append(p.Name).AppendLine("]");
            foreach (var e in p.Entries)
                sb.Append(e.Key).Append(" = ").AppendLine(e.Value);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Strips wg-quick-only keys (Address, DNS, MTU, Table, PreUp, PostUp, PreDown, PostDown, SaveConfig)
    /// producing a clean pure WireGuard config suitable for `wg setconf`.
    /// </summary>
    public string SerializeForWgSetConf()
    {
        var allowedInterfaceKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "PrivateKey", "ListenPort", "FwMark"
        };
        var allowedPeerKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "PublicKey", "PresharedKey", "AllowedIPs", "Endpoint", "PersistentKeepalive"
        };

        var sb = new StringBuilder();
        sb.AppendLine("[Interface]");
        foreach (var e in Interface.Entries)
        {
            if (allowedInterfaceKeys.Contains(e.Key))
                sb.Append(e.Key).Append(" = ").AppendLine(e.Value);
        }

        foreach (var p in Peers)
        {
            sb.AppendLine();
            sb.AppendLine("[Peer]");
            foreach (var e in p.Entries)
            {
                if (allowedPeerKeys.Contains(e.Key))
                    sb.Append(e.Key).Append(" = ").AppendLine(e.Value);
            }
        }

        return sb.ToString();
    }

    public TunnelConfig Clone()
    {
        return new TunnelConfig
        {
            Interface = Interface.Clone(),
            Peers = Peers.Select(p => p.Clone()).ToList()
        };
    }
}

public enum TunnelStatus
{
    Stopped,
    Starting,
    Running,
    Stopping,
    Error
}

public static class TunnelStatusExtensions
{
    public static string ToGermanLabel(this TunnelStatus status) => status switch
    {
        TunnelStatus.Stopped => "Gestoppt",
        TunnelStatus.Starting => "Startet …",
        TunnelStatus.Running => "Aktiv",
        TunnelStatus.Stopping => "Stoppt …",
        TunnelStatus.Error => "Fehler",
        _ => "Unbekannt"
    };
}

public sealed class TunnelStats
{
    public long Rx { get; set; }
    public long Tx { get; set; }
    public DateTimeOffset? LastHandshake { get; set; }
    public string? Endpoint { get; set; }
    public List<string> AllowedIPs { get; set; } = new();
    public int? ListenPort { get; set; }
}

public sealed class TunnelInfo
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public TunnelConfig Config { get; set; } = new();
    public TunnelStatus Status { get; set; } = TunnelStatus.Stopped;
    public string? ErrorMessage { get; set; }
    public TunnelStats Stats { get; set; } = new();
    public string? InterfaceName { get; set; }
    public List<string> Dependencies { get; set; } = new();
    public string Alias { get; set; } = "";

    public string DisplayName => string.IsNullOrWhiteSpace(Alias) ? Name : Alias.Trim();
}

public static class ByteFormatter
{
    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) bytes = 0;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int idx = 0;
        while (value >= 1024.0 && idx < units.Length - 1)
        {
            value /= 1024.0;
            idx++;
        }
        return idx == 0
            ? $"{bytes.ToString("N0", CultureInfo.GetCultureInfo("de-DE"))} B"
            : $"{value.ToString(value >= 100 ? "F0" : "F1", CultureInfo.GetCultureInfo("de-DE"))} {units[idx]}";
    }
}
