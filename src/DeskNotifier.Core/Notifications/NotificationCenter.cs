using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using DeskKit.Core.Text;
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
/// <item>同一組連線 10 秒內超過 3 則，收回前面的，換成一則「有 5 則新通知」。之後每來一則就更新，直到 10 秒沒有新的。數字只算還沒讀的。</item>
/// <item>漏掉的（<see cref="NotificationItem.IsCatchUp"/>）馬上進清單，等正在補的連線都補完，或從第一則送來等滿 30 秒，再合併成一則。只漏掉一則就直接跳那一則。</item>
/// <item>一則從「收件夾未讀」變成已讀、移到回收桶或永久刪除，它的系統通知就收回。標成未讀或移回收件夾，不會再跳。
/// 合併的通知要裡面每一則都不是未讀了才收回，在那之前不改數字，因為改一次就會再跳一次。</item>
/// <item>每小時整理一次，到期的收件夾通知移進回收桶，到期的回收桶通知永久刪除。</item>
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
public sealed class NotificationCenter : IDisposable
{
    private const string AppName = "Desk Notifier";
    private const string CatchUpToastId = "catch-up";
    private const string StatusPrefix = "status|";
    private const int MaxToastIdLength = 200;
    private const int MaxSeparateToasts = 3;

    private static readonly TimeSpan BurstWindow = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CatchUpWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LongestHold = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan TidyEvery = TimeSpan.FromHours(1);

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

