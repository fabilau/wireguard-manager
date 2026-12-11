using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using WireguardManager.Core;

namespace WireguardManager.Helper;

public sealed class WireGuardOsDriver
{
    private static readonly Regex SafeNameRegex = new(@"^[A-Za-z0-9_.\-]{1,64}$", RegexOptions.Compiled);
    private readonly ConcurrentDictionary<string, string> _macUtunMap = new(StringComparer.OrdinalIgnoreCase);

    public string DefaultConfigDir { get; } = ConfigDirectoryResolver.GetDefaultConfigDir();

    public static bool IsSafeName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && SafeNameRegex.IsMatch(name);

    public string ResolveConfigDir(string? requested)
    {
        if (string.IsNullOrWhiteSpace(requested))
            return DefaultConfigDir;
        return Path.GetFullPath(requested.Trim());
    }

    public HelperResponse ListConfigs(string? requestedDir)
    {
        try
        {
            var dir = ResolveConfigDir(requestedDir);
            var list = new List<ConfigFileDto>();
            if (Directory.Exists(dir))
            {
                foreach (var file in Directory.GetFiles(dir, "*.conf", SearchOption.TopDirectoryOnly).OrderBy(f => f))
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    if (!IsSafeName(name)) continue;
                    list.Add(new ConfigFileDto
                    {
                        Name = name,
                        Path = file,
                        Content = File.ReadAllText(file)
                    });
                }
            }
            return new HelperResponse { Ok = true, Configs = list };
        }
        catch (Exception ex)
        {
            return new HelperResponse { Ok = false, Error = ex.Message };
        }
    }

    public HelperResponse WriteConfig(string? name, string? requestedDir, string? content)
    {
        if (!IsSafeName(name))
            return new HelperResponse { Ok = false, Error = "Ungültiger Tunnelname." };
        if (content is null)
            return new HelperResponse { Ok = false, Error = "Kein Config-Inhalt übergeben." };

        try
        {
            var dir = ResolveConfigDir(requestedDir);
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"{name}.conf");
            File.WriteAllText(path, content);
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
            }
            return new HelperResponse { Ok = true, Message = $"Gespeichert: {path}" };
        }
        catch (Exception ex)
        {
            return new HelperResponse { Ok = false, Error = ex.Message };
        }
    }

    public HelperResponse DeleteConfig(string? name, string? requestedDir)
    {
        if (!IsSafeName(name))
            return new HelperResponse { Ok = false, Error = "Ungültiger Tunnelname." };

        try
        {
            var dir = ResolveConfigDir(requestedDir);
            var path = Path.Combine(dir, $"{name}.conf");
            if (File.Exists(path))
                File.Delete(path);
            return new HelperResponse { Ok = true };
        }
        catch (Exception ex)
        {
            return new HelperResponse { Ok = false, Error = ex.Message };
        }
    }

    public async Task<HelperResponse> GetStatusAsync(CancellationToken ct)
    {
        var wgExe = FindExecutable(RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? [@"C:\Program Files\WireGuard\wg.exe", @"C:\Program Files (x86)\WireGuard\wg.exe", "wg.exe"]
            : ["/usr/bin/wg", "/usr/local/bin/wg", "/opt/homebrew/bin/wg", "wg"]);

        if (wgExe is null)
            return new HelperResponse { Ok = true, Active = new List<ActiveInterfaceDto>() };

        var (code, stdout, _) = await RunProcessAsync(wgExe, ["show", "all", "dump"], ct);
        if (code != 0)
            return new HelperResponse { Ok = true, Active = new List<ActiveInterfaceDto>() };

        var parsed = WgDumpParser.ParseAllDump(stdout);
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            var reverse = _macUtunMap.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.OrdinalIgnoreCase);
            foreach (var item in parsed)
            {
                if (reverse.TryGetValue(item.InterfaceName, out var tunnelName))
                    item.Name = tunnelName;
            }
        }
        return new HelperResponse { Ok = true, Active = parsed };
    }

    public async Task<HelperResponse> UpAsync(string? name, string? configPath, CancellationToken ct)
    {
        if (!IsSafeName(name))
            return new HelperResponse { Ok = false, Error = "Ungültiger Tunnelname." };

        var conf = !string.IsNullOrWhiteSpace(configPath) && File.Exists(configPath)
            ? Path.GetFullPath(configPath)
            : Path.Combine(DefaultConfigDir, $"{name}.conf");

        if (!File.Exists(conf))
            return new HelperResponse { Ok = false, Error = $"Config-Datei nicht gefunden: {conf}" };

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return await UpWindowsAsync(name!, conf, ct);

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            return await UpMacOsAsync(name!, conf, ct);

        return await UpLinuxAsync(name!, conf, ct);
    }

    public async Task<HelperResponse> DownAsync(string? name, string? configPath, CancellationToken ct)
    {
        if (!IsSafeName(name))
            return new HelperResponse { Ok = false, Error = "Ungültiger Tunnelname." };

        var conf = !string.IsNullOrWhiteSpace(configPath) && File.Exists(configPath)
            ? Path.GetFullPath(configPath)
            : Path.Combine(DefaultConfigDir, $"{name}.conf");

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return await DownWindowsAsync(name!, ct);

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            return await DownMacOsAsync(name!, ct);

        return await DownLinuxAsync(name!, conf, ct);
    }

    private async Task<HelperResponse> UpWindowsAsync(string name, string confPath, CancellationToken ct)
    {
        var wgApp = FindExecutable([@"C:\Program Files\WireGuard\wireguard.exe", @"C:\Program Files (x86)\WireGuard\wireguard.exe", "wireguard.exe"]);
        if (wgApp is null)
            return new HelperResponse { Ok = false, Error = "WireGuard für Windows nicht gefunden (bitte von wireguard.com/install installieren)." };

        var (code, stdout, stderr) = await RunProcessAsync(wgApp, ["/installtunnelservice", confPath], ct);
        if (code != 0)
            return new HelperResponse { Ok = false, Error = $"wireguard.exe Exit {code}: {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim()}" };

        return new HelperResponse { Ok = true, InterfaceName = name };
    }

    private async Task<HelperResponse> DownWindowsAsync(string name, CancellationToken ct)
    {
        var wgApp = FindExecutable([@"C:\Program Files\WireGuard\wireguard.exe", @"C:\Program Files (x86)\WireGuard\wireguard.exe", "wireguard.exe"]);
        if (wgApp is null)
            return new HelperResponse { Ok = false, Error = "WireGuard für Windows nicht gefunden." };

        var (code, stdout, stderr) = await RunProcessAsync(wgApp, ["/uninstalltunnelservice", name], ct);
        if (code != 0)
            return new HelperResponse { Ok = false, Error = $"wireguard.exe Exit {code}: {(string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim()}" };

        return new HelperResponse { Ok = true };
    }

    private async Task<HelperResponse> UpMacOsAsync(string name, string confPath, CancellationToken ct)
    {
        var wgGo = FindExecutable(["/opt/homebrew/bin/wireguard-go", "/usr/local/bin/wireguard-go", "wireguard-go"]);
        var wgExe = FindExecutable(["/opt/homebrew/bin/wg", "/usr/local/bin/wg", "wg"]);
        if (wgGo is null || wgExe is null)
            return new HelperResponse { Ok = false, Error = "wireguard-go oder wg nicht gefunden (brew install wireguard-go wireguard-tools)." };

        var cfg = TunnelConfig.Parse(await File.ReadAllTextAsync(confPath, ct));
        var tunNameFile = Path.Combine(Path.GetTempPath(), $"wgm-tun-{name}-{Guid.NewGuid():N}.txt");
        var tmpWgConf = Path.Combine(Path.GetTempPath(), $"wgm-mac-{name}-{Guid.NewGuid():N}.conf");

        try
        {
            await File.WriteAllTextAsync(tmpWgConf, cfg.SerializeForWgSetConf(), ct);

            var psi = new ProcessStartInfo(wgGo)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("utun");
            psi.Environment["WG_TUN_NAME_FILE"] = tunNameFile;
            using (var proc = Process.Start(psi))
            {
                if (proc is null)
                    return new HelperResponse { Ok = false, Error = "wireguard-go konnte nicht gestartet werden." };
                await proc.WaitForExitAsync(ct);
                if (proc.ExitCode != 0)
                {
                    var err = await proc.StandardError.ReadToEndAsync(ct);
                    return new HelperResponse { Ok = false, Error = $"wireguard-go Exit {proc.ExitCode}: {err.Trim()}" };
                }
            }

            if (!File.Exists(tunNameFile))
                return new HelperResponse { Ok = false, Error = "wireguard-go hat keinen utun-Namen geschrieben." };

            var utun = (await File.ReadAllTextAsync(tunNameFile, ct)).Trim();
            var (c2, _, e2) = await RunProcessAsync(wgExe, ["setconf", utun, tmpWgConf], ct);
            if (c2 != 0)
            {
                try { File.Delete($"/var/run/wireguard/{utun}.sock"); } catch { }
                return new HelperResponse { Ok = false, Error = $"wg setconf fehlgeschlagen: {e2.Trim()}" };
            }

            var addrs = (cfg.Interface["Address"] ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var addr in addrs)
            {
                var ipOnly = addr.Split('/')[0];
                if (ipOnly.Contains(':'))
                    await RunProcessAsync("/sbin/ifconfig", [utun, "inet6", addr, "alias"], ct);
                else
                    await RunProcessAsync("/sbin/ifconfig", [utun, "inet", addr, ipOnly, "alias"], ct);
            }

            if (int.TryParse(cfg.Interface["MTU"], out var mtu) && mtu > 0)
                await RunProcessAsync("/sbin/ifconfig", [utun, "mtu", mtu.ToString()], ct);

            await RunProcessAsync("/sbin/ifconfig", [utun, "up"], ct);

            foreach (var peer in cfg.Peers)
            {
                var aips = (peer["AllowedIPs"] ?? "")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var cidr in aips)
                {
                    if (cidr == "0.0.0.0/0")
                    {
                        await RunProcessAsync("/sbin/route", ["-q", "-n", "add", "-inet", "0.0.0.0/1", "-interface", utun], ct);
                        await RunProcessAsync("/sbin/route", ["-q", "-n", "add", "-inet", "128.0.0.0/1", "-interface", utun], ct);
                    }
                    else if (cidr == "::/0")
                    {
                        await RunProcessAsync("/sbin/route", ["-q", "-n", "add", "-inet6", "::/1", "-interface", utun], ct);
                        await RunProcessAsync("/sbin/route", ["-q", "-n", "add", "-inet6", "8000::/1", "-interface", utun], ct);
                    }
                    else if (cidr.Contains(':'))
                    {
                        await RunProcessAsync("/sbin/route", ["-q", "-n", "add", "-inet6", cidr, "-interface", utun], ct);
                    }
                    else
                    {
                        await RunProcessAsync("/sbin/route", ["-q", "-n", "add", "-inet", cidr, "-interface", utun], ct);
                    }
                }
            }

            _macUtunMap[name] = utun;
            return new HelperResponse { Ok = true, InterfaceName = utun };
        }
        finally
        {
            try { File.Delete(tunNameFile); } catch { }
            try { File.Delete(tmpWgConf); } catch { }
        }
    }

    private async Task<HelperResponse> DownMacOsAsync(string name, CancellationToken ct)
    {
        if (_macUtunMap.TryRemove(name, out var utun))
        {
            await RunProcessAsync("/sbin/ifconfig", [utun, "down"], ct);
            var sock = $"/var/run/wireguard/{utun}.sock";
            if (File.Exists(sock))
                File.Delete(sock);
            return new HelperResponse { Ok = true };
        }
        var directSock = $"/var/run/wireguard/{name}.sock";
        if (File.Exists(directSock))
        {
            File.Delete(directSock);
            return new HelperResponse { Ok = true };
        }
        return new HelperResponse { Ok = true };
    }

    private async Task<HelperResponse> UpLinuxAsync(string name, string confPath, CancellationToken ct)
    {
        var wgQuick = FindExecutable(["/usr/bin/wg-quick", "/usr/sbin/wg-quick", "/usr/local/bin/wg-quick", "wg-quick"]);
        if (wgQuick is not null)
        {
            var (code, stdout, stderr) = await RunProcessAsync(wgQuick, ["up", confPath], ct);
            if (code == 0)
                return new HelperResponse { Ok = true, InterfaceName = name };

            var err = (string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim();
            return new HelperResponse { Ok = false, Error = $"wg-quick up Exit {code}: {err}" };
        }

        var ipExe = FindExecutable(["/usr/sbin/ip", "/sbin/ip", "/usr/bin/ip", "ip"]);
        var wgExe = FindExecutable(["/usr/bin/wg", "/usr/local/bin/wg", "wg"]);
        if (ipExe is null || wgExe is null)
            return new HelperResponse { Ok = false, Error = "wireguard-tools (wg / ip) sind auf diesem System nicht installiert." };

        var cfg = TunnelConfig.Parse(await File.ReadAllTextAsync(confPath, ct));
        var tmpWgConf = Path.Combine(Path.GetTempPath(), $"wgm-{name}-{Guid.NewGuid():N}.conf");
        try
        {
            await File.WriteAllTextAsync(tmpWgConf, cfg.SerializeForWgSetConf(), ct);
            var (c1, _, e1) = await RunProcessAsync(ipExe, ["link", "add", "dev", name, "type", "wireguard"], ct);
            if (c1 != 0)
            {
                var wgGo = FindExecutable(["/usr/bin/wireguard-go", "/usr/local/bin/wireguard-go", "wireguard-go"]);
                if (wgGo is null)
                    return new HelperResponse { Ok = false, Error = $"ip link add fehlgeschlagen: {e1.Trim()}" };
                var (cg, _, eg) = await RunProcessAsync(wgGo, [name], ct);
                if (cg != 0)
                    return new HelperResponse { Ok = false, Error = $"wireguard-go fehlgeschlagen: {eg.Trim()}" };
            }

            var (c2, _, e2) = await RunProcessAsync(wgExe, ["setconf", name, tmpWgConf], ct);
            if (c2 != 0)
            {
                await RunProcessAsync(ipExe, ["link", "del", "dev", name], ct);
                return new HelperResponse { Ok = false, Error = $"wg setconf fehlgeschlagen: {e2.Trim()}" };
            }

            var addrs = (cfg.Interface["Address"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var addr in addrs)
                await RunProcessAsync(ipExe, ["address", "add", addr, "dev", name], ct);

            if (int.TryParse(cfg.Interface["MTU"], out var mtu) && mtu > 0)
                await RunProcessAsync(ipExe, ["link", "set", "mtu", mtu.ToString(), "dev", name], ct);

            await RunProcessAsync(ipExe, ["link", "set", "up", "dev", name], ct);

            foreach (var peer in cfg.Peers)
            {
                var aips = (peer["AllowedIPs"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var cidr in aips)
                {
                    if (cidr == "0.0.0.0/0")
                    {
                        await RunProcessAsync(ipExe, ["route", "replace", "0.0.0.0/1", "dev", name], ct);
                        await RunProcessAsync(ipExe, ["route", "replace", "128.0.0.0/1", "dev", name], ct);
                    }
                    else if (cidr == "::/0")
                    {
                        await RunProcessAsync(ipExe, ["-6", "route", "replace", "::/1", "dev", name], ct);
                        await RunProcessAsync(ipExe, ["-6", "route", "replace", "8000::/1", "dev", name], ct);
                    }
                    else if (cidr.Contains(':'))
                    {
                        await RunProcessAsync(ipExe, ["-6", "route", "replace", cidr, "dev", name], ct);
                    }
                    else
                    {
                        await RunProcessAsync(ipExe, ["route", "replace", cidr, "dev", name], ct);
                    }
                }
            }

            return new HelperResponse { Ok = true, InterfaceName = name };
        }
        finally
        {
            try { File.Delete(tmpWgConf); } catch { }
        }
    }

    private async Task<HelperResponse> DownLinuxAsync(string name, string confPath, CancellationToken ct)
    {
        var wgQuick = FindExecutable(["/usr/bin/wg-quick", "/usr/sbin/wg-quick", "/usr/local/bin/wg-quick", "wg-quick"]);
        if (wgQuick is not null && File.Exists(confPath))
        {
            var (code, stdout, stderr) = await RunProcessAsync(wgQuick, ["down", confPath], ct);
            if (code == 0) return new HelperResponse { Ok = true };
            var err = (string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim();
            return new HelperResponse { Ok = false, Error = $"wg-quick down Exit {code}: {err}" };
        }

        var ipExe = FindExecutable(["/usr/sbin/ip", "/sbin/ip", "/usr/bin/ip", "ip"]);
        if (ipExe is null)
            return new HelperResponse { Ok = false, Error = "ip-Befehl nicht gefunden." };

        var (c, _, e) = await RunProcessAsync(ipExe, ["link", "del", "dev", name], ct);
        return c == 0 ? new HelperResponse { Ok = true } : new HelperResponse { Ok = false, Error = e.Trim() };
    }

    private static string? FindExecutable(string[] candidates)
    {
        foreach (var c in candidates)
        {
            if (Path.IsPathRooted(c))
            {
                if (File.Exists(c)) return c;
            }
            else
            {
                var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    var full = Path.Combine(dir, c);
                    if (File.Exists(full)) return full;
                }
            }
        }
        return null;
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessAsync(
        string fileName, IEnumerable<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Prozess {fileName} konnte nicht gestartet werden.");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        return (proc.ExitCode, await stdoutTask, await stderrTask);
    }
}
