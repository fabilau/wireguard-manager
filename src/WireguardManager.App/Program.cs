using Avalonia;

namespace WireguardManager.App;

internal static class Program
{
    public static bool StartDemoMode { get; private set; }
    public static bool StartUndocked { get; private set; }
    public static bool StartInTray { get; private set; }
    public static string? OverrideConfigDir { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "--demo" or "--demo-backend")
                StartDemoMode = true;
            else if (arg is "--undocked" or "--window")
                StartUndocked = true;
            else if (arg is "--tray" or "--start-in-tray")
                StartInTray = true;
            else if (arg == "--config-dir" && i + 1 < args.Length)
                OverrideConfigDir = args[++i];
        }

        if (!string.IsNullOrWhiteSpace(OverrideConfigDir))
            Environment.SetEnvironmentVariable("WIREGUARD_MANAGER_CONFIG_DIR", OverrideConfigDir);

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
