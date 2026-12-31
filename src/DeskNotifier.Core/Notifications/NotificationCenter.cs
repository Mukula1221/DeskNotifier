using System.Diagnostics;
using DeskKit.Core.Toasts;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Notifications;

/// <summary>
/// 決定系統通知什麼時候跳、怎麼合併、什麼時候收回，以及點了之後要做什麼。插件送來的內容都從這裡進清單，
/// 清單分成收件夾（已讀和未讀）和回收桶。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>剛發生的馬上跳。有 <see cref="NotificationItem.HoldFor"/> 的先等，等的時候讀過就不跳，也不進清單。</item>
/// <item>同一組連線 10 秒內超過 3 則，收回前面的，換成一則「有 5 則新通知」。之後每來一則就更新，直到 10 秒沒有新的。數字只算還沒讀的，前面的都讀過了就直接跳新來的那一則。</item>
/// <item>漏掉的（<see cref="NotificationItem.IsCatchUp"/>）馬上進清單，等正在補的連線都補完，或從第一則送來等滿 30 秒，再合併成一則。只漏掉一則就直接跳那一則。</item>
/// <item>一則從「收件夾未讀」變成已讀、移到回收桶或永久刪除，它的系統通知就收回。標成未讀或移回收件夾，不會再跳。
/// 合併的通知要裡面每一則都不是未讀了才收回，在那之前不改數字，因為改一次就會再跳一次。</item>
/// <item>每小時整理一次，到期的收件夾通知移進回收桶，到期的回收桶通知永久刪除。</item>
/// <item>稍後提醒的不在收件夾，到時間變回未讀、回到收件夾，再跳一次。同一次到時間的有兩則以上就合併成一則。只有暫停會擋，不看連線的設定和規則。</item>
/// </list>
/// <para>
/// 重開程式之後，已經在清單裡的不會再跳。還在等 <see cref="NotificationItem.HoldFor"/> 的接著等，最多 1 分鐘。
/// 插件的名稱要等 <see cref="CatchUpStarted"/> 才知道，在那之前跳出來的，標題前面沒有來源。
/// </para>
/// <para>
/// 所有成員都可以從多個執行緒呼叫，也可以在事件的 handler 裡呼叫。
/// 事件和 <see cref="IToastService"/> 的呼叫一個接一個，順序就是決定的順序，執行時沒有占住任何鎖。
/// 在哪個執行緒上不一定：有人正在執行的時候，其他執行緒排進去就返回，由那個人一起做完。要更新畫面的話，自己切換到畫面執行緒。
/// </para>
/// <para>
/// handler 和 <see cref="IToastService"/> 不應該丟例外。丟了的話交給 <see cref="Failed"/>，不會從任何呼叫丟出來，
/// 排在後面的還是會做完，清單和通知的紀錄也不會亂。
/// 因為執行的不一定是排進去的人，可能是別的插件的 <see cref="Publish"/>、timer 或點通知的畫面執行緒，丟出去的話記錯對象，或讓程式當掉。
/// 參數不對的例外還是從呼叫的地方丟出來。
/// </para>
/// </remarks>
public sealed partial class NotificationCenter : IDisposable
{
    private const string AppName = "Desk Notifier";
    private const string CatchUpToastId = "catch-up";
    private const string StatusPrefix = "status|";
    private const int MaxToastIdLength = 200;
    private const int MaxSeparateToasts = 3;
    private const string OpenButtonId = "open";
    private const string ReadButtonId = "read";
    private const string SnoozeButtonId = "snooze";
    private const string RemindToastId = "remind";

    private static readonly ToastButton OpenButton = new(OpenButtonId, "打開網頁");
    private static readonly ToastButton ReadButton = new(ReadButtonId, "標成已讀");
    private static readonly ToastButton SnoozeButton = new(SnoozeButtonId, "稍後提醒");
    private static readonly TimeSpan SnoozeButtonLength = TimeSpan.FromHours(1);

    private static readonly TimeSpan BurstWindow = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CatchUpWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LongestHold = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan TidyEvery = TimeSpan.FromHours(1);

    // 倒數照經過的時間算，電腦的時間被改了或睡眠過，就和提醒時間對不上，所以最多倒數 1 分鐘就重新看一次
    private static readonly TimeSpan LongestRemindWait = TimeSpan.FromMinutes(1);

