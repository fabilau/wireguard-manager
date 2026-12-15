using WireguardManager.Core;
using Xunit;

namespace WireguardManager.Tests;

public sealed class WireguardManagerTests
{
    [Fact]
    public void TunnelConfig_RoundTrip_PreservesUnknownKeysAndStripsWgQuickForSetConf()
    {
        var raw = """
            [Interface]
            PrivateKey = AAAA
            Address = 10.10.0.2/24
            DNS = 1.1.1.1
            MTU = 1400
            PostUp = echo up
            CustomIfaceFlag = yes

            [Peer]
            PublicKey = BBBB
            Endpoint = vpn.example.net:51820
            AllowedIPs = 10.10.0.0/24
            PersistentKeepalive = 25
            CustomPeerTag = office-main
            """;

        var cfg = TunnelConfig.Parse(raw);
        Assert.Equal("AAAA", cfg.Interface["PrivateKey"]);
        Assert.Equal("1400", cfg.Interface["MTU"]);
        Assert.Equal("echo up", cfg.Interface["PostUp"]);
        Assert.Equal("yes", cfg.Interface["CustomIfaceFlag"]);
        Assert.Single(cfg.Peers);
        Assert.Equal("office-main", cfg.Peers[0]["CustomPeerTag"]);

        var serialized = cfg.Serialize();
        Assert.Contains("CustomIfaceFlag = yes", serialized);
        Assert.Contains("CustomPeerTag = office-main", serialized);

        var wgConf = cfg.SerializeForWgSetConf();
        Assert.Contains("PrivateKey = AAAA", wgConf);
        Assert.Contains("PublicKey = BBBB", wgConf);
        Assert.DoesNotContain("Address =", wgConf);
        Assert.DoesNotContain("DNS =", wgConf);
        Assert.DoesNotContain("PostUp =", wgConf);
        Assert.DoesNotContain("CustomPeerTag", wgConf);
    }

    [Fact]
    public void DependencyResolver_ResolvesChainAndDetectsCycles()
    {
        var deps = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["home"] = ["office"],
            ["office"] = ["bastion"],
            ["bastion"] = []
        };

        var order = DependencyResolver.ResolveStartOrder("home", deps);
        Assert.Equal(["bastion", "office", "home"], order);

