using System.Diagnostics;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;

namespace DeskNotifier.Core.Tests;

public sealed class PollingNotifierPluginTests : IDisposable
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static readonly FieldValues Values = new(new Dictionary<string, string>(), _ => null);

    private readonly WaitingTimeProvider _time = new();
    private readonly CancellationTokenSource _stop = new();

    public void Dispose() => _stop.Dispose();

    [Fact]
    public async Task Polling_FirstTime_OnlyRemembersThePosition()
    {
        // 伺服器第一次就回傳舊的內容。使用者剛設定好，不想看到以前的
        var plugin = new FakePolling(_time, new PollResult("10", [Item("9"), Item("10")]) { ReadElsewhere = ["8"] });
        var context = new RecordingContext(Values);

        await RunUntilWaitingAsync(plugin, context);

        Assert.Equal([null], plugin.Checkpoints);
        Assert.Equal(["LoadCheckpoint", "ReportConnected", "SaveCheckpoint 10", "CatchUpFinished"], context.Calls);
    }

    [Fact]
    public async Task Polling_FirstRoundAfterStart_IsCatchUp()
    {
        // 插件填的 IsCatchUp 故意和正確的相反
        var plugin = new FakePolling(
            _time,
            new PollResult("11", [Item("11") with { IsCatchUp = false }]),
            new PollResult("12", [Item("12") with { IsCatchUp = true }]),
            new PollResult("13", [Item("13") with { IsCatchUp = false }]));
        var context = new RecordingContext(Values, checkpoint: "10");
        await RunUntilWaitingAsync(plugin, context, rounds: 2);
        var next = new RecordingContext(Values, context.Checkpoint);
        await RunUntilWaitingAsync(plugin, next);

        Assert.Equal([("11", true), ("12", false)], context.Items.Select(i => (i.Id, i.IsCatchUp)));
        Assert.Equal([("13", true)], next.Items.Select(i => (i.Id, i.IsCatchUp)));
        Assert.Equal(["10", "11", "12"], plugin.Checkpoints);
        Assert.All([context, next], c => Assert.Single(c.Calls, "ReportConnected"));
        Assert.All([context, next], c => Assert.Single(c.Calls, "CatchUpFinished"));
    }

    [Fact]
    public async Task Polling_SavesTheCheckpoint_AfterPublishing()
    {
        var plugin = new FakePolling(
            _time,
            new PollResult("12", [Item("11"), Item("12")]) { ReadElsewhere = ["7"] },
            new PollResult("13", [Item("13")]) { ReadElsewhere = ["8"] });
        var context = new RecordingContext(Values, checkpoint: "10");

        await RunUntilWaitingAsync(plugin, context, rounds: 2);

        Assert.Equal(
            [
                "LoadCheckpoint", "ReportConnected", "Publish 11", "Publish 12", "MarkRead 7", "SaveCheckpoint 12", "CatchUpFinished",
                "Publish 13", "MarkRead 8", "SaveCheckpoint 13",
            ],
            context.Calls);
    }

    [Fact]
    public async Task Polling_DoesNotSaveTheSameCheckpointAgain()
    {
        var plugin = new FakePolling(_time, new PollResult("10", []), new PollResult("10", []), new PollResult("11", []), new PollResult("11", []));
        var context = new RecordingContext(Values, checkpoint: "10");

        await RunUntilWaitingAsync(plugin, context, rounds: 4);

        Assert.Equal(["LoadCheckpoint", "ReportConnected", "CatchUpFinished", "SaveCheckpoint 11"], context.Calls);
    }

    [Fact]
    public async Task ReadChanges_BetweenPolls_GoToSyncRead_AndKeepTheSchedule()
    {
        var session = new FakeSession();
        var synced = new List<(object? Session, string? Checkpoint, string Changes)>();
        var plugin = new FakePolling(_time, new PollResult("11", []), new PollResult("12", []))
        {
            Poll = (round, request) =>
            {
                request.Session = session;
                return Task.FromResult(new PollResult(round == 1 ? "11" : "12", []));
            },
            Sync = (request, changes) =>
            {
                var text = string.Join(",", changes.Select(c => $"{c.ItemId}:{c.IsRead}"));
                synced.Add((request.Session, request.Checkpoint, text));
                return Task.FromResult("11+" + text);
            },
        };
        var context = new RecordingContext(Values, checkpoint: "10");
        using var stop = new CancellationTokenSource();
        var run = plugin.RunAsync(context, stop.Token);

        await _time.WhenWaitingAsync();
        _time.Advance(TimeSpan.FromSeconds(20));
        context.AddReadChange(new ReadChange("a", false));
        await _time.WhenWaitingAsync();

        Assert.Equal([((object?)session, (string?)"11", "a:False")], synced);
        Assert.Contains("SaveCheckpoint 11+a:False", context.Calls);
        Assert.Equal(TimeSpan.FromSeconds(40), _time.Waits[^1]);

        _time.Advance(TimeSpan.FromSeconds(40));
        await _time.WhenWaitingAsync();
        Assert.Equal(["10", "11+a:False"], plugin.Checkpoints);

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Patience, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Refresh_PollsAtOnce_ThenWaitsTheWholeInterval()
    {
        var plugin = new FakePolling(_time, new PollResult("11", []), new PollResult("12", [Item("12")]), new PollResult("13", []));
        var context = new RecordingContext(Values, checkpoint: "10");
        using var stop = new CancellationTokenSource();
        var run = plugin.RunAsync(context, stop.Token);

        await _time.WhenWaitingAsync();
        _time.Advance(TimeSpan.FromSeconds(20));
        context.AddRefreshRequest();
        await _time.WhenWaitingAsync();

        Assert.Equal(["10", "11"], plugin.Checkpoints);
        Assert.False(Assert.Single(context.Items).IsCatchUp);
        Assert.Equal(["Publish 12", "SaveCheckpoint 12", "RefreshFinished"], context.Calls.TakeLast(3));
        Assert.Equal(plugin.Interval, _time.Waits[^1]);

        // 之後照平常的時間查，不會再說檢查完
        _time.Advance(plugin.Interval);
        await _time.WhenWaitingAsync();
        Assert.Equal(["10", "11", "12"], plugin.Checkpoints);
        Assert.Single(context.Calls, "RefreshFinished");

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Patience, TestContext.Current.CancellationToken));
    }

    // 正在查的那一次可能已經看過收件夾了，要再查一次才看得到剛剛到的
    [Fact]
    public async Task Refresh_DuringAPoll_PollsOnceMore()
    {
        RecordingContext context = null!;
        var plugin = new FakePolling(_time)
        {
            Poll = (round, _) =>
            {
                if (round == 1)
                {
                    context.AddRefreshRequest();
                    context.AddRefreshRequest();
                }

                return Task.FromResult(new PollResult(round == 1 ? "11" : "12", []));
            },
        };
        context = new RecordingContext(Values, checkpoint: "10");
        using var stop = new CancellationTokenSource();
        var run = plugin.RunAsync(context, stop.Token);

        await _time.WhenWaitingAsync();

        Assert.Equal(["10", "11"], plugin.Checkpoints);
        Assert.Single(context.Calls, "RefreshFinished");
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Patience, TestContext.Current.CancellationToken));
    }

    // 同步要先做完，不然查到的還是舊的已讀狀態
    [Fact]
    public async Task Refresh_WithReadChanges_SyncsFirst()
    {
        var plugin = new FakePolling(_time, new PollResult("11", []), new PollResult("12", []))
        {
            Sync = (_, _) => Task.FromResult("11 同步過"),
        };
        var context = new RecordingContext(Values, checkpoint: "10");
        using var stop = new CancellationTokenSource();
        var run = plugin.RunAsync(context, stop.Token);

        await _time.WhenWaitingAsync();
        context.AddReadChange(new ReadChange("a", true));
        context.AddRefreshRequest();
        await context.WaitForAsync(calls => calls.Contains("RefreshFinished"));

        Assert.Equal(["10", "11 同步過"], plugin.Checkpoints);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Patience, TestContext.Current.CancellationToken));
    }

    // 舊的主程式沒有已讀變動，給的是已經結束的通道。還是要等到時間才查下一次
    [Fact]
    public async Task HostWithoutReadChanges_IsStillPolledOnTime()
    {
        var plugin = new FakePolling(_time, new PollResult("11", []), new PollResult("12", []));
        using var stop = new CancellationTokenSource();
        var run = plugin.RunAsync(new OldHostContext(new RecordingContext(Values, checkpoint: "10")), stop.Token);

        await _time.WhenWaitingAsync();
        Assert.Equal(["10"], plugin.Checkpoints);
        Assert.Equal(plugin.Interval, _time.Waits[^1]);
        _time.Advance(plugin.Interval);
        await _time.WhenWaitingAsync();
        Assert.Equal(["10", "11"], plugin.Checkpoints);

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Patience, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SyncReadFails_LogsAndKeepsPolling()
    {
        var plugin = new FakePolling(_time, new PollResult("11", []), new PollResult("12", []))
        {
            Sync = (_, _) => throw new InvalidOperationException("壞了"),
        };
        var context = new RecordingContext(Values, checkpoint: "10");
        using var stop = new CancellationTokenSource();
        var run = plugin.RunAsync(context, stop.Token);

        await _time.WhenWaitingAsync();
        context.AddReadChange(new ReadChange("a", true));
        await _time.WhenWaitingAsync();
        _time.Advance(plugin.Interval);
        await _time.WhenWaitingAsync();

        Assert.Contains(context.Calls, c => c.StartsWith("Log 已讀狀態沒有同步到來源", StringComparison.Ordinal));
        Assert.Equal(["10", "11"], plugin.Checkpoints);

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Patience, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WithoutSyncRead_ReadChangesChangeNothing()
    {
        var plugin = new FakePolling(_time, new PollResult("11", []), new PollResult("12", []));
        var context = new RecordingContext(Values, checkpoint: "10");
        using var stop = new CancellationTokenSource();
        var run = plugin.RunAsync(context, stop.Token);

        await _time.WhenWaitingAsync();
        context.AddReadChange(new ReadChange("a", true));
        await _time.WhenWaitingAsync();
        _time.Advance(plugin.Interval);
        await _time.WhenWaitingAsync();

        Assert.Equal(["10", "11"], plugin.Checkpoints);
        Assert.Equal(["SaveCheckpoint 11", "SaveCheckpoint 12"], context.Calls.Where(c => c.StartsWith("SaveCheckpoint", StringComparison.Ordinal)));

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Patience, TestContext.Current.CancellationToken));
    }

    private static string TextOf(IReadOnlyList<TrashChange> changes) => string.Join(",", changes.Select(c => $"{c.ItemId}:{c.IsTrashed}"));

    [Fact]
    public async Task TrashChanges_BetweenPolls_ComeAfterReadChanges_AndKeepTheSchedule()
    {
        var order = new List<string>();
        var plugin = new FakePolling(_time, new PollResult("11", []), new PollResult("12", []), new PollResult("11", []))
        {
            Sync = (request, changes) =>
            {
                order.Add($"讀 {request.Checkpoint}");
                return Task.FromResult("11r");
            },
            SyncTrash = (request, changes, _) =>
            {
                order.Add($"丟 {request.Checkpoint} {TextOf(changes)}");
                return Task.FromResult("11t");
            },
        };
        var context = new RecordingContext(Values, checkpoint: "10");
        using var stop = new CancellationTokenSource();
        var run = plugin.RunAsync(context, stop.Token);

        await _time.WhenWaitingAsync();
        _time.Advance(TimeSpan.FromSeconds(20));
        context.AddTrashChange(new TrashChange("a", true));
        await _time.WhenWaitingAsync();
        Assert.Equal(["丟 11 a:True"], order);
        Assert.Equal(TimeSpan.FromSeconds(40), _time.Waits[^1]);

        _time.Advance(TimeSpan.FromSeconds(40));
        await _time.WhenWaitingAsync();
        Assert.Equal(["10", "11t"], plugin.Checkpoints);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Patience, TestContext.Current.CancellationToken));

        // 查詢的時候兩種都來了：先處理已讀
        order.Clear();
        var second = new RecordingContext(Values, checkpoint: "10");
        second.AddTrashChange(new TrashChange("a", true));
        second.AddTrashChange(new TrashChange("b", false));
        second.AddReadChange(new ReadChange("a", true));
        await RunUntilWaitingAsync(plugin, second, rounds: 1);
        Assert.Equal(["讀 11", "丟 11r a:True,b:False"], order);
    }

    // 搬到一半先存的，之後丟例外也要從那裡接著做，不能退回查詢完的那一份
    [Fact]
    public async Task SyncTrashFails_ContinuesFromWhatItSaved()
    {
        var plugin = new FakePolling(_time, new PollResult("11", []), new PollResult("12", []))
        {
            SyncTrash = (request, _, _) =>
            {
                request.SaveCheckpoint("11 搬到一半");
                throw new IOException("斷線");
            },
        };
        var context = new RecordingContext(Values, checkpoint: "10");
        using var stop = new CancellationTokenSource();
        var run = plugin.RunAsync(context, stop.Token);

        await _time.WhenWaitingAsync();
        context.AddTrashChange(new TrashChange("a", true));
        await _time.WhenWaitingAsync();
        _time.Advance(plugin.Interval);
        await _time.WhenWaitingAsync();

        Assert.Equal(["10", "11 搬到一半"], plugin.Checkpoints);
        Assert.Contains("SaveCheckpoint 11 搬到一半", context.Calls);
        Assert.Contains(context.Calls, c => c.StartsWith("Log 刪除或復原沒有同步到來源", StringComparison.Ordinal));
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Patience, TestContext.Current.CancellationToken));
    }

    // 主機沒有回應時，那一輪要等一陣子才失敗。這段時間刪的不能不見，要讓插件記下來，下次連上再做
    [Fact]
    public async Task PollFails_TrashChangesInTheMeantime_AreHandedOverToBeSaved()
    {
        RecordingContext context = null!;
        CancellationToken given = default;
        var plugin = new FakePolling(_time, new PollResult("11", []))
        {
            Poll = (_, _) =>
            {
                context.AddTrashChange(new TrashChange("a", true));
                throw new PluginUnreachableException("連不到主機");
            },
            SyncTrash = (request, changes, ct) =>
            {
                given = ct;
                request.SaveCheckpoint($"{request.Checkpoint} 要搬 {TextOf(changes)}");
                ct.ThrowIfCancellationRequested();
                throw new InvalidOperationException("不能再連線，會讓「連不上」晚很久才出現");
            },
        };
        context = new RecordingContext(Values, checkpoint: "10");

        await Assert.ThrowsAsync<PluginUnreachableException>(() => plugin.RunAsync(context, CancellationToken.None).WaitAsync(Patience, TestContext.Current.CancellationToken));

        Assert.True(given.IsCancellationRequested);
        Assert.Equal("SaveCheckpoint 10 要搬 a:True", Assert.Single(context.Calls, c => c.StartsWith("SaveCheckpoint", StringComparison.Ordinal)));
        Assert.DoesNotContain(context.Calls, c => c.StartsWith("Log", StringComparison.Ordinal));
    }

    // 第一輪還沒查過的話沒有位置可以記，也不會有使用者看過的通知
    [Fact]
    public async Task FirstPollFails_WithoutACheckpoint_DoesNotHandOver()
    {
        RecordingContext context = null!;
        var plugin = new FakePolling(_time, new PollResult("11", []))
        {
            Poll = (_, _) =>
            {
                context.AddTrashChange(new TrashChange("a", true));
                throw new PluginUnreachableException("連不到主機");
            },
            SyncTrash = (_, _, _) => throw new InvalidOperationException("不該呼叫"),
        };
        context = new RecordingContext(Values, checkpoint: null);

        await Assert.ThrowsAsync<PluginUnreachableException>(() => plugin.RunAsync(context, CancellationToken.None).WaitAsync(Patience, TestContext.Current.CancellationToken));

        Assert.DoesNotContain(context.Calls, c => c.StartsWith("Log", StringComparison.Ordinal));
    }

    // 只和查詢前的比，會以為沒有變，存檔就停在中間那一份
    [Fact]
    public async Task SaveCheckpoint_DuringAPoll_ThenReturningTheOldOne_SavesTheOldOne()
    {
        var plugin = new FakePolling(_time, new PollResult("10", []))
        {
            Poll = (_, request) =>
            {
                request.SaveCheckpoint("中間");
                return Task.FromResult(new PollResult("10", []));
            },
        };
        var context = new RecordingContext(Values, checkpoint: "10");

        await RunUntilWaitingAsync(plugin, context, rounds: 1);

        Assert.Equal("10", context.Checkpoint);
    }

    [Fact]
    public async Task SaveCheckpoint_DuringAPoll_IsSaved_ButNotWhenTesting()
    {
        var plugin = new FakePolling(_time, new PollResult("11", []))
        {
            Poll = (_, request) =>
            {
                request.SaveCheckpoint("中間");
                Assert.Throws<ArgumentNullException>(() => request.SaveCheckpoint(null!));
                return Task.FromResult(new PollResult("11", []));
            },
        };
        await plugin.TestConnectionAsync(Values, TestContext.Current.CancellationToken);

        var context = new RecordingContext(Values, checkpoint: "10");
        await RunUntilWaitingAsync(plugin, context, rounds: 1);

        Assert.Equal(["SaveCheckpoint 中間", "SaveCheckpoint 11"], context.Calls.Where(c => c.StartsWith("SaveCheckpoint", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Polling_PassesOnWhatWasReadElsewhere()
    {
        var plugin = new FakePolling(_time, new PollResult("10", []), new PollResult("10", []) { ReadElsewhere = ["8", "9"] });
        var context = new RecordingContext(Values, checkpoint: "10");

        await RunUntilWaitingAsync(plugin, context, rounds: 2);

        Assert.Equal(["LoadCheckpoint", "ReportConnected", "CatchUpFinished", "MarkRead 8", "MarkRead 9"], context.Calls);
    }

    [Fact]
    public async Task Polling_PassesOnWhatWasDeletedElsewhere()
    {
        var plugin = new FakePolling(_time, new PollResult("12", [Item("11")]) { ReadElsewhere = ["7"], DeletedElsewhere = ["8"] });
        var context = new RecordingContext(Values, checkpoint: "10");

        await RunUntilWaitingAsync(plugin, context, rounds: 1);

        Assert.Equal(["LoadCheckpoint", "ReportConnected", "Publish 11", "MarkRead 7", "MarkDeleted 8", "SaveCheckpoint 12", "CatchUpFinished"], context.Calls);
    }

    [Theory]
    [InlineData("DeletedElsewhere 不能是 null")]
    [InlineData("DeletedElsewhere 裡不能有 null")]
    public async Task DeletedElsewhereWithNull_IsRejected(string problem)
    {
        var result = problem == "DeletedElsewhere 不能是 null"
            ? new PollResult("11", []) { DeletedElsewhere = null! }
            : new PollResult("11", []) { DeletedElsewhere = [null!] };
        var context = new RecordingContext(Values, checkpoint: "10");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new FakePolling(_time, result).RunAsync(context, _stop.Token));

        Assert.Contains(problem, error.Message);
        Assert.Equal(["LoadCheckpoint"], context.Calls);
    }

    [Fact]
    public async Task Polling_WaitsTheInterval_AndStopsAtOnce()
    {
        var plugin = new FakePolling(_time, new PollResult("10", []), new PollResult("11", [Item("11")])) { Interval = TimeSpan.FromMinutes(1) };
        var context = new RecordingContext(Values, checkpoint: "10");
        var run = plugin.RunAsync(context, _stop.Token);
        await _time.WhenWaitingAsync();

        _time.Advance(TimeSpan.FromMinutes(1) - TimeSpan.FromMilliseconds(1));
        Assert.Single(plugin.Checkpoints);
        _time.Advance(TimeSpan.FromMilliseconds(1));
        await _time.WhenWaitingAsync();
        Assert.Equal(2, plugin.Checkpoints.Count);
        Assert.Equal([TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1)], _time.Waits);

        // 時間沒有往前，所以能結束就代表不是等到下一次查詢
        await _stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Patience, TestContext.Current.CancellationToken));
        Assert.Equal(2, plugin.Checkpoints.Count);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(9_999)]
    [InlineData(10_000)]
    public async Task Polling_IntervalBelow10Seconds_CountsAs10(int milliseconds)
    {
        var plugin = new FakePolling(_time, new PollResult("10", [])) { Interval = TimeSpan.FromMilliseconds(milliseconds) };

        await RunUntilWaitingAsync(plugin, new RecordingContext(Values));

        Assert.Equal([TimeSpan.FromSeconds(10)], _time.Waits);
    }

    [Theory]
    [InlineData(24)]
    [InlineData(25)]
    [InlineData(60 * 24)] // 超過 49.7 天，Task.Delay 會丟例外
    public async Task Polling_IntervalAbove1Day_CountsAs1Day(int hours)
    {
        var plugin = new FakePolling(_time, new PollResult("10", [])) { Interval = TimeSpan.FromHours(hours) };

        await RunUntilWaitingAsync(plugin, new RecordingContext(Values));

        Assert.Equal([TimeSpan.FromDays(1)], _time.Waits);
    }

    [Fact]
    public async Task Polling_AnAnswerThatComesAfterStopping_IsIgnored()
    {
        var answer = new TaskCompletionSource<PollResult>();
        var plugin = new FakePolling(_time) { Poll = (_, _) => answer.Task };
        var context = new RecordingContext(Values, checkpoint: "10");
        var run = plugin.RunAsync(context, _stop.Token);

        await _stop.CancelAsync();
        answer.SetResult(new PollResult("11", [Item("11")]));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Patience, TestContext.Current.CancellationToken));
        Assert.Equal(["LoadCheckpoint"], context.Calls);
    }

    [Fact]
    public async Task Polling_LetsExceptionsThrough()
    {
        foreach (var error in new Exception[] { new PluginUnreachableException("連不到"), new PluginSignInException("密碼錯誤"), new InvalidOperationException("壞了") })
        {
            // 第一次就連不到的話，不能說已經連上
            var offline = new RecordingContext(Values, checkpoint: "10");
            var first = new FakePolling(_time) { Poll = (_, _) => Task.FromException<PollResult>(error) };
            Assert.Same(error, await Record.ExceptionAsync(() => first.RunAsync(offline, _stop.Token)));
            Assert.Equal(["LoadCheckpoint"], offline.Calls);

            // 連上之後才斷線
            var later = new FakePolling(_time) { Poll = (round, _) => round == 1 ? Task.FromResult(new PollResult("11", [])) : Task.FromException<PollResult>(error) };
            var run = later.RunAsync(new RecordingContext(Values, checkpoint: "10"), _stop.Token);
            await _time.WhenWaitingAsync();
            _time.Advance(later.Interval);
            Assert.Same(error, await Record.ExceptionAsync(() => run.WaitAsync(Patience, TestContext.Current.CancellationToken)));
        }
    }

    // 少了 checkpoint 的話，插件看起來正常，但是永遠不會有通知
    [Theory]
    [InlineData("PollResult 不能是 null")]
    [InlineData("Checkpoint 不能是 null")]
    [InlineData("Items 不能是 null")]
    [InlineData("Items 裡不能有 null")]
    [InlineData("ReadElsewhere 不能是 null")]
    [InlineData("ReadElsewhere 裡不能有 null")]
    public async Task Polling_ResultWithNull_SaysWhichPart(string problem)
    {
        var result = problem switch
        {
            "PollResult 不能是 null" => null!,
            "Checkpoint 不能是 null" => new PollResult(null!, []),
            "Items 不能是 null" => new PollResult("11", null!),
            "Items 裡不能有 null" => new PollResult("11", [Item("11"), null!]),
            "ReadElsewhere 不能是 null" => new PollResult("11", []) { ReadElsewhere = null! },
            _ => new PollResult("11", []) { ReadElsewhere = [null!] },
        };
        var context = new RecordingContext(Values, checkpoint: "10");

        var errors = new[]
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => new FakePolling(_time, result).RunAsync(context, _stop.Token)),
            await Assert.ThrowsAsync<InvalidOperationException>(() => new FakePolling(_time, result).TestConnectionAsync(Values, _stop.Token)),
        };

        Assert.All(errors, e => Assert.Contains(problem, e.Message));
        Assert.Equal(["LoadCheckpoint"], context.Calls);
    }

    [Fact]
    public async Task Polling_Session_IsKeptDuringTheRun_AndDisposedAtTheEnd()
    {
        var created = new List<FakeSession>();
        var seen = new List<IDisposable?>();
        var plugin = new FakePolling(_time)
        {
            Poll = (_, request) =>
            {
                seen.Add(request.Session);
                if (request.Session is not FakeSession)
                {
                    var session = new FakeSession();
                    created.Add(session);
                    request.Session = session;
                }

                Assert.Equal(0, created[^1].DisposeCount);
                return Task.FromResult(new PollResult("10", []));
            },
        };

        await RunUntilWaitingAsync(plugin, new RecordingContext(Values), rounds: 3);
        Assert.Equal([null, created[0], created[0]], seen);
        Assert.Equal(1, created[0].DisposeCount);

        // 下一次執行和測試連線都要自己重新連線
        await RunUntilWaitingAsync(plugin, new RecordingContext(Values));
        await plugin.TestConnectionAsync(Values, _stop.Token);
        Assert.Equal([null, created[0], created[0], null, null], seen);
        Assert.Equal([1, 1, 1], created.Select(s => s.DisposeCount));
    }

    [Fact]
    public async Task Polling_Session_IsDisposed_WhenTheRunFails()
    {
        var session = new FakeSession();
        var error = new PluginUnreachableException("斷線");
        var plugin = new FakePolling(_time)
        {
            Poll = (_, request) =>
            {
                request.Session = session;
                return Task.FromException<PollResult>(error);
            },
        };

        Assert.Same(error, await Record.ExceptionAsync(() => plugin.RunAsync(new RecordingContext(Values), _stop.Token)));
        Assert.Equal(1, session.DisposeCount);

        Assert.Same(error, await Record.ExceptionAsync(() => plugin.TestConnectionAsync(Values, _stop.Token)));
        Assert.Equal(2, session.DisposeCount);
    }

    [Fact]
    public async Task Polling_ReplacedSession_IsDisposedAtOnce()
    {
        var (first, second) = (new FakeSession(), new FakeSession());
        var plugin = new FakePolling(_time)
        {
            Poll = (_, request) =>
            {
                request.Session = first;
                request.Session = first;
                Assert.Equal(0, first.DisposeCount);

                request.Session = second;
                Assert.Equal((1, 0), (first.DisposeCount, second.DisposeCount));

                request.Session = null;
                Assert.Equal((1, 1), (first.DisposeCount, second.DisposeCount));
                return Task.FromResult(new PollResult("10", []));
            },
        };

        await RunUntilWaitingAsync(plugin, new RecordingContext(Values));

        Assert.Equal((1, 1), (first.DisposeCount, second.DisposeCount));
    }

    [Fact]
    public async Task Polling_SessionThatComesAfterTheRun_IsDisposedToo()
    {
        PollRequest? kept = null;
        var plugin = new FakePolling(_time)
        {
            Poll = (_, request) =>
            {
                kept = request;
                return Task.FromResult(new PollResult("10", []));
            },
        };
        await RunUntilWaitingAsync(plugin, new RecordingContext(Values));

        // 插件留在背景的連線，到執行結束之後才連上
        var late = new FakeSession();
        kept!.Session = late;

        Assert.Equal(1, late.DisposeCount);
        Assert.Null(kept.Session);
    }

    [Fact]
    public async Task Polling_DisposeThatFails_IsLogged_AndDoesNotHideTheError()
    {
        var error = new PluginUnreachableException("斷線");
        var plugin = new FakePolling(_time)
        {
            Poll = (_, request) =>
            {
                request.Session = new FakeSession { Error = new IOException("換掉時失敗") };
                request.Session = new FakeSession { Error = new UnreadableException() };
                return Task.FromException<PollResult>(error);
            },
        };
        var context = new RecordingContext(Values);

        Assert.Same(error, await Record.ExceptionAsync(() => plugin.RunAsync(context, _stop.Token)));

        Assert.Equal(3, context.Calls.Count);
        Assert.Contains("換掉時失敗", context.Calls[1]);
        Assert.Contains(nameof(UnreadableException), context.Calls[2]);
    }

    [Fact]
    public async Task Polling_DisposeThatFailsAfterTestConnection_IsTraced_AndDoesNotHideTheError()
    {
        // Trace 是整個程式共用的，所以只找這次測試的文字
        var marker = $"{Guid.NewGuid()}";
        using var trace = new StringWriter();
        using var listener = new TextWriterTraceListener(TextWriter.Synchronized(trace));
        Trace.Listeners.Add(listener);
        try
        {
            var plugin = new FakePolling(_time)
            {
                Poll = (_, request) =>
                {
                    request.Session = new FakeSession { Error = new IOException(marker) };
                    return Task.FromResult(new PollResult("10", []));
                },
            };

            await plugin.TestConnectionAsync(Values, _stop.Token);
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }

        Assert.Contains(marker, trace.ToString());
    }

    [Fact]
    public async Task Polling_Log_GoesToTheContext()
    {
        var plugin = new FakePolling(_time)
        {
            Poll = (_, request) =>
            {
                Assert.Same(Values, request.Values);
                request.Log("查了一次");
                return Task.FromResult(new PollResult("10", []));
            },
        };
        var context = new RecordingContext(Values, checkpoint: "10");

        await RunUntilWaitingAsync(plugin, context);

        Assert.Equal(["LoadCheckpoint", "Log 查了一次", "ReportConnected", "CatchUpFinished"], context.Calls);
    }

    [Fact]
    public async Task Polling_TestConnection_AsksOnceWithoutACheckpoint()
    {
        var error = new PluginSignInException("密碼錯誤");
        var plugin = new FakePolling(_time) { Poll = (round, _) => round == 1 ? Task.FromResult(new PollResult("10", [])) : Task.FromException<PollResult>(error) };

        await plugin.TestConnectionAsync(Values, _stop.Token);
        Assert.Equal([null], plugin.Checkpoints);

        Assert.Same(error, await Record.ExceptionAsync(() => plugin.TestConnectionAsync(Values, _stop.Token)));
    }

    [Fact]
    public async Task Polling_LoadChoices_SaysWhichFieldIsMissing()
    {
        var error = await Assert.ThrowsAsync<NotSupportedException>(() => new FakePolling(_time).LoadChoicesAsync("rooms", Values, _stop.Token));

        Assert.Contains("rooms", error.Message);
    }

    [Fact]
    public async Task Polling_WithoutATimeProvider_UsesTheSystemTime()
    {
        var plugin = new PluginWithoutConstructor();
        var context = new RecordingContext(Values);
        var run = plugin.RunAsync(context, _stop.Token);

        await context.WaitForAsync(calls => calls.Contains("CatchUpFinished"));
        await _stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Patience, TestContext.Current.CancellationToken));
    }

    private static NotificationItem Item(string id) =>
        new(id, "標題", "內文", DateTimeOffset.UnixEpoch, new Uri("https://example.com/"), new NotificationKind("封", "新信"), IsCatchUp: false);

    // 執行到插件等了 rounds 次，再停掉
    private async Task RunUntilWaitingAsync(FakePolling plugin, RecordingContext context, int rounds = 1)
    {
        using var stop = new CancellationTokenSource();
        var run = plugin.RunAsync(context, stop.Token);
        for (var round = 1; round < rounds; round++)
        {
            await _time.WhenWaitingAsync();
            _time.Advance(plugin.Interval);
        }

        await _time.WhenWaitingAsync();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Patience, TestContext.Current.CancellationToken));
    }

    private sealed class FakeSession : IDisposable
    {
        public int DisposeCount { get; private set; }

        public Exception? Error { get; init; }

        public void Dispose()
        {
            DisposeCount++;
            if (Error is not null) throw Error;
        }
    }

    // 插件自己的例外型別，連讀訊息都會失敗
    private sealed class UnreadableException : Exception
    {
        public override string Message => throw new InvalidOperationException("讀不出來");
    }

    private class PluginWithoutConstructor : PollingNotifierPlugin
    {
        public override PluginInfo Info { get; } = new("fake", "假插件", "測試用", new Version(1, 0), new Version(0, 1), "M4 4h16v16H4z", "#336699");

        public override IReadOnlyList<SettingField> Fields => [];

        protected override TimeSpan GetInterval(FieldValues values) => TimeSpan.FromMinutes(1);

        protected override Task<PollResult> PollAsync(PollRequest request, CancellationToken ct) => Task.FromResult(new PollResult("1", []));
    }

    private sealed class FakePolling(TimeProvider time, params PollResult[] answers) : PollingNotifierPlugin(time)
    {
        public TimeSpan Interval { get; init; } = TimeSpan.FromMinutes(1);

        // 第幾次查詢（從 1 開始），回傳什麼
        public Func<int, PollRequest, Task<PollResult>> Poll { get; init; } = (round, _) => Task.FromResult(answers[round - 1]);

        public List<string?> Checkpoints { get; } = [];

        // null 的話用 PollingNotifierPlugin 原本的做法
        public Func<PollRequest, IReadOnlyList<ReadChange>, Task<string>>? Sync { get; init; }

        public override PluginInfo Info { get; } = new("fake", "假插件", "測試用", new Version(1, 0), new Version(0, 1), "M4 4h16v16H4z", "#336699");

        protected override Task<string> SyncReadAsync(PollRequest request, IReadOnlyList<ReadChange> changes, CancellationToken ct) =>
            Sync is null ? base.SyncReadAsync(request, changes, ct) : Sync(request, changes);

        public Func<PollRequest, IReadOnlyList<TrashChange>, CancellationToken, Task<string>>? SyncTrash { get; init; }

        protected override Task<string> SyncTrashAsync(PollRequest request, IReadOnlyList<TrashChange> changes, CancellationToken ct) =>
            SyncTrash is null ? base.SyncTrashAsync(request, changes, ct) : SyncTrash(request, changes, ct);

        public override IReadOnlyList<SettingField> Fields => [];

        protected override TimeSpan GetInterval(FieldValues values) => Interval;

        protected override Task<PollResult> PollAsync(PollRequest request, CancellationToken ct)
        {
            Checkpoints.Add(request.Checkpoint);
            return Poll(Checkpoints.Count, request);
        }
    }

    // 沒有改寫 ReadChanges，拿到的是介面預設的那一個
    private sealed class OldHostContext(RecordingContext context) : IPluginContext
    {
        public FieldValues Values => context.Values;

        public string? LoadCheckpoint() => context.LoadCheckpoint();

        public void SaveCheckpoint(string value) => context.SaveCheckpoint(value);

        public void ReportConnected() => context.ReportConnected();

        public void Publish(NotificationItem item) => context.Publish(item);

        public void MarkRead(string itemId) => context.MarkRead(itemId);

        public void CatchUpFinished() => context.CatchUpFinished();

        public void Log(string message) => context.Log(message);
    }
}
