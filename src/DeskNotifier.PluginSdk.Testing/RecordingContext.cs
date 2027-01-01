using System.Globalization;
using System.Threading.Channels;
using DeskKit.Forms;

namespace DeskNotifier.PluginSdk.Testing;

/// <summary>
/// 測試用的 <see cref="IPluginContext"/>，把插件的呼叫依照順序記下來，不會跳通知，也不會寫檔案。
/// 可以從多個執行緒呼叫。
/// </summary>
/// <remarks>
/// <para>
/// 一個 <see cref="RecordingContext"/> 只代表一次 <see cref="INotifierPlugin.RunAsync"/>，和主程式一樣，每次執行都要建立新的。
/// 要測「重開程式之後再連上」，就把第一次的 <see cref="Checkpoint"/> 給第二個：<c>new RecordingContext(values, first.Checkpoint)</c>。
/// </para>
/// <para>最多記 100,000 次呼叫，之後的不記，插件寫成無窮迴圈時才不會用光記憶體。</para>
/// </remarks>
/// <param name="values">插件讀到的設定。</param>
/// <param name="checkpoint">上次看到哪裡。null 代表使用者剛設定好。</param>
public sealed class RecordingContext(FieldValues values, string? checkpoint = null) : IPluginContext
{
    internal const int MaxCalls = 100_000;

    // 訊息的寫法不要跟著電腦的語言設定變
    internal static readonly string MaxCallsText = MaxCalls.ToString("N0", CultureInfo.InvariantCulture);

    private static readonly TimeSpan DefaultPatience = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private readonly List<Call> _calls = [];

