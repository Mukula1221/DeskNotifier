using System.Text;
using System.Threading.Channels;
using DeskKit.Core.Storage;
using DeskKit.Core.Work;
using DeskKit.Forms;
using DeskNotifier.Core.Notifications;
using DeskNotifier.PluginProtocol;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins;

/// <summary>
/// 主程式給插件一次 <see cref="INotifierPlugin.RunAsync"/> 的 <see cref="IPluginContext"/>。
/// 通知交給 <see cref="NotificationCenter"/>，checkpoint 存成 <c>{folder}/checkpoints/{connectionId}.txt</c>，
/// <see cref="ReportConnected"/> 轉給 <see cref="IWorkSignal"/>。
/// </summary>
/// <remarks>
/// <para>
/// 插件呼叫的方法都不會丟例外：不合格的通知、存不進去的 checkpoint 都記到 log 再略過，log 裡沒有通知的內容。
/// 丟給插件的話，插件會被當成壞掉。
/// </para>
/// <para>
/// <see cref="Close"/> 之後插件呼叫什麼都不理會。<see cref="Close"/> 會等正在處理的呼叫做完，
/// 所以 <see cref="Close"/> 返回之後，這一次執行不會再改到清單和 checkpoint。所有成員都可以從多個執行緒呼叫。
/// </para>
/// </remarks>
public sealed class PluginContext : IPluginContext
{
    private readonly string _connectionId;
    private readonly Func<string> _name;
    private readonly string _checkpointPath;
    private readonly NotificationCenter _center;
    private readonly FileLog _log;
    private readonly IWorkSignal _signal;
    private readonly SyncQueues? _sync;
    private readonly Channel<ReadChange> _readChanges = ChangeChannel.Create<ReadChange>();
    private readonly Channel<TrashChange> _trashChanges = ChangeChannel.Create<TrashChange>();

    private readonly Channel<RefreshRequest> _refreshRequests = ChangeChannel.Create<RefreshRequest>();

    // 每個呼叫都在鎖裡面做完，Close 才能等到正在處理的呼叫
    private readonly object _gate = new();
    private bool _isClosed;

    /// <summary>準備給一次執行用。不會讀寫檔案。</summary>
    /// <param name="connectionId">哪一組連線，會變成檔名，只能是小寫英文、數字和 <c>-</c>。</param>
    /// <param name="name">
    /// 讀插件現在的名稱，例如 <see cref="PluginEntry.DisplayName"/>，整理過，會顯示在通知上。每次送通知都讀一次，改了名稱不用重新啟動，下一則就用新的。
    /// 要很快返回，不能丟例外。
    /// </param>
    /// <param name="values">使用者存好的設定。</param>
    /// <param name="folder">程式的資料夾，checkpoint 放在裡面的 <c>checkpoints</c>。</param>
    /// <param name="center">收通知的地方。</param>
    /// <param name="log">記錄插件的 <see cref="Log"/> 和略過的東西。</param>
    /// <param name="signal">這一次執行的 <see cref="IWorkSignal"/>。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionId"/> 的格式不對，或 <paramref name="folder"/> 是空字串。</exception>
    public PluginContext(
        string connectionId, Func<string> name, FieldValues values, string folder, NotificationCenter center, FileLog log, IWorkSignal signal,
        SyncQueues? sync = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(center);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(signal);

        _connectionId = connectionId;
        _name = name;
        Values = values;
        _checkpointPath = CheckpointPath(folder, connectionId);
        _center = center;
        _log = log;
        _signal = signal;
        _sync = sync;
        if (sync is not null) return;
        _readChanges.Writer.Complete();
        _trashChanges.Writer.Complete();
    }

    /// <inheritdoc />
    public FieldValues Values { get; }

    /// <summary><see cref="Values"/> 的密碼從這裡讀，執行中可以換新的。null 代表不會換。</summary>
    internal LatestSecrets? Secrets { get; init; }

    /// <summary>檢查過一次有沒有新的了，新的都送來了：補漏完成，或「重新整理」檢查完。</summary>
    internal Action? Checked { get; set; }

    internal string ConnectionId => _connectionId;

    internal bool IsClosed
    {
        get
        {
            lock (_gate) return _isClosed;
        }
    }

    /// <summary>
    /// 忘記一組連線的 checkpoint，下次從現在開始算。換了伺服器或帳號時用。沒有存過也可以呼叫。
    /// 要先停掉那組連線的插件，不然它可能又存一次。
    /// </summary>
    /// <param name="folder">和建立 <see cref="PluginContext"/> 時同一個資料夾。</param>
    /// <param name="connectionId">哪一組連線。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionId"/> 的格式不對，或 <paramref name="folder"/> 是空字串。</exception>
    /// <exception cref="IOException">檔案刪不掉，例如別的程式正開著。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限刪除。</exception>
    public static void ForgetCheckpoint(string folder, string connectionId)
    {
        try
        {
            File.Delete(CheckpointPath(folder, connectionId));
        }
        catch (DirectoryNotFoundException)
        {
            // 資料夾都還沒有，就是沒有存過
        }
    }

    /// <summary>之後插件呼叫什麼都不理會。會等正在處理的呼叫做完。可以重複呼叫。</summary>
    public void Close()
    {
        lock (_gate) _isClosed = true;
        _sync?.Read.Detach(_readChanges.Writer);
        _sync?.Trash.Detach(_trashChanges.Writer);
        _readChanges.Writer.TryComplete();
        _trashChanges.Writer.TryComplete();
        _refreshRequests.Writer.TryComplete();
    }

