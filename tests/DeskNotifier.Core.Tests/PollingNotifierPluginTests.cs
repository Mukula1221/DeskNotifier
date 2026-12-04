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
        await RunUntilWaitingAsync(plugin, context);

        Assert.Equal([("11", true), ("12", false), ("13", true)], context.Items.Select(i => (i.Id, i.IsCatchUp)));
        Assert.Equal(["10", "11", "12"], plugin.Checkpoints);
        Assert.Equal(2, context.Calls.Count(c => c == "ReportConnected"));
        Assert.Equal(2, context.Calls.Count(c => c == "CatchUpFinished"));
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
    public async Task Polling_PassesOnWhatWasReadElsewhere()
    {
        var plugin = new FakePolling(_time, new PollResult("10", []), new PollResult("10", []) { ReadElsewhere = ["8", "9"] });
        var context = new RecordingContext(Values, checkpoint: "10");

        await RunUntilWaitingAsync(plugin, context, rounds: 2);

        Assert.Equal(["LoadCheckpoint", "ReportConnected", "CatchUpFinished", "MarkRead 8", "MarkRead 9"], context.Calls);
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

    private class PluginWithoutConstructor : PollingNotifierPlugin
    {
        public override PluginInfo Info { get; } = new("fake", "假插件", "測試用", new Version(1, 0), new Version(0, 1), "M4 4h16v16H4z", "#336699");

        public override IReadOnlyList<SettingField> Fields => [];

        protected override TimeSpan GetInterval(FieldValues values) => TimeSpan.FromMinutes(1);

        protected override Task<PollResult> PollAsync(FieldValues values, string? checkpoint, CancellationToken ct) => Task.FromResult(new PollResult("1", []));
    }

    private sealed class FakePolling(TimeProvider time, params PollResult[] answers) : PollingNotifierPlugin(time)
    {
        public TimeSpan Interval { get; init; } = TimeSpan.FromMinutes(1);

        // 第幾次查詢（從 1 開始），回傳什麼
        public Func<int, CancellationToken, Task<PollResult>> Poll { get; init; } = (round, _) => Task.FromResult(answers[round - 1]);

        public List<string?> Checkpoints { get; } = [];

        public override PluginInfo Info { get; } = new("fake", "假插件", "測試用", new Version(1, 0), new Version(0, 1), "M4 4h16v16H4z", "#336699");

        public override IReadOnlyList<SettingField> Fields => [];

        protected override TimeSpan GetInterval(FieldValues values) => Interval;

        protected override Task<PollResult> PollAsync(FieldValues values, string? checkpoint, CancellationToken ct)
        {
            Checkpoints.Add(checkpoint);
            return Poll(Checkpoints.Count, ct);
        }
    }
}
