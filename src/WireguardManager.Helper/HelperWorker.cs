using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WireguardManager.Core;

namespace WireguardManager.Helper;

public sealed class HelperWorker : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly ILogger<HelperWorker> _logger;
    private readonly WireGuardOsDriver _driver = new();

    public HelperWorker(ILogger<HelperWorker> logger)
    {
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            await RunWindowsNamedPipeServerAsync(stoppingToken);
        else
            await RunUnixSocketServerAsync(stoppingToken);
    }

    [SupportedOSPlatform("windows")]
    private async Task RunWindowsNamedPipeServerAsync(CancellationToken ct)
    {
        var pipeName = HelperEndpointDefaults.GetWindowsPipeName();
        _logger.LogInformation("WireGuard Manager Helper Windows-Dienst startet Named Pipe: {Pipe}", pipeName);

        while (!ct.IsCancellationRequested)
        {
            var security = new PipeSecurity();
            security.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                PipeAccessRights.ReadWrite, AccessControlType.Allow));

            var server = NamedPipeServerStreamAcl.Create(
                pipeName,
                PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                4096,
                4096,
                security);

            try
            {
                await server.WaitForConnectionAsync(ct);
                _ = Task.Run(async () =>
                {
                    await using (server)
                    {
                        await HandleStreamAsync(server, ct);
                    }
                }, ct);
            }
            catch (OperationCanceledException)
            {
                await server.DisposeAsync();
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Fehler beim Akzeptieren einer Named-Pipe-Verbindung.");
                await server.DisposeAsync();
                await Task.Delay(250, ct);
            }
        }
    }

    private async Task RunUnixSocketServerAsync(CancellationToken ct)
    {
        var sockPath = HelperEndpointDefaults.GetUnixSocketPath();
        var dir = Path.GetDirectoryName(sockPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        if (File.Exists(sockPath))
            File.Delete(sockPath);

        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(sockPath));
        listener.Listen(32);

        try
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                File.SetUnixFileMode(sockPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite |
                    UnixFileMode.GroupRead | UnixFileMode.GroupWrite |
                    UnixFileMode.OtherRead | UnixFileMode.OtherWrite);
            }
        }
        catch { }

        _logger.LogInformation("WireGuard Manager Helper lauscht auf Unix-Socket: {Socket}", sockPath);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var client = await listener.AcceptAsync(ct);
                _ = Task.Run(async () =>
                {
                    using (client)
                    await using (var ns = new NetworkStream(client, ownsSocket: false))
                    {
                        await HandleStreamAsync(ns, ct);
                    }
                }, ct);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            try { if (File.Exists(sockPath)) File.Delete(sockPath); } catch { }
        }
    }

    private async Task HandleStreamAsync(Stream stream, CancellationToken ct)
    {
        try
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(line)) return;

            var req = JsonSerializer.Deserialize<HelperRequest>(line, JsonOpts);
            var resp = req is null
                ? new HelperResponse { Ok = false, Error = "Ungültige JSON-Anfrage." }
                : await DispatchAsync(req, ct);

            var json = JsonSerializer.Serialize(resp, JsonOpts) + "\n";
            var bytes = Encoding.UTF8.GetBytes(json);
            await stream.WriteAsync(bytes, ct);
            await stream.FlushAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Fehler beim Verarbeiten einer Helper-Anfrage.");
        }
    }

    private async Task<HelperResponse> DispatchAsync(HelperRequest req, CancellationToken ct)
    {
        return req.Op.ToLowerInvariant() switch
        {
            "ping" => new HelperResponse
            {
                Ok = true,
                Version = "3.0.0",
                Platform = $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})"
            },
            "status" => await _driver.GetStatusAsync(ct),
            "list_configs" => _driver.ListConfigs(req.ConfigDir),
            "write_config" => _driver.WriteConfig(req.Name, req.ConfigDir, req.Content),
            "delete_config" => _driver.DeleteConfig(req.Name, req.ConfigDir),
            "up" => await _driver.UpAsync(req.Name, req.ConfigPath, ct),
            "down" => await _driver.DownAsync(req.Name, req.ConfigPath, ct),
            _ => new HelperResponse { Ok = false, Error = $"Unbekannte Operation: {req.Op}" }
        };
    }
}
