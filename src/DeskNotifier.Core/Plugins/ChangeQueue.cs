using System.Threading.Channels;
using DeskNotifier.PluginProtocol;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins;

/// <summary>
/// 一組連線還沒交給插件的變動，例如使用者標的已讀。連上時交給那一次執行，斷線時先留著，下次連上再一起交。只放在記憶體，關掉程式就沒了。
/// 可以從任何執行緒呼叫。
/// </summary>
/// <param name="itemIdOf">變動是哪一則的。</param>
public sealed class ChangeQueue<T>(Func<T, string> itemIdOf) where T : class
{
    private readonly object _gate = new();

    // 同一則只留最後一次，順序照最後一次變動
    private readonly List<T> _pending = [];
    private ChannelWriter<T>? _target;

    internal IReadOnlyList<T> Pending
    {
        get
        {
            lock (_gate) return [.. _pending];
        }
    }

    /// <summary>有連上就交出去，沒有就留著。最多留 1000 則，超過丟最舊的。</summary>
    /// <exception cref="ArgumentNullException"><paramref name="changes"/> 是 null。</exception>
    public void Add(IReadOnlyList<T> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        lock (_gate)
        {
            foreach (var change in changes)
            {
                if (_target is not null)
                {
                    _target.TryWrite(change);
                    continue;
                }

                _pending.RemoveAll(c => itemIdOf(c) == itemIdOf(change));
                _pending.Add(change);
                if (_pending.Count > ChangeChannel.Capacity) _pending.RemoveAt(0);
            }
        }
    }

    /// <summary>連上了：留著的全部交出去，之後的直接交給 <paramref name="target"/>。</summary>
    public void Attach(ChannelWriter<T> target)
    {
        ArgumentNullException.ThrowIfNull(target);
        lock (_gate)
        {
            foreach (var change in _pending) target.TryWrite(change);
            _pending.Clear();
            _target = target;
        }
    }

    /// <summary>那一次執行結束了，之後的先留著。<paramref name="target"/> 已經不是現在的就不理會，舊的執行可能比新的晚結束。</summary>
    public void Detach(ChannelWriter<T> target)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_target, target)) _target = null;
        }
    }

    /// <summary>丟掉還沒交出去的。已經交給執行中插件的拿不回來。</summary>
    internal void Clear()
    {
        lock (_gate) _pending.Clear();
    }
}

/// <summary>使用者在主程式改的、要讓插件同步回來源的變動，一組連線一份。</summary>
public sealed class SyncQueues
{
    /// <summary>標成已讀、未讀。</summary>
    public ChangeQueue<ReadChange> Read { get; } = new(c => c.ItemId);

    /// <summary>移到回收桶、移回收件夾。</summary>
    public ChangeQueue<TrashChange> Trash { get; } = new(c => c.ItemId);

    /// <summary>丟掉還沒交出去的。</summary>
    internal void Clear()
    {
        Read.Clear();
        Trash.Clear();
    }
}
