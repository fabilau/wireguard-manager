using System.Runtime.InteropServices;
using System.Text.Json;

namespace WireguardManager.Core;

public sealed class AppSettings
{
    public Dictionary<string, string> Aliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> Dependencies { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? ConfigDirOverride { get; set; }
    public bool StartUndocked { get; set; }
    public bool AutostartEnabled { get; set; }
}

public static class ConfigDirectoryResolver
{
    public static string GetDefaultConfigDir()
    {
        var env = Environment.GetEnvironmentVariable("WIREGUARD_MANAGER_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(env))
            return env.Trim();

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            var progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (string.IsNullOrWhiteSpace(progData)) progData = @"C:\ProgramData";
            return Path.Combine(progData, "WireGuard", "Configurations");
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            return "/opt/homebrew/etc/wireguard";

        return "/etc/wireguard";
    }

    public static string GetSettingsFilePath()
    {
        var env = Environment.GetEnvironmentVariable("WIREGUARD_MANAGER_SETTINGS");
        if (!string.IsNullOrWhiteSpace(env))
            return env.Trim();

        string baseDir;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            baseDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(baseDir)) baseDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(baseDir, "WireguardManager", "settings.json");
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Application Support", "WireguardManager", "settings.json");
        }

        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrWhiteSpace(xdg))
            xdg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(xdg, "wireguard-manager", "settings.json");
    }
}

public sealed class AppSettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string FilePath { get; }

    public AppSettingsStore(string? filePath = null)
    {
        FilePath = filePath ?? ConfigDirectoryResolver.GetSettingsFilePath();
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts);
                if (loaded is not null)
                {
                    loaded.Aliases ??= new(StringComparer.OrdinalIgnoreCase);
                    loaded.Dependencies ??= new(StringComparer.OrdinalIgnoreCase);
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to fresh settings if file is unreadable
        }
        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(settings, JsonOpts);
        File.WriteAllText(FilePath, json);
    }
}
