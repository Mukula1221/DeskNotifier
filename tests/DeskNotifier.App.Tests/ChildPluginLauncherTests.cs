using DeskNotifier.App.Plugins;
using DeskNotifier.Core.Plugins.Remote;
using DeskNotifier.Core.Tests;

namespace DeskNotifier.App.Tests;

public sealed class ChildPluginLauncherTests : IAsyncDisposable
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly List<IAsyncDisposable> _opened = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PluginHostRequest Demo => new("demo", Path.Combine(PluginFolder.WithDemoPlugin, "DemoPlugin"), "DemoPlugin");

    public async ValueTask DisposeAsync()
    {
        foreach (var opened in _opened) await opened.DisposeAsync();
    }

    // macOS 的 named pipe 是暫存資料夾裡的 socket 檔，完整路徑最多 103 字。暫存資料夾就占了 49 字，.NET 還會在前面加 CoreFxPipe_
    [Fact]
    public void PipeName_FitsTheMacOSPathLimit()
    {
        const string macTemp = "/var/folders/q2/p1t6rgxj5fj32g1dc7dmd49r0000gn/T/";

        var path = macTemp + "CoreFxPipe_" + PluginHostConnection.NewPipeName();

        Assert.True(path.Length <= 103, $"路徑有 {path.Length} 字");
    }

    [Fact]
    public async Task Start_LoadsDemoPlugin()
    {
        var launcher = new ChildPluginLauncher(AppContext.BaseDirectory, TimeProvider.System);

        var loaded = await RemotePlugin.LoadAsync(launcher, Demo, TimeProvider.System, Ct).WaitAsync(Patience, Ct);

        var plugin = Assert.IsType<RemotePlugin>(loaded.Plugin);
        _opened.Add(plugin);
        Assert.Equal("示範插件", plugin.Info.Name);
    }

    [Fact]
    public async Task Kill_EndsHost()
    {
        var launcher = new ChildPluginLauncher(AppContext.BaseDirectory, TimeProvider.System);
        var host = await launcher.StartAsync(Demo, Ct).WaitAsync(Patience, Ct);
        _opened.Add(host);

        host.Kill();

        await host.Exited.WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }
}
