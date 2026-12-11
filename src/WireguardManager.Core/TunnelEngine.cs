using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace WireguardManager.Core;

public sealed class TunnelEngine
{
    private readonly AppSettingsStore _settingsStore;
    private readonly HelperClient _helper;
    private readonly AutostartManager _autostart;
    private readonly bool _demoMode;
    private readonly ConcurrentDictionary<string, DemoTunnelState> _demoRunning = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    private AppSettings _settings;
    private List<TunnelInfo> _tunnels = new();
    private readonly List<string> _logLines = new();

    public event Action? StateChanged;

    public bool IsDemoMode => _demoMode;
    public string ConfigDir => string.IsNullOrWhiteSpace(_settings.ConfigDirOverride)
        ? ConfigDirectoryResolver.GetDefaultConfigDir()
        : _settings.ConfigDirOverride!;

    public bool HelperReady { get; private set; }
    public bool SessionUnlocked { get; private set; }
    public bool Busy { get; private set; }
    public string? Message { get; private set; }
    public bool IsReadyForControl => (HelperReady || _demoMode) && SessionUnlocked;
    public bool AutostartEnabled => _autostart.IsEnabled();
    public string AutostartLocation => _autostart.GetEntryLocation();

    public IReadOnlyList<TunnelInfo> Tunnels
    {
        get { lock (_lock) return _tunnels.ToList(); }
    }

    public int ActiveCount
    {
        get { lock (_lock) return _tunnels.Count(t => t.Status == TunnelStatus.Running); }
    }

    public IReadOnlyList<string> LogLines
    {
        get { lock (_lock) return _logLines.ToList(); }
    }

    public TunnelEngine(AppSettingsStore? settingsStore = null, HelperClient? helper = null, bool? demoMode = null, AutostartManager? autostart = null)
    {
        _settingsStore = settingsStore ?? new AppSettingsStore();
        _helper = helper ?? new HelperClient();
        _autostart = autostart ?? new AutostartManager();
        _demoMode = demoMode ?? string.Equals(Environment.GetEnvironmentVariable("WIREGUARD_MANAGER_DEMO"), "1", StringComparison.Ordinal);
        _settings = _settingsStore.Load();
    }