    // 和主程式一樣最多放 1000 則
    private readonly Channel<ReadChange> _readChanges =
        Channel.CreateBounded<ReadChange>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Channel<TrashChange> _trashChanges =
        Channel.CreateBounded<TrashChange>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });

    private readonly Channel<RefreshRequest> _refreshRequests = Channel.CreateUnbounded<RefreshRequest>();

    private TaskCompletionSource _nextCall = NewSignal();
    private string? _checkpoint = checkpoint;
    private bool _isClosed;

    /// <summary>一次呼叫。<paramref name="Item"/> 只有 Publish 才有。</summary>
    internal sealed record Call(string Name, string? Argument = null, NotificationItem? Item = null)
    {
        // 等待的時候會一直讀，所以先組好
        public string Text { get; } = Argument is null ? Name : $"{Name} {Argument}";
    }

    /// <inheritdoc />
    public FieldValues Values { get; } = values;

    /// <summary>最近一次 <see cref="SaveCheckpoint"/> 的內容，還沒存過就是建立時給的。讀這個屬性不算插件的呼叫。</summary>
    public string? Checkpoint
    {
        get
        {
            lock (_gate) return _checkpoint;
        }
    }

    /// <summary>
    /// 到目前為止的呼叫，依照順序。寫法是方法名稱，有參數的話空一格再接參數，例如
    /// <c>LoadCheckpoint</c>、<c>ReportConnected</c>、<c>Publish mail-1</c>（通知的 Id）、<c>MarkRead mail-1</c>、<c>MarkDeleted mail-1</c>、
    /// <c>SaveCheckpoint 42</c>、<c>CatchUpFinished</c>、<c>RefreshFinished</c>、<c>Log 斷線</c>。每次讀取都是新的一份。
    /// </summary>
    public IReadOnlyList<string> Calls => [.. Recorded.Select(c => c.Text)];

    /// <summary>到目前為止送出的通知，依照順序。每次讀取都是新的一份。</summary>
    public IReadOnlyList<NotificationItem> Items => [.. Recorded.Select(c => c.Item).OfType<NotificationItem>()];

    // 這次執行開始時有沒有 checkpoint
    internal bool IsFirstConnection { get; } = checkpoint is null;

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
    /// <param name="isEnough">看 <see cref="Calls"/> 決定夠了沒有。有新的呼叫就會再問，插件連續呼叫好幾次時可能只問一次。</param>
    /// <param name="patience">最多等多久，用的是真正的時間。沒有給就是 10 秒。</param>
    /// <returns>夠了就完成的 task。</returns>
    /// <exception cref="TimeoutException">時間到了還不夠，或已經記滿了。訊息會列出最後幾個呼叫。</exception>
    public async Task WaitForAsync(Func<IReadOnlyList<string>, bool> isEnough, TimeSpan? patience = null)
    {
        ArgumentNullException.ThrowIfNull(isEnough);

        var limit = patience ?? DefaultPatience;
        if (await WaitForAsync(isEnough, Task.Delay(limit)).ConfigureAwait(false)) return;

        var calls = Calls;
        var reason = calls.Count >= MaxCalls ? $"插件呼叫了 {MaxCallsText} 次" : $"等了 {limit.TotalSeconds:0.#} 秒";
        throw new TimeoutException($"{reason}，還沒有等到。共 {calls.Count} 次呼叫，最後幾次是：{string.Join("、", calls.TakeLast(10).Select(Shorten))}");
    }

    // giveUp 先完成，或已經記滿了，就回傳 false
    internal async Task<bool> WaitForAsync(Func<IReadOnlyList<string>, bool> isEnough, Task giveUp)
    {
        while (true)
        {
            // 先拿訊號再看呼叫，中間來的呼叫才不會漏掉
            Task nextCall;
            bool isFull;
            lock (_gate) (nextCall, isFull) = (_nextCall.Task, _calls.Count >= MaxCalls);
            if (isEnough(Calls)) return true;
            if (isFull) return false;

            // 不能看 WhenAny 回傳哪一個：插件一直呼叫的話，每次都是 nextCall 先完成，就永遠不會放棄
            await Task.WhenAny(nextCall, giveUp).ConfigureAwait(false);
            if (giveUp.IsCompleted) return isEnough(Calls);
        }
    }

    // 那一次執行結束或被放棄了。和主程式一樣，之後的呼叫都不理會
    internal void Close()
    {
        lock (_gate) _isClosed = true;
    }

    /// <inheritdoc />
    public string? LoadCheckpoint()
    {
        lock (_gate)
        {
            Record(new Call(nameof(LoadCheckpoint)));
            return _checkpoint;
        }
    }

    /// <inheritdoc />
    public void SaveCheckpoint(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        // 在同一個鎖裡面改值和記錄，好幾個執行緒同時存的時候，留下的才會是最後記下來的那一個
        lock (_gate)
        {
            if (!_isClosed) _checkpoint = value;
            Record(new Call(nameof(SaveCheckpoint), value));
        }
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
    public void MarkDeleted(string itemId)
    {
        ArgumentNullException.ThrowIfNull(itemId);
        Record(new Call(nameof(MarkDeleted), itemId));
    }

    /// <inheritdoc />
    public void CatchUpFinished() => Record(new Call(nameof(CatchUpFinished)));

    /// <inheritdoc />
    public ChannelReader<ReadChange> ReadChanges => _readChanges.Reader;

    /// <summary>假裝使用者在主程式把一則通知標成已讀或未讀，插件會從 <see cref="ReadChanges"/> 讀到。</summary>
    /// <param name="change">變動。</param>
    /// <exception cref="ArgumentNullException"><paramref name="change"/> 是 null。</exception>
    public void AddReadChange(ReadChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        _readChanges.Writer.TryWrite(change);
    }

    /// <inheritdoc />
    public ChannelReader<TrashChange> TrashChanges => _trashChanges.Reader;

    /// <summary>假裝使用者在主程式把一則通知移到回收桶或移回收件夾，插件會從 <see cref="TrashChanges"/> 讀到。</summary>
    /// <param name="change">變動。</param>
    /// <exception cref="ArgumentNullException"><paramref name="change"/> 是 null。</exception>
    public void AddTrashChange(TrashChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        _trashChanges.Writer.TryWrite(change);
    }

    /// <inheritdoc />
    public ChannelReader<RefreshRequest> RefreshRequests => _refreshRequests.Reader;

    /// <summary>假裝使用者按了「重新整理」，插件會從 <see cref="RefreshRequests"/> 讀到，檢查完會呼叫 <see cref="RefreshFinished"/>。</summary>
    public void AddRefreshRequest() => _refreshRequests.Writer.TryWrite(new RefreshRequest());

    /// <inheritdoc />
    public void RefreshFinished() => Record(new Call(nameof(RefreshFinished)));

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
            if (_isClosed || _calls.Count >= MaxCalls) return;
            _calls.Add(call);
            (signal, _nextCall) = (_nextCall, NewSignal());
        }

        signal.SetResult();
    }

    private static string Shorten(string text) => text.Length <= 80 ? text : $"{text[..80]}…";

    // 等的人在別的執行緒繼續，測試裡的程式才不會跑到插件的呼叫堆疊裡
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
