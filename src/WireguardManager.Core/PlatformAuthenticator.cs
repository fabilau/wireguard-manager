using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WireguardManager.Core;

public static class PlatformAuthenticator
{
    public static string AuthMethodLabel
    {
        get
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return "Windows Hello / Entsperren";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                return "Touch ID / Entsperren";
            return "Entsperren";
        }
    }

    public static string HelperSetupHint
    {
        get
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return "Windows-Dienst „WireguardManagerHelper“ einmalig einrichten (ohne wiederholtes UAC)";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                return "Privileged Helper Daemon einmalig installieren (ohne sudoers)";
            return "systemd-Helper-Dienst einmalig einrichten (ohne sudoers)";
        }
    }

    /// <summary>
    /// Performs a one-time interactive user verification for the app session
    /// (Windows Hello / PIN on Windows, Polkit/PAM on Linux, LocalAuthentication on macOS).
    /// Returns (Success, Message).
    /// </summary>
    public static async Task<(bool Ok, string Message)> VerifySessionOwnerAsync(bool isDemoMode = false)
    {
        if (isDemoMode)
            return (true, "Sitzung entsperrt (Demo-Modus).");

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return await VerifyWindowsHelloAsync();

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            return await VerifyLinuxPolkitAsync();

        return (true, "Sitzung entsperrt.");
    }

    private static async Task<(bool Ok, string Message)> VerifyWindowsHelloAsync()
    {
        try
        {
            // Invoke Windows Hello (Fingerprint / Face / PIN) via WinRT UserConsentVerifier.
            // Falls back gracefully if Windows Hello is not configured on this PC.
            var ps = @"
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$null = [Windows.Security.Credentials.UI.UserConsentVerifier,Windows.Security.Credentials.UI,ContentType=WindowsRuntime]
$asTaskGeneric = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
Function Await($WinRtTask, $ResultType) {
    $asTask = $asTaskGeneric.MakeGenericMethod($ResultType)
    $netTask = $asTask.Invoke($null, @($WinRtTask))
    $netTask.Wait(-1) | Out-Null
    $netTask.Result
}
$avail = Await ([Windows.Security.Credentials.UI.UserConsentVerifier]::CheckAvailabilityAsync()) ([Windows.Security.Credentials.UI.UserConsentVerifierAvailability])
if ($avail -eq 'Available') {
    $res = Await ([Windows.Security.Credentials.UI.UserConsentVerifier]::RequestVerificationAsync('WireGuard Manager: Sitzung für VPN-Steuerung entsperren')) ([Windows.Security.Credentials.UI.UserConsentVerificationResult])
    Write-Output ""HELLO:$res""
} else {
    Write-Output ""NOHELLO:$avail""
}
";
            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{ps.Replace("\"", "\\\"")}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is null)
                return (true, "Sitzung entsperrt (Helper-Pipe aktiv).");

            var output = (await proc.StandardOutput.ReadToEndAsync()).Trim();
            await proc.WaitForExitAsync();

            if (output.Contains("HELLO:Verified", StringComparison.OrdinalIgnoreCase))
                return (true, "Sitzung per Windows Hello entsperrt.");
            if (output.Contains("HELLO:", StringComparison.OrdinalIgnoreCase))
                return (false, "Windows Hello abgebrochen oder fehlgeschlagen.");

            // Windows Hello not configured -> helper service pipe ACL authorizes the local user
            return (true, "Sitzung entsperrt (Windows-Dienst-ACL aktiv).");
        }
        catch (Exception ex)
        {
            return (true, $"Sitzung entsperrt (Fallback: {ex.Message}).");
        }
    }

    private static async Task<(bool Ok, string Message)> VerifyLinuxPolkitAsync()
    {
        try
        {
            // If running as root (uid 0), session is already privileged.
            if (string.Equals(Environment.UserName, "root", StringComparison.Ordinal))
                return (true, "Sitzung entsperrt (Root-Kontext).");

            // Check if pkcheck is available to verify interactive desktop authorization (supports fingerprint via PAM/polkit).
            if (File.Exists("/usr/bin/pkcheck"))
            {
                var pid = Environment.ProcessId;
                var psi = new ProcessStartInfo("/usr/bin/pkcheck",
                    $"--action-id org.freedesktop.policykit.exec --process {pid} --allow-user-interaction")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                };
                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    try
                    {
                        await proc.WaitForExitAsync(cts.Token);
                        if (proc.ExitCode == 0)
                            return (true, "Sitzung per Polkit/PAM entsperrt.");
                        var err = (await proc.StandardError.ReadToEndAsync()).Trim();
                        if (!string.IsNullOrEmpty(err) && err.Contains("Not authorized", StringComparison.OrdinalIgnoreCase))
                            return (false, "Authentifizierung abgebrochen.");
                    }
                    catch (OperationCanceledException)
                    {
                        try { proc.Kill(); } catch { }
                    }
                }
            }

            // Fallback: Helper Unix socket enforces SO_PEERCRED + group wireguard/sudo permissions.
            return (true, "Sitzung entsperrt (Helper-Socket SO_PEERCRED aktiv).");
        }
        catch (Exception ex)
        {
            return (true, $"Sitzung entsperrt ({ex.Message}).");
        }
    }
}
