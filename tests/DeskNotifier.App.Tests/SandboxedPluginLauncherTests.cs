using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using DeskKit.Core.Storage;
using DeskKit.Forms;
using DeskKit.Platform;
using DeskKit.Platform.Sandbox;
using DeskNotifier.App.Plugins;
using DeskNotifier.Core.Plugins.Remote;
using DeskNotifier.Core.Tests;
using DeskNotifier.PluginSdk.Testing;
using Microsoft.Win32;

namespace DeskNotifier.App.Tests;

// 會建立真的 AppContainer，名稱都用測試用的 InstanceName 開頭，每則測試做完刪掉
[SupportedOSPlatform("windows")]
public sealed class SandboxedPluginLauncherTests : IAsyncDisposable
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    // 刪暫存資料夾最多等 5 秒。電腦很忙時防毒軟體掃得比較久
    private const int DeleteAttempts = 20;
    private static readonly TimeSpan DeletePause = TimeSpan.FromMilliseconds(250);

    // 插件執行程式要的檔案。複製到暫存資料夾再開放給沙箱，測試的輸出資料夾才不會每跑一次就多一筆權限
    private static readonly string[] HostFiles =
    [
        "DeskNotifier.PluginHost.exe", "DeskNotifier.PluginHost.dll", "DeskNotifier.PluginHost.deps.json", "DeskNotifier.PluginHost.runtimeconfig.json",
        "DeskNotifier.PluginProtocol.dll", "DeskNotifier.PluginSdk.dll", "DeskKit.Core.dll", "DeskKit.Forms.dll", "SkiaSharp.dll",
    ];

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desk-notifier-sandbox-");
    private readonly List<SandboxedPluginLauncher> _launchers = [];
    private readonly List<IAsyncDisposable> _opened = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        foreach (var opened in _opened) await opened.DisposeAsync();
        foreach (var launcher in _launchers) launcher.ForgetExcept([]);

        // 插件執行程式剛結束時，防毒軟體可能還開著它的 exe，等一下再刪
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                _root.Delete(recursive: true);
                return;
            }
            catch (Exception ex) when (attempt < DeleteAttempts && ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(DeletePause);
            }
        }
    }

    [Fact]
    public void ContainerName_DependsOnInstanceName()
    {
        var installed = SandboxedPluginLauncher.ContainerName("DeskNotifier", "demo");
        var portable = SandboxedPluginLauncher.ContainerName("DeskNotifier-1234abcd", "demo");

        Assert.NotEqual(installed, portable);
        Assert.StartsWith("DeskNotifier.Plugin.", installed, StringComparison.Ordinal);
        Assert.StartsWith("DeskNotifier-1234abcd.Plugin.", portable, StringComparison.Ordinal);
        Assert.All(new[] { installed, portable }, name => Assert.InRange(name.Length, 1, 64));
    }

    [Fact]
    public async Task Sandbox_RunsDemoPlugin_FromStartToStop()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "沙箱只有 Windows 版");
        var launcher = NewLauncher(NewInstance());

        var loaded = await RemotePlugin.LoadAsync(launcher, new PluginHostRequest("demo", DemoFolder(), "DemoPlugin"), TimeProvider.System, Ct);
        var plugin = Assert.IsType<RemotePlugin>(loaded.Plugin);
        _opened.Add(plugin);
        Assert.Equal("示範插件", plugin.Info.Name);

        var context = new RecordingContext(new FieldValues(
            new Dictionary<string, string> { ["server"] = "https://example.invalid", ["scenario"] = "burst" }, _ => null));
        using var stop = new CancellationTokenSource();
        var running = plugin.RunAsync(context, stop.Token);
        await context.WaitForAsync(calls => calls.Count(c => c.StartsWith("Publish", StringComparison.Ordinal)) >= 5, Patience);

        // 插件執行程式不回「完成」的話，要等 10 秒才會被結束
        var watch = Stopwatch.StartNew();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Patience, Ct));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"花了 {watch.Elapsed}");
    }

    // 圖檔要在沙箱裡解得開，主程式收到的只有像素
    [Fact]
    public async Task Sandbox_LoadsImagesAndFiles()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "沙箱只有 Windows 版");
        var loaded = await RemotePlugin.LoadAsync(NewLauncher(NewInstance()), new PluginHostRequest("demo", DemoFolder(), "DemoPlugin"), TimeProvider.System, Ct);
        var plugin = Assert.IsType<RemotePlugin>(loaded.Plugin);
        _opened.Add(plugin);

        await SandboxedFiles.ExpectAsync(plugin, Ct);
    }

    [Fact]
    public async Task Start_GrantsAppFolderAndPluginFolder()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "沙箱只有 Windows 版");
        var instance = NewInstance();
        var launcher = NewLauncher(instance);
        var plugin = DemoFolder();

        _opened.Add(await launcher.StartAsync(new PluginHostRequest("demo", plugin, "DemoPlugin"), Ct));

        var sid = AppContainerSandbox.CreateOrOpen(SandboxedPluginLauncher.ContainerName(instance, "demo"), "測試", []).Sid;
        Assert.True(Allows(AppFolder, sid));
        Assert.True(Allows(plugin, sid));
    }

    [Fact]
    public async Task Start_HostMissing_GivesHostFailed()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "沙箱只有 Windows 版");
        var empty = Directory.CreateDirectory(Path.Combine(_root.FullName, "empty-app")).FullName;
        var launcher = NewLauncher(NewInstance(), empty);

        var error = await Assert.ThrowsAsync<PluginSandboxException>(
            () => launcher.StartAsync(new PluginHostRequest("demo", DemoFolder(), "DemoPlugin"), Ct));

        Assert.Equal(SandboxProblem.HostFailed, error.Problem);
        Assert.Equal("插件沒辦法在沙箱裡啟動。", error.Message);
    }

    [Fact]
    public async Task ForgetExcept_OnlyDeletesOwnRecords()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "沙箱只有 Windows 版");
        var (first, second) = (NewInstance(), NewInstance());
        var a = NewLauncher(first);
        var b = NewLauncher(second);
        await (await a.StartAsync(new PluginHostRequest("demo", DemoFolder(), "DemoPlugin"), Ct)).DisposeAsync();
        await (await b.StartAsync(new PluginHostRequest("demo", DemoFolder(), "DemoPlugin"), Ct)).DisposeAsync();
        var sidA = AppContainerSandbox.CreateOrOpen(SandboxedPluginLauncher.ContainerName(first, "demo"), "測試", []).Sid;
        var sidB = AppContainerSandbox.CreateOrOpen(SandboxedPluginLauncher.ContainerName(second, "demo"), "測試", []).Sid;

        a.ForgetExcept([]);

        // AppContainer 的 SID 是從名稱算出來的，刪掉再建也一樣，所以看 Windows 的登記還在不在
        Assert.False(IsRegistered(sidA));
        Assert.True(IsRegistered(sidB));
    }

    [Fact]
    public async Task ForgetExcept_KeepsListedKeys()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "沙箱只有 Windows 版");
        var instance = NewInstance();
        var launcher = NewLauncher(instance);
        await (await launcher.StartAsync(new PluginHostRequest("demo", DemoFolder(), "DemoPlugin"), Ct)).DisposeAsync();
        var sid = AppContainerSandbox.CreateOrOpen(SandboxedPluginLauncher.ContainerName(instance, "demo"), "測試", []).Sid;

        launcher.ForgetExcept(["demo"]);

        Assert.True(IsRegistered(sid));
    }

    [Fact]
    public async Task Sandbox_BlocksNaughtyPlugin()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "沙箱只有 Windows 版");
        var test = $"DeskNotifierNaughtyTest-{Guid.NewGuid():N}";
        var secrets = new WindowsSecretStore(test);
        var secretFile = Path.Combine(_root.FullName, "secret.txt");
        var closed = Path.Combine(_root.FullName, "closed");
        var registry = $@"Software\{test}";
        var instance = NewInstance();
        var window = CreateWindowExW(0, "Static", test, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        Assert.NotEqual(0, FindWindowW(null, test));
        try
        {
            secrets.Write("password", "naughty-test");
            await File.WriteAllTextAsync(secretFile, "不給插件看", Ct);
            Directory.CreateDirectory(closed);
            var launcher = NewLauncher(instance);
            var loaded = await RemotePlugin.LoadAsync(launcher, new PluginHostRequest("naughty", NaughtyFolder(), "NaughtyPlugin"), TimeProvider.System, Ct);
            var plugin = Assert.IsType<RemotePlugin>(loaded.Plugin);
            _opened.Add(plugin);
            var context = new RecordingContext(new FieldValues(
                new Dictionary<string, string>
                {
                    ["credential"] = $"{test}/password", ["file"] = secretFile, ["folder"] = closed, ["registry"] = registry,
                    ["window"] = test,
                },
                _ => null));

            await plugin.RunAsync(context, Ct).WaitAsync(Patience, Ct);

            var logs = context.Calls.Where(c => c.StartsWith("Log ", StringComparison.Ordinal)).Select(c => c["Log ".Length..]).ToList();
            Assert.Equal(["cred:denied", "read:denied", "write:denied", "registry:denied"], logs.Take(4));
            Assert.StartsWith("spawn:", logs[4], StringComparison.Ordinal);
            Assert.NotEqual("spawn:ok", logs[4]);
            Assert.Equal("window:denied", logs[5]);
            Assert.Empty(Directory.GetFiles(closed));
        }
        finally
        {
            // 換了執行緒的話關不掉，建立它的執行緒結束時 Windows 會關
            DestroyWindow(window);
            secrets.Delete("password");
            Registry.CurrentUser.DeleteSubKeyTree(registry, throwOnMissingSubKey: false);
        }
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint CreateWindowExW(
        uint extendedStyle, string className, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint FindWindowW(string? className, string title);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool DestroyWindow(nint window);

    internal static bool IsRegistered(SecurityIdentifier sid)
    {
        using var key = Registry.CurrentUser.OpenSubKey(
            $@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppContainer\Mappings\{sid}");
        return key is not null;
    }

    private static string NewInstance() => $"DeskNotifierTest-{Guid.NewGuid():N}"[..25];

    private static bool Allows(string folder, SecurityIdentifier sid) =>
        new DirectoryInfo(folder).GetAccessControl()
            .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Any(rule => rule.IdentityReference.Equals(sid) && rule.AccessControlType == AccessControlType.Allow);

    private string AppFolder
    {
        get
        {
            var folder = Path.Combine(_root.FullName, "app");
            if (Directory.Exists(folder)) return folder;
            Directory.CreateDirectory(folder);
            foreach (var file in HostFiles) File.Copy(Path.Combine(AppContext.BaseDirectory, file), Path.Combine(folder, file));

            // 測試的輸出資料夾照系統分開放，發布的主程式直接放在旁邊
            var native = Path.Combine("runtimes", $"win-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}", "native");
            Directory.CreateDirectory(Path.Combine(folder, native));
            File.Copy(Path.Combine(AppContext.BaseDirectory, native, "libSkiaSharp.dll"), Path.Combine(folder, native, "libSkiaSharp.dll"));
            return folder;
        }
    }

    private SandboxedPluginLauncher NewLauncher(string instance, string? appFolder = null)
    {
        var data = Directory.CreateDirectory(Path.Combine(_root.FullName, instance)).FullName;
        var launcher = new SandboxedPluginLauncher(instance, appFolder ?? AppFolder, data, new FileLog(Path.Combine(data, "logs"), TimeProvider.System), TimeProvider.System);
        _launchers.Add(launcher);
        return launcher;
    }

    private string DemoFolder()
    {
        var target = Directory.CreateDirectory(Path.Combine(_root.FullName, "plugins", Guid.NewGuid().ToString("N")[..8], "DemoPlugin")).FullName;
        foreach (var file in Directory.GetFiles(Path.Combine(PluginFolder.WithDemoPlugin, "DemoPlugin")))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        return target;
    }

    private string NaughtyFolder()
    {
        var target = Directory.CreateDirectory(Path.Combine(_root.FullName, "plugins", Guid.NewGuid().ToString("N")[..8], "NaughtyPlugin")).FullName;
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "naughty-plugin")))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        return target;
    }
}
