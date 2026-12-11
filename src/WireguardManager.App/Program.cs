using System.Runtime.InteropServices;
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
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            WriteCrashLog("AppDomain.UnhandledException", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            WriteCrashLog("TaskScheduler.UnobservedTaskException", e.Exception);
            e.SetObserved();
        };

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

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            WriteCrashLog("Main", ex);
            throw;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    internal static void WriteCrashLog(string source, Exception? ex)
    {
        if (ex is null) return;
        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string dir;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                dir = Path.Combine(home, "Library", "Logs", "WireguardManager");
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WireguardManager");
            else
                dir = Path.Combine(home, ".local", "state", "wireguard-manager");

            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "crash.log");
            var entry = $"[{DateTimeOffset.Now:O}] [{source}]\n{ex}\n\n";
            File.AppendAllText(path, entry);
            Console.Error.WriteLine(entry);
        }
        catch
        {
            // Never throw from crash logger
        }
    }
}
