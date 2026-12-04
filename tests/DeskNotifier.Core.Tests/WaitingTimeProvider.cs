using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Core.Tests;

/// <summary>
/// 假的時間，並且記下插件每次要等多久。
/// 插件還沒開始等就把時間往前調，插件會從調過的時間才開始算，永遠等不到，所以要先呼叫 <see cref="WhenWaitingAsync"/>。
/// </summary>
internal sealed class WaitingTimeProvider() : FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero))
{
    // 只有測試失敗時才會等這麼久
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim _started = new(0);
    private readonly List<TimeSpan> _waits = [];

    public IReadOnlyList<TimeSpan> Waits
    {
        get
        {
            lock (_waits) return [.. _waits];
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        lock (_waits) _waits.Add(dueTime);
        _started.Release();
        return timer;
    }

    /// <summary>等到插件開始等。每呼叫一次算一次等待。</summary>
    public async Task WhenWaitingAsync() =>
        Assert.True(await _started.WaitAsync(Patience, TestContext.Current.CancellationToken), "插件一直沒有開始等。");
}