    public TunnelInfo? GetTunnel(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        lock (_lock)
            return _tunnels.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    public string DisplayName(string name)
    {
        var t = GetTunnel(name);
        if (t is not null && !string.IsNullOrWhiteSpace(t.Alias))
            return t.Alias.Trim();
        if (_settings.Aliases.TryGetValue(name, out var alias) && !string.IsNullOrWhiteSpace(alias))
            return alias.Trim();
        return name;
    }

    public void Log(string line)
    {
        var stamp = DateTime.Now.ToString("HH:mm:ss");
        lock (_lock)
        {
            _logLines.Add($"[{stamp}] {line}");
            if (_logLines.Count > 500)
                _logLines.RemoveAt(0);
        }
        Notify();
    }

    public void SetToast(string? message)
    {
        Message = message;
        Notify();
    }

    public void ClearToastIfMatch(string message)
    {
        if (Message == message)
        {
            Message = null;
            Notify();
        }
    }

    public async Task InitializeAsync(bool autoUnlock = true)
    {
        Busy = true;
        Notify();

        await CheckHelperAsync();
        await ReloadAsync();
        await PollStatusAsync();

        if (autoUnlock && (HelperReady || _demoMode) && !SessionUnlocked)
        {
            var (ok, msg) = await PlatformAuthenticator.VerifySessionOwnerAsync(_demoMode);
            SessionUnlocked = ok;
            Log(msg);
        }

        Busy = false;
        Notify();
    }

    public async Task<bool> CheckHelperAsync()
    {
        if (_demoMode)
        {
            HelperReady = true;
            Log("Demo-Backend aktiv (simulierter Tunnel-Betrieb ohne Kernel-TUN).");
            Notify();
            return true;
        }

        try
        {
            var resp = await _helper.SendAsync(new HelperRequest { Op = "ping" }, timeoutMs: 2500);
            HelperReady = resp.Ok;
            if (resp.Ok)
                Log($"Privileged Helper verbunden (v{resp.Version ?? "3.0"}, {resp.Platform ?? RuntimeInformation.OSDescription}).");
            else
                Log($"Helper nicht aktiv: {resp.Error}");
        }
        catch (Exception ex)
        {
            HelperReady = false;
            Log($"Helper nicht erreichbar: {ex.Message}");
        }

        Notify();
        return HelperReady;
    }

    public async Task AuthenticateSessionOnceAsync()
    {
        if (Busy) return;
        Busy = true;
        Notify();

        try
        {
            await CheckHelperAsync();
            var (ok, msg) = await PlatformAuthenticator.VerifySessionOwnerAsync(_demoMode);
            SessionUnlocked = ok;
            Log(msg);
            SetToast(msg);
        }
        finally
        {
            Busy = false;
            Notify();
        }
    }


    public (bool Ok, string Message) SetAutostart(bool enabled, string? executablePath = null)
    {
        var (ok, msg) = _autostart.SetEnabled(enabled, executablePath);
        if (ok)
        {
            _settings.AutostartEnabled = enabled;
            _settingsStore.Save(_settings);
        }
        Log(msg);
        SetToast(msg);
        Notify();
        return (ok, msg);
    }

    public async Task SetConfigDirOverrideAsync(string? dir)
    {
        _settings.ConfigDirOverride = string.IsNullOrWhiteSpace(dir) ? null : dir.Trim();
        _settingsStore.Save(_settings);
        Log($"Config-Verzeichnis gesetzt: {ConfigDir}");
        await ReloadAsync();
    }

    public async Task ReloadAsync()
    {
        var loaded = new List<TunnelInfo>();
        var dir = ConfigDir;
        bool loadedViaHelper = false;

        if (!_demoMode && HelperReady)
        {
            try
            {
                var resp = await _helper.SendAsync(new HelperRequest { Op = "list_configs", ConfigDir = dir }, timeoutMs: 5000);
                if (resp.Ok && resp.Configs is not null)
                {
                    foreach (var cf in resp.Configs.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
                        loaded.Add(BuildTunnelInfo(cf.Name, cf.Path, cf.Content));
                    loadedViaHelper = true;
                }
            }
            catch (Exception ex)
            {
                Log($"Helper list_configs Fallback auf lokalen Zugriff: {ex.Message}");
            }
        }

        if (!loadedViaHelper)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    var files = Directory.GetFiles(dir, "*.conf", SearchOption.TopDirectoryOnly)
                        .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase);
                    foreach (var file in files)
                    {
                        var name = Path.GetFileNameWithoutExtension(file);
                        var content = await File.ReadAllTextAsync(file);
                        loaded.Add(BuildTunnelInfo(name, file, content));
                    }
                }
            }
            catch (Exception ex)
            {
                Log($"Fehler beim Lesen von {dir}: {ex.Message}");
            }
        }

        lock (_lock)
        {
            var prevByName = _tunnels.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var item in loaded)
            {
                if (prevByName.TryGetValue(item.Name, out var prev))
                {
                    item.Status = prev.Status;
                    item.InterfaceName = prev.InterfaceName;
                    item.Stats = prev.Stats;
                    item.ErrorMessage = prev.ErrorMessage;
                }
            }
            _tunnels = loaded;
        }

        Notify();
    }

    private TunnelInfo BuildTunnelInfo(string name, string path, string content)
    {
        _settings.Aliases.TryGetValue(name, out var alias);
        _settings.Dependencies.TryGetValue(name, out var deps);
        return new TunnelInfo
        {
            Name = name,
            Path = path,
            Config = TunnelConfig.Parse(content),
            Alias = alias ?? "",
            Dependencies = deps is not null ? new List<string>(deps) : new List<string>()
        };
    }

    public async Task PollStatusAsync()
    {
        List<ActiveInterfaceDto>? activeList = null;

        if (_demoMode)
        {
            activeList = new List<ActiveInterfaceDto>();
            foreach (var kv in _demoRunning)
            {
                kv.Value.Rx += Random.Shared.Next(1200, 18500);
                kv.Value.Tx += Random.Shared.Next(600, 9200);
                activeList.Add(new ActiveInterfaceDto
                {
                    Name = kv.Key,
                    InterfaceName = kv.Value.InterfaceName,
                    Rx = kv.Value.Rx,
                    Tx = kv.Value.Tx,
                    LastHandshakeUnix = kv.Value.LastHandshake.ToUnixTimeSeconds(),
                    Endpoint = kv.Value.Endpoint,
                    AllowedIPs = kv.Value.AllowedIPs,
                    ListenPort = kv.Value.ListenPort
                });
            }
        }
        else if (HelperReady)
        {
            try
            {
                var resp = await _helper.SendAsync(new HelperRequest { Op = "status" }, timeoutMs: 4000);
                if (resp.Ok && resp.Active is not null)
                    activeList = resp.Active;
            }
            catch
            {
                // Transient poll miss; keep last known state until next poll
                return;
            }
        }

        if (activeList is null) return;

        var activeByName = activeList.ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
        var activeByIface = activeList.ToDictionary(a => a.InterfaceName, StringComparer.OrdinalIgnoreCase);

        lock (_lock)
        {
            foreach (var t in _tunnels)
            {
                ActiveInterfaceDto? match = null;
                if (activeByName.TryGetValue(t.Name, out var byN))
                    match = byN;
                else if (!string.IsNullOrEmpty(t.InterfaceName) && activeByIface.TryGetValue(t.InterfaceName, out var byI))
                    match = byI;

                if (match is not null)
                {
                    t.Status = TunnelStatus.Running;
                    t.InterfaceName = match.InterfaceName;
                    t.ErrorMessage = null;
                    t.Stats = new TunnelStats
                    {
                        Rx = match.Rx,
                        Tx = match.Tx,
                        LastHandshake = match.LastHandshakeUnix > 0
                            ? DateTimeOffset.FromUnixTimeSeconds(match.LastHandshakeUnix).ToLocalTime()
                            : null,
                        Endpoint = match.Endpoint,
                        AllowedIPs = match.AllowedIPs ?? new List<string>(),
                        ListenPort = match.ListenPort
                    };
                }
                else if (t.Status == TunnelStatus.Running)
                {
                    t.Status = TunnelStatus.Stopped;
                    t.InterfaceName = null;
                    t.Stats = new TunnelStats();
                }
            }
        }

        Notify();
    }

    public async Task StartAsync(string name)
    {
        var target = GetTunnel(name);
        if (target is null) return;

        if (!HelperReady && !_demoMode)
        {
            var err = "Privileged Helper ist nicht aktiv. Bitte zuerst über das Installationsskript einrichten.";
            target.Status = TunnelStatus.Error;
            target.ErrorMessage = err;
            Log($"Start von {name} abgebrochen: {err}");
            SetToast(err);
            return;
        }

        if (!SessionUnlocked)
        {
            await AuthenticateSessionOnceAsync();
            if (!SessionUnlocked) return;
        }

        List<string> order;
        try
        {
            Dictionary<string, IReadOnlyList<string>> depMap;
            lock (_lock)
                depMap = _tunnels.ToDictionary(t => t.Name, t => (IReadOnlyList<string>)t.Dependencies, StringComparer.OrdinalIgnoreCase);
            order = DependencyResolver.ResolveStartOrder(name, depMap);
        }
        catch (InvalidOperationException ex)
        {
            target.Status = TunnelStatus.Error;
            target.ErrorMessage = ex.Message;
            Log(ex.Message);
            SetToast(ex.Message);
            return;
        }

        if (order.Count > 1)
        {
            var chainText = string.Join(" → ", order.Select(DisplayName));
            Log($"Starte Abhängigkeitskette: {chainText}");
            SetToast($"Abhängigkeitskette: {chainText}");
        }

        foreach (var stepName in order)
        {
            var step = GetTunnel(stepName);
            if (step is null)
            {
                var err = $"Abhängigkeit „{stepName}“ nicht gefunden.";
                target.Status = TunnelStatus.Error;
                target.ErrorMessage = err;
                Log(err);
                SetToast(err);
                return;
            }

            if (step.Status == TunnelStatus.Running)
                continue;

            var ok = await StartSingleAsync(step);
            if (!ok)
            {
                if (!string.Equals(step.Name, target.Name, StringComparison.OrdinalIgnoreCase))
                {
                    var err = $"Abhängigkeit „{DisplayName(step.Name)}“ konnte nicht gestartet werden.";
                    target.Status = TunnelStatus.Error;
                    target.ErrorMessage = err;
                    SetToast(err);
                }
                return;
            }
        }

        await PollStatusAsync();
    }

    private async Task<bool> StartSingleAsync(TunnelInfo tunnel)
    {
        tunnel.Status = TunnelStatus.Starting;
        tunnel.ErrorMessage = null;
        Notify();
        Log($"Verbinde Tunnel „{DisplayName(tunnel.Name)}“ ({tunnel.Name}.conf) …");

        if (_demoMode)
        {
            await Task.Delay(350);
            var iface = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? tunnel.Name
                : $"wg-{tunnel.Name}";
            var ep = tunnel.Config.Peers.FirstOrDefault()?["Endpoint"] ?? "10.90.0.1:51820";
            var aips = (tunnel.Config.Peers.FirstOrDefault()?["AllowedIPs"] ?? "0.0.0.0/0")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
            _demoRunning[tunnel.Name] = new DemoTunnelState
            {
                InterfaceName = iface,
                Rx = Random.Shared.Next(24000, 180000),
                Tx = Random.Shared.Next(12000, 95000),
                LastHandshake = DateTimeOffset.Now,
                Endpoint = ep,
                AllowedIPs = aips,
                ListenPort = 51820 + _demoRunning.Count
            };
            tunnel.Status = TunnelStatus.Running;
            tunnel.InterfaceName = iface;
            Log($"Tunnel „{DisplayName(tunnel.Name)}“ aktiv auf {iface} (Demo-Backend).");
            SetToast($"{DisplayName(tunnel.Name)} verbunden");
            return true;
        }

        try
        {
            var resp = await _helper.SendAsync(new HelperRequest
            {
                Op = "up",
                Name = tunnel.Name,
                ConfigPath = tunnel.Path
            }, timeoutMs: 25000);

            if (resp.Ok)
            {
                tunnel.Status = TunnelStatus.Running;
                tunnel.InterfaceName = resp.InterfaceName ?? tunnel.Name;
                tunnel.ErrorMessage = null;
                Log($"Tunnel „{DisplayName(tunnel.Name)}“ aktiv ({tunnel.InterfaceName}).");
                SetToast($"{DisplayName(tunnel.Name)} verbunden");
                return true;
            }

            tunnel.Status = TunnelStatus.Error;
            tunnel.ErrorMessage = resp.Error ?? "Unbekannter Fehler beim Starten.";
            Log($"Fehler bei {tunnel.Name}: {tunnel.ErrorMessage}");
            SetToast($"Fehler: {tunnel.ErrorMessage}");
            return false;
        }
        catch (Exception ex)
        {
            tunnel.Status = TunnelStatus.Error;
            tunnel.ErrorMessage = ex.Message;
            Log($"Fehler bei {tunnel.Name}: {ex.Message}");
            SetToast($"Fehler: {ex.Message}");
            return false;
        }
    }

    public async Task StopAsync(string name)
    {
        var tunnel = GetTunnel(name);
        if (tunnel is null) return;

        tunnel.Status = TunnelStatus.Stopping;
        tunnel.ErrorMessage = null;
        Notify();
        Log($"Trenne Tunnel „{DisplayName(name)}“ …");

        if (_demoMode)
        {
            await Task.Delay(200);
            _demoRunning.TryRemove(name, out _);
            tunnel.Status = TunnelStatus.Stopped;
            tunnel.InterfaceName = null;
            tunnel.Stats = new TunnelStats();
            Log($"Tunnel „{DisplayName(name)}“ getrennt.");
            SetToast($"{DisplayName(name)} getrennt");
            return;
        }

        try
        {
            var resp = await _helper.SendAsync(new HelperRequest
            {
                Op = "down",
                Name = tunnel.Name,
                ConfigPath = tunnel.Path
            }, timeoutMs: 20000);

            if (resp.Ok)
            {
                tunnel.Status = TunnelStatus.Stopped;
                tunnel.InterfaceName = null;
                tunnel.Stats = new TunnelStats();
                Log($"Tunnel „{DisplayName(name)}“ getrennt.");
                SetToast($"{DisplayName(name)} getrennt");
            }
            else
            {
                tunnel.Status = TunnelStatus.Error;
                tunnel.ErrorMessage = resp.Error ?? "Fehler beim Trennen.";
                Log($"Fehler beim Trennen von {name}: {tunnel.ErrorMessage}");
                SetToast($"Fehler: {tunnel.ErrorMessage}");
            }
        }
        catch (Exception ex)
        {
            tunnel.Status = TunnelStatus.Error;
            tunnel.ErrorMessage = ex.Message;
            Log($"Fehler beim Trennen von {name}: {ex.Message}");
        }
    }

    public void SetAlias(string name, string alias)
    {
        var cleaned = alias.Trim();
        if (string.IsNullOrEmpty(cleaned) || string.Equals(cleaned, name, StringComparison.Ordinal))
            _settings.Aliases.Remove(name);
        else
            _settings.Aliases[name] = cleaned;

        _settingsStore.Save(_settings);

        var t = GetTunnel(name);
        if (t is not null)
            t.Alias = string.Equals(cleaned, name, StringComparison.Ordinal) ? "" : cleaned;

        Log(string.IsNullOrEmpty(cleaned)
            ? $"Alias für {name}.conf zurückgesetzt."
            : $"Alias für {name}.conf gesetzt: „{cleaned}“.");
        SetToast(string.IsNullOrEmpty(cleaned) ? $"Name zurückgesetzt ({name})" : $"Umbenannt in „{cleaned}“");
    }

    public (bool Ok, string? Error) SetDependencies(string name, IEnumerable<string> dependencies)
    {
        var list = dependencies
            .Where(d => !string.IsNullOrWhiteSpace(d) && !string.Equals(d, name, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Dictionary<string, IReadOnlyList<string>> currentMap;
        lock (_lock)
            currentMap = _tunnels.ToDictionary(t => t.Name, t => (IReadOnlyList<string>)t.Dependencies, StringComparer.OrdinalIgnoreCase);

        if (DependencyResolver.WouldCreateCycle(name, list, currentMap))
        {
            const string err = "Diese Auswahl würde eine zyklische Abhängigkeit erzeugen.";
            SetToast(err);
            return (false, err);
        }

        if (list.Count == 0)
            _settings.Dependencies.Remove(name);
        else
            _settings.Dependencies[name] = list;

        _settingsStore.Save(_settings);

        var t = GetTunnel(name);
        if (t is not null)
            t.Dependencies = list;

        Log($"Abhängigkeiten für {name} gespeichert: {(list.Count == 0 ? "keine" : string.Join(", ", list))}");
        SetToast("Abhängigkeiten gespeichert");
        return (true, null);
    }

    public async Task<bool> CreateConfigAsync(string rawName)
    {
        var name = SanitizeName(rawName);
        if (string.IsNullOrEmpty(name)) return false;

        var template = """
[Interface]
PrivateKey = 
Address = 10.0.0.2/24
DNS = 1.1.1.1

[Peer]
PublicKey = 
Endpoint = vpn.example.net:51820
AllowedIPs = 0.0.0.0/0, ::/0
PersistentKeepalive = 25
""";
        var ok = await WriteConfigFileAsync(name, template);
        if (ok)
        {
            Log($"Neue Config erstellt: {name}.conf");
            SetToast($"Config {name}.conf erstellt");
            await ReloadAsync();
        }
        return ok;
    }

    public async Task<bool> SaveConfigAsync(string name, TunnelConfig config)
    {
        var text = config.Serialize();
        var ok = await WriteConfigFileAsync(name, text);
        if (ok)
        {
            var t = GetTunnel(name);
            if (t is not null)
                t.Config = TunnelConfig.Parse(text);
            Log($"Config {name}.conf gespeichert.");
            SetToast($"{DisplayName(name)} gespeichert");
            Notify();
        }
        return ok;
    }

    public async Task<bool> DeleteConfigAsync(string name)
    {
        var t = GetTunnel(name);
        if (t is null) return false;

        if (t.Status == TunnelStatus.Running)
            await StopAsync(name);

        bool deleted = false;
        if (!_demoMode && HelperReady)
        {
            try
            {
                var resp = await _helper.SendAsync(new HelperRequest { Op = "delete_config", Name = name, ConfigDir = ConfigDir });
                deleted = resp.Ok;
            }
            catch { }
        }

        if (!deleted)
        {
            try
            {
                if (File.Exists(t.Path))
                {
                    File.Delete(t.Path);
                    deleted = true;
                }
            }
            catch (Exception ex)
            {
                Log($"Konnte {t.Path} nicht löschen: {ex.Message}");
                SetToast($"Löschen fehlgeschlagen: {ex.Message}");
                return false;
            }
        }

        if (deleted)
        {
            _settings.Aliases.Remove(name);
            _settings.Dependencies.Remove(name);
            _settingsStore.Save(_settings);
            Log($"Config {name}.conf gelöscht.");
            SetToast($"Config {name}.conf gelöscht");
            await ReloadAsync();
        }
        return deleted;
    }

    private async Task<bool> WriteConfigFileAsync(string name, string content)
    {
        var path = Path.Combine(ConfigDir, $"{name}.conf");

        if (!_demoMode && HelperReady)
        {
            try
            {
                var resp = await _helper.SendAsync(new HelperRequest
                {
                    Op = "write_config",
                    Name = name,
                    ConfigDir = ConfigDir,
                    Content = content
                });
                if (resp.Ok) return true;
            }
            catch { }
        }

        try
        {
            Directory.CreateDirectory(ConfigDir);
            await File.WriteAllTextAsync(path, content);
            return true;
        }
        catch (Exception ex)
        {
            Log($"Schreibfehler für {path}: {ex.Message}");
            SetToast($"Speichern fehlgeschlagen: {ex.Message}");
            return false;
        }
    }

    private static string SanitizeName(string raw)
    {
        var s = raw.Trim();
        if (s.EndsWith(".conf", StringComparison.OrdinalIgnoreCase))
            s = s[..^5];
        foreach (var ch in Path.GetInvalidFileNameChars().Concat(['/', '\\', ' ']))
            s = s.Replace(ch, '-');
        return s.Trim('-');
    }

    private void Notify() => StateChanged?.Invoke();

    private sealed class DemoTunnelState
    {
        public string InterfaceName { get; set; } = "";
        public long Rx { get; set; }
        public long Tx { get; set; }
        public DateTimeOffset LastHandshake { get; set; }
        public string? Endpoint { get; set; }
        public List<string> AllowedIPs { get; set; } = new();
        public int ListenPort { get; set; }
    }
}
