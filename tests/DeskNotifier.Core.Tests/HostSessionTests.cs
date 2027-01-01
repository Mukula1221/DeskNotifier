using System.Diagnostics;
using System.IO.Pipes;
using DeskKit.Core.Messaging;
using DeskKit.Forms;
using DeskNotifier.PluginHost;
using DeskNotifier.PluginProtocol;
using DeskNotifier.PluginSdk;
using DeskNotifier.Samples;

namespace DeskNotifier.Core.Tests;

// 測試扮演主程式：用 named pipe 接插件執行程式的邏輯，在同一個程式裡跑
public sealed partial class HostSessionTests : IAsyncDisposable
{
    private static int _count;

    private readonly PluginFolder _plugins = new();
    private Session? _session;

    private static Dictionary<string, string> None => [];

    public async ValueTask DisposeAsync()
    {
        if (_session is not null) await _session.DisposeAsync();
    }

    [Fact]
    public async Task Start_SendsLoaded()
    {
        var session = await StartAsync(Path.Combine(PluginFolder.WithDemoPlugin, "DemoPlugin"), "DemoPlugin");

        var loaded = await session.NextAsync<Loaded>();

        Assert.Equal("示範插件", loaded.Info!.Name);
        Assert.Equal(new DemoPlugin(TimeProvider.System).Fields.Select(f => f.Key), loaded.Fields.Select(f => f.Key));
    }