        Assert.True(DependencyResolver.WouldCreateCycle("bastion", ["home"], deps));
        Assert.False(DependencyResolver.WouldCreateCycle("bastion", ["other"], deps));
    }

    [Fact]
    public void WgDumpParser_ParsesMultipleInterfacesAndStats()
    {
        var dump =
            "wg0\tpriv1\tpub1\t51820\toff\n" +
            "wg0\tpeerPub1\t(none)\t203.0.113.1:51820\t10.0.0.0/24,10.0.1.0/24\t1760000000\t1024\t2048\t25\n" +
            "wg1\tpriv2\tpub2\t51821\toff\n" +
            "wg1\tpeerPub2\t(none)\t(none)\t10.2.0.0/24\t0\t500\t750\toff\n";

        var list = WgDumpParser.ParseAllDump(dump);
        Assert.Equal(2, list.Count);

        var wg0 = list.Single(x => x.Name == "wg0");
        Assert.Equal(1024, wg0.Rx);
        Assert.Equal(2048, wg0.Tx);
        Assert.Equal(1760000000, wg0.LastHandshakeUnix);
        Assert.Equal("203.0.113.1:51820", wg0.Endpoint);
        Assert.Equal(2, wg0.AllowedIPs.Count);

        var wg1 = list.Single(x => x.Name == "wg1");
        Assert.Null(wg1.Endpoint);
        Assert.Equal(500, wg1.Rx);
        Assert.Equal(750, wg1.Tx);
    }

    [Fact]
    public void AutostartManager_LinuxAndMac_CreatesAndRemovesEntries()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "wgm-autostart-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            var linux = new AutostartManager(AutostartPlatform.Linux, tmp);
            Assert.False(linux.IsEnabled());
            var (ok1, _) = linux.SetEnabled(true, "/opt/wireguard-manager/WireguardManager");
            Assert.True(ok1);
            Assert.True(linux.IsEnabled());
            var desktopText = File.ReadAllText(linux.GetLinuxDesktopPath());
            Assert.Contains("Exec=/opt/wireguard-manager/WireguardManager --tray", desktopText);
            Assert.Contains("X-GNOME-Autostart-enabled=true", desktopText);

            var (ok2, _) = linux.SetEnabled(false);
            Assert.True(ok2);
            Assert.False(linux.IsEnabled());

            var mac = new AutostartManager(AutostartPlatform.MacOS, tmp);
            Assert.False(mac.IsEnabled());
            var (ok3, _) = mac.SetEnabled(true, "/Applications/Wireguard Manager.app/Contents/MacOS/WireguardManager");
            Assert.True(ok3);
            Assert.True(mac.IsEnabled());
            Assert.EndsWith("lrzs.fabi.wgmanager.plist", mac.GetMacPlistPath());
            var plistText = File.ReadAllText(mac.GetMacPlistPath());
            Assert.Contains("<string>lrzs.fabi.wgmanager</string>", plistText);
            Assert.Contains("<key>RunAtLoad</key>", plistText);
            Assert.Contains("<string>--tray</string>", plistText);

            var (ok4, _) = mac.SetEnabled(false);
            Assert.True(ok4);
            Assert.False(mac.IsEnabled());
        }
        finally
        {
            Directory.Delete(tmp, recursive: true);
        }
    }

    [Fact]
    public async Task TunnelEngine_AutoStartsDependenciesPersistsAliasAndEditsConfig()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "wgm-engine-" + Guid.NewGuid().ToString("N"));
        var confDir = Path.Combine(tmp, "configs");
        var settingsPath = Path.Combine(tmp, "settings.json");
        var autoDir = Path.Combine(tmp, "autostart");
        Directory.CreateDirectory(confDir);
        try
        {
            File.WriteAllText(Path.Combine(confDir, "office.conf"),
                "[Interface]\nPrivateKey = K1\nAddress = 10.91.0.2/24\n\n[Peer]\nPublicKey = P1\nEndpoint = 10.91.0.1:51820\nAllowedIPs = 10.91.0.0/24\n");
            File.WriteAllText(Path.Combine(confDir, "home.conf"),
                "[Interface]\nPrivateKey = K2\nAddress = 10.92.0.2/24\nCustomKey = keep-me\n\n[Peer]\nPublicKey = P2\nEndpoint = 10.92.0.1:51820\nAllowedIPs = 10.92.0.0/24\n");

            var store = new AppSettingsStore(settingsPath);
            var settings = store.Load();
            settings.ConfigDirOverride = confDir;
            store.Save(settings);

            var autostart = new AutostartManager(AutostartPlatform.Linux, autoDir);
            var engine = new TunnelEngine(store, demoMode: true, autostart: autostart);
            await engine.InitializeAsync(autoUnlock: true);

            Assert.Equal(2, engine.Tunnels.Count);

            // Alias without renaming file
            engine.SetAlias("office", "Büro (Hauptsitz)");
            Assert.Equal("Büro (Hauptsitz)", engine.DisplayName("office"));
            Assert.True(File.Exists(Path.Combine(confDir, "office.conf")));
            Assert.False(File.Exists(Path.Combine(confDir, "Büro (Hauptsitz).conf")));

            // Dependency: home requires office
            var (depOk, _) = engine.SetDependencies("home", ["office"]);
            Assert.True(depOk);
            var (cycOk, _) = engine.SetDependencies("office", ["home"]);
            Assert.False(cycOk);

            // Start home -> office auto-starts first, both active in parallel
            await engine.StartAsync("home");
            Assert.Equal(TunnelStatus.Running, engine.GetTunnel("office")!.Status);
            Assert.Equal(TunnelStatus.Running, engine.GetTunnel("home")!.Status);
            Assert.Equal(2, engine.ActiveCount);

            // Edit home config preserving CustomKey
            var cfg = engine.GetTunnel("home")!.Config.Clone();
            cfg.Interface["MTU"] = "1380";
            var saved = await engine.SaveConfigAsync("home", cfg);
            Assert.True(saved);
            var disk = File.ReadAllText(Path.Combine(confDir, "home.conf"));
            Assert.Contains("MTU = 1380", disk);
            Assert.Contains("CustomKey = keep-me", disk);

            // Autostart toggle
            Assert.False(engine.AutostartEnabled);
            var (aOk, _) = engine.SetAutostart(true, "/usr/local/bin/WireguardManager");
            Assert.True(aOk);
            Assert.True(engine.AutostartEnabled);
        }
        finally
        {
            Directory.Delete(tmp, recursive: true);
        }
    }

    [Fact]
    public void AppTrayMenu_NeverReassignsTrayIconMenuProperty()
    {
        // Regression test for macOS Avalonia.Native crash:
        // System.ArgumentException: The menu being updated does not match. (Parameter 'menu')
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "WireguardManager.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);

        var appCs = File.ReadAllText(Path.Combine(dir!.FullName, "src", "WireguardManager.App", "App.axaml.cs"));
        Assert.DoesNotContain("_trayIcon.Menu =", appCs);
        Assert.Contains("_trayMenu.Items.Clear()", appCs);
    }

    [Fact]
    public void MacOsDependencyView_StoresSelectionOutsideViewStructAndAvoidsRedundantPollPublishes()
    {
        // Regression test: DependencyView previously owned `@ObservedObject var dep = DepModel()` inline,
        // which reset the checkmark selection on every 2-second poll redraw of ContentView.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "WireguardManager.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);

        var editorSwift = File.ReadAllText(Path.Combine(dir!.FullName, "macos-native", "src", "EditorView.swift"));
        Assert.DoesNotContain("@ObservedObject var dep = DepModel()", editorSwift);
        Assert.DoesNotContain("class DepModel", editorSwift);
        Assert.Contains("ui.depSelected", editorSwift);

        var tmSwift = File.ReadAllText(Path.Combine(dir.FullName, "macos-native", "src", "TunnelManager.swift"));
        Assert.Contains("if PrivilegeManager.shared.helperReady != resp.ok", tmSwift);
    }

    [Fact]
    public void MacOsPackagingAndInstaller_EmbedsHelperInLaunchServicesAndSupportsFlatFallback()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "WireguardManager.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);

        var packageSh = File.ReadAllText(Path.Combine(dir!.FullName, "installers", "macos", "package.sh"));
        Assert.Contains("Contents/Library/LaunchServices/${HELPER_LABEL}", packageSh);
        Assert.Contains("unzip -Z1", packageSh);
        Assert.Contains("--verify-only", packageSh);

        var installSh = File.ReadAllText(Path.Combine(dir!.FullName, "installers", "macos", "install.sh"));
        Assert.Contains("${APP_DIR}/Contents/Library/LaunchServices/${HELPER_LABEL}", installSh);
        Assert.Contains("${SCRIPT_DIR}/${HELPER_LABEL}", installSh);

        var releaseYml = File.ReadAllText(Path.Combine(dir!.FullName, ".github", "workflows", "release.yml"));
        Assert.Contains("./installers/macos/package.sh", releaseYml);
    }
}