    private readonly NotificationStore _store;
    private readonly ContentStore? _contents;
    private readonly IToastService _toasts;
    private readonly TimeProvider _time;
    private readonly ActionQueue _outputs;

    // 鎖裡面不能改清單、不能執行外面的程式，也不能建立 timer：SaveFailed 的 handler 可能在等畫面執行緒，
    // 時間到的 timer 可能當場執行別人的 callback
    private readonly object _gate = new();

    // 清單裡的每一則。用物件本身來找，不用 Id：忘記連線之後，同一個 Id 再送來是新的一則
    private readonly Dictionary<NotificationItem, Entry> _entries = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, Connection> _connections = [];

    // 跳出去還沒收回的，Id 對到內容。點過的也留著，點的瞬間可能剛好又跳了一次，之後要收得掉
    private readonly Dictionary<string, ShownToast> _shown = [];

    // 漏掉而且還沒跳的，照收到的順序
    private readonly List<Entry> _missed = [];

    // 開始補漏，還沒補完的連線
    private readonly HashSet<string> _catchingUp = [];

    // 收到漏掉的內容，正在等其他人補完。null 代表沒有在等
    private Countdown? _catchUpWait;

    private IReadOnlyList<StoredItem> _followed;
    private List<Countdown> _newCountdowns = [];

    // 清單裡不見的，出了鎖才交給 ContentStore 刪內文檔
    private List<(string ConnectionId, string ItemId)> _vanished = [];
    private bool _hasChanged;
    private bool _hideContent;
    private ToastRules _rules = ToastRules.None;
    private HashSet<string> _muted = [];

    // 暫停到什麼時候，null 代表沒有暫停。_pauseEnd 是現在算數的那個倒數，舊的倒數到了要認得出來
    private DateTimeOffset? _pausedUntil;
    private Countdown? _pauseEnd;

    // 稍後提醒的倒數。_remindPlannedFor 是上次算倒數時的清單，清單沒變就不用再找一次最早的
    private bool _remindersStarted;
    private Countdown? _remindWait;
    private DateTimeOffset _remindWaitEnd;
    private IReadOnlyList<StoredItem>? _remindPlannedFor;
    private volatile bool _isDisposed;
    private readonly ITimer _tidyTimer;

    /// <summary>接上清單和系統通知。清單裡還在等的，從現在開始接著等。建立時整理過的結果也會存進檔案。</summary>
    /// <param name="store">收件夾和回收桶的通知。之後加入和改變都要透過這裡，不然要到下一次呼叫才會收回通知。</param>
    /// <param name="toasts">跳系統通知的地方。</param>
    /// <param name="time">所有的等待都用這個時間。</param>
    /// <param name="contents">
    /// 完整內文。null 的話不存內文，<see cref="LoadContent"/> 一律是 null。有的話要接著 <paramref name="store"/>，建立後在背景清一次用不到的內文檔。
    /// </param>
    /// <exception cref="ArgumentNullException">任何參數是 null，<paramref name="contents"/> 除外。</exception>
    /// <exception cref="ArgumentException"><paramref name="contents"/> 接的不是 <paramref name="store"/>。</exception>
    public NotificationCenter(NotificationStore store, IToastService toasts, TimeProvider time, ContentStore? contents = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(time);
        if (contents is not null && !ReferenceEquals(contents.Notifications, store))
            throw new ArgumentException("內文要和通知存在同一份清單。", nameof(contents));

        _store = store;
        _contents = contents;
        _toasts = toasts;
        _time = time;
        _outputs = new ActionQueue(Report);

        _followed = store.Items;
        foreach (var item in _followed)
        {
            var entry = Remember(item);
            if (entry.IsUnread) TryHold(entry, item.VisibleAt);
        }

        Decide();

        // 建立 store 時整理掉的東西還沒寫進檔案，不然要等到下一次有改變
        store.SavePending();

        // 程式開著沒有新通知的時候，30 天到期的通知也要移走
        _tidyTimer = time.CreateTimer(_ => Tidy(), null, TidyEvery, TidyEvery);
        toasts.Clicked += OnClicked;
        toasts.ButtonClicked += OnButtonClicked;
        contents?.CleanUpLater();
    }

    /// <summary><see cref="Inbox"/>、<see cref="Snoozed"/> 或 <see cref="Trash"/> 有看得到的改變，包含已讀和未讀。還在等 <see cref="NotificationItem.HoldFor"/> 的不算。</summary>
    public event Action? Changed;

