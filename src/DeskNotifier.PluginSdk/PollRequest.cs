using DeskKit.Forms;

namespace DeskNotifier.PluginSdk;

/// <summary>查詢一次需要的東西。每次呼叫 <see cref="PollingNotifierPlugin.PollAsync"/> 都是新的，由 <see cref="PollingNotifierPlugin"/> 建立。</summary>
/// <remarks>以後要給插件更多東西，只會在這裡加成員，舊的插件不用重新編譯。可以從多個執行緒呼叫。</remarks>
public sealed class PollRequest
{
    private readonly PollSession _session;
    private readonly Action<string> _log;
    private readonly Action<string> _save;

    internal PollRequest(FieldValues values, string? checkpoint, PollSession session, Action<string> log, Action<string> save)
    {
        Values = values;
        Checkpoint = checkpoint;
        _session = session;
        _log = log;
        _save = save;
    }

    /// <summary>使用者的設定。測試連線時是畫面上還沒存的內容。</summary>
    public FieldValues Values { get; }

    /// <summary>
    /// 上次回傳的 <see cref="PollResult.Checkpoint"/>，重開程式之後也還在。第一次和測試連線時是 null，這時只要回傳現在的位置，不要回傳舊的內容。
    /// 可能是舊版插件存的，看不懂的話當成 null 處理。
    /// </summary>
    public string? Checkpoint { get; }

    /// <summary>
    /// 想留到下一輪的連線或登入狀態。每次執行和每次測試連線都從 null 開始，插件放進去之後，同一次執行的下一輪還在。
    /// 例如信箱插件第一輪連到 IMAP 並登入，之後每一輪都用同一條連線，不用每分鐘登入一次。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 不用自己 Dispose。那一次執行結束時會 Dispose，不管是停止還是丟例外，測試連線結束時也會。
    /// 換成別的或設成 null 時，舊的會馬上 Dispose。執行結束之後才放進來的，也會馬上 Dispose。
    /// </para>
    /// <para>
    /// 先放進來再連線，連到一半失敗才會關掉。斷線時丟 <see cref="PluginUnreachableException"/> 就好，下一次執行會從 null 重新開始。
    /// </para>
    /// <para>Dispose 要馬上返回，不要在裡面等伺服器。自己先 Dispose 過也沒關係，但是要可以重複呼叫。丟的例外會寫進 log，不影響執行。</para>
    /// </remarks>
    public IDisposable? Session
    {
        get => _session.Current;
        set => _session.Current = value;
    }

    /// <summary>
    /// 事情做到一半，先記住做到哪裡，不用等這次呼叫回傳。之後丟例外或程式被關掉，下一次的 <see cref="Checkpoint"/> 就是這一份。
    /// 例如把信從一個資料夾搬到另一個，每做完一步就存一次。測試連線時沒有作用。
    /// </summary>
    /// <remarks>
    /// 主程式 1.8.0 才有。在 <see cref="PollingNotifierPlugin.PollAsync"/> 裡，存的位置不能超過還沒回傳的新內容，
    /// 不然程式剛好在這時候關掉，那幾則就永遠不會通知。
    /// </remarks>
    /// <param name="checkpoint">規則和 <see cref="PollResult.Checkpoint"/> 一樣，不能有密碼或 token。</param>
    /// <exception cref="ArgumentNullException"><paramref name="checkpoint"/> 是 null。</exception>
    public void SaveCheckpoint(string checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        _save(checkpoint);
    }

    /// <summary>寫一行到主程式的 log，規則和 <see cref="IPluginContext.Log"/> 一樣，不能有密碼、token、信件主旨或訊息內容。</summary>
    /// <remarks>測試連線時沒有主程式的 log 可以寫，只會寫到 <see cref="System.Diagnostics.Trace"/>，用偵錯工具才看得到。</remarks>
    /// <param name="message">發生了什麼事。</param>
    public void Log(string message) => _log(message);
}

/// <summary>保管一次執行的 <see cref="PollRequest.Session"/>，確定放進來的每一個都會 Dispose，而且只有一次。</summary>
internal sealed class PollSession(Action<string> log)
{
    private readonly object _gate = new();
    private IDisposable? _current;
    private bool _hasEnded;

    public IDisposable? Current
    {
        get
        {
            lock (_gate) return _current;
        }
        set
        {
            IDisposable? unused;
            lock (_gate)
            {
                if (ReferenceEquals(value, _current)) return;
                (unused, _current) = _hasEnded ? (value, null) : (_current, value);
            }

            Close(unused);
        }
    }

    public void End()
    {
        IDisposable? unused;
        lock (_gate)
        {
            _hasEnded = true;
            (unused, _current) = (_current, null);
        }

        Close(unused);
    }

    // 不能往外丟：這時候可能正在往外丟真正的原因，例如斷線
    private void Close(IDisposable? session)
    {
        try
        {
            session?.Dispose();
        }
        catch (Exception e)
        {
            log($"關閉 Session 時發生錯誤：{Describe(e)}");
        }
    }

    // 插件自己的例外型別，可能連讀訊息都會丟例外
    internal static string Describe(Exception error)
    {
        try
        {
            return error.ToString();
        }
        catch (Exception)
        {
            return $"{error.GetType()}（讀不出訊息）";
        }
    }
}
