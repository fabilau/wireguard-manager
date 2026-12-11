using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace WireguardManager.Core;

public enum AutostartPlatform
{
    Windows,
    Linux,
    MacOS
}

public sealed class AutostartManager
{
    public const string AppId = "wireguard-manager";
    public const string WindowsRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string WindowsValueName = "WireguardManager";
    public const string MacLaunchAgentLabel = "de.gx10.wireguard-manager";

    private readonly AutostartPlatform _platform;
    private readonly string? _customDir;

    public AutostartManager(AutostartPlatform? platformOverride = null, string? customDir = null)
    {
        _platform = platformOverride ?? DetectPlatform();
        _customDir = customDir;
    }

    public static AutostartPlatform DetectPlatform()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return AutostartPlatform.Windows;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            return AutostartPlatform.MacOS;
        return AutostartPlatform.Linux;
    }

    public static string ResolveCurrentExecutablePath()
    {
        var path = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(path))
            return path;
        return Path.Combine(AppContext.BaseDirectory,
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "WireguardManager.exe" : "WireguardManager");
    }

    public string GetEntryLocation() => _platform switch
    {
        AutostartPlatform.Windows => $@"HKCU\{WindowsRunKeyPath}\{WindowsValueName}",
        AutostartPlatform.MacOS => GetMacPlistPath(),
        _ => GetLinuxDesktopPath()
    };

    public string GetLinuxDesktopPath()
    {
        if (!string.IsNullOrEmpty(_customDir))
            return Path.Combine(_customDir, $"{AppId}.desktop");

        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrWhiteSpace(xdg))
            xdg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(xdg, "autostart", $"{AppId}.desktop");
    }

    public string GetMacPlistPath()
    {
        if (!string.IsNullOrEmpty(_customDir))
            return Path.Combine(_customDir, $"{MacLaunchAgentLabel}.plist");

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, "Library", "LaunchAgents", $"{MacLaunchAgentLabel}.plist");
    }

    public bool IsEnabled()
    {
        try
        {
            return _platform switch
            {
                AutostartPlatform.Windows => IsWindowsEnabled(),
                AutostartPlatform.MacOS => File.Exists(GetMacPlistPath()),
                _ => File.Exists(GetLinuxDesktopPath())
            };
        }
        catch
        {
            return false;
        }
    }

    public (bool Ok, string Message) SetEnabled(bool enabled, string? executablePath = null)
    {
        var exe = string.IsNullOrWhiteSpace(executablePath) ? ResolveCurrentExecutablePath() : executablePath.Trim();
        try
        {
            return _platform switch
            {
                AutostartPlatform.Windows => SetWindowsEnabled(enabled, exe),
                AutostartPlatform.MacOS => SetMacEnabled(enabled, exe),
                _ => SetLinuxEnabled(enabled, exe)
            };
        }
        catch (Exception ex)
        {
            return (false, $"Autostart konnte nicht geändert werden: {ex.Message}");
        }
    }

    private (bool Ok, string Message) SetLinuxEnabled(bool enabled, string exePath)
    {
        var path = GetLinuxDesktopPath();
        if (!enabled)
        {
            if (File.Exists(path))
                File.Delete(path);
            return (true, "Autostart deaktiviert.");
        }

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var escapedExec = exePath.Contains(' ') ? $"\"{exePath}\"" : exePath;
        var content =
$"""
[Desktop Entry]
Type=Application
Version=1.0
Name=WireGuard Manager
Comment=WireGuard VPN Manager mit Tray-Steuerung
Exec={escapedExec} --tray
Icon=wireguard-manager
Terminal=false
Categories=Network;Utility;
X-GNOME-Autostart-enabled=true
""";
        File.WriteAllText(path, content);
        return (true, $"Autostart aktiviert ({path}).");
    }

    private (bool Ok, string Message) SetMacEnabled(bool enabled, string exePath)
    {
        var path = GetMacPlistPath();
        if (!enabled)
        {
            if (File.Exists(path))
                File.Delete(path);
            return (true, "Autostart deaktiviert.");
        }

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var xmlExe = SecurityElement.Escape(exePath) ?? exePath;
        var plist =
$"""
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>Label</key>
    <string>{MacLaunchAgentLabel}</string>
    <key>ProgramArguments</key>
    <array>
        <string>{xmlExe}</string>
        <string>--tray</string>
    </array>
    <key>RunAtLoad</key>
    <true/>
    <key>KeepAlive</key>
    <false/>
</dict>
</plist>
""";
        File.WriteAllText(path, plist);
        return (true, $"Autostart aktiviert ({path}).");
    }

    private bool IsWindowsEnabled()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        return IsWindowsRegistryEnabled();
    }

    [SupportedOSPlatform("windows")]
    private static bool IsWindowsRegistryEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(WindowsRunKeyPath, writable: false);
        var val = key?.GetValue(WindowsValueName) as string;
        return !string.IsNullOrWhiteSpace(val);
    }

    private (bool Ok, string Message) SetWindowsEnabled(bool enabled, string exePath)
    {
        if (!OperatingSystem.IsWindows())
            return (false, "Windows-Registry ist nur unter Windows verfügbar.");
        return SetWindowsRegistryEnabled(enabled, exePath);
    }

    [SupportedOSPlatform("windows")]
    private static (bool Ok, string Message) SetWindowsRegistryEnabled(bool enabled, string exePath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(WindowsRunKeyPath, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(WindowsRunKeyPath, writable: true);
        if (key is null)
            return (false, "Windows Autostart-Registryschlüssel konnte nicht geöffnet werden.");

        if (!enabled)
        {
            if (key.GetValue(WindowsValueName) is not null)
                key.DeleteValue(WindowsValueName, throwOnMissingValue: false);
            return (true, "Autostart deaktiviert.");
        }

        key.SetValue(WindowsValueName, $"\"{exePath}\" --tray", RegistryValueKind.String);
        return (true, $@"Autostart aktiviert (HKCU\{WindowsRunKeyPath}\{WindowsValueName}).");
    }
}