    /// <summary>
    /// 使用者要打開一則通知，參數是要用瀏覽器開的網址，一定是 <c>https</c>，而且沒有帳號或密碼。那一則已經標成已讀了。
    /// </summary>
    public event Action<Uri>? OpenRequested;

    /// <summary>
    /// 使用者點了一則的系統通知，要在閱讀畫面看那一則。參數是連線和 <see cref="NotificationItem.Id"/>，那一則已經標成已讀了。
    /// 那一則已經不在清單裡的話，改成觸發 <see cref="ListRequested"/>。
    /// </summary>
    public event Action<string, string>? ReadRequested;

    /// <summary>
    /// 使用者在這裡把通知標成已讀或未讀，例如打開了通知、按了「全部標成已讀」、按了系統通知的按鈕。參數是連線，和那一組這次真的有變的那幾則。
    /// 插件說在別的地方讀過的不算。改完、出了鎖才觸發，和 <see cref="Changed"/> 在同一個執行緒。
    /// </summary>
    public event Action<string, IReadOnlyList<ReadChange>>? ReadChangedHere;

    /// <summary>
    /// 使用者在這裡把通知移到回收桶，或移回收件夾。參數是連線，和那一組這次真的有移的那幾則。
    /// 滿 30 天或超過上限自動移過去的、永久刪除的不算。改完、出了鎖才觸發，和 <see cref="Changed"/> 在同一個執行緒。
    /// </summary>
    public event Action<string, IReadOnlyList<TrashChange>>? TrashChangedHere;

    /// <summary>使用者要看通知清單，例如點了合併的通知，或要打開的那一則網址不能用。</summary>
    public event Action? ListRequested;

    /// <summary>使用者點了 <see cref="ShowStatus"/> 跳的通知，參數是當時傳的 id。上次執行留下的也算。</summary>
    public event Action<string>? StatusRequested;

    /// <summary>
    /// 事件的 handler 或 <see cref="IToastService"/> 丟了例外。參數就是那個例外，排在後面的動作還是照樣做完。
    /// 使用者可能因此漏掉通知，所以要記到 log，並讓使用者看得到。
    /// </summary>
    /// <remarks>
    /// 在正在執行事件的那個執行緒上觸發，可能是 timer 或畫面執行緒。沒有人訂閱的話，寫到 <see cref="Trace"/>。
    /// 這裡的 handler 可以呼叫這個物件的成員。handler 自己丟的例外寫到 <see cref="Trace"/>，不會再觸發一次，其他 handler 照樣收得到。
    /// </remarks>
    public event Action<Exception>? Failed;

    /// <summary>暫停、恢復，或暫停的時間到了。可能在背景執行緒上觸發。</summary>
    public event Action? PauseChanged;

    /// <summary>
    /// 系統通知只寫哪個插件有哪一種新內容，例如「1 封新信」，不寫標題和內文。清單裡還是有。
    /// 改成 true 時，把已經跳出來、有內容的通知收回，不會重新跳。合併的通知和狀態沒有內容，不受影響。
    /// </summary>
    public bool HideContent
    {
        get
        {
            lock (_gate) return _hideContent;
        }
        set => Decide(() =>
        {
            _hideContent = value;
            if (!value) return;
            foreach (var entry in _shown.Values.Where(t => t.HasContent).SelectMany(t => t.Entries).ToList()) TakeOffScreen(entry);
        });
    }

    /// <summary>
    /// 決定哪些通知要跳系統通知，見 <see cref="ToastRules"/>。被擋下的照樣進清單，也不算進合併和補漏的則數。
    /// 改了之後的通知照新的規則，已經跳出來的不收回。狀態通知不受影響。
    /// </summary>
    /// <exception cref="ArgumentNullException">設成 null。</exception>
    public ToastRules Rules
    {
        get
        {
            lock (_gate) return _rules;
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            Decide(() => _rules = value);
        }
    }

    /// <summary>
    /// 不跳系統通知的連線。這些連線的通知照樣進清單，也不算進合併和補漏的則數。比 <see cref="Rules"/> 先看，標題有「一定要跳」的名字也不跳。
    /// 改了之後的通知照新的設定，已經跳出來的不收回。狀態通知不受影響。每次讀都是當下的一份。
    /// </summary>
    /// <exception cref="ArgumentNullException">設成 null。</exception>
    public IReadOnlyCollection<string> MutedConnections
    {
        get
        {
            lock (_gate) return [.. _muted];
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            HashSet<string> muted = [.. value];
            Decide(() => _muted = muted);
        }
    }

