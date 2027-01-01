using System.Buffers.Binary;
using DeskKit.Core.Plugins;
using DeskKit.Forms;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Remote;
using DeskNotifier.PluginProtocol;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;
using DeskNotifier.Samples;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

public sealed class RemotePluginTests : IAsyncDisposable
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private static readonly PluginInfo Info = new("fake", "假插件", "測試用", new Version(1, 0), new Version(1, 0), "M4 4h16v12H7l-3 4z", "#7E57C2");
    private static int _count;

    private readonly FakeTimeProvider _time = new();
    private readonly InProcessPluginLauncher _inProcess = new();
    private readonly ScriptedLauncher _scripted = new();
    private readonly PluginFolder _plugins = new();
    private readonly List<INotifierPlugin> _loaded = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        foreach (var plugin in _loaded) await ((RemotePlugin)plugin).DisposeAsync();
        await _scripted.DisposeAsync();
    }

    [Fact]
    public async Task Load_GivesInfoAndFields()
    {
        var loaded = await LoadAsync(_inProcess, Path.Combine(PluginFolder.WithDemoPlugin, "DemoPlugin"), "DemoPlugin");

        Assert.Equal("DemoPlugin", loaded.FolderName);
        Assert.Equal("示範插件", loaded.Plugin!.Info.Name);
        Assert.Equal(new DemoPlugin(TimeProvider.System).Fields.Select(f => f.Key), loaded.Plugin.Fields.Select(f => f.Key));
    }

    [Fact]
    public async Task Load_SandboxNotAllowed_GivesThatText()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "沙箱只有 Windows 版");
        _scripted.StartError = new PluginSandboxException(SandboxProblem.NotAllowed);

        var loaded = await LoadAsync(_scripted, @"C:\plugins\Mail\", "Mail");

        Assert.Null(loaded.Plugin);
        Assert.Equal("Mail", loaded.FolderName);
        Assert.Equal("這台電腦不允許建立沙箱，插件沒有啟動。", loaded.Error!.Message);
    }

    [Fact]
    public async Task Load_NoIntroIn10Seconds_KillsAndGivesHostFailed()
    {
        var host = await _scripted.AddHostAsync();
        var loading = RemotePlugin.LoadAsync(_scripted, Request(@"C:\plugins\Fake", "Fake"), _time, Ct);

        _time.Advance(TimeSpan.FromSeconds(9.9));
        await Task.Delay(100, Ct);
        Assert.False(loading.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(0.1));

        var loaded = await loading.WaitAsync(Patience, Ct);
        Assert.Equal(1, host.Kills);
        Assert.Equal("插件沒辦法在沙箱裡啟動。", loaded.Error!.Message);
    }

    [Fact]
    public async Task Load_BrokenDll_GivesSameMessageAsBefore()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_plugins.Path, "Broken")).FullName;
        File.WriteAllText(Path.Combine(folder, "Broken.dll"), "這不是 DLL");
        var before = Assert.IsType<PluginLoadException>(new PluginLoader<INotifierPlugin>(typeof(FieldValues).Assembly).Load(folder, "Broken").Error);

        var loaded = await LoadAsync(_inProcess, folder, "Broken");

        var error = Assert.IsType<PluginLoadException>(loaded.Error);
        Assert.Equal(before.Message, error.Message);
        Assert.Equal(before.Reason, error.Reason);
        Assert.Equal(before.ThrownByPlugin, error.ThrownByPlugin);
    }

    [Fact]
    public async Task Load_InfoFailed_InfoThrowsRemoteError()
    {
        var plugin = await LoadFakeAsync(new InfoThrowingPlugin());

        var error = Assert.Throws<RemotePluginException>(() => plugin.Info);
        Assert.Equal(typeof(InvalidOperationException).FullName, error.TypeName);
        Assert.Throws<RemotePluginException>(() => plugin.Fields);
    }

    [Fact]
    public void UsesNewerContract_SeesRemoteError()
    {
        var remote = new RemotePluginException(new RemoteError(ErrorKind.Other, "找不到方法", "System.MissingMethodException", "詳細", true));

        Assert.True(PluginInspection.UsesNewerContract(new PluginLoadException("Fake", "原因", null, false, remote)));
    }

    [Fact]
    public async Task Test_SignIn_ThrowsSignInException()
    {
        var plugin = await LoadFakeAsync(new FakePlugin { Test = (_, _) => throw new PluginSignInException("密碼錯了") });

        var error = await Assert.ThrowsAsync<PluginSignInException>(() => plugin.TestConnectionAsync(Values(), Ct));

        Assert.Equal("密碼錯了", error.Message);
    }

    [Fact]
    public async Task Test_Unreachable_ThrowsUnreachableException()
    {
        var plugin = await LoadFakeAsync(new FakePlugin { Test = (_, _) => throw new PluginUnreachableException("連不到伺服器") });

        var error = await Assert.ThrowsAsync<PluginUnreachableException>(() => plugin.TestConnectionAsync(Values(), Ct));

        Assert.Equal("連不到伺服器", error.Message);
    }

    [Fact]
    public async Task Test_Other_ThrowsRemoteError_WithTypeName()
    {
        var plugin = await LoadFakeAsync(new FakePlugin { Test = (_, _) => throw new FormatException("格式不對") });

        var error = await Assert.ThrowsAsync<RemotePluginException>(() => plugin.TestConnectionAsync(Values(), Ct));

        Assert.Equal(typeof(FormatException).FullName, error.TypeName);
        Assert.Equal("格式不對", error.Message);
        Assert.Contains(typeof(FormatException).FullName!, error.ToString());
    }

    [Fact]
    public async Task Run_SendsValuesSecretsAndCheckpoint()
    {
        var fake = new FakePlugin
        {
            Fields = [new SettingField("url", "網址", FieldKind.Text), new SettingField("password", "密碼", FieldKind.Secret)],
        };
        var plugin = await LoadFakeAsync(fake);
        var context = new RecordingContext(
            new FieldValues(new Dictionary<string, string> { ["url"] = "https://mail.example.com" }, key => key == "password" ? "p@ss" : null), "42");
        using var stop = new CancellationTokenSource();

        var running = plugin.RunAsync(context, stop.Token);
        var run = await fake.NextRunAsync();

        Assert.Equal("https://mail.example.com", run.Context.Values.Text("url"));
        Assert.Equal("p@ss", run.Context.Values.Secret("password"));
        Assert.Equal("42", run.Context.LoadCheckpoint());
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Patience, Ct));
    }

    [Fact]
    public async Task Run_ReportsReachContextInOrder()
    {
        var fake = new FakePlugin();
        var plugin = await LoadFakeAsync(fake);
        var context = new RecordingContext(Values());
        using var stop = new CancellationTokenSource();
        var running = plugin.RunAsync(context, stop.Token);
        var run = await fake.NextRunAsync();

        run.Context.ReportConnected();
        run.Context.Publish(Item("mail-1"));
        run.Context.SaveCheckpoint("43");
        run.Context.CatchUpFinished();
        run.Context.MarkRead("mail-1");
        run.Context.MarkDeleted("mail-2");
        run.Context.Log("斷線");

        string[] expected =
        [
            "LoadCheckpoint", "ReportConnected", "Publish mail-1", "SaveCheckpoint 43", "CatchUpFinished", "MarkRead mail-1", "MarkDeleted mail-2", "Log 斷線",
        ];
        await context.WaitForAsync(calls => calls.Count >= expected.Length);
        Assert.Equal(expected, context.Calls);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Patience, Ct));
    }

    [Fact]
    public async Task Run_ReadAndTrashChanges_ReachThePlugin()
    {
        var fake = new FakePlugin();
        var plugin = await LoadFakeAsync(fake);
        var context = new RecordingContext(Values());
        using var stop = new CancellationTokenSource();
        var running = plugin.RunAsync(context, stop.Token);
        var run = await fake.NextRunAsync();

        context.AddReadChange(new ReadChange("mail-1", true));
        context.AddReadChange(new ReadChange("mail-2", false));
        context.AddTrashChange(new TrashChange("mail-1", true));

        Assert.Equal(new ReadChange("mail-1", true), await run.Context.ReadChanges.ReadAsync(Ct).AsTask().WaitAsync(Patience, Ct));
        Assert.Equal(new ReadChange("mail-2", false), await run.Context.ReadChanges.ReadAsync(Ct).AsTask().WaitAsync(Patience, Ct));
        Assert.Equal(new TrashChange("mail-1", true), await run.Context.TrashChanges.ReadAsync(Ct).AsTask().WaitAsync(Patience, Ct));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Patience, Ct));
    }

    [Fact]
    public async Task Run_Refresh_ReachesThePlugin_AndItsAnswerComesBack()
    {
        var fake = new FakePlugin();
        var plugin = await LoadFakeAsync(fake);
        var context = new RecordingContext(Values());
        using var stop = new CancellationTokenSource();
        var running = plugin.RunAsync(context, stop.Token);
        var run = await fake.NextRunAsync();
        var refreshes = run.Context.RefreshRequests;

        context.AddRefreshRequest();
        await refreshes.ReadAsync(Ct).AsTask().WaitAsync(Patience, Ct);
        Assert.DoesNotContain("RefreshFinished", context.Calls);
        run.Context.RefreshFinished();

        await context.WaitForAsync(calls => calls.Contains("RefreshFinished"));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Patience, Ct));
    }

    [Fact]
    public async Task Run_Cancel_HostStops()
    {
        var fake = new FakePlugin();
        var plugin = await LoadFakeAsync(fake);
        using var stop = new CancellationTokenSource();
        var running = plugin.RunAsync(new RecordingContext(Values()), stop.Token);
        var run = await fake.NextRunAsync();

        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Patience, Ct));
        Assert.True(run.Token.IsCancellationRequested);
        Assert.Equal(0, _inProcess.Kills);
    }

    [Fact]
    public async Task Run_Cancel_HostIgnores_KilledAfter10Seconds()
    {
        var (plugin, host) = await LoadScriptedAsync();
        using var stop = new CancellationTokenSource();
        var running = plugin.RunAsync(new RecordingContext(Values()), stop.Token);
        var run = await host.NextAsync<RunRequest>();

        await stop.CancelAsync();
        Assert.Equal(run.Id, (await host.NextAsync<CancelRequest>()).Id);
        _time.Advance(TimeSpan.FromSeconds(9.9));
        await Task.Delay(100, Ct);
        Assert.Equal(0, host.Kills);
        _time.Advance(TimeSpan.FromSeconds(0.1));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Patience, Ct));
        Assert.Equal(1, host.Kills);
    }

    [Fact]
    public async Task HostSendsTooBig_IsKilled_AndCallFails()
    {
        var (plugin, host) = await LoadScriptedAsync();
        var testing = plugin.TestConnectionAsync(Values(), Ct);
        await host.NextAsync<TestRequest>();

        var length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, Protocol.MaxMessageBytes + 1);
        await host.SendRawAsync(length);

        await Assert.ThrowsAsync<RemotePluginException>(() => testing.WaitAsync(Patience, Ct));
        Assert.Equal(1, host.Kills);
    }

    [Fact]
    public async Task HostSendsGarbage_IsKilled()
    {
        var (plugin, host) = await LoadScriptedAsync();
        var testing = plugin.TestConnectionAsync(Values(), Ct);
        await host.NextAsync<TestRequest>();

        await host.SendLastAsync("這不是 JSON"u8.ToArray());

        await Assert.ThrowsAsync<RemotePluginException>(() => testing.WaitAsync(Patience, Ct));
        Assert.Equal(1, host.Kills);
    }

    [Fact]
    public async Task HostExits_DuringRun_RunFails_AndPendingCallsFail()
    {
        var (plugin, host) = await LoadScriptedAsync();
        var running = plugin.RunAsync(new RecordingContext(Values()), Ct);
        await host.NextAsync<RunRequest>();
        var testing = plugin.TestConnectionAsync(Values(), Ct);
        await host.NextAsync<TestRequest>();

        host.Exit(42);

        var runError = await Assert.ThrowsAsync<RemotePluginException>(() => running.WaitAsync(Patience, Ct));
        var testError = await Assert.ThrowsAsync<RemotePluginException>(() => testing.WaitAsync(Patience, Ct));
        Assert.Contains("42", runError.Message);
        Assert.Contains("42", testError.Message);
    }

    [Fact]
    public async Task Report_ForFinishedRun_IsIgnored()
    {
        var (plugin, host) = await LoadScriptedAsync();
        var context = new RecordingContext(Values());
        var running = plugin.RunAsync(context, Ct);
        var run = await host.NextAsync<RunRequest>();
        await host.SendAsync(new Done(run.Id, null, null));
        await running.WaitAsync(Patience, Ct);

        await host.SendAsync(new Published(run.Id, Item("late")));

        // 回報和回答照順序處理，等到這個回答，前面那則回報一定處理過了
        var testing = plugin.TestConnectionAsync(Values(), Ct);
        await host.SendAsync(new Done((await host.NextAsync<TestRequest>()).Id, null, null));
        await testing.WaitAsync(Patience, Ct);
        Assert.DoesNotContain(context.Calls, call => call.StartsWith("Publish", StringComparison.Ordinal));
        Assert.Equal(0, host.Kills);
    }

    [Fact]
    public async Task Idle30Seconds_ClosesHost_NextCallStartsNew()
    {
        var plugin = await LoadFakeAsync(new FakePlugin());
        await plugin.TestConnectionAsync(Values(), Ct);

        _time.Advance(TimeSpan.FromSeconds(29.9));
        await Task.Delay(100, Ct);
        Assert.Equal(0, _inProcess.Kills);
        _time.Advance(TimeSpan.FromSeconds(0.1));
        await Eventually.Until(() => _inProcess.Kills == 1);

        await plugin.TestConnectionAsync(Values(), Ct);
        Assert.Equal(2, _inProcess.Started);
    }

    // 閒置從最後一次呼叫結束開始算，不是從第一次
    [Fact]
    public async Task IdleTime_StartsOver_AfterEachCall()
    {
        var plugin = await LoadFakeAsync(new FakePlugin());
        await plugin.TestConnectionAsync(Values(), Ct);
        _time.Advance(TimeSpan.FromSeconds(20));
        await plugin.TestConnectionAsync(Values(), Ct);

        _time.Advance(TimeSpan.FromSeconds(20));
        await Task.Delay(100, Ct);
        Assert.Equal(0, _inProcess.Kills);

        _time.Advance(TimeSpan.FromSeconds(10));
        await Eventually.Until(() => _inProcess.Kills == 1);
    }

    [Fact]
    public async Task Restart_DifferentPlugin_Fails()
    {
        var (plugin, first) = await LoadScriptedAsync();
        var testing = plugin.TestConnectionAsync(Values(), Ct);
        await first.SendAsync(new Done((await first.NextAsync<TestRequest>()).Id, null, null));
        await testing.WaitAsync(Patience, Ct);
        _time.Advance(TimeSpan.FromSeconds(30));
        await Eventually.Until(() => first.Kills == 1);
        var second = await _scripted.AddHostAsync();

        var again = plugin.TestConnectionAsync(Values(), Ct);
        await second.SendLastAsync(new Loaded(Info with { Id = "other" }, []));

        await Assert.ThrowsAsync<RemotePluginException>(() => again.WaitAsync(Patience, Ct));
        Assert.Equal(1, second.Kills);
    }

    [Fact]
    public async Task LoadFile_WritesTheFile_AndSaysWhenItIsGone()
    {
        var plugin = await LoadFakeAsync(new FakePlugin
        {
            Info = Info,
            File = async (reference, _, to, ct) =>
            {
                if (reference == "gone") return false;
                await to.WriteAsync(new byte[MediaLimits.ChunkBytes + 5], ct);
                return true;
            },
        });
        using var file = new MemoryStream();

        Assert.True(await plugin.LoadFileAsync("a", Values(), file, Ct));
        Assert.Equal(MediaLimits.ChunkBytes + 5, file.Length);
        Assert.False(await plugin.LoadFileAsync("gone", Values(), file, Ct));
        Assert.Null(await ((IImageLoader)plugin).LoadImageAsync("gone", Values(), Ct));
    }

    // 磁碟滿了是這邊的問題，同一支插件還在收通知，不能跟著斷線
    [Fact]
    public async Task LoadFile_WhenTheDiskIsFull_StopsOnlyThatFile()
    {
        var plugin = await LoadFakeAsync(new FakePlugin
        {
            Info = Info,
            File = async (_, _, to, ct) =>
            {
                while (true) await to.WriteAsync(new byte[MediaLimits.ChunkBytes], ct);
            },
        });

        var error = await Assert.ThrowsAsync<IOException>(() => plugin.LoadFileAsync("a", Values(), new FullDisk(), Ct).WaitAsync(Patience, Ct));

        Assert.Equal("磁碟滿了", error.Message);
        await plugin.TestConnectionAsync(Values(), Ct);
        Assert.Equal(1, _inProcess.Started);
    }

    private sealed class FullDisk : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("磁碟滿了");
    }

    private static FieldValues Values() => new(new Dictionary<string, string>(), _ => null);

    private static PluginHostRequest Request(string folder, string mainName) => new("fake", folder, mainName);

    private static NotificationItem Item(string id) =>
        new(id, "王小明", "明天開會", DateTimeOffset.UnixEpoch, new Uri("https://mail.example.com/read/1"), new NotificationKind("封", "新信"), false);

    private async Task<LoadedPlugin<INotifierPlugin>> LoadAsync(IPluginProcessLauncher launcher, string folder, string mainName)
    {
        var loaded = await RemotePlugin.LoadAsync(launcher, Request(folder, mainName), _time, Ct).WaitAsync(Patience, Ct);
        if (loaded.Plugin is { } plugin) _loaded.Add(plugin);
        return loaded;
    }

    private async Task<INotifierPlugin> LoadFakeAsync(INotifierPlugin fake)
    {
        var name = $"RemoteFake{Interlocked.Increment(ref _count)}";
        _plugins.Add(name, () => fake);
        var loaded = await LoadAsync(_inProcess, Path.Combine(_plugins.Path, name), name);
        return Assert.IsType<RemotePlugin>(loaded.Plugin);
    }

    private async Task<(INotifierPlugin Plugin, ScriptedHost Host)> LoadScriptedAsync()
    {
        var host = await _scripted.AddHostAsync();
        var loading = LoadAsync(_scripted, @"C:\plugins\Fake", "Fake");
        await host.SendAsync(new Loaded(Info, []));
        return (Assert.IsType<RemotePlugin>((await loading).Plugin), host);
    }

    private sealed class InfoThrowingPlugin : INotifierPlugin
    {
        public PluginInfo Info => throw new InvalidOperationException("讀不出介紹");

        public IReadOnlyList<SettingField> Fields => [];

        public Task TestConnectionAsync(FieldValues values, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<FieldChoice>> LoadChoicesAsync(string fieldKey, FieldValues values, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<FieldChoice>>([]);

        public Task RunAsync(IPluginContext context, CancellationToken ct) => Task.CompletedTask;
    }
}