    // 暫停到什麼時候，null 代表沒有暫停。_pauseEnd 是現在算數的那個倒數，舊的倒數到了要認得出來
    private DateTimeOffset? _pausedUntil;
    private Countdown? _pauseEnd;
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
        contents?.CleanUpLater();
    }

    /// <summary><see cref="Inbox"/> 或 <see cref="Trash"/> 有看得到的改變，包含已讀和未讀。還在等 <see cref="NotificationItem.HoldFor"/> 的不算。</summary>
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
    /// 收件夾，已讀和未讀都有，新的在前，不含還在等 <see cref="NotificationItem.HoldFor"/> 的。每次讀都是當下的一份，之後不會變。
    /// </summary>
    public IReadOnlyList<StoredItem> Inbox
    {
        get
        {
            lock (_gate) return [.. _store.Items.Where(i => !i.IsInTrash && _entries.TryGetValue(i.Item, out var entry) && !entry.IsHeld)];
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

    /// <summary>
    /// 標成已讀，使用者在這裡按的，或插件說使用者在別的地方讀過了，結果一樣。沒跳的不跳，跳過的收回，通知留在原本的地方。
    /// 還在等 <see cref="NotificationItem.HoldFor"/> 的使用者沒看過，直接永久刪除。沒有這一則就不做任何事。
    /// </summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public void MarkRead(string connectionId, string itemId) => ChangeList(() => _store.MarkRead(connectionId, itemId));

    /// <summary>使用者按了「全部標成已讀」。只動傳進來的，按下去的瞬間剛到的要留著。只寫一次檔案。</summary>
    /// <param name="items">畫面上看得到的，就是畫面上次讀到的 <see cref="Inbox"/>。</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public void MarkAllRead(IReadOnlyCollection<StoredItem> items) => ChangeList(() => _store.MarkRead(items));

    /// <summary>標成未讀。不會再跳系統通知。只對收件夾有效，沒有這一則就不做任何事。</summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public void MarkUnread(string connectionId, string itemId) => ChangeList(() => _store.MarkUnread(connectionId, itemId));

    /// <summary>從收件夾移進回收桶，跳過的系統通知收回。沒有這一則就不做任何事。</summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。</param>
    /// <returns>真的移進回收桶就是 true。找不到，或已經在回收桶，就是 false。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public bool MoveToTrash(string connectionId, string itemId)
    {
        var moved = false;
        ChangeList(() => moved = _store.MoveToTrash(connectionId, itemId));
        return moved;
    }

    /// <summary>從回收桶移回收件夾，不會再跳系統通知。沒有這一則就不做任何事。</summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public void Restore(string connectionId, string itemId) => ChangeList(() => _store.Restore(connectionId, itemId));

    /// <summary>
    /// 一次從收件夾移進回收桶，跳過的系統通知收回。已經在回收桶、或已經不在清單裡的略過。只寫一次檔案，<see cref="Changed"/> 只觸發一次。
    /// 清單勾選好幾則按「刪除」用這個。
    /// </summary>
    /// <param name="items">要移的，就是畫面上勾選的。只看 <see cref="StoredItem.ConnectionId"/> 和 <see cref="NotificationItem.Id"/>。</param>
    /// <returns>真的移進回收桶的那幾則。「復原」把這些交給 <see cref="Restore(IReadOnlyCollection{StoredItem})"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public IReadOnlyList<StoredItem> MoveToTrash(IReadOnlyCollection<StoredItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        IReadOnlyList<StoredItem> moved = [];
        ChangeList(() => moved = _store.MoveToTrash(items));
        return moved;
    }

    /// <summary>
    /// 一次從回收桶移回收件夾，不會再跳系統通知。已經不在回收桶的略過，例如刪除之後又被永久刪除的。只寫一次檔案，<see cref="Changed"/> 只觸發一次。
    /// </summary>
    /// <param name="items">要移回的。只看 <see cref="StoredItem.ConnectionId"/> 和 <see cref="NotificationItem.Id"/>。</param>
    /// <returns>移回了幾則。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public int Restore(IReadOnlyCollection<StoredItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var count = 0;
        ChangeList(() => count = _store.Restore(items));
        return count;
    }

    /// <summary>
    /// 永久刪除，收件夾或回收桶裡的都可以，跳過的系統通知收回。之後插件再送來同一則也不會回來。
    /// 使用者按「永久刪除」，和插件說這一則已經不存在了，都走這裡。
    /// </summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public void Delete(string connectionId, string itemId) => ChangeList(() => _store.Remove(connectionId, itemId));

    /// <summary>永久刪除回收桶裡全部的通知，收件夾的不動。</summary>
    /// <returns>刪了幾則。</returns>
    public int EmptyTrash()
    {
        var count = 0;
        ChangeList(() => count = _store.EmptyTrash());
        return count;
    }

    /// <summary>
    /// 永久刪除回收桶裡的這幾則，跳過的系統通知收回。已經不在回收桶的略過，例如問的時候還在、之後被移回收件夾或刪掉的。只寫一次檔案。
    /// 「清空回收桶」用這個，只刪確認視窗問的時候在回收桶的那幾則。
    /// </summary>
    /// <param name="items">要刪的，就是問的時候讀到的 <see cref="Trash"/>。只看 <see cref="StoredItem.ConnectionId"/> 和 <see cref="NotificationItem.Id"/>。</param>
    /// <returns>刪了幾則。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public int EmptyTrash(IReadOnlyCollection<StoredItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var count = 0;
        ChangeList(() => count = _store.EmptyTrash(items));
        return count;
    }

    /// <summary>
    /// 打開一則，並標成已讀，留在原本的地方，收件夾或回收桶都可以。網址可以開就觸發 <see cref="OpenRequested"/>。
    /// 不能開就只標成已讀，並觸發 <see cref="ListRequested"/>。清單裡已經沒有這一則，只觸發 <see cref="ListRequested"/>。
    /// <see cref="Dispose"/> 之後不做任何事，因為沒有打開就不能算已讀。
    /// </summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public void Open(string connectionId, string itemId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        ArgumentNullException.ThrowIfNull(itemId);

        Open(_store.Items.FirstOrDefault(i => i.ConnectionId == connectionId && i.Item.Id == itemId));
    }

    /// <summary>讀出一則的完整內文。會讀檔案，任何執行緒都可以呼叫，不要在畫面執行緒上做。</summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。</param>
    /// <returns>整理好的內文。插件沒有送、沒有接 <see cref="ContentStore"/>，或內文檔讀不到，都是 null。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public StoredContent? LoadContent(string connectionId, string itemId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        ArgumentNullException.ThrowIfNull(itemId);

        return _contents?.Read(connectionId, itemId);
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
        _tidyTimer.Dispose();
        lock (_gate)
        {
            _isDisposed = true;
            _outputs.Close();
            _catchUpWait?.Stop();
            _pauseEnd?.Stop();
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

        Read(_store.Items.FirstOrDefault(i => ItemToastId(i.ConnectionId, i.Item.Id) == toastId));
    }

    private void Read(StoredItem? item)
    {
        if (_isDisposed) return;

        if (item is null)
        {
            Decide(() => Raise(ListRequested, handler => handler()));
            return;
        }

        ChangeList(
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
        ChangeList(() => _store.MarkRead(item.ConnectionId, item.Item.Id), () =>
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

    // 呼叫的人應該整理過了。再整理一次，漏掉的話通知上也不會出現改變文字方向的字元
    private static string NameOf(string name) => DisplayText.Clean(name, 50);

    private static NotificationItem Clean(NotificationItem item)
    {
        // 有 null 的原樣交給 NotificationStore，由它說明為什麼不收
        if (item is not { Title: not null, Body: not null, Kind: { Unit: not null, Name: not null } }) return item;

        var kind = new NotificationKind(CleanOr(item.Kind.Unit, 10, "則"), CleanOr(item.Kind.Name, 30, "通知"));
        return item with { Title = CleanOr(item.Title, 200, kind.Name), Body = DisplayText.Clean(item.Body, 1000, maxLines: 2), Kind = kind };
    }

    private static string CleanOr(string text, int maxLength, string fallback) =>
        DisplayText.Clean(text, maxLength) is { Length: > 0 } cleaned ? cleaned : fallback;

    // 太長的 Id，ToastService 重開之後就認不出來
    private static string ItemToastId(string connectionId, string itemId)
    {
        var id = $"item|{connectionId}|{itemId}";

        // # 開頭的一定是 SHA-256，所以沒有人能取一個 Id，剛好和另一個 Id 的 SHA-256 一樣
        return id.Length <= MaxToastIdLength && !itemId.StartsWith('#')
            ? id
            : $"item|{connectionId}|#{Convert.ToHexStringLower(SHA256.HashData(MemoryMarshal.AsBytes(itemId.AsSpan())))}";
    }

    // SaveFailed 的 handler 丟例外的話，清單還是變了，所以不管怎樣都要照新的清單決定
    private void ChangeList(Action change, Action? decide = null)
    {
        try
        {
            change();
        }
        finally
        {
            Decide(decide);
        }
    }

    // 所有的決定都經過這裡。下面其他的方法都只能在鎖裡面呼叫，要對外面做的事排進 _outputs，出了鎖才做
    private void Decide(Action? decide = null)
    {
        List<Countdown> countdowns;
        List<(string, string)> vanished;
        lock (_gate)
        {
            FollowTheList();
            decide?.Invoke();
            if (_hasChanged) Raise(Changed, handler => handler());
            _hasChanged = false;
            (countdowns, _newCountdowns) = (_newCountdowns, []);
            (vanished, _vanished) = (_vanished, []);
        }

        foreach (var countdown in countdowns) countdown.Start(_time);
        if (vanished.Count > 0) _contents?.DeleteLater(vanished);
        _outputs.Run();
    }

    // 不能丟例外，不然 _outputs 會停住。Failed 的 handler 丟的不再交給 Failed，不然可能一直繞下去
    private void Report(Exception error)
    {
        if (Failed is not { } failed)
        {
            Trace.TraceError($"通知中心的 handler 或系統通知失敗：{error}");
            return;
        }

        foreach (var handler in Delegate.EnumerateInvocationList(failed))
        {
            try
            {
                handler(error);
            }
            catch (Exception ex)
            {
                Trace.TraceError($"通知中心的 Failed handler 失敗：{ex}{Environment.NewLine}原本的例外：{error}");
            }
        }
    }

    // 每個 handler 各排一次，一個壞掉時其他的還是收得到
    private void Raise<T>(T? handlers, Action<T> call) where T : Delegate
    {
        foreach (var handler in Delegate.EnumerateInvocationList(handlers)) _outputs.Add(() => call(handler));
    }

    // 比對清單，看多了哪些、少了哪些、留下來的狀態有沒有變。不能用「我剛剛加了哪一則」來決定：清單是在鎖外面改的，
    // 加入之後、決定之前，那一則可能已經被別的執行緒標成已讀
    private void FollowTheList()
    {
        var all = _store.Items;
        if (ReferenceEquals(all, _followed)) return;
        _followed = all;

        var current = new Dictionary<NotificationItem, StoredItem>(ReferenceEqualityComparer.Instance);
        foreach (var item in all) current[item.Item] = item;

        foreach (var entry in _entries.Values.ToList())
        {
            if (!current.TryGetValue(entry.Item, out var stored))
            {
                Forget(entry);
                continue;
            }

            if (stored == entry.Stored) continue;

            var wasUnread = entry.IsUnread;
            entry.Stored = stored;

            // 還在等的，使用者看不到，只有離開收件夾的未讀才有東西要告訴畫面
            if (!entry.IsHeld || !entry.IsUnread) _hasChanged = true;

            // 變回未讀的不跳，使用者剛剛才處理過
            if (wasUnread && !entry.IsUnread) Withdraw(entry);
        }

        // 清單是新的在前，先收到的要先跳
        foreach (var item in all.Reverse())
        {
            if (!_entries.ContainsKey(item.Item)) Arrive(item);
        }
    }

    private void Arrive(StoredItem item)
    {
        var entry = Remember(item);

        // 還沒決定就被讀掉或移走了，收件夾或回收桶裡有新的一則，但沒有東西可跳
        if (!entry.IsUnread)
        {
            _hasChanged = true;
            return;
        }

        if (item.Item.IsCatchUp)
        {
            _hasChanged = true;
            _missed.Add(entry);

            // 從第一則漏掉的開始算，不等第一個補完的：補到一半就斷線的連線不會說它補完了
            if (_catchUpWait is null)
            {
                Countdown? wait = null;
                wait = Later(CatchUpWait, () =>
                {
                    if (_catchUpWait == wait) Announce();
                });
                _catchUpWait = wait;
            }
        }
        else if (!TryHold(entry, item.VisibleAt))
        {
            Appear(entry);
        }
    }

    private Entry Remember(StoredItem item)
    {
        var entry = new Entry(item.ConnectionId, item.Item) { Stored = item };
        _entries.Add(item.Item, entry);
        return entry;
    }

    // VisibleAt 只在這裡看一次，之後用倒數的。使用者把時鐘往回調，VisibleAt 又會變成未來
    private bool TryHold(Entry entry, DateTimeOffset visibleAt)
    {
        var wait = visibleAt - _time.GetUtcNow();
        if (wait <= TimeSpan.Zero) return false;

        entry.IsHeld = true;
        entry.Hold = Later(wait < LongestHold ? wait : LongestHold, () =>
        {
            if (!entry.IsHeld) return;
            entry.IsHeld = false;
            Appear(entry);
        });
        return true;
    }

    // 倒數可能晚一點才到，所以也看時間
    private bool IsPaused => _pausedUntil is { } until && _time.GetUtcNow() < until;

    // 看跳出來那一刻的時間，延後出現和補漏的通知可能已經到了下班時間
    private bool MayShow(Entry entry) => !IsPaused && _rules.Allows(entry.Item.Title, entry.Item.Body, _time.GetLocalNow());

    private void EndPause()
    {
        _pauseEnd?.Stop();
        _pauseEnd = null;
        _pausedUntil = null;
        Raise(PauseChanged, handler => handler());
    }

    private void Appear(Entry entry)
    {
        _hasChanged = true;
        if (!MayShow(entry)) return;

        var connection = ConnectionOf(entry.ConnectionId);
        connection.Recent.RemoveAll(r => !IsWithin(r.ShownAt, BurstWindow));
        if (connection.Recent.Count == 0) connection.IsMerging = false;
        connection.Recent.Add((entry, _time.GetTimestamp()));

        if (!connection.IsMerging && connection.Recent.Count <= MaxSeparateToasts)
        {
            ShowItem(entry);
            return;
        }

        var toastId = $"burst|{entry.ConnectionId}";
        HashSet<Entry> merged = connection.IsMerging
            ? [.. _shown.GetValueOrDefault(toastId)?.Entries ?? []]
            : [.. connection.Recent.Select(r => r.Entry).Where(e => e.IsUnread && _entries.ContainsKey(e.Item))];
        merged.Add(entry);
        connection.IsMerging = true;
        Show(new Toast(toastId, connection.Title, $"有 {merged.Count} 則新通知"), hasContent: false, merged);
    }

    private void Announce()
    {
        _catchUpWait?.Stop();
        _catchUpWait = null;
        List<Entry> missed = [.. _missed.Where(MayShow)];
        _missed.Clear();

        if (missed.Count == 1)
        {
            ShowItem(missed[0]);
        }
        else if (missed.Count > 1)
        {
            // 先照插件第一次出現的順序排，再把同一種加起來
            var kinds = missed.GroupBy(e => e.ConnectionId).SelectMany(c => c).GroupBy(e => e.Item.Kind);
            var text = string.Join('、', kinds.Select(k => Count(k.Count(), k.Key)));
            Show(new Toast(CatchUpToastId, AppName, $"你不在時有 {text}"), hasContent: false, [.. missed]);
        }
    }

    private static string Count(int count, NotificationKind kind) => $"{count} {kind.Unit}{kind.Name}";

    private void ShowItem(Entry entry)
    {
        var (id, item, connection) = (ItemToastId(entry.ConnectionId, entry.Item.Id), entry.Item, ConnectionOf(entry.ConnectionId));
        var toast = _hideContent
            ? new Toast(id, connection.Title, Count(1, item.Kind))
            : new Toast(id, connection.Name.Length > 0 ? $"{connection.Name}：{item.Title}" : item.Title, item.Body);
        Show(toast, hasContent: !_hideContent, [entry]);
    }

    private void Show(Toast toast, bool hasContent, HashSet<Entry> entries)
    {
        // 同一個 Id 會直接換掉，不用先收回
        if (_shown.Remove(toast.Id, out var replaced))
        {
            foreach (var entry in replaced.Entries) entry.Toast = null;
        }

        var shown = new ShownToast(toast.Id, hasContent, entries);
        foreach (var entry in entries)
        {
            TakeOffScreen(entry);
            entry.Toast = shown;
        }

        _shown.Add(toast.Id, shown);
        _outputs.Add(() => _toasts.Show(toast));
    }

    // 通知裡還有別則沒讀的話留著
    private void TakeOffScreen(Entry entry)
    {
        if (entry.Toast is not { } toast) return;

        entry.Toast = null;
        toast.Entries.Remove(entry);
        if (toast.Entries.Count > 0) return;

        _shown.Remove(toast.Id);
        _outputs.Add(() => _toasts.Withdraw(toast.Id));
    }

    private void Forget(Entry entry)
    {
        if (!entry.IsHeld) _hasChanged = true;
        _entries.Remove(entry.Item);
        _vanished.Add((entry.ConnectionId, entry.Item.Id));
        Withdraw(entry);
    }

    // 不再等、不再補漏，已經跳出去的收回
    private void Withdraw(Entry entry)
    {
        entry.IsHeld = false;
        entry.Hold?.Stop();
        _missed.Remove(entry);
        TakeOffScreen(entry);
    }

    private Connection ConnectionOf(string connectionId)
    {
        if (!_connections.TryGetValue(connectionId, out var connection)) _connections[connectionId] = connection = new Connection();
        return connection;
    }

    private Countdown Later(TimeSpan length, Action decide)
    {
        var countdown = new Countdown(length, () => Decide(decide));
        _newCountdowns.Add(countdown);
        return countdown;
    }

    // 往回跳的當成很久以前，不然會一直合併下去
    private bool IsWithin(long timestamp, TimeSpan length) => _time.GetElapsedTime(timestamp) is var ago && ago >= TimeSpan.Zero && ago < length;

    // 清單裡的一則，已讀和在回收桶的也有，變回未讀時才認得出來不是新的
    private sealed class Entry(string connectionId, NotificationItem item)
    {
        public string ConnectionId => connectionId;

        public NotificationItem Item => item;

        // 上次比對時清單裡的樣子
        public required StoredItem Stored { get; set; }

        public bool IsUnread => Stored is { IsRead: false, IsInTrash: false };

        public bool IsHeld { get; set; }

        public Countdown? Hold { get; set; }

        // 畫面上哪一則通知包含這一則
        public ShownToast? Toast { get; set; }
    }

    private sealed class Connection
    {
        // 空的代表還不知道，或插件沒有取名稱
        public string Name { get; set; } = "";

        public string Title => Name.Length > 0 ? Name : AppName;

        // 10 秒內出現的，讀過的也算，不然邊讀邊來的話會一直跳
        public List<(Entry Entry, long ShownAt)> Recent { get; } = [];

        public bool IsMerging { get; set; }
    }

    // Entries 是裡面還沒讀的
    private sealed class ShownToast(string id, bool hasContent, HashSet<Entry> entries)
    {
        public string Id => id;

        public bool HasContent => hasContent;

        public HashSet<Entry> Entries => entries;
    }

    // 倒數一次。停掉的時候可能還沒開始，或剛好時間到，所以時間到了要自己檢查還算不算數
    private sealed class Countdown(TimeSpan length, Action onEnd)
    {
        private ITimer? _timer;

        public void Start(TimeProvider time) => _timer = time.CreateTimer(_ => onEnd(), null, length, Timeout.InfiniteTimeSpan);

        public void Stop() => _timer?.Dispose();
    }
}