    /// <summary>暫停到什麼時候，沒有暫停是 null。</summary>
    public DateTimeOffset? PausedUntil
    {
        get
        {
            lock (_gate) return _pausedUntil;
        }
    }

    /// <summary>
    /// 暫停跳系統通知，從現在開始算 <paramref name="length"/>。暫停中什麼系統通知都不跳，狀態通知也一樣，通知照樣進清單。
    /// 已經跳出來的不收回。暫停中再呼叫一次，從現在重新算。
    /// </summary>
    /// <param name="length">暫停多久。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> 不是正的。</exception>
    public void Pause(TimeSpan length)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(length, TimeSpan.Zero);
        Decide(() =>
        {
            _pauseEnd?.Stop();
            _pausedUntil = _time.GetUtcNow() + length;
            Countdown? end = null;
            end = Later(length, () =>
            {
                if (_pauseEnd == end) EndPause();
            });
            _pauseEnd = end;
            Raise(PauseChanged, handler => handler());
        });
    }

    /// <summary>馬上恢復跳系統通知。暫停中收到的不會補跳。沒有暫停的話什麼都不做。</summary>
    public void Resume() => Decide(() =>
    {
        if (_pausedUntil is not null) EndPause();
    });
    /// <summary>
    /// 收件夾，已讀和未讀都有，新的在前，不含還在等 <see cref="NotificationItem.HoldFor"/> 的，也不含等稍後提醒的。每次讀都是當下的一份，之後不會變。
    /// </summary>
    public IReadOnlyList<StoredItem> Inbox
    {
        get
        {
            lock (_gate) return [.. _store.Items.Where(i => !i.IsInTrash && !i.IsSnoozed && _entries.TryGetValue(i.Item, out var entry) && !entry.IsHeld)];
        }
    }

    /// <summary>等稍後提醒的，先提醒的在前。每次讀都是當下的一份，之後不會變。</summary>
    public IReadOnlyList<StoredItem> Snoozed
    {
        get
        {
            lock (_gate) return [.. _store.Items.Where(i => i.IsSnoozed).OrderBy(i => i.RemindAt)];
        }
    }

    /// <summary>回收桶，新的在前。每次讀都是當下的一份，之後不會變。</summary>
    public IReadOnlyList<StoredItem> Trash
    {
        get
        {
            lock (_gate) return [.. _store.Items.Where(i => i.IsInTrash)];
        }
    }

    /// <summary><see cref="Inbox"/> 裡還沒讀的有幾則。</summary>
    public int UnreadCount => Inbox.Count(i => !i.IsRead);

    /// <summary>收到一則新內容。先整理文字再存進收件夾，以前收過同一個 <see cref="NotificationItem.Id"/> 就不理會，不管讀過了沒有，也不管在不在回收桶。</summary>
    /// <remarks>
    /// 標題最多 200 字，內文 1000 字，種類的量詞 10 字、名稱 30 字，插件名稱 50 字。
    /// 完整內文用 <see cref="ContentCleaner"/> 整理，先寫進內文檔再加進清單，清單裡的那一則不帶 <see cref="NotificationItem.Content"/>。
    /// 標題沒有看得見的字，就用種類的名稱代替。清單和通知用同一份。
    /// <see cref="Dispose"/> 之後還是會存，下次啟動時在清單裡。
    /// </remarks>
    /// <param name="connectionId">哪一組連線收到的。</param>
    /// <param name="name">插件的名稱，整理過，例如 <c>PluginEntry.DisplayName</c>。會顯示在通知上。</param>
    /// <param name="item">新內容。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException">
    /// <see cref="NotificationStore.Add"/> 不收這一則，例如 Id 是空的、有 null 或太大。什麼都沒有變，例外裡沒有通知的內容。
    /// </exception>
    public void Publish(string connectionId, string name, NotificationItem item)
    {
        ArgumentException.ThrowIfNullOrEmpty(connectionId);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(item);

        name = NameOf(name);
        var cleaned = Clean(item) with { Content = null };
        var content = _contents is null ? null : ContentCleaner.Clean(item.Content);
        lock (_gate) ConnectionOf(connectionId).Name = name;
        ChangeList(() =>
        {
            if (_contents is null) _store.Add(connectionId, cleaned);
            else _contents.Add(connectionId, cleaned, content);
        });
    }

    /// <summary>一組連線開始連線，接著會補上漏掉的。每次連線都要呼叫，重試也要。已經在補的話，只會更新插件的名稱。</summary>
    /// <remarks>
    /// 好幾組一起開始的話，例如程式啟動或電腦醒來，<b>先全部呼叫一遍，再真的開始連線</b>。
    /// 不然最快的那一組補完時，這裡還不知道有別人要等，就會各跳一則。
    /// </remarks>
    /// <param name="connectionId">哪一組連線。</param>
    /// <param name="name">插件的名稱，整理過，例如 <c>PluginEntry.DisplayName</c>。會顯示在通知上。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public void CatchUpStarted(string connectionId, string name)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        ArgumentNullException.ThrowIfNull(name);

        name = NameOf(name);
        Decide(() =>
        {
            ConnectionOf(connectionId).Name = name;
            _catchingUp.Add(connectionId);
        });
    }

    /// <summary>
    /// 一組連線漏掉的都送完了，沒有漏掉的也要呼叫。不會再送的時候也要，例如停用、需要登入、出錯已停止，不然別的連線要等滿 30 秒。
    /// </summary>
    /// <remarks>
    /// 還有別的連線在補就等，從第一則漏掉的內容送進來開始算，最多 30 秒。沒有人補完也一樣，所以補到一半就斷線的，已經送來的也會跳。
    /// 通知跳了之後才補完的，另外跳一則。
    /// 沒有呼叫過 <see cref="CatchUpStarted"/> 也可以呼叫，一樣會處理到目前為止漏掉的。
    /// </remarks>
    /// <param name="connectionId">哪一組連線。</param>
    /// <exception cref="ArgumentNullException"><paramref name="connectionId"/> 是 null。</exception>
    public void CatchUpFinished(string connectionId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);

        Decide(() =>
        {
            _catchingUp.Remove(connectionId);
            if (_catchingUp.Count == 0) Announce();
        });
    }

    /// <summary>
    /// 忘記一組連線的所有內容：清單、收過的 Id、跳出來的通知，以及還在等的。換了伺服器或帳號時用，因為新的那一邊可能有一樣的 Id。
    /// </summary>
    /// <remarks>
    /// <b>要先停掉那組連線的插件，等到它真的停下來。</b>還在執行的話，接著送來的是舊帳號的內容，會留在清單裡，
    /// 收過的 Id 也會擋掉新帳號一樣的 Id。
    /// 補漏的通知裡還有別的連線還沒讀的，就留著，數字不變。
    /// </remarks>
    /// <param name="connectionId">哪一組連線。</param>
    /// <exception cref="ArgumentNullException"><paramref name="connectionId"/> 是 null。</exception>
    public void ForgetConnection(string connectionId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);

        ChangeList(() =>
        {
            if (_contents is null) _store.ForgetConnection(connectionId);
            else _contents.ForgetConnection(connectionId);
        }, () =>
        {
            // 不然新帳號的第一則會被當成和舊帳號的同一陣
            _connections.Remove(connectionId);
            _catchingUp.Remove(connectionId);
            if (_catchUpWait is not null && _catchingUp.Count == 0) Announce();
        });
    }

    /// <summary>
    /// 跳一則和內容無關的通知，例如斷線或需要登入。不進清單，不受 <see cref="HideContent"/> 影響，點了會觸發 <see cref="StatusRequested"/>。
    /// </summary>
    /// <param name="id">同一個 <paramref name="id"/> 再呼叫一次，會換掉原本那則。</param>
    /// <param name="title">標題。可以放外面來的文字，<see cref="IToastService"/> 會整理。</param>
    /// <param name="body">內文。可以放外面來的文字，<see cref="IToastService"/> 會整理。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException"><paramref name="id"/> 是空字串。</exception>
    public void ShowStatus(string id, string title, string body)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(body);

        var toast = new Toast(StatusPrefix + id, title, body);
        Decide(() =>
        {
            if (!IsPaused) _outputs.Add(() => _toasts.Show(toast));
        });
    }

    /// <summary>收回 <see cref="ShowStatus"/> 跳的那則，例如連線恢復了。沒有跳過也可以呼叫。</summary>
    /// <param name="id">和 <see cref="ShowStatus"/> 的 id 一樣。</param>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> 是 null。</exception>
    /// <exception cref="ArgumentException"><paramref name="id"/> 是空字串。</exception>
    public void WithdrawStatus(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);

        Decide(() => _outputs.Add(() => _toasts.Withdraw(StatusPrefix + id)));
    }

    /// <summary>
    /// 不再跳通知，也不再觸發事件，也不再定時整理。還在等的，下次啟動時在清單裡。已經跳出來的不會收回。
    /// 不等正在執行的 handler，所以可以在 handler 裡呼叫。可以重複呼叫。
    /// </summary>
    public void Dispose()
    {
        _toasts.Clicked -= OnClicked;
        _toasts.ButtonClicked -= OnButtonClicked;
        _tidyTimer.Dispose();
        lock (_gate)
        {
            _isDisposed = true;
            _outputs.Close();
            _catchUpWait?.Stop();
            _pauseEnd?.Stop();
            _remindWait?.Stop();
            foreach (var entry in _entries.Values) entry.Hold?.Stop();
        }
    }

    private void OnClicked(string toastId)
    {
        // 狀態的 id 不是清單裡的東西，可以直接拆。上次執行留下的也要知道是哪一組連線
        if (toastId.Length > StatusPrefix.Length && toastId.StartsWith(StatusPrefix, StringComparison.Ordinal))
        {
            if (_isDisposed) return;
            var id = toastId[StatusPrefix.Length..];
            Decide(() => Raise(StatusRequested, handler => handler(id)));
            return;
        }

        Read(ItemOfToast(toastId));
    }

    private void OnButtonClicked(string toastId, string button)
    {
        var item = ItemOfToast(toastId);
        switch (button)
        {
            case OpenButtonId:
                Open(item);
                break;

            // 那一則已經不在清單裡的話，沒有東西可以標，也不用打開清單
            case ReadButtonId when item is not null && !_isDisposed:
                MarkRead(item.ConnectionId, item.Item.Id);
                break;

            case SnoozeButtonId when item is not null && !_isDisposed:
                Snooze([item], _time.GetUtcNow() + SnoozeButtonLength);
                break;
        }
    }

    private StoredItem? ItemOfToast(string toastId) => _store.Items.FirstOrDefault(i => ItemToastId(i.ConnectionId, i.Item.Id) == toastId);

    private void Read(StoredItem? item)
    {
        if (_isDisposed) return;

        if (item is null)
        {
            Decide(() => Raise(ListRequested, handler => handler()));
            return;
        }

        ChangeRead(
            [item.Key], true,
            () => _store.MarkRead(item.ConnectionId, item.Item.Id),
            () => Raise(ReadRequested, handler => handler(item.ConnectionId, item.Item.Id)));
    }

    private void Open(StoredItem? item)
    {
        if (_isDisposed) return;

        if (item is null)
        {
            Decide(() => Raise(ListRequested, handler => handler()));
            return;
        }

        var address = SafeAddress(item.Item.OpenUri);
        ChangeRead([item.Key], true, () => _store.MarkRead(item.ConnectionId, item.Item.Id), () =>
        {
            if (address is null)
                Raise(ListRequested, handler => handler());
            else
                Raise(OpenRequested, handler => handler(address));
        });
    }

    private void Tidy()
    {
        // 停不掉的 timer 在 Dispose 之後還會來
        if (_isDisposed) return;

        try
        {
            ChangeList(() => _store.Tidy());
        }
        catch (Exception ex)
        {
            // timer 的執行緒上沒有人可以接，丟出去程式會當掉
            Report(ex);
        }
    }

    /// <summary>
    /// 網址可不可以用瀏覽器打開：完整的 <c>https</c> 網址，沒有帳號或密碼。和設定裡的網址用同一個檢查，
    /// 所以 <c>https://chat.example.com@evil.example/</c> 這種也擋得下來。
    /// </summary>
    /// <param name="address">插件給的網址。</param>
    /// <returns>可以打開的網址，不行就是 null。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="address"/> 是 null。</exception>
    public static Uri? SafeAddress(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);

        try
        {
            return new FieldValues(new Dictionary<string, string> { ["address"] = address.OriginalString }, readSecret: _ => null).Url("address");
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
