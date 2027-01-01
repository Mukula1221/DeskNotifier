using System.Collections.Concurrent;
using System.Threading.Channels;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskKit.Forms;
using DeskNotifier.Core.Notifications;
using DeskNotifier.Core.Plugins;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

public sealed class PluginRunnerTests : IAsyncDisposable
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    // Supervisor 預設的停止時限和第一次重試的間隔
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(5);

    private static readonly DateTimeOffset Start = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
    private static readonly FieldValues Values = new(new Dictionary<string, string>(), _ => null);
    private const string ChatPlugin = "聊天室";

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("desk-notifier-");
    private readonly FakeTimeProvider _time = new(Start);
    private readonly FakeToastService _toasts = new();
    private readonly List<PluginRunner> _runners = [];
    private readonly FileLog _log;
    private readonly NotificationCenter _center;

    public PluginRunnerTests()
    {
        _log = new FileLog(LogFolder, _time);
        var store = new NotificationStore(Path.Combine(_folder.FullName, "notifications.dat"), new MemorySecretStore(), _time, NotificationStoreTests.RunNow);
        _center = new NotificationCenter(store, _toasts, _time);
    }

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    private string LogFolder => Path.Combine(_folder.FullName, "logs");

    private string CheckpointFile => Path.Combine(_folder.FullName, "checkpoints", "fake.txt");

    // 讀的時候 FileLog 可能正在寫，所以要允許別人同時寫
    private string LogText => !Directory.Exists(LogFolder) ? "" : string.Join('\n', Directory.GetFiles(LogFolder, "*.log").Select(file =>
    {
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }));

    public async ValueTask DisposeAsync()
    {
        foreach (var runner in _runners) await StopOrAbandonAsync(runner);
        _center.Dispose();
        FileRetry.WhenNobodyHoldsTheFile(() => _folder.Delete(recursive: true));
    }

    [Fact]
    public async Task Connected_IsOk()
    {
        var plugin = new FakePlugin();
        var runner = Create(plugin);
        var states = new StateLog(runner);
        Assert.Equal(new PluginState(PluginCondition.Disabled), runner.State);
        Assert.Equal(("已停用", false), (runner.State.Label, runner.State.NeedsAttention));

        runner.Start();
        var run = await plugin.NextRunAsync();
        var connecting = await states.WaitForAsync(PluginCondition.Connecting);
        Assert.Equal(("連線中", false), (connecting.Label, connecting.NeedsAttention));

        run.Context.ReportConnected();
        var ok = await states.WaitForAsync(PluginCondition.Ok);

        Assert.Equal(new PluginState(PluginCondition.Ok), ok);
        Assert.Equal(("正常", false), (ok.Label, ok.NeedsAttention));
        Assert.Equal("正常", ok.Text);
    }

    [Fact]
    public async Task UnreachableException_IsRetried_AndShowsItsReason()
    {
        var plugin = new FakePlugin
        {
            FailsAtOnce = number => number == 1 ? new PluginUnreachableException("連不到主機‮，請確認有沒有連上 VPN\r\n") : null,
        };
        var runner = Create(plugin);
        var states = new StateLog(runner);

        runner.Start();
        await plugin.NextRunAsync();
        var unreachable = await states.WaitForAsync(PluginCondition.Unreachable);

        Assert.Equal(new PluginState(PluginCondition.Unreachable, "連不到主機，請確認有沒有連上 VPN"), unreachable);
        Assert.Equal(("連不上", true), (unreachable.Label, unreachable.NeedsAttention));

        _time.Advance(FirstRetry);
        var second = await plugin.NextRunAsync();
        second.Context.ReportConnected();
        await states.WaitForAsync(PluginCondition.Ok);
        Assert.Equal(2, second.Number);
    }

    [Fact]
    public async Task SignInException_StopsAndShowsItsReason()
    {
        var plugin = new FakePlugin { FailsAtOnce = _ => new PluginSignInException("帳號或密碼錯誤\u0007") };
        var runner = Create(plugin);
        var states = new StateLog(runner);

        runner.Start();
        await plugin.NextRunAsync();
        var signIn = await states.WaitForAsync(PluginCondition.SignInNeeded);
        _time.Advance(TimeSpan.FromHours(24));
        await plugin.ExpectNoNewRunAsync();

        Assert.Equal(new PluginState(PluginCondition.SignInNeeded, "帳號或密碼錯誤"), signIn);
        Assert.Equal(("需要重新登入", true), (signIn.Label, signIn.NeedsAttention));
        Assert.Equal("需要重新登入：帳號或密碼錯誤", signIn.Text);
        Assert.Equal(1, plugin.Runs);
        Assert.Equal(signIn, runner.State);
    }

    // 使用者重新輸入密碼之後會再開始一次，不能還卡在上一次的登入失敗
    [Fact]
    public async Task Start_AfterASignInProblem_RunsThePluginAgain()
    {
        var plugin = new FakePlugin { FailsAtOnce = number => number == 1 ? new PluginSignInException("帳號或密碼錯誤") : null };
        var runner = Create(plugin);
        var states = new StateLog(runner);
        runner.Start();
        await plugin.NextRunAsync();
        await states.WaitForAsync(PluginCondition.SignInNeeded);

        runner.Start();
        (await plugin.NextRunAsync()).Context.ReportConnected();
        await states.WaitForAsync(PluginCondition.Ok);

        Assert.Equal(2, plugin.Runs);
    }

    [Fact]
    public async Task OtherExceptions_EndAsStopped_WithAGeneralReason()
    {
        var plugin = new FakePlugin { FailsAtOnce = number => new InvalidOperationException($"內部細節 detail-{number}") };
        var runner = Create(plugin);
        var states = new StateLog(runner);

        runner.Start();
        for (var number = 1; number < 5; number++)
        {
            await plugin.NextRunAsync();
            var retrying = await states.WaitForAsync(PluginCondition.Unreachable);
            Assert.Equal("插件發生錯誤，等一下再試", retrying.Reason);
            _time.Advance(TimeSpan.FromMinutes(5));
        }

        var stopped = await states.WaitForAsync(PluginCondition.Stopped);

        Assert.Equal(new PluginState(PluginCondition.Stopped, "插件發生錯誤，已經試了 5 次"), stopped);
        Assert.Equal(("出錯已停止", true), (stopped.Label, stopped.NeedsAttention));
        Assert.Equal(5, plugin.Runs);
        for (var number = 1; number <= 5; number++) Assert.Contains($"detail-{number}", LogText);
    }

    [Fact]
    public async Task StoppedPlugin_CannotPublishAnymore()
    {
        var plugin = new FakePlugin();
        var runner = Create(plugin);
        var states = new StateLog(runner);
        runner.Start();
        var run = await plugin.NextRunAsync();
        run.Context.ReportConnected();
        await states.WaitForAsync(PluginCondition.Ok);
        run.Context.Publish(Mail(1));

        await runner.StopAsync().WaitAsync(Patience, TestToken);
        run.Context.Publish(Mail(2));
        run.Context.SaveCheckpoint("2");
        run.Context.Log("stopped-marker");

        Assert.Equal(["1"], _center.Inbox.Where(i => !i.IsRead).Select(i => i.Item.Id));
        Assert.False(File.Exists(CheckpointFile));
        Assert.DoesNotContain("stopped-marker", LogText);
        Assert.Equal(new PluginState(PluginCondition.Disabled), runner.State);
    }

    [Fact]
    public async Task AbandonedRun_CannotPublishAnymore()
    {
        var plugin = new FakePlugin { IgnoresCancellation = true };
        var runner = Create(plugin);
        var states = new StateLog(runner);
        runner.Start();
        var run = await plugin.NextRunAsync();
        run.Context.ReportConnected();
        await states.WaitForAsync(PluginCondition.Ok);

        var stopping = runner.StopAsync();
        Assert.True(run.Token.IsCancellationRequested);
        run.Context.Log("still-running-marker");
        _time.Advance(StopTimeout);
        await stopping.WaitAsync(Patience, TestToken);

        run.Context.Publish(Mail(1));
        run.Context.SaveCheckpoint("1");
        run.Context.Log("abandoned-marker");

        Assert.Equal(0, _center.UnreadCount);
        Assert.False(File.Exists(CheckpointFile));
        Assert.Contains("still-running-marker", LogText);
        Assert.DoesNotContain("abandoned-marker", LogText);
        Assert.Equal(PluginCondition.Disabled, runner.State.Condition);
    }

    [Fact]
    public async Task Checkpoint_IsKept_AfterRestart()
    {
        var plugin = new FakePlugin();
        var runner = Create(plugin);
        runner.Start();
        var first = await plugin.NextRunAsync();
        Assert.Null(first.Context.LoadCheckpoint());
        Assert.DoesNotContain("checkpoint", LogText);
        first.Context.SaveCheckpoint("42");
        await runner.StopAsync().WaitAsync(Patience, TestToken);

        // 重開程式：新的插件物件和新的 runner，只剩下檔案
        var again = new FakePlugin();
        Create(again).Start();
        var second = await again.NextRunAsync();

        Assert.Equal("42", second.Context.LoadCheckpoint());
        Assert.Equal("42", File.ReadAllText(CheckpointFile));
    }

    // 讀不到或存不進去時照樣執行，最多重送幾則收過的，不能一直連不上
    [Fact]
    public async Task CheckpointThatCannotBeUsed_IsLogged_AndThePluginKeepsRunning()
    {
        // 資料夾占住檔名，讀和寫都會失敗
        Directory.CreateDirectory(CheckpointFile);
        var plugin = new FakePlugin();
        Create(plugin).Start();
        var run = await plugin.NextRunAsync();

        Assert.Null(run.Context.LoadCheckpoint());
        Assert.Contains("checkpoint 讀不到", LogText);
        run.Context.SaveCheckpoint("1");
        Assert.Contains("checkpoint 存不進去", LogText);

        Assert.False(run.Token.IsCancellationRequested);
        run.Context.Publish(Mail(1));
        Assert.Equal(1, _center.UnreadCount);
    }

    [Fact]
    public async Task Reconnect_RestartsARunningPlugin()
    {
        var plugin = new FakePlugin();
        var runner = Create(plugin);
        var states = new StateLog(runner);
        runner.Start();
        var first = await plugin.NextRunAsync();
        first.Context.ReportConnected();
        first.Context.SaveCheckpoint("7");
        await states.WaitForAsync(PluginCondition.Ok);

        Assert.True(runner.Reconnect());
        var second = await plugin.NextRunAsync();

        Assert.True(first.Token.IsCancellationRequested);
        Assert.Equal("7", second.Context.LoadCheckpoint());
        Assert.Equal(1, plugin.MostAtOnce);
        second.Context.ReportConnected();
        await states.WaitForAsync(PluginCondition.Ok);
    }

    // 舊的那一次卡住不理會取消，被放棄之後才送通知。新的那一次開始時，舊的必須已經送不進來
    [Fact]
    public async Task Reconnect_OldRunCannotPublishAnymore()
    {
        var plugin = new FakePlugin { IgnoresCancellation = true };
        var runner = Create(plugin);
        var states = new StateLog(runner);
        runner.Start();
        var first = await plugin.NextRunAsync();
        first.Context.ReportConnected();
        await states.WaitForAsync(PluginCondition.Ok);

        Assert.True(runner.Reconnect());
        _time.Advance(StopTimeout);
        await plugin.NextRunAsync();
        first.Context.Publish(Mail(1));

        Assert.Equal(0, _center.UnreadCount);
    }

    [Fact]
    public async Task Reconnect_DoesNothing_WhenNotRunning()
    {
        var plugin = new FakePlugin();
        var runner = Create(plugin);
        Assert.False(runner.Reconnect());

        runner.Start();
        await plugin.NextRunAsync();
        await runner.StopAsync().WaitAsync(Patience, TestToken);
        Assert.False(runner.Reconnect());

        await runner.DisposeAsync();
        Assert.False(runner.Reconnect());
        await plugin.ExpectNoNewRunAsync();
    }

    [Fact]
    public async Task Reconnect_RetriesAtOnce_WhileWaitingToRetry()
    {
        var plugin = new FakePlugin { FailsAtOnce = number => number == 1 ? new PluginUnreachableException("斷線") : null };
        var runner = Create(plugin);
        var states = new StateLog(runner);
        runner.Start();
        await plugin.NextRunAsync();
        await states.WaitForAsync(PluginCondition.Unreachable);

        Assert.True(runner.Reconnect());
        var second = await plugin.NextRunAsync();

        Assert.Equal(2, second.Number);
    }

    [Fact]
    public async Task Reconnect_DoesNotRetryASignInProblem()
    {
        var plugin = new FakePlugin { FailsAtOnce = _ => new PluginSignInException("帳號或密碼錯誤") };
        var runner = Create(plugin);
        var states = new StateLog(runner);
        runner.Start();
        await plugin.NextRunAsync();
        await states.WaitForAsync(PluginCondition.SignInNeeded);

        Assert.False(runner.Reconnect());
        _time.Advance(TimeSpan.FromHours(24));
        await plugin.ExpectNoNewRunAsync();

        Assert.Equal(1, plugin.Runs);
        Assert.Equal(PluginCondition.SignInNeeded, runner.State.Condition);
    }

    // 登入失敗的那一刻剛好電腦醒來：Supervisor 還沒變成 GaveUp，Reconnect 以為還在執行，就停掉再開始。
    // 這時候 Supervisor 已經不算那一次的結果，重新開始的那一次不能再用錯的密碼登入
    [Fact]
    public async Task Reconnect_RightAfterASignInProblem_DoesNotRunThePluginAgain()
    {
        var plugin = new FakePlugin { IgnoresCancellation = true };
        var runner = Create(plugin);
        var states = new StateLog(runner);
        runner.Start();
        var first = await plugin.NextRunAsync();
        first.Context.ReportConnected();
        await states.WaitForAsync(PluginCondition.Ok);

        Assert.True(runner.Reconnect());
        first.Fail(new PluginSignInException("帳號或密碼錯誤"));

        var signIn = await states.WaitForAsync(PluginCondition.SignInNeeded);
        await plugin.ExpectNoNewRunAsync();

        Assert.Equal("帳號或密碼錯誤", signIn.Reason);
        Assert.Equal(1, plugin.Runs);
    }

    // 重新連線是停掉再開始。中間那一下不能讓使用者看到「已停用」
    [Fact]
    public async Task Reconnect_NeverLooksDisabled()
    {
        var plugin = new FakePlugin();
        var runner = Create(plugin);
        var states = new StateLog(runner);
        runner.Start();
        (await plugin.NextRunAsync()).Context.ReportConnected();
        await states.WaitForAsync(PluginCondition.Ok);
        var seen = new ConcurrentQueue<PluginCondition>();
        runner.StateChanged += r => seen.Enqueue(r.State.Condition);

        Assert.True(runner.Reconnect());
        (await plugin.NextRunAsync()).Context.ReportConnected();
        await states.WaitForAsync(PluginCondition.Ok);

        Assert.DoesNotContain(PluginCondition.Disabled, seen);
    }

    [Fact]
    public async Task Reconnect_Twice_RunsOnlyOnce()
    {
        var plugin = new FakePlugin();
        var runner = Create(plugin);
        var states = new StateLog(runner);
        runner.Start();
        (await plugin.NextRunAsync()).Context.ReportConnected();
        await states.WaitForAsync(PluginCondition.Ok);

        Assert.True(runner.Reconnect());
        Assert.True(runner.Reconnect());
        var second = await plugin.NextRunAsync();
        second.Context.ReportConnected();
        await states.WaitForAsync(PluginCondition.Ok);
        await plugin.ExpectNoNewRunAsync();

        Assert.Equal(2, plugin.Runs);
        Assert.Equal(1, plugin.MostAtOnce);
    }

    [Fact]
    public async Task EveryRun_StartsACatchUp()
    {
        var plugin = new FakePlugin();
        var runner = Create(plugin);
        var states = new StateLog(runner);
        runner.Start();
        var first = await plugin.NextRunAsync();
        first.Context.CatchUpFinished();
        first.Fail(new PluginUnreachableException("斷線"));
        await states.WaitForAsync(PluginCondition.Unreachable);
        _time.Advance(FirstRetry);
        var second = await plugin.NextRunAsync();

        ChatCatchesUp();
        Assert.Empty(_toasts.Visible);

        second.Context.CatchUpFinished();
        Assert.Equal("item|chat|chat-1", Assert.Single(_toasts.Visible).Id);
    }

    [Fact]
    public async Task CatchUp_IsFinished_WhenSignInIsNeeded()
    {
        var plugin = new FakePlugin();
        var runner = Create(plugin);
        var states = new StateLog(runner);
        runner.Start();
        var run = await plugin.NextRunAsync();
        ChatCatchesUp();
        Assert.Empty(_toasts.Visible);

        run.Fail(new PluginSignInException("帳號或密碼錯誤"));
        await states.WaitForAsync(PluginCondition.SignInNeeded);

        Assert.Equal("item|chat|chat-1", Assert.Single(_toasts.Visible).Id);
    }

    [Fact]
    public async Task CatchUp_IsFinished_WhenStopped()
    {
        var plugin = new FakePlugin();
        var runner = Create(plugin);
        runner.Start();
        await plugin.NextRunAsync();
        ChatCatchesUp();
        Assert.Empty(_toasts.Visible);

        await runner.StopAsync().WaitAsync(Patience, TestToken);

        Assert.Equal("item|chat|chat-1", Assert.Single(_toasts.Visible).Id);
    }

    [Fact]
    public async Task CatchUp_IsNotFinished_WhileUnreachable()
    {
        var plugin = new FakePlugin();
        var runner = Create(plugin);
        var states = new StateLog(runner);
        runner.Start();
        var run = await plugin.NextRunAsync();
        ChatCatchesUp();

        run.Fail(new PluginUnreachableException("斷線"));
        await states.WaitForAsync(PluginCondition.Unreachable);

        Assert.Empty(_toasts.Visible);
    }

    [Fact]
    public async Task BadItems_AreSkipped_AndLoggedWithoutTheirContent()
    {
        var plugin = new FakePlugin();
        var runner = Create(plugin);
        runner.Start();
        var context = (await plugin.NextRunAsync()).Context;

        context.Publish(Mail(1) with { Id = "", Title = "secret-title-1" });
        context.Publish(Mail(2) with { Title = null!, Body = "secret-body-2" });
        context.Publish(Mail(3) with { Title = "secret-title-3", OpenUri = new Uri($"https://mail.example.com/{new string('a', 30_000)}") });
        context.Publish(null!);
        context.Publish(Mail(4));

        Assert.Equal(["4"], _center.Inbox.Where(i => !i.IsRead).Select(i => i.Item.Id));
        var log = LogText;
        Assert.Equal(4, log.Split('\n').Count(line => line.Contains("略過")));
        Assert.DoesNotContain("secret", log);
        Assert.DoesNotContain("aaaa", log);
    }

    [Fact]
    public async Task MarkDeleted_RemovesItFromInboxAndTrash()
    {
        var plugin = new FakePlugin();
        var runner = Create(plugin);
        runner.Start();
        var context = (await plugin.NextRunAsync()).Context;
        context.Publish(Mail(1));
        context.Publish(Mail(2));
        context.Publish(Mail(3));
        _center.MoveToTrash("fake", "2");

        context.MarkDeleted("1");
        context.MarkDeleted("2");

        Assert.Equal(["3"], _center.Inbox.Select(i => i.Item.Id));
        Assert.Empty(_center.Trash);
    }

    [Fact]
    public async Task MarkDeleted_Null_IsLoggedAndSkipped()
    {
        var plugin = new FakePlugin();
        var runner = Create(plugin);
        runner.Start();
        var context = (await plugin.NextRunAsync()).Context;
        context.Publish(Mail(1));

        context.MarkDeleted(null!);

        Assert.Equal(["1"], _center.Inbox.Select(i => i.Item.Id));
        Assert.Contains("略過 MarkDeleted：插件送了 null", LogText);
    }

    [Fact]
    public async Task CheckpointThatCannotBeSaved_IsLogged()
    {
        // 放 checkpoint 的資料夾名稱被一個檔案占走，資料夾建不起來
        File.WriteAllText(Path.Combine(_folder.FullName, "checkpoints"), "");
        var plugin = new FakePlugin();
        var runner = Create(plugin);
        runner.Start();
        var context = (await plugin.NextRunAsync()).Context;

        context.SaveCheckpoint("5");

        Assert.Contains("checkpoint", LogText);
        Assert.Null(context.LoadCheckpoint());
    }

    [Fact]
    public void ForgetCheckpoint_DeletesIt()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CheckpointFile)!);
        File.WriteAllText(CheckpointFile, "42");

        PluginContext.ForgetCheckpoint(_folder.FullName, "fake");
        PluginContext.ForgetCheckpoint(_folder.FullName, "fake");
        PluginContext.ForgetCheckpoint(Path.Combine(_folder.FullName, "missing"), "fake");

        Assert.False(File.Exists(CheckpointFile));
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("A")]
    [InlineData("fake\n")]
    [InlineData("")]
    public void BadConnectionId_IsRejected(string connectionId)
    {
        Assert.ThrowsAny<ArgumentException>(() => PluginContext.ForgetCheckpoint(_folder.FullName, connectionId));
        Assert.ThrowsAny<ArgumentException>(() => new PluginContext(connectionId, () => "假插件", Values, _folder.FullName, _center, _log, new NoSignal()));
    }

    [Fact]
    public void Context_GivesReadChanges_OnlyAfterConnected_AndEndsWhenClosed()
    {
        var sync = new SyncQueues();
        var queue = sync.Read;
        var context = new PluginContext("fake", () => "假插件", Values, _folder.FullName, _center, _log, new NoSignal(), sync);
        queue.Add([new ReadChange("a", true)]);

        Assert.False(context.ReadChanges.TryRead(out _));

        context.ReportConnected();
        Assert.True(context.ReadChanges.TryRead(out var change));
        Assert.Equal(new ReadChange("a", true), change);

        context.Close();
        queue.Add([new ReadChange("b", true)]);
        Assert.True(context.ReadChanges.Completion.IsCompleted);
        Assert.Equal([new ReadChange("b", true)], queue.Pending);
    }

    [Fact]
    public void Context_GivesTrashChanges_OnlyAfterConnected_AndEndsWhenClosed()
    {
        var sync = new SyncQueues();
        var context = new PluginContext("fake", () => "假插件", Values, _folder.FullName, _center, _log, new NoSignal(), sync);
        sync.Trash.Add([new TrashChange("a", true)]);

        Assert.False(context.TrashChanges.TryRead(out _));

        context.ReportConnected();
        Assert.True(context.TrashChanges.TryRead(out var change));
        Assert.Equal(new TrashChange("a", true), change);

        context.Close();
        sync.Trash.Add([new TrashChange("b", true)]);
        Assert.True(context.TrashChanges.Completion.IsCompleted);
        Assert.Equal([new TrashChange("b", true)], sync.Trash.Pending);
    }

    [Fact]
    public void Context_WithoutQueue_ReadChangesIsEnded()
    {
        var context = new PluginContext("fake", () => "假插件", Values, _folder.FullName, _center, _log, new NoSignal());

        Assert.True(context.ReadChanges.Completion.IsCompleted);
        Assert.True(context.TrashChanges.Completion.IsCompleted);
    }

    // 插件說在別的地方讀過的，不能當成使用者在這裡標的
    [Fact]
    public void Context_MarkRead_IsNotReadChangedHere()
    {
        var told = 0;
        _center.ReadChangedHere += (_, _) => told++;
        var context = new PluginContext("fake", () => "假插件", Values, _folder.FullName, _center, _log, new NoSignal());
        context.Publish(Mail(1));

        context.MarkRead("1");

        Assert.Equal(0, _center.UnreadCount);
        Assert.Equal(0, told);
    }

    [Fact]
    public async Task Refresh_WhenOk_AsksThePlugin_AndWaitsForItsAnswer()
    {
        var plugin = new FakePlugin();
        var runner = Create(plugin);
        runner.Start();
        var run = await plugin.NextRunAsync();

        // 連線中：等第一次檢查完
        var first = runner.RefreshAsync();
        run.Context.ReportConnected();
        Assert.False(first.IsCompleted);
        run.Context.CatchUpFinished();
        Assert.Null(await first.WaitAsync(Patience, TestToken));
        Assert.False(run.Context.RefreshRequests.TryRead(out _));

        var second = runner.RefreshAsync();
        Assert.True(run.Context.RefreshRequests.TryRead(out _));
        Assert.False(second.IsCompleted);
        run.Context.RefreshFinished();
        Assert.Null(await second.WaitAsync(Patience, TestToken));
        Assert.Equal(1, plugin.Runs);
    }

    [Fact]
    public async Task Refresh_WhenWaitingToRetry_RetriesNow()
    {
        var plugin = new FakePlugin { FailsAtOnce = number => number <= 2 ? new PluginUnreachableException("連不到主機") : null };
        var runner = Create(plugin);
        var states = new StateLog(runner);
        runner.Start();
        await plugin.NextRunAsync();
        await states.WaitForAsync(PluginCondition.Unreachable);

        // 還是連不上
        var failing = runner.RefreshAsync();
        await plugin.NextRunAsync();
        Assert.Equal(new PluginState(PluginCondition.Unreachable, "連不到主機"), await failing.WaitAsync(Patience, TestToken));
        await states.WaitForAsync(PluginCondition.Unreachable);

        var working = runner.RefreshAsync();
        var run = await plugin.NextRunAsync();
        run.Context.ReportConnected();
        run.Context.CatchUpFinished();
        Assert.Null(await working.WaitAsync(Patience, TestToken));
    }

    [Theory]
    [InlineData(false, PluginCondition.SignInNeeded)]
    [InlineData(true, PluginCondition.Disabled)]
    public async Task Refresh_ThatCannotFinish_SaysWhy(bool isStopped, PluginCondition expected)
    {
        var plugin = new FakePlugin();
        var runner = Create(plugin);
        runner.Start();
        var run = await plugin.NextRunAsync();
        run.Context.ReportConnected();
        run.Context.CatchUpFinished();

        var refresh = runner.RefreshAsync();
        if (isStopped) await runner.StopAsync().WaitAsync(Patience, TestToken);
        else run.Fail(new PluginSignInException("密碼過期"));

        Assert.Equal(expected, (await refresh.WaitAsync(Patience, TestToken))?.Condition);

        // 之後再按不會重試，馬上回答
        Assert.Equal(expected, (await runner.RefreshAsync().WaitAsync(Patience, TestToken))?.Condition);
        Assert.Equal(1, plugin.Runs);
    }

    private static NotificationItem Mail(int number) => new(
        $"{number}", $"寄件人 {number}", $"主旨 {number}", Start, new Uri($"https://mail.example.com/{number}"), new NotificationKind("封", "新信"), IsCatchUp: false);

    // 另一組連線補漏，送了一則漏掉的就補完。之後只等假插件的連線
    private void ChatCatchesUp()
    {
        _center.CatchUpStarted("chat", ChatPlugin);
        _center.Publish("chat", ChatPlugin, Mail(1) with { Id = "chat-1", IsCatchUp = true });
        _center.CatchUpFinished("chat");
    }

    private PluginRunner Create(FakePlugin plugin)
    {
        var runner = new PluginRunner(
            plugin, signal => new PluginContext("fake", () => plugin.Info.Name, Values, _folder.FullName, _center, _log, signal), _log, _time);
        _runners.Add(runner);
        return runner;
    }

    // 插件不理會取消的話，要等到停止的時限
    private async Task StopOrAbandonAsync(PluginRunner runner)
    {
        var stopping = runner.StopAsync();
        _time.Advance(StopTimeout);
        await stopping.WaitAsync(Patience, TestToken);
    }

    private sealed class NoSignal : DeskKit.Core.Work.IWorkSignal
    {
        public void ReportRunning()
        {
        }
    }

    // 依序記下 StateChanged 時的狀態
    private sealed class StateLog
    {
        private readonly Channel<PluginState> _states = Channel.CreateUnbounded<PluginState>();

        public StateLog(PluginRunner runner) => runner.StateChanged += r => _states.Writer.TryWrite(r.State);

        public async Task<PluginState> WaitForAsync(PluginCondition condition)
        {
            while (true)
            {
                var state = await _states.Reader.ReadAsync(TestToken).AsTask().WaitAsync(Patience, TestToken);
                if (state.Condition == condition) return state;
            }
        }
    }
}