    [Fact]
    public async Task Start_BrokenDll_SendsLoadFailed_AndEnds()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_plugins.Path, "Broken")).FullName;
        File.WriteAllText(Path.Combine(folder, "Broken.dll"), "這不是 DLL");
        var session = await StartAsync(folder, "Broken");

        var failed = await session.NextAsync<LoadFailed>();

        Assert.Equal(LoadErrorKind.PluginLoad, failed.Error.Kind);
        Assert.Equal("Broken", failed.Error.FolderName);
        Assert.Equal(HostExitCodes.PluginNotLoaded, await session.EndedAsync());
    }

    [Fact]
    public async Task Start_BadMainName_SendsLoadFailed()
    {
        var session = await StartAsync(Path.Combine(PluginFolder.WithDemoPlugin, "DemoPlugin"), @"..\x");

        var failed = await session.NextAsync<LoadFailed>();

        Assert.Equal(LoadErrorKind.BadMainName, failed.Error.Kind);
        Assert.Equal(HostExitCodes.PluginNotLoaded, await session.EndedAsync());
    }

    [Fact]
    public async Task Start_InfoThrows_SendsInfoFailed()
    {
        var session = await StartAsync(() => new InfoThrowingPlugin());

        var failed = await session.NextAsync<InfoFailed>();

        Assert.Equal(typeof(InvalidOperationException).FullName, failed.Error.TypeName);
        Assert.Equal(HostExitCodes.PluginNotLoaded, await session.EndedAsync());
    }

    [Fact]
    public async Task Start_InfoIsNull_SendsLoadedWithNull()
    {
        var session = await StartAsync(() => new FakePlugin { Info = null! });

        Assert.Null((await session.NextAsync<Loaded>()).Info);
    }

    [Fact]
    public async Task Test_Ok_SendsDone()
    {
        var session = await StartLoadedAsync(new FakePlugin());

        await session.SendAsync(new TestRequest(1, None, None));

        var done = await session.NextAsync<Done>();
        Assert.Equal(1, done.RequestId);
        Assert.Null(done.Error);
    }

    [Fact]
    public async Task Test_SignIn_SendsKindAndMessage()
    {
        var session = await StartLoadedAsync(new FakePlugin { Test = (_, _) => throw new PluginSignInException("密碼錯了") });

        await session.SendAsync(new TestRequest(1, None, None));

        var error = (await session.NextAsync<Done>()).Error!;
        Assert.Equal(ErrorKind.SignIn, error.Kind);
        Assert.Equal("密碼錯了", error.Message);
    }

    [Fact]
    public async Task Test_ReadsValuesAndSecrets()
    {
        string? url = null, password = null;
        var session = await StartLoadedAsync(new FakePlugin
        {
            Test = (values, _) =>
            {
                url = values.Text("url");
                password = values.Secret("password");
                return Task.CompletedTask;
            },
        });

        await session.SendAsync(new TestRequest(1, new Dictionary<string, string> { ["url"] = "https://mail.example.com" }, new Dictionary<string, string> { ["password"] = "p@ss" }));
        await session.NextAsync<Done>();

        Assert.Equal("https://mail.example.com", url);
        Assert.Equal("p@ss", password);
    }

    [Fact]
    public async Task Choices_SendsList()
    {
        var session = await StartLoadedAsync(new FakePlugin
        {
            Choices = (key, _, _) => Task.FromResult<IReadOnlyList<FieldChoice>>([new FieldChoice(key + "-a", "甲")]),
        });

        await session.SendAsync(new ChoicesRequest(1, "team", None, None));

        var choice = Assert.Single((await session.NextAsync<Done>()).Choices!);
        Assert.Equal("team-a", choice.Value);
    }

    [Fact]
    public async Task Run_LoadCheckpoint_GivesRequestValue()
    {
        var fake = new FakePlugin();
        var session = await StartLoadedAsync(fake);

        await session.SendAsync(new RunRequest(1, None, None, "42"));

        Assert.Equal("42", (await fake.NextRunAsync()).Context.LoadCheckpoint());
    }

    [Fact]
    public async Task Run_SaveThenLoad_GivesSaved()
    {
        var fake = new FakePlugin();
        var session = await StartLoadedAsync(fake);
        await session.SendAsync(new RunRequest(1, None, None, "42"));
        var run = await fake.NextRunAsync();

        run.Context.SaveCheckpoint("43");

        Assert.Equal("43", run.Context.LoadCheckpoint());
        Assert.Equal(new CheckpointSaved(1, "43"), await session.NextAsync<CheckpointSaved>());
    }

    [Fact]
    public async Task Run_SaveNull_KeepsOld_AndTellsMain()
    {
        var fake = new FakePlugin();
        var session = await StartLoadedAsync(fake);
        await session.SendAsync(new RunRequest(1, None, None, "42"));
        var run = await fake.NextRunAsync();

        run.Context.SaveCheckpoint(null!);

        Assert.Equal("42", run.Context.LoadCheckpoint());
        Assert.Null((await session.NextAsync<CheckpointSaved>()).Value);
    }

    [Fact]
    public async Task Run_PublishThenSave_ArriveInOrder()
    {
        var fake = new FakePlugin();
        var session = await StartLoadedAsync(fake);
        await session.SendAsync(new RunRequest(1, None, None, null));
        var run = await fake.NextRunAsync();

        run.Context.Publish(Item("mail-1"));
        run.Context.SaveCheckpoint("44");
        run.Fail(new PluginUnreachableException("斷線"));

        Assert.Equal("mail-1", (await session.NextAsync<Published>()).Item!.Id);
        Assert.Equal("44", (await session.NextAsync<CheckpointSaved>()).Value);
        Assert.Equal(ErrorKind.Unreachable, (await session.NextAsync<Done>()).Error!.Kind);
    }

    [Fact]
    public async Task Run_EveryReport_ReachesMain()
    {
        var fake = new FakePlugin();
        var session = await StartLoadedAsync(fake);
        await session.SendAsync(new RunRequest(1, None, None, null));
        var run = await fake.NextRunAsync();

        run.Context.ReportConnected();
        run.Context.MarkRead("mail-1");
        run.Context.MarkDeleted("mail-2");
        run.Context.CatchUpFinished();
        run.Context.Log("連上了");
        run.Context.Publish(null!);

        Assert.Equal(new Connected(1), await session.NextAsync<Connected>());
        Assert.Equal(new MarkedRead(1, "mail-1"), await session.NextAsync<MarkedRead>());
        Assert.Equal(new MarkedDeleted(1, "mail-2"), await session.NextAsync<MarkedDeleted>());
        Assert.Equal(new CaughtUp(1), await session.NextAsync<CaughtUp>());
        Assert.Equal(new Logged(1, "連上了"), await session.NextAsync<Logged>());
        Assert.Null((await session.NextAsync<Published>()).Item);
    }

    [Fact]
    public async Task Run_LongText_IsShortened()
    {
        var fake = new FakePlugin();
        var session = await StartLoadedAsync(fake);
        await session.SendAsync(new RunRequest(1, None, None, null));
        var run = await fake.NextRunAsync();

        run.Context.Publish(Item("mail-1") with { Body = new string('b', 150_000) });

        Assert.Equal(Protocol.MaxTextLength, (await session.NextAsync<Published>()).Item!.Body.Length);
        await session.SendAsync(new TestRequest(2, None, None));
        Assert.Equal(2, (await session.NextAsync<Done>()).RequestId);
    }

    [Fact]
    public async Task Run_UnreadableItem_IsSkipped_WithLog()
    {
        var fake = new FakePlugin();
        var session = await StartLoadedAsync(fake);
        await session.SendAsync(new RunRequest(1, None, None, null));
        var run = await fake.NextRunAsync();

        // 每個字都是 3 byte，100,000 字的三個欄位加上附件名稱，超過 4 MB
        var huge = new string('字', 100_000);
        var attachments = Enumerable.Range(0, 20).Select(i => new ContentAttachment(huge, i)).ToList();
        run.Context.Publish(Item("mail-1") with { Content = new MessageContent("內文", ContentFormat.PlainText) { Attachments = attachments } });
        run.Context.Publish(Item("mail-2"));

        Assert.Contains("略過一則通知", (await session.NextAsync<Logged>()).Message);
        Assert.Equal("mail-2", (await session.NextAsync<Published>()).Item!.Id);
    }

    [Fact]
    public async Task Run_PublishDoesNotWaitForMain()
    {
        var fake = new FakePlugin();
        var session = await StartLoadedAsync(fake);
        await session.SendAsync(new RunRequest(1, None, None, null));
        var run = await fake.NextRunAsync();
        var item = Item("mail") with { Body = new string('b', 10_000) };

        // 主程式這邊不讀，pipe 的緩衝很快就滿了
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 1_000; i++) run.Context.Publish(item with { Id = $"mail-{i}" });

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"花了 {watch.Elapsed}");
    }

    [Fact]
    public async Task Run_Cancel_CancelsToken_AndSendsDone()
    {
        var fake = new FakePlugin();
        var session = await StartLoadedAsync(fake);
        await session.SendAsync(new RunRequest(1, None, None, null));
        var run = await fake.NextRunAsync();

        await session.SendAsync(new CancelRequest(1));

        var done = await session.NextAsync<Done>();
        Assert.True(run.Token.IsCancellationRequested);
        Assert.Equal(1, done.RequestId);
        Assert.NotNull(done.Error);
    }

    [Fact]
    public async Task Run_ReadAndTrashChanges_ReachThePlugin_UntilTheRunEnds()
    {
        var fake = new FakePlugin();
        var session = await StartLoadedAsync(fake);
        await session.SendAsync(new RunRequest(1, None, None, null));
        var run = await fake.NextRunAsync();
        var ct = TestContext.Current.CancellationToken;

        // 沒有這一次執行的不理會
        await session.SendAsync(new ReadChangesRequest(7, [new ReadChange("x", true)]));
        await session.SendAsync(new ReadChangesRequest(1, [new ReadChange("a", true), new ReadChange("b", false)]));

        Assert.Equal(new ReadChange("a", true), await run.Context.ReadChanges.ReadAsync(ct));
        Assert.Equal(new ReadChange("b", false), await run.Context.ReadChanges.ReadAsync(ct));

        await session.SendAsync(new TrashChangesRequest(7, [new TrashChange("x", true)]));
        await session.SendAsync(new TrashChangesRequest(1, [new TrashChange("a", true), new TrashChange("a", false)]));

        Assert.Equal(new TrashChange("a", true), await run.Context.TrashChanges.ReadAsync(ct));
        Assert.Equal(new TrashChange("a", false), await run.Context.TrashChanges.ReadAsync(ct));

        await session.SendAsync(new CancelRequest(1));
        await session.NextAsync<Done>();
        await run.Context.ReadChanges.Completion.WaitAsync(TimeSpan.FromSeconds(10), ct);
        await run.Context.TrashChanges.Completion.WaitAsync(TimeSpan.FromSeconds(10), ct);
    }

    [Fact]
    public async Task Run_Refresh_ReachesThePlugin_OrIsAnsweredForIt()
    {
        var fake = new FakePlugin();
        var session = await StartLoadedAsync(fake);
        await session.SendAsync(new RunRequest(1, None, None, null));
        var run = await fake.NextRunAsync();
        var ct = TestContext.Current.CancellationToken;

        // 插件沒有讀過通道，不會處理。馬上回答，主程式才不會白等
        await session.SendAsync(new RefreshNowRequest(7));
        await session.SendAsync(new RefreshNowRequest(1));
        Assert.Equal(1, (await session.NextAsync<Refreshed>()).RunId);

        var refreshes = run.Context.RefreshRequests;
        await session.SendAsync(new RefreshNowRequest(1));
        await refreshes.ReadAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), ct);
        run.Context.RefreshFinished();
        Assert.Equal(1, (await session.NextAsync<Refreshed>()).RunId);

        await session.SendAsync(new CancelRequest(1));
        await session.NextAsync<Done>();
        await refreshes.Completion.WaitAsync(TimeSpan.FromSeconds(10), ct);
    }

    [Fact]
    public async Task Run_TestDuringRun_BothAnswer()
    {
        var fake = new FakePlugin();
        var session = await StartLoadedAsync(fake);
        await session.SendAsync(new RunRequest(1, None, None, null));
        var run = await fake.NextRunAsync();

        await session.SendAsync(new TestRequest(2, None, None));

        Assert.Equal(2, (await session.NextAsync<Done>()).RequestId);
        Assert.False(run.Token.IsCancellationRequested);
        Assert.False(run.Ended.IsCompleted);
    }

    [Fact]
    public async Task Run_CallsAfterEnd_SendNothing()
    {
        var fake = new FakePlugin();
        var session = await StartLoadedAsync(fake);
        await session.SendAsync(new RunRequest(1, None, None, "42"));
        var run = await fake.NextRunAsync();
        run.Fail(new InvalidOperationException("結束"));
        await session.NextAsync<Done>();

        run.Context.Publish(Item("late"));
        run.Context.SaveCheckpoint("late");
        run.Context.Log("late");

        await session.SendAsync(new TestRequest(2, None, None));
        Assert.Equal(2, (await session.NextAsync<Done>()).RequestId);
        Assert.Null(run.Context.LoadCheckpoint());
    }

    [Fact]
    public async Task MainCloses_SessionEnds()
    {
        var fake = new FakePlugin();
        var session = await StartLoadedAsync(fake);
        await session.SendAsync(new RunRequest(1, None, None, null));
        var run = await fake.NextRunAsync();

        await session.CloseAsync();

        Assert.Equal(HostExitCodes.Normal, await session.EndedAsync());
        Assert.True(run.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task Garbage_EndsWithProtocolError()
    {
        var session = await StartLoadedAsync(new FakePlugin());

        await session.SendRawAsync("這不是 JSON"u8.ToArray());

        Assert.Equal(HostExitCodes.ProtocolError, await session.EndedAsync());
    }

    private static NotificationItem Item(string id) =>
        new(id, "王小明", "明天開會", DateTimeOffset.UnixEpoch, new Uri("https://mail.example.com/read/1"), new NotificationKind("封", "新信"), false);

    private async Task<Session> StartAsync(Func<INotifierPlugin> create)
    {
        var name = $"HostFake{Interlocked.Increment(ref _count)}";
        _plugins.Add(name, create);
        return await StartAsync(Path.Combine(_plugins.Path, name), name);
    }

    private async Task<Session> StartLoadedAsync(INotifierPlugin plugin)
    {
        var session = await StartAsync(() => plugin);
        await session.NextAsync<Loaded>();
        return session;
    }

    private async Task<Session> StartAsync(string folder, string mainName)
    {
        _session = await Session.StartAsync(folder, mainName);
        return _session;
    }

    private sealed class Session : IAsyncDisposable
    {
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

        private readonly MessageChannel _main;
        private readonly Task<int> _ended;

        private Session(MessageChannel main, Task<int> ended)
        {
            _main = main;
            _ended = ended;
        }

        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        public static async Task<Session> StartAsync(string folder, string mainName)
        {
            var name = $"DNTest.{Guid.NewGuid():N}";
            var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 64 * 1024, 64 * 1024);
            var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            var waiting = server.WaitForConnectionAsync(Ct);
            await client.ConnectAsync(Ct);
            await waiting;
            var ended = Task.Run(() => HostSession.RunAsync(client, folder, mainName, CancellationToken.None), Ct);
            return new Session(new MessageChannel(server, Protocol.MaxMessageBytes), ended);
        }

        public Task SendAsync(MainMessage message) => _main.SendAsync(Protocol.Write(message), Ct);

        public Task SendRawAsync(byte[] bytes) => _main.SendAsync(bytes, Ct);

        public async Task<T> NextAsync<T>() where T : HostMessage => Assert.IsType<T>(await NextAsync());

        public async Task<HostMessage> NextAsync()
        {
            var bytes = await _main.ReceiveAsync(Ct).WaitAsync(Patience, Ct);
            Assert.NotNull(bytes);
            return Protocol.ReadHost(bytes);
        }

        public Task<int> EndedAsync() => _ended.WaitAsync(Patience, Ct);

        public ValueTask CloseAsync() => _main.DisposeAsync();

        public async ValueTask DisposeAsync()
        {
            await _main.DisposeAsync();
            await _ended.WaitAsync(Patience, Ct);
        }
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
