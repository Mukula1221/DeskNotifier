using System.Threading.Channels;
using DeskKit.Forms;
using DeskNotifier.PluginProtocol;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.PluginHost;

/// <summary>
/// 一次執行給插件的 <see cref="IPluginContext"/>。每個呼叫都排進佇列就返回，不等主程式。
/// 執行結束後 <see cref="Close"/>，之後的呼叫什麼都不做。
/// </summary>
internal sealed class HostContext(
    long runId, IReadOnlyDictionary<string, string> values, LatestSecrets secrets, string? checkpoint, ChannelWriter<HostMessage> outbox) : IPluginContext
{
    private readonly object _gate = new();
    private readonly Channel<ReadChange> _readChanges = ChangeChannel.Create<ReadChange>();
    private readonly Channel<TrashChange> _trashChanges = ChangeChannel.Create<TrashChange>();
    private readonly Channel<RefreshRequest> _refreshRequests = ChangeChannel.Create<RefreshRequest>();
    private volatile bool _handlesRefresh;
    private string? _checkpoint = checkpoint;
    private bool _isClosed;

    public FieldValues Values { get; } = new(values, secrets.Read);

    // 一次執行中只有插件自己會改「看到哪裡」，所以手上這份一定是最新的，不用問主程式
    public string? LoadCheckpoint()
    {
        lock (_gate) return _isClosed ? null : _checkpoint;
    }

    // null 不更新手上這份，但還是告訴主程式，主程式照原本的規則寫 log
    public void SaveCheckpoint(string value) => Send(() =>
    {
        if (value is not null) _checkpoint = value;
        return new CheckpointSaved(runId, value);
    });

    public void ReportConnected() => Send(() => new Connected(runId));

    public void Publish(NotificationItem item) => Send(() => new Published(runId, item is null ? null : Protocol.Shortened(item)));

    public void MarkRead(string itemId) => Send(() => new MarkedRead(runId, itemId));

    public void MarkDeleted(string itemId) => Send(() => new MarkedDeleted(runId, itemId));

    public void CatchUpFinished() => Send(() => new CaughtUp(runId));

    public void Log(string message) => Send(() => new Logged(runId, message));

    public ChannelReader<ReadChange> ReadChanges => _readChanges.Reader;

    public ChannelReader<TrashChange> TrashChanges => _trashChanges.Reader;

    public ChannelReader<RefreshRequest> RefreshRequests
    {
        get
        {
            _handlesRefresh = true;
            return _refreshRequests.Reader;
        }
    }

    public void RefreshFinished() => Send(() => new Refreshed(runId));

    /// <summary>使用者按了「重新整理」。插件沒有讀過 <see cref="RefreshRequests"/> 的話不會處理，馬上回答，主程式才不會白等。</summary>
    public void Refresh()
    {
        if (_handlesRefresh) _refreshRequests.Writer.TryWrite(new RefreshRequest());
        else RefreshFinished();
    }

    /// <summary>主程式送來新的密碼，之後讀 <see cref="Values"/> 就是新的。</summary>
    public void Replace(IReadOnlyDictionary<string, string>? renewed)
    {
        if (renewed is not null) secrets.Replace(renewed);
    }

    /// <summary>主程式送來使用者標的已讀、未讀。結束之後送來的不理會。</summary>
    public void Deliver(IReadOnlyList<ReadChange>? changes)
    {
        foreach (var change in changes ?? [])
        {
            if (change?.ItemId is not null) _readChanges.Writer.TryWrite(change);
        }
    }

    /// <summary>主程式送來使用者移到回收桶、移回收件夾的。結束之後送來的不理會。</summary>
    public void Deliver(IReadOnlyList<TrashChange>? changes)
    {
        foreach (var change in changes ?? [])
        {
            if (change?.ItemId is not null) _trashChanges.Writer.TryWrite(change);
        }
    }

    /// <summary>之後插件呼叫什麼都不做。回傳之後不會再有這次執行的回報排進佇列。</summary>
    public void Close()
    {
        lock (_gate) _isClosed = true;
        _readChanges.Writer.TryComplete();
        _trashChanges.Writer.TryComplete();
        _refreshRequests.Writer.TryComplete();
    }

    // 在鎖裡排進佇列：Close 回傳之後才排的「完成」一定在所有回報後面
    private void Send(Func<HostMessage> create)
    {
        lock (_gate)
        {
            if (_isClosed) return;
            outbox.TryWrite(create());
        }
    }
}
