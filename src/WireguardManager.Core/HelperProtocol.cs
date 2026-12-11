using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WireguardManager.Core;

public sealed class HelperRequest
{
    [JsonPropertyName("op")]
    public string Op { get; set; } = "";

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("configPath")]
    public string? ConfigPath { get; set; }

    [JsonPropertyName("configDir")]
    public string? ConfigDir { get; set; }

    [JsonPropertyName("content")]
    public string? Content { get; set; }
}

public sealed class ActiveInterfaceDto
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("interfaceName")]
    public string InterfaceName { get; set; } = "";

    [JsonPropertyName("rx")]
    public long Rx { get; set; }

    [JsonPropertyName("tx")]
    public long Tx { get; set; }

    [JsonPropertyName("lastHandshakeUnix")]
    public long LastHandshakeUnix { get; set; }

    [JsonPropertyName("endpoint")]
    public string? Endpoint { get; set; }

    [JsonPropertyName("allowedIPs")]
    public List<string> AllowedIPs { get; set; } = new();

    [JsonPropertyName("listenPort")]
    public int? ListenPort { get; set; }
}

public sealed class ConfigFileDto
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("path")]
    public string Path { get; set; } = "";

    [JsonPropertyName("content")]
    public string Content { get; set; } = "";
}

public sealed class HelperResponse
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("version")]
    public string? Version { get; set; }

    [JsonPropertyName("platform")]
    public string? Platform { get; set; }

    [JsonPropertyName("interfaceName")]
    public string? InterfaceName { get; set; }

    [JsonPropertyName("active")]
    public List<ActiveInterfaceDto>? Active { get; set; }

    [JsonPropertyName("configs")]
    public List<ConfigFileDto>? Configs { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }
}

public static class HelperEndpointDefaults
{
    public const string DefaultLinuxSocketPath = "/run/wireguard-manager/helper.sock";
    public const string DefaultMacSocketPath = "/var/run/wireguard-manager/helper.sock";
    public const string DefaultUnixSocketPath = DefaultLinuxSocketPath;
    public const string DefaultWindowsPipeName = "WireguardManagerHelper";

    public static string GetUnixSocketPath()
    {
        var env = Environment.GetEnvironmentVariable("WIREGUARD_MANAGER_SOCKET");
        if (!string.IsNullOrWhiteSpace(env))
            return env.Trim();
        return RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
            ? DefaultMacSocketPath
            : DefaultLinuxSocketPath;
    }

    public static string GetWindowsPipeName()
    {
        var env = Environment.GetEnvironmentVariable("WIREGUARD_MANAGER_PIPE");
        return string.IsNullOrWhiteSpace(env) ? DefaultWindowsPipeName : env.Trim();
    }
}

public sealed class HelperClient
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public string UnixSocketPath { get; }
    public string WindowsPipeName { get; }

    public HelperClient(string? unixSocketPath = null, string? windowsPipeName = null)
    {
        UnixSocketPath = unixSocketPath ?? HelperEndpointDefaults.GetUnixSocketPath();
        WindowsPipeName = windowsPipeName ?? HelperEndpointDefaults.GetWindowsPipeName();
    }

    public async Task<HelperResponse> SendAsync(HelperRequest request, int timeoutMs = 15000, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);

        var payload = JsonSerializer.Serialize(request, JsonOpts) + "\n";
        var bytes = Encoding.UTF8.GetBytes(payload);

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return await SendViaNamedPipeAsync(bytes, cts.Token);

        return await SendViaUnixSocketAsync(bytes, cts.Token);
    }

    private async Task<HelperResponse> SendViaUnixSocketAsync(byte[] payload, CancellationToken ct)
    {
        if (!File.Exists(UnixSocketPath))
            return new HelperResponse { Ok = false, Error = $"Helper-Socket nicht gefunden ({UnixSocketPath})." };

        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(UnixSocketPath), ct);

        using var stream = new NetworkStream(socket, ownsSocket: false);
        await stream.WriteAsync(payload, ct);
        await stream.FlushAsync(ct);

        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        var line = await reader.ReadLineAsync(ct);
        if (string.IsNullOrWhiteSpace(line))
            return new HelperResponse { Ok = false, Error = "Leere Antwort vom Privileged Helper." };

        return JsonSerializer.Deserialize<HelperResponse>(line, JsonOpts)
               ?? new HelperResponse { Ok = false, Error = "Ungültige JSON-Antwort vom Helper." };
    }

    private async Task<HelperResponse> SendViaNamedPipeAsync(byte[] payload, CancellationToken ct)
    {
        using var pipe = new NamedPipeClientStream(".", WindowsPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(3000, ct);

        await pipe.WriteAsync(payload, ct);
        await pipe.FlushAsync(ct);

        using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
        var line = await reader.ReadLineAsync(ct);
        if (string.IsNullOrWhiteSpace(line))
            return new HelperResponse { Ok = false, Error = "Leere Antwort vom Windows-Helper-Dienst." };

        return JsonSerializer.Deserialize<HelperResponse>(line, JsonOpts)
               ?? new HelperResponse { Ok = false, Error = "Ungültige JSON-Antwort vom Windows-Helper-Dienst." };
    }
}
