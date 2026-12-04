using DeskKit.Forms;

namespace DeskNotifier.PluginSdk.Testing;

/// <summary>
/// 測試用的 <see cref="IPluginContext"/>，把插件的呼叫依照順序記下來，不會跳通知，也不會寫檔案。
/// 可以從多個執行緒呼叫。
/// </summary>
/// <remarks>
/// 存過的 checkpoint 會留著。同一個 <see cref="RecordingContext"/> 拿去執行第二次，就像重開程式之後再連上。
/// </remarks>
/// <param name="values">插件讀到的設定。</param>
/// <param name="checkpoint">上次看到哪裡。null 代表使用者剛設定好。</param>
public sealed class RecordingContext(FieldValues values, string? checkpoint = null) : IPluginContext
{
    private static readonly TimeSpan DefaultPatience = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private readonly List<Call> _calls = [];
    private TaskCompletionSource _nextCall = NewSignal();
    private string? _checkpoint = checkpoint;

    /// <summary>一次呼叫。<paramref name="Item"/> 只有 Publish 才有。</summary>
    internal sealed record Call(string Name, string? Argument = null, NotificationItem? Item = null);

    /// <inheritdoc />
    public FieldValues Values { get; } = values;

    /// <summary>
    /// 到目前為止的呼叫，依照順序。寫法是方法名稱，有參數的話空一格再接參數，例如
    /// <c>LoadCheckpoint</c>、<c>ReportConnected</c>、<c>Publish mail-1</c>（通知的 Id）、<c>MarkRead mail-1</c>、
    /// <c>SaveCheckpoint 42</c>、<c>CatchUpFinished</c>、<c>Log 斷線</c>。每次讀取都是新的一份。
    /// </summary>
    public IReadOnlyList<string> Calls => [.. Recorded.Select(c => c.Argument is null ? c.Name : $"{c.Name} {c.Argument}")];

    /// <summary>到目前為止送出的通知，依照順序。每次讀取都是新的一份。</summary>
    public IReadOnlyList<NotificationItem> Items => [.. Recorded.Select(c => c.Item).OfType<NotificationItem>()];

    internal IReadOnlyList<Call> Recorded
    {
        get
        {
            lock (_gate) return [.. _calls];
        }
    }

    /// <summary>
    /// 等到插件做到某件事，例如 <c>WaitForAsync(calls => calls.Contains("CatchUpFinished"))</c>。插件先做完了也沒關係，會馬上返回。
    /// </summary>
    /// <param name="isEnough">看 <see cref="Calls"/> 決定夠了沒有。每次有新的呼叫就會再問一次。</param>
    /// <param name="patience">最多等多久，用的是真正的時間。沒有給就是 10 秒。</param>
    /// <returns>夠了就完成的 task。</returns>
    /// <exception cref="TimeoutException">時間到了還不夠。訊息會列出目前的呼叫。</exception>
    public async Task WaitForAsync(Func<IReadOnlyList<string>, bool> isEnough, TimeSpan? patience = null)
    {
        ArgumentNullException.ThrowIfNull(isEnough);

        var limit = patience ?? DefaultPatience;
        if (!await WaitForAsync(isEnough, Task.Delay(limit)).ConfigureAwait(false))
            throw new TimeoutException($"等了 {limit.TotalSeconds:0.#} 秒，插件還沒有做到。目前的呼叫：{string.Join("、", Calls)}");
    }

    // giveUp 先完成就回傳 false
    internal async Task<bool> WaitForAsync(Func<IReadOnlyList<string>, bool> isEnough, Task giveUp)
    {
        while (true)
        {
            // 先拿訊號再看呼叫，中間來的呼叫才不會漏掉
            Task nextCall;
            lock (_gate) nextCall = _nextCall.Task;
            if (isEnough(Calls)) return true;
            if (await Task.WhenAny(nextCall, giveUp).ConfigureAwait(false) == giveUp) return false;
        }
    }

    /// <inheritdoc />
    public string? LoadCheckpoint()
    {
        Record(new Call(nameof(LoadCheckpoint)));
        lock (_gate) return _checkpoint;
    }

    /// <inheritdoc />
    public void SaveCheckpoint(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        lock (_gate) _checkpoint = value;
        Record(new Call(nameof(SaveCheckpoint), value));
    }

    /// <inheritdoc />
    public void ReportConnected() => Record(new Call(nameof(ReportConnected)));

    /// <inheritdoc />
    public void Publish(NotificationItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Record(new Call(nameof(Publish), item.Id, item));
    }

    /// <inheritdoc />
    public void MarkRead(string itemId)
    {
        ArgumentNullException.ThrowIfNull(itemId);
        Record(new Call(nameof(MarkRead), itemId));
    }

    /// <inheritdoc />
    public void CatchUpFinished() => Record(new Call(nameof(CatchUpFinished)));

    /// <inheritdoc />
    public void Log(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        Record(new Call(nameof(Log), message));
    }

    private void Record(Call call)
    {
        TaskCompletionSource signal;
        lock (_gate)
        {
            _calls.Add(call);
            (signal, _nextCall) = (_nextCall, NewSignal());
        }

        signal.SetResult();
    }

    // 等的人在別的執行緒繼續，測試裡的程式才不會跑到插件的呼叫堆疊裡
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