    /// <summary>使用者按了「重新整理」，插件檢查完會呼叫 <see cref="RefreshFinished"/>。</summary>
    internal void Refresh() => _refreshRequests.Writer.TryWrite(new RefreshRequest());

    /// <inheritdoc />
    public string? LoadCheckpoint() => IfOpen(() =>
    {
        try
        {
            return File.ReadAllText(_checkpointPath, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 當成第一次執行：這次從現在開始算，關掉期間的會漏掉，但不會因此一直連不上
            Write($"checkpoint 讀不到，這次從現在開始算（{ex.GetType().Name}）");
            return null;
        }
    });

    /// <inheritdoc />
    public void SaveCheckpoint(string value) => IfOpen(() =>
    {
        if (value is null)
        {
            Write("略過 null 的 checkpoint");
            return;
        }

        try
        {
            AtomicFile.Write(_checkpointPath, Encoding.UTF8.GetBytes(value));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 下次會從舊的位置開始，多送幾則已經收過的，NotificationStore 會擋掉
            Write($"checkpoint 存不進去（{ex.GetType().Name}）");
        }
    });

    /// <inheritdoc />
    public void ReportConnected() => IfOpen(() =>
    {
        _signal.ReportRunning();

        // 連上了才交出去。還連不上時一直重試，每一次都交出去的話，會被失敗的那幾次吃掉
        _sync?.Read.Attach(_readChanges.Writer);
        _sync?.Trash.Attach(_trashChanges.Writer);
    });

    /// <inheritdoc />
    public ChannelReader<ReadChange> ReadChanges => _readChanges.Reader;

    /// <inheritdoc />
    public ChannelReader<TrashChange> TrashChanges => _trashChanges.Reader;

    /// <inheritdoc />
    public void Publish(NotificationItem item) => IfOpen(() =>
    {
        if (item is null)
        {
            Write("略過一則通知：插件送了 null");
            return;
        }

        try
        {
            _center.Publish(_connectionId, _name(), item);
        }
        catch (ArgumentException ex)
        {
            // NotificationCenter 說明過這種例外的訊息裡沒有通知的內容
            Write($"略過一則通知：{ex.Message}");
        }
        catch (Exception ex)
        {
            // 不知道訊息裡有什麼，可能有標題，所以只記型別和位置
            Write($"略過一則通知，處理時發生錯誤。{ErrorText.WithoutMessages(ex)}");
        }
    });

    /// <inheritdoc />
    public void MarkRead(string itemId) => IfOpen(() =>
    {
        if (itemId is null)
        {
            Write("略過 MarkRead：插件送了 null");
            return;
        }

        try
        {
            _center.MarkReadElsewhere(_connectionId, itemId);
        }
        catch (Exception ex)
        {
            Write($"MarkRead 沒有處理完。{ErrorText.WithoutMessages(ex)}");
        }
    });

    /// <inheritdoc />
    public void MarkDeleted(string itemId) => IfOpen(() =>
    {
        if (itemId is null)
        {
            Write("略過 MarkDeleted：插件送了 null");
            return;
        }

        try
        {
            _center.Delete(_connectionId, itemId);
        }
        catch (Exception ex)
        {
            Write($"MarkDeleted 沒有處理完。{ErrorText.WithoutMessages(ex)}");
        }
    });

    /// <inheritdoc />
    public void CatchUpFinished()
    {
        IfOpen(FinishCatchUp);
        TellChecked();
    }

    /// <inheritdoc />
    public ChannelReader<RefreshRequest> RefreshRequests => _refreshRequests.Reader;

    /// <inheritdoc />
    public void RefreshFinished() => TellChecked();

    /// <inheritdoc />
    public void Log(string message) => IfOpen(() =>
    {
        if (message is not null) Write(message);
    });

    // 以下兩個是主程式自己呼叫的，關掉之後也要有作用：停用或放棄時要告訴通知中心不會再補了
    internal void StartCatchUp() => _center.CatchUpStarted(_connectionId, _name());

    internal void FinishCatchUp()
    {
        try
        {
            _center.CatchUpFinished(_connectionId);
        }
        catch (Exception ex)
        {
            Write($"CatchUpFinished 沒有處理完。{ErrorText.WithoutMessages(ex)}");
        }
    }

    private static string CheckpointPath(string folder, string connectionId)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentNullException.ThrowIfNull(connectionId);
        if (!IdFormat.IsValid(connectionId))
            throw new ArgumentException("連線的識別碼只能有小寫英文、數字和 -，開頭不能是 -，最長 64 個字。", nameof(connectionId));

        return Path.Combine(folder, DataFiles.Checkpoints, connectionId + ".txt");
    }

    // 在鎖外面呼叫：PluginRunner 會在自己的鎖裡面呼叫 Close，反過來會互相等
    private void TellChecked()
    {
        if (!IsClosed) Checked?.Invoke();
    }

    private void Write(string message) => _log.Write(PluginEntry.LogSourceOf(_connectionId), message);

    private void IfOpen(Action call)
    {
        lock (_gate)
        {
            if (!_isClosed) call();
        }
    }

    private T? IfOpen<T>(Func<T?> call)
    {
        lock (_gate) return _isClosed ? default : call();
    }
}
