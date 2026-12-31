using System.Diagnostics;
using System.Runtime.Versioning;
using DeskKit.Core.Storage;
using DeskKit.Forms;
using DeskKit.Platform;
using DeskNotifier.App.Plugins;
using DeskNotifier.Core.Plugins.Remote;
using DeskNotifier.Core.Tests;
using DeskNotifier.PluginSdk.Testing;

namespace DeskNotifier.App.Tests;

/// <summary>macOS 的插件沙箱。會真的在沙箱裡執行插件執行程式。</summary>
[SupportedOSPlatform("macos")]
public sealed class MacPluginLauncherTests : IAsyncDisposable
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly DirectoryInfo _root;
    private readonly List<IAsyncDisposable> _opened = [];

    public MacPluginLauncherTests()
    {
        // 略過的測試不會呼叫 DisposeAsync，所以確定要跑才建立資料夾
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "這個沙箱只有 macOS 版");
        _root = Directory.CreateTempSubdirectory("dn-");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PluginHostRequest Demo => new("demo", Path.Combine(PluginFolder.WithDemoPlugin, "DemoPlugin"), "DemoPlugin");

    private string Data => _root.FullName;

    public async ValueTask DisposeAsync()
    {
        foreach (var opened in _opened) await opened.DisposeAsync();
        _root.Delete(recursive: true);
    }

    [Fact]
    public async Task Sandbox_RunsDemoPlugin_FromStartToStop()
    {
        var loaded = await RemotePlugin.LoadAsync(NewLauncher(), Demo, TimeProvider.System, Ct).WaitAsync(Patience, Ct);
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
        var loaded = await RemotePlugin.LoadAsync(NewLauncher(), Demo, TimeProvider.System, Ct).WaitAsync(Patience, Ct);
        var plugin = Assert.IsType<RemotePlugin>(loaded.Plugin);
        _opened.Add(plugin);

        await SandboxedFiles.ExpectAsync(plugin, Ct);
    }

    [Fact]
    public async Task Sandbox_BlocksNaughtyPlugin()
    {
        var test = $"DeskNotifierNaughtyTest-{Guid.NewGuid():N}";
        var secrets = new MacSecretStore(test);
        var secretFile = Path.Combine(_root.FullName, "secret.txt");
        var closed = Directory.CreateDirectory(Path.Combine(_root.FullName, "closed")).FullName;
        await File.WriteAllTextAsync(secretFile, "不給插件看", Ct);
        secrets.Write("password", "naughty-test");
        try
        {
            var request = new PluginHostRequest("naughty", Path.Combine(AppContext.BaseDirectory, "naughty-plugin"), "NaughtyPlugin");
            var loaded = await RemotePlugin.LoadAsync(NewLauncher(), request, TimeProvider.System, Ct).WaitAsync(Patience, Ct);
            var plugin = Assert.IsType<RemotePlugin>(loaded.Plugin);
            _opened.Add(plugin);
            var context = new RecordingContext(new FieldValues(
                new Dictionary<string, string> { ["credential"] = $"{test}/password", ["file"] = secretFile, ["folder"] = closed }, _ => null));

            await plugin.RunAsync(context, Ct).WaitAsync(Patience, Ct);

            var logs = context.Calls.Where(c => c.StartsWith("Log ", StringComparison.Ordinal)).Select(c => c["Log ".Length..]).ToList();
            Assert.Equal(["cred:denied", "read:denied", "write:denied", "clipboard:denied"], logs.Take(4));
            Assert.StartsWith("spawn:", logs[4], StringComparison.Ordinal);
            Assert.NotEqual("spawn:ok", logs[4]);
            Assert.Equal("own:ok", logs[5]);
            Assert.Empty(Directory.GetFiles(closed));
        }
        finally
        {
            secrets.Delete("password");
        }
    }

    [Fact]
    public async Task Start_HostMissing_GivesHostFailed()
    {
        var empty = _root.CreateSubdirectory("empty-app").FullName;

        var error = await Assert.ThrowsAsync<PluginSandboxException>(() => NewLauncher(empty).StartAsync(Demo, Ct));

        Assert.Equal(SandboxProblem.HostFailed, error.Problem);
        Assert.Equal("插件沒辦法在沙箱裡啟動。", error.Message);
    }

    [Fact]
    public async Task Kill_EndsHost()
    {
        var host = await NewLauncher().StartAsync(Demo, Ct).WaitAsync(Patience, Ct);
        _opened.Add(host);

        host.Kill();

        await host.Exited.WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    // 移除插件之後，它在沙箱裡留下的檔案也要刪掉
    [Fact]
    public async Task ForgetExcept_DeletesTheFoldersOfOtherPlugins()
    {
        var launcher = NewLauncher();
        launcher.ForgetExcept([]);
        await (await launcher.StartAsync(Demo, Ct).WaitAsync(Patience, Ct)).DisposeAsync();
        await (await launcher.StartAsync(Demo with { PluginKey = "移除了/的插件" }, Ct).WaitAsync(Patience, Ct)).DisposeAsync();
        var (kept, removed) = (MacPluginLauncher.FolderOf(Data, "demo"), MacPluginLauncher.FolderOf(Data, "移除了/的插件"));
        Assert.True(Directory.Exists(kept) && Directory.Exists(removed));

        launcher.ForgetExcept(["demo"]);

        Assert.True(Directory.Exists(kept));
        Assert.False(Directory.Exists(removed));
    }

    private MacPluginLauncher NewLauncher(string? appFolder = null) =>
        new(appFolder ?? AppContext.BaseDirectory, Data, new FileLog(Path.Combine(Data, "logs"), TimeProvider.System), TimeProvider.System);
}
