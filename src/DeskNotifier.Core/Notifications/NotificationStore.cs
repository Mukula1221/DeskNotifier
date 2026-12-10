using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Notifications;

/// <summary>收件夾或回收桶裡的一則通知。</summary>
/// <param name="ConnectionId">哪一組連線收到的。</param>
/// <param name="Item">通知的內容。</param>
/// <param name="VisibleAt">到這個時間才讓使用者看到，是收到的時間加上 <see cref="NotificationItem.HoldFor"/>。</param>
/// <param name="IsRead">使用者讀過了。在回收桶裡的也有已讀和未讀。</param>
/// <param name="InboxSince">進收件夾的時間，收件夾的 30 天從這裡算。從回收桶移回來的，是移回來的時間。</param>
/// <param name="TrashedAt">移進回收桶的時間，回收桶的 30 天從這裡算。在收件夾裡就是 null。</param>
public sealed record StoredItem(
    string ConnectionId, NotificationItem Item, DateTimeOffset VisibleAt, bool IsRead, DateTimeOffset InboxSince, DateTimeOffset? TrashedAt)
{
    /// <summary>在回收桶裡就是 true。</summary>
    public bool IsInTrash => TrashedAt is not null;

    /// <summary>稍後提醒的時間。沒有設定稍後提醒就是 null。</summary>
    public DateTimeOffset? RemindAt { get; init; }

    /// <summary>設定稍後提醒之前是不是已讀，取消提醒時照這個還原。沒有設定稍後提醒就是 null。</summary>
    public bool? WasRead { get; init; }

    /// <summary>上一次稍後提醒到時間的時間，清單照這個時間排。沒提醒過就是 null。</summary>
    public DateTimeOffset? RemindedAt { get; init; }

    /// <summary>正在等稍後提醒就是 true。等待中的一律存成未讀，<see cref="WasRead"/> 才是原本的狀態。</summary>
    public bool IsSnoozed => RemindAt is not null;

    /// <summary>使用者加了星號。移進回收桶也留著，移回收件夾後還在。</summary>
    public bool IsStarred { get; init; }
}

/// <summary>
/// 收到的通知，分成收件夾和回收桶，以及每組連線最近收過哪些 Id。存成加密的檔案，所以重開程式之後清單還在，看過的也不會再跳一次。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Add"/> 和 <see cref="ForgetConnection"/> 寫完檔案才返回。其他改變只改清單就返回，馬上在背景寫進檔案，因為清單大的時候寫一次要 0.1 秒左右，畫面不能等。
/// 背景正在寫的時候又有改變，等那一次寫完再一起寫一次。程式結束前要呼叫 <see cref="SavePending"/>，不然最後的改變可能還沒寫進去。
/// </para>
/// <para>
/// 寫不進去也不會丟例外，而是觸發 <see cref="SaveFailed"/>，因為 <see cref="Add"/> 是插件呼叫的，丟出去會被當成插件壞掉。
/// 下一次清單真的有變，或呼叫 <see cref="SavePending"/> 時，會再寫一次。什麼都沒有變的呼叫不會寫。
/// </para>
/// <para>
/// 收件夾的通知放 30 天，從進收件夾算起，最多 <see cref="MaxInbox"/> 則。到期或超過的移進回收桶。
/// 回收桶也放 30 天，從移進去算起，最多 <see cref="MaxTrash"/> 則。到期或超過的永久刪除。
/// 這個整理在建立、加入新的一則、移動和呼叫 <see cref="Tidy"/> 時做。永久刪除的仍然算收過。
/// </para>
/// <para>可以從多個執行緒使用。一個檔案只能用一個 <see cref="NotificationStore"/>。</para>
/// </remarks>
public sealed class NotificationStore
{
    /// <summary>收件夾最多放幾則，超過的把最舊的移進回收桶。</summary>
    public const int MaxInbox = 2000;

    /// <summary>回收桶最多放幾則，超過的把最舊的永久刪除。</summary>
    public const int MaxTrash = 2000;

    private const int FormatVersion = 2;

    // 收件夾加回收桶的上限。永久刪除的還要記得，不然插件再送一次就又出現了
    private const int MaxReceivedIds = 4000;
    private const int MaxIdLength = 200;
    private const int MaxEntryBytes = 20 * 1024;
    private const string NewerFileMessage = "通知清單是比較新的 Desk Notifier 存的，這一版讀不懂。請更新 Desk Notifier。";

    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);
    private static readonly TimeSpan LongestHold = TimeSpan.FromMinutes(1);

    private static readonly JsonSerializerOptions Options = new()
    {
        // 少了欄位或有 null 要算檔案壞掉，不能讀成一則沒有標題的通知
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        // 預設會把中文寫成 \uXXXX，變成兩倍大。那是為了安全地放進網頁，這個檔案用不到
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        // 完整內文另外存在 ContentStore。連 "Content": null 都不寫，檔案才和 0.2.0 存的一模一樣，20 KB 的上限也不受影響
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { WithoutContent } },
    };

    private readonly TimeProvider _time;
    private readonly EncryptedJsonFile<Content> _file;
    private readonly Action<Action> _runInBackground;
    private readonly Action<Action> _writeFile;
    private readonly object _gate = new();

    // 要寫的內容拿到這個鎖之後才取，所以後寫的一定比先寫的新，舊的內容不會蓋掉新的
    // 畫面會呼叫的方法不能拿這個鎖，不然要等別人寫完檔案
    private readonly object _writeGate = new();

    // 收件夾和回收桶放在一起，新的在前
    private readonly List<Entry> _entries;

    // 連線對到收過的 Id，最近收到的在最後
    private readonly Dictionary<string, List<string>> _received;

    // 另外放一份，畫面讀清單時才不用等別人寫完檔案
    private volatile IReadOnlyList<StoredItem> _items;

    // 清單改變過幾次。和 _savedVersion 不一樣，就是還有改變沒寫進檔案
    private long _version;

    // 檔案裡是第幾次改變之後的清單
    // 只在 _writeGate 裡面讀寫，_gate 管不到
    private long _savedVersion;

    // 背景存檔排了，還沒取要寫的內容。在那之前的改變都由那一次一起寫，不用再排
    private bool _isSaveQueued;

    /// <summary>讀取清單。檔案不存在就是空的。</summary>
    /// <param name="path">檔案的路徑。</param>
    /// <param name="secrets">保管金鑰的地方，金鑰的名稱是 <c>store-key</c>，沒有就產生一把。</param>
    /// <param name="time">收到的時間和過期都看這裡。</param>
    /// <remarks>第 1 版的檔案讀進來全部是收件夾的未讀。建立時沒有寫檔，整理過的話會記成還沒存，等 <see cref="SavePending"/> 或下一次改變才寫。</remarks>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> 是空字串。</exception>
    /// <exception cref="IOException">讀不到檔案，例如別的程式正開著，或壞掉的檔案改不了名。檔案沒有變。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限讀取或改名。檔案沒有變。</exception>
    /// <exception cref="NotSupportedException">檔案是比較新的 Desk Notifier 存的。檔案沒有變。</exception>
    /// <exception cref="CryptographicException">金鑰存不進 <paramref name="secrets"/>，或存著的格式不對。看 <see cref="SecretKey.GetOrCreate"/>。</exception>
    /// <exception cref="Exception"><paramref name="secrets"/> 丟的其他例外也會原樣丟出來。</exception>
    public NotificationStore(string path, ISecretStore secrets, TimeProvider time)
        : this(path, secrets, time, work => ThreadPool.QueueUserWorkItem(_ => work()))
    {
    }

    /// <summary>和另一個建構式一樣，但是背景存檔交給 <paramref name="runInBackground"/>。測試用來決定背景存檔什麼時候做。</summary>
    /// <param name="path">檔案的路徑。</param>
    /// <param name="secrets">保管金鑰的地方。</param>
    /// <param name="time">收到的時間和過期都看這裡。</param>
    /// <param name="runInBackground">收到要在背景做的事，可以之後在任何執行緒上做，也可以馬上做。</param>
    /// <param name="writeFile">收到寫檔案的動作，要在同一個執行緒上呼叫它，寫完才返回。測試用來讓寫檔停在一半。null 就直接寫。</param>
    internal NotificationStore(string path, ISecretStore secrets, TimeProvider time, Action<Action> runInBackground, Action<Action>? writeFile = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(runInBackground);

        _time = time;
        _runInBackground = runInBackground;
        _writeFile = writeFile ?? (write => write());
        _file = new EncryptedJsonFile<Content>(path, "notifications", SecretKey.GetOrCreate(secrets, "store-key"), FormatVersion, Options);

        var content = Read(path, out var wasBroken);
        WasBroken = wasBroken;

        _entries = content?.Items ?? [];
        _received = content?.Received ?? [];

        // 整理過的話，算一次還沒寫進檔案的改變
        if (TidyAt(_time.GetUtcNow())) _version = 1;
        _items = Snapshot();
    }

    /// <summary>
    /// 建立時讀到的檔案是不是壞的，或金鑰不見了所以打不開。是的話清單從空的開始，舊檔改名成「檔名.broken副檔名」，只留最近一次的。
    /// </summary>
    public bool WasBroken { get; }

    /// <summary>
    /// 收件夾和回收桶全部的通知，依收到的順序排，新的在前。同時收到的，後加入的在前。
    /// 每次讀都是當下的一份，之後不會變。沒有變的那幾則，<see cref="StoredItem.Item"/> 是同一個物件。
    /// </summary>
    public IReadOnlyList<StoredItem> Items => _items;

    /// <summary>
    /// 寫不進檔案。<see cref="Items"/> 已經更新了，之後寫成功時會一起存進去，在那之前關掉程式的話就不見了。
    /// 每次寫失敗都會觸發，包含 <see cref="SavePending"/>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="Add"/>、<see cref="ForgetConnection"/> 和 <see cref="SavePending"/> 寫的，在呼叫的那個執行緒上觸發，handler 丟的例外會從那個呼叫丟出去。
    /// 呼叫 <see cref="Add"/> 的是插件，丟出去會被當成插件壞掉，所以 handler 不要丟例外。
    /// </para>
    /// <para>
    /// 其他改變是在背景寫的，在 thread pool 的執行緒上觸發。背景寫檔時丟出的任何例外都算寫不進去，交給這個事件。
    /// handler 丟的例外沒有人能接，所以寫進 <see cref="Trace"/>，其他 handler 照樣會收到。
    /// </para>
    /// <para>觸發時沒有占住清單，handler 可以呼叫這個物件的成員。</para>
    /// </remarks>
    public event Action<Exception>? SaveFailed;

    /// <summary>
    /// 寫進檔案了，之前寫失敗的也一起存好了。什麼都沒有變、沒有寫的呼叫不會觸發。
    /// 在哪個執行緒上觸發，handler 丟的例外去哪裡，都和 <see cref="SaveFailed"/> 一樣。
    /// </summary>
    public event Action? Saved;

    /// <summary>加入一則剛收到的通知，放進收件夾，未讀。</summary>
    /// <param name="connectionId">哪一組連線收到的。</param>
    /// <param name="item">通知的內容，會原樣存起來，所以文字要先整理過。</param>
    /// <returns>加入了就是 true。這組連線以前收過同一個 <see cref="NotificationItem.Id"/> 就是 false，不管讀過了沒有，也不管在不在回收桶。</returns>
    /// <remarks>
    /// 寫完檔案才返回，之前還沒寫進去的改變也一起寫。背景正在寫的話，先等那一次寫完。
    /// 插件等 <c>Publish</c> 返回才存「上次看到哪裡」，所以不能改成背景存。
    /// </remarks>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="connectionId"/> 或 <see cref="NotificationItem.Id"/> 是空的，<paramref name="item"/> 裡有 null，
    /// 存成 JSON 超過 20 KB，或存了之後讀不回來。清單沒有變，這一則也不算收過。例外裡沒有通知的內容。
    /// </exception>
    public bool Add(string connectionId, NotificationItem item)
    {
        ArgumentException.ThrowIfNullOrEmpty(connectionId);
        ThrowIfIncomplete(item);
        ThrowIfUnreadable(new Entry(connectionId, item, ReceivedAt: default, IsRead: false, InboxSince: default, TrashedAt: null));

        return Change(() =>
        {
            // 只記得最近的 Id，很久沒看的那一則可能已經不在裡面，所以清單也要找
            if (!Remember(connectionId, item.Id) || IndexOf(connectionId, item.Id) >= 0) return false;

            var now = _time.GetUtcNow();
            _entries.Insert(0, new Entry(connectionId, item, now, IsRead: false, InboxSince: now, TrashedAt: null));
            TidyAt(now);
            return true;
        }, isSavedNow: true);
    }

    /// <summary>
    /// 這組連線收過這個 Id 嗎：在收件夾、回收桶，或在收過的紀錄裡（永久刪除的也算）。和 <see cref="Add"/> 判斷重複的規則一樣。
    /// </summary>
    /// <param name="connectionId">哪一組連線。</param>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。</param>
    /// <returns>收過就是 true，這時候 <see cref="Add"/> 會回傳 false。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public bool HasReceived(string connectionId, string itemId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        ArgumentNullException.ThrowIfNull(itemId);

        lock (_gate)
        {
            return (_received.TryGetValue(connectionId, out var ids) && ids.Contains(ShortId(itemId))) || IndexOf(connectionId, itemId) >= 0;
        }
    }

    /// <summary>永久刪除一則，收件夾或回收桶裡的都可以。之後再收到也不會加入。</summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。</param>
    /// <returns>清單裡有這一則就是 true。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public bool Remove(string connectionId, string itemId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        ArgumentNullException.ThrowIfNull(itemId);

        return Change(() =>
        {
            var index = IndexOf(connectionId, itemId);
            if (index < 0) return false;

            _entries.RemoveAt(index);
            return true;
        });
    }

    /// <summary>
    /// 標成已讀。還沒到 <see cref="StoredItem.VisibleAt"/> 的，使用者根本沒看過，直接永久刪除，之後再收到也不會加入。
    /// 在回收桶裡的只標已讀，仍然在回收桶。
    /// </summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。</param>
    /// <returns>有改變就是 true。找不到，或本來就是已讀，就是 false。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public bool MarkRead(string connectionId, string itemId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        ArgumentNullException.ThrowIfNull(itemId);

        return Change(() =>
        {
            var index = IndexOf(connectionId, itemId);
            return index >= 0 && MarkReadAt(index, _time.GetUtcNow());
        });
    }

    /// <summary>一次標成已讀，規則和 <see cref="MarkRead(string, string)"/> 一樣，只寫一次檔案。</summary>
    /// <param name="items">要標的。只看 <see cref="StoredItem.ConnectionId"/> 和 <see cref="NotificationItem.Id"/>，已經不在清單裡的會略過。</param>
    /// <returns>有任何一則改變就是 true。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public bool MarkRead(IReadOnlyCollection<StoredItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var keys = KeysOf(items);
        return Change(() =>
        {
            var now = _time.GetUtcNow();
            var changed = false;

            // 由後往前，刪掉的才不會讓還沒看的位置跑掉
            for (var i = _entries.Count - 1; i >= 0; i--)
            {
                if (keys.Contains((_entries[i].ConnectionId, _entries[i].Item.Id))) changed |= MarkReadAt(i, now);
            }

            return changed;
        });
    }

    /// <summary>標成未讀。只對收件夾有效，回收桶裡的不能標。</summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。</param>
    /// <returns>有改變就是 true。找不到、在回收桶，或本來就是未讀，就是 false。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public bool MarkUnread(string connectionId, string itemId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        ArgumentNullException.ThrowIfNull(itemId);

        return Change(() =>
        {
            var index = IndexOf(connectionId, itemId);
            if (index < 0 || _entries[index] is not { IsRead: true, TrashedAt: null } entry) return false;

            _entries[index] = entry with { IsRead = false };
            return true;
        });
    }

    /// <summary>一次標成未讀，規則和 <see cref="MarkUnread(string, string)"/> 一樣，只寫一次檔案。</summary>
    /// <param name="items">要標的。只看 <see cref="StoredItem.ConnectionId"/> 和 <see cref="NotificationItem.Id"/>，已經不在清單裡的會略過。</param>
    /// <returns>有任何一則改變就是 true。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public bool MarkUnread(IReadOnlyCollection<StoredItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var keys = KeysOf(items);
        return Change(() =>
        {
            var changed = false;
            for (var i = 0; i < _entries.Count; i++)
            {
                if (_entries[i] is not { IsRead: true, TrashedAt: null } entry || !keys.Contains((entry.ConnectionId, entry.Item.Id))) continue;

                _entries[i] = entry with { IsRead = false };
                changed = true;
            }

            return changed;
        });
    }

    /// <summary>從收件夾移進回收桶，已讀或未讀的狀態不變。在等稍後提醒的會取消提醒，已讀狀態照設定提醒之前的。回收桶滿了的話，最舊的會永久刪除。</summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。</param>
    /// <returns>有改變就是 true。找不到，或已經在回收桶，就是 false。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public bool MoveToTrash(string connectionId, string itemId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        ArgumentNullException.ThrowIfNull(itemId);

        return Change(() =>
        {
            var index = IndexOf(connectionId, itemId);
            if (index < 0 || _entries[index].TrashedAt is not null) return false;

            var now = _time.GetUtcNow();
            _entries[index] = ToTrash(_entries[index], now);
            TidyAt(now, new HashSet<(string, string)> { (connectionId, itemId) });
            return true;
        });
    }

    /// <summary>從回收桶移回收件夾，已讀或未讀的狀態不變。在收件夾的 30 天重新算。收件夾滿了的話，最舊的會移進回收桶。</summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。</param>
    /// <returns>有改變就是 true。找不到，或不在回收桶，就是 false。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public bool Restore(string connectionId, string itemId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        ArgumentNullException.ThrowIfNull(itemId);

        return Change(() =>
        {
            var index = IndexOf(connectionId, itemId);
            if (index < 0 || _entries[index].TrashedAt is null) return false;

            var now = _time.GetUtcNow();
            _entries[index] = _entries[index] with { TrashedAt = null, InboxSince = now };
            TidyAt(now, new HashSet<(string, string)> { (connectionId, itemId) });
            return true;
        });
    }

    /// <summary>
    /// 一次從收件夾移進回收桶，規則和 <see cref="MoveToTrash(string, string)"/> 一樣，只寫一次檔案。
    /// 回收桶滿了的話，刪掉的是原本就在回收桶裡最舊的，這一批不會互相擠掉。
    /// </summary>
    /// <param name="items">要移的。只看 <see cref="StoredItem.ConnectionId"/> 和 <see cref="NotificationItem.Id"/>，已經在回收桶或不在清單裡的會略過。</param>
    /// <returns>真的移進回收桶的那幾則，是移完的樣子，順序和 <see cref="Items"/> 一樣。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public IReadOnlyList<StoredItem> MoveToTrash(IReadOnlyCollection<StoredItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        return MoveMany(KeysOf(items), e => e.TrashedAt is null, ToTrash);
    }

    /// <summary>
    /// 一次從回收桶移回收件夾，規則和 <see cref="Restore(string, string)"/> 一樣，只寫一次檔案。
    /// 收件夾滿了的話，移進回收桶的是原本就在收件夾裡最舊的，這一批不會互相擠掉。
    /// </summary>
    /// <param name="items">要移回的。只看 <see cref="StoredItem.ConnectionId"/> 和 <see cref="NotificationItem.Id"/>，不在回收桶或不在清單裡的會略過。</param>
    /// <returns>移回了幾則。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public int Restore(IReadOnlyCollection<StoredItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        return MoveMany(KeysOf(items), e => e.TrashedAt is not null, (e, now) => e with { TrashedAt = null, InboxSince = now }).Count;
    }

    /// <summary>
    /// 設定稍後提醒，到 <paramref name="until"/> 之前不算在收件夾裡，存成未讀。已經在等的只改時間，原本的已讀狀態還是第一次設定時的。
    /// 只對收件夾裡、已經看得到的有效。
    /// </summary>
    /// <param name="items">要設定的。只看 <see cref="StoredItem.ConnectionId"/> 和 <see cref="NotificationItem.Id"/>，不在收件夾或不在清單裡的會略過。</param>
    /// <param name="until">提醒的時間。</param>
    /// <returns>有任何一則改變就是 true。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public bool Snooze(IReadOnlyCollection<StoredItem> items, DateTimeOffset until)
    {
        ArgumentNullException.ThrowIfNull(items);

        var keys = KeysOf(items);
        return Change(() =>
        {
            var now = _time.GetUtcNow();
            var changed = false;
            for (var i = 0; i < _entries.Count; i++)
            {
                var entry = _entries[i];
                if (entry.TrashedAt is not null || VisibleAt(entry) > now || entry.RemindAt == until || !keys.Contains((entry.ConnectionId, entry.Item.Id))) continue;

                _entries[i] = entry with { RemindAt = until, WasRead = entry.RemindAt is null ? entry.IsRead : entry.WasRead, IsRead = false };
                changed = true;
            }

            return changed;
        });
    }

    /// <summary>取消稍後提醒，回到收件夾，已讀狀態照設定提醒之前的。</summary>
    /// <param name="items">要取消的。只看 <see cref="StoredItem.ConnectionId"/> 和 <see cref="NotificationItem.Id"/>，沒在等的會略過。</param>
    /// <returns>有任何一則改變就是 true。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public bool CancelSnooze(IReadOnlyCollection<StoredItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var keys = KeysOf(items);
        return Change(() =>
        {
            var changed = false;
            for (var i = 0; i < _entries.Count; i++)
            {
                var entry = _entries[i];
                if (entry.RemindAt is null || !keys.Contains((entry.ConnectionId, entry.Item.Id))) continue;

                _entries[i] = Unsnoozed(entry);
                changed = true;
            }

            return changed;
        });
    }

    /// <summary>
    /// 加星號或移除星號。有星號的不會因為超過 30 天或收件夾超過上限被移進回收桶。
    /// 移除星號時，收件夾的 30 天從現在重新算，不然收到超過 30 天的，一移除就被整理進回收桶。
    /// </summary>
    /// <param name="items">要改的。只看 <see cref="StoredItem.ConnectionId"/> 和 <see cref="NotificationItem.Id"/>，在回收桶或不在清單裡的會略過。</param>
    /// <param name="starred">true 是加星號，false 是移除星號。</param>
    /// <returns>有任何一則改變就是 true。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public bool SetStarred(IReadOnlyCollection<StoredItem> items, bool starred)
    {
        ArgumentNullException.ThrowIfNull(items);

        var keys = KeysOf(items);
        return Change(() =>
        {
            var now = _time.GetUtcNow();
            var changed = false;
            for (var i = 0; i < _entries.Count; i++)
            {
                var entry = _entries[i];
                if (entry.TrashedAt is not null || entry.IsStarred == starred || !keys.Contains((entry.ConnectionId, entry.Item.Id))) continue;

                _entries[i] = starred ? entry with { IsStarred = true } : entry with { IsStarred = false, InboxSince = now };
                changed = true;
            }

            return changed;
        });
    }

    /// <summary>
    /// 稍後提醒到時間的回到收件夾，變成未讀，<see cref="StoredItem.RemindedAt"/> 和 <see cref="StoredItem.InboxSince"/> 都是現在。
    /// 在收件夾的 30 天從提醒的時間重新算，不然等超過 30 天的，一回來就被整理進回收桶。
    /// </summary>
    /// <returns>這次到時間的，改好之後的樣子。</returns>
    public IReadOnlyList<StoredItem> RemindDue()
    {
        IReadOnlyList<StoredItem> due = [];
        Change(() =>
        {
            var now = _time.GetUtcNow();
            List<StoredItem> reminded = [];
            for (var i = 0; i < _entries.Count; i++)
            {
                var entry = _entries[i];
                if (entry.RemindAt is not { } at || at > now) continue;

                _entries[i] = entry with { IsRead = false, RemindAt = null, WasRead = null, RemindedAt = now, InboxSince = now };
                reminded.Add(Stored(_entries[i]));
            }

            due = reminded;
            return reminded.Count > 0;
        });
        return due;
    }

    /// <summary>永久刪除回收桶裡全部的通知。收件夾的不動，之後再收到也不會加入。</summary>
    /// <returns>刪了幾則。</returns>
    public int EmptyTrash()
    {
        var count = 0;
        Change(() => (count = _entries.RemoveAll(e => e.TrashedAt is not null)) > 0);
        return count;
    }

    /// <summary>永久刪除回收桶裡的這幾則，只寫一次檔案。已經不在回收桶的略過。之後再收到也不會加入。</summary>
    /// <param name="items">要刪的。只看 <see cref="StoredItem.ConnectionId"/> 和 <see cref="NotificationItem.Id"/>。</param>
    /// <returns>刪了幾則。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public int EmptyTrash(IReadOnlyCollection<StoredItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var keys = KeysOf(items);
        var count = 0;
        Change(() => (count = _entries.RemoveAll(e => e.TrashedAt is not null && keys.Contains((e.ConnectionId, e.Item.Id)))) > 0);
        return count;
    }

    /// <summary>
    /// 整理一次：到期的收件夾通知移進回收桶，到期的回收桶通知永久刪除，超過上限的也一樣處理。要定時呼叫，程式開著沒有新通知的時候才會整理。
    /// </summary>
    /// <returns>有整理掉東西就是 true。</returns>
    public bool Tidy() => Change(() => TidyAt(_time.GetUtcNow()));

    /// <summary>
    /// 拿掉一組連線的所有通知，收件夾和回收桶的都拿掉，也忘記收過哪些 Id。換了伺服器或帳號時用，因為新的那一邊可能有一樣的 Id。
    /// 有 <see cref="NotificationCenter"/> 的話，呼叫 <see cref="NotificationCenter.ForgetConnection"/>，跳出來的通知才會一起收回。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>要先停掉那組連線的插件，等到它真的停下來。</b>還在執行的話，接著送來的是舊帳號的通知，會留在清單裡，
    /// 收過的 Id 也會擋掉新帳號一樣的 Id。
    /// </para>
    /// <para>
    /// 寫完檔案才返回，背景正在寫的話先等那一次寫完。呼叫的人已經刪掉插件「上次看到哪裡」的紀錄，接著用新帳號從頭收。
    /// 還沒寫進檔案就當機的話，重開會讀回舊帳號的通知和收過的 Id，新帳號一樣 Id 的通知會被當成收過，不會跳出來。
    /// </para>
    /// </remarks>
    /// <param name="connectionId">哪一組連線。</param>
    /// <exception cref="ArgumentNullException"><paramref name="connectionId"/> 是 null。</exception>
    public void ForgetConnection(string connectionId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);

        Change(() =>
        {
            var hadItems = _entries.RemoveAll(e => e.ConnectionId == connectionId) > 0;
            return _received.Remove(connectionId) || hadItems;
        }, isSavedNow: true);
    }

    /// <summary>
    /// 把還沒寫進檔案的改變寫進去，寫完才返回。背景正在寫的話，先等那一次寫完，再寫之後的改變。
    /// 還在等背景寫的、上次寫失敗的、建立時整理過的都算。都存好了就什麼都不做。
    /// 定時呼叫，沒有新的改變時，寫失敗的才不會一直沒有存到。程式結束前一定要呼叫。
    /// </summary>
    public void SavePending() => Save(isQueued: false);

    // change 回傳清單有沒有變。沒有變就不寫，上次寫失敗也一樣：檔案被別的程式開著的話，每寫一次要等 0.2 秒
    private bool Change(Func<bool> change, bool isSavedNow = false)
    {
        var isQueued = false;
        lock (_gate)
        {
            if (!change()) return false;

            _items = Snapshot();
            _version++;
            if (!isSavedNow && !_isSaveQueued) _isSaveQueued = isQueued = true;
        }

        // 要在鎖外面：Save 先拿 _writeGate 再拿 _gate，拿著 _gate 去等 _writeGate 會和正在寫的執行緒互等
        // runInBackground 也一樣，它可能當場就呼叫 Save
        if (isSavedNow)
            Save(isQueued: false);
        else if (isQueued)
            _runInBackground(() => Save(isQueued: true));
        return true;
    }

    // isQueued 是背景存檔。Add、ForgetConnection 和 SavePending 也走這裡，所以會先等正在寫的那一次寫完
    private void Save(bool isQueued)
    {
        Exception? error;
        lock (_writeGate)
        {
            Content content;
            long version;
            lock (_gate)
            {
                // 從這裡開始的改變，這一次寫不到，要再排一次
                if (isQueued) _isSaveQueued = false;
                if (_version == _savedVersion) return;

                // 寫檔在鎖外面，清單會繼續變，所以寫的是一份複本
                content = new Content([.. _entries], _received.ToDictionary(p => p.Key, p => new List<string>(p.Value)));
                version = _version;
            }

            error = TryWrite(content, isQueued);
            if (error is null) _savedVersion = version;
        }

        Report(error, isQueued);
    }

    // 寫過檔才呼叫。在兩個鎖外面呼叫：handler 可能會等另一個執行緒，而那個執行緒正在等其中一個鎖
    private void Report(Exception? error, bool isQueued)
    {
        if (!isQueued)
        {
            if (error is not null) SaveFailed?.Invoke(error);
            else Saved?.Invoke();
            return;
        }

        if (error is not null) RaiseInBackground(SaveFailed, handler => handler(error), $"{Environment.NewLine}沒有存進去的原因：{error}");
        else RaiseInBackground(Saved, handler => handler(), "");
    }

    // 背景存檔沒有呼叫的人，handler 的例外丟出去程式會結束，所以寫進 Trace
    // 每個 handler 各包一次，一個壞掉時其他的還是收得到
    private static void RaiseInBackground<T>(T? handlers, Action<T> call, string detail) where T : Delegate
    {
        foreach (var handler in Delegate.EnumerateInvocationList(handlers))
        {
            try
            {
                call(handler);
            }
            catch (Exception ex)
            {
                Trace.TraceError($"通知清單存檔事件的 handler 失敗：{ex}{detail}");
            }
        }
    }

    private Exception? TryWrite(Content content, bool isQueued)
    {
        try
        {
            _writeFile(() => _file.Write(content));
            return null;
        }
        // 背景存檔沒有呼叫的人可以接，所以什麼例外都算寫不進去，交給 SaveFailed，之後再寫
        catch (Exception ex) when (isQueued || ex is IOException or UnauthorizedAccessException)
        {
            return ex;
        }
    }

    private static void WithoutContent(JsonTypeInfo info)
    {
        if (info.Type != typeof(NotificationItem)) return;
        foreach (var property in info.Properties.Where(p => p.Name == nameof(NotificationItem.Content)).ToList()) info.Properties.Remove(property);
    }

    private static HashSet<(string, string)> KeysOf(IReadOnlyCollection<StoredItem> items) => items.Select(i => (i.ConnectionId, i.Item.Id)).ToHashSet();

    private IReadOnlyList<StoredItem> Snapshot() => [.. _entries.Select(Stored)];

    private static StoredItem Stored(Entry e) => new(e.ConnectionId, e.Item, VisibleAt(e), e.IsRead, e.InboxSince, e.TrashedAt)
    {
        RemindAt = e.RemindAt,
        WasRead = e.WasRead,
        RemindedAt = e.RemindedAt,
        IsStarred = e.IsStarred,
    };

    private static Entry Unsnoozed(Entry entry) => entry.RemindAt is null ? entry : entry with { IsRead = entry.WasRead ?? entry.IsRead, RemindAt = null, WasRead = null };

    private static Entry ToTrash(Entry entry, DateTimeOffset now) => Unsnoozed(entry) with { TrashedAt = now };

    // 一次移動好幾則：只看 keys 裡、符合 canMove 的，移完整理時保留這一批。回傳移動後的樣子
    private IReadOnlyList<StoredItem> MoveMany(HashSet<(string, string)> keys, Func<Entry, bool> canMove, Func<Entry, DateTimeOffset, Entry> move)
    {
        IReadOnlyList<StoredItem> result = [];
        Change(() =>
        {
            var now = _time.GetUtcNow();
            var moved = new HashSet<(string, string)>();
            for (var i = 0; i < _entries.Count; i++)
            {
                var entry = _entries[i];
                if (!canMove(entry) || !keys.Contains((entry.ConnectionId, entry.Item.Id))) continue;

                _entries[i] = move(entry, now);
                moved.Add((entry.ConnectionId, entry.Item.Id));
            }

            if (moved.Count == 0) return false;

            TidyAt(now, moved);
            result = [.. _entries.Where(e => moved.Contains((e.ConnectionId, e.Item.Id))).Select(Stored)];
            return true;
        });
        return result;
    }

    private static DateTimeOffset VisibleAt(Entry entry)
    {
        // 補漏的不用等，本來就要等補漏完成才跳
        var hold = entry.Item.IsCatchUp ? TimeSpan.Zero : TimeSpan.FromTicks(Math.Clamp(entry.Item.HoldFor.Ticks, 0, LongestHold.Ticks));
        return entry.ReceivedAt > DateTimeOffset.MaxValue - hold ? DateTimeOffset.MaxValue : entry.ReceivedAt + hold;
    }

    // 收件夾裡還在等 HoldFor 的，使用者根本沒看過，留著也沒有意義，所以整則刪掉。Id 還留在收過的清單
    private bool MarkReadAt(int index, DateTimeOffset now)
    {
        var entry = _entries[index];
        if (entry.IsRead) return false;

        if (entry.TrashedAt is null && VisibleAt(entry) > now)
            _entries.RemoveAt(index);
        else
            _entries[index] = entry with { IsRead = true, RemindAt = null, WasRead = null };
        return true;
    }

    // keep 是這次呼叫剛移動的那幾則。時間往回調時，很多則的時間會一樣，不排除的話，剛移動的可能馬上又被移走或刪掉
    private bool TidyAt(DateTimeOffset now, IReadOnlySet<(string, string)>? keep = null)
    {
        var changed = false;
        var cutoff = now - KeepFor;
        bool IsKept(int index) => keep is not null && keep.Contains((_entries[index].ConnectionId, _entries[index].Item.Id));

        // 電腦的時間曾經太快的話，那時候的時間改成現在，不然會一直不過期，還排在新的前面
        // 這一步要最先做，後面的到期判斷才看得到修好的時間
        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            var tidy = entry;
            if (tidy.ReceivedAt > now) tidy = tidy with { ReceivedAt = now };
            if (tidy.InboxSince > now) tidy = tidy with { InboxSince = now };
            if (tidy.TrashedAt > now) tidy = tidy with { TrashedAt = now };
            if (tidy.RemindedAt > now) tidy = tidy with { RemindedAt = now };
            if (tidy.TrashedAt is null && tidy.RemindAt is null && !tidy.IsStarred && tidy.InboxSince < cutoff) tidy = tidy with { TrashedAt = now };
            if (ReferenceEquals(tidy, entry)) continue;

            _entries[i] = tidy;
            changed = true;
        }

        // 這一步要在刪除之前，收件夾超量移進去的才會算進回收桶的上限
        // 同一個時間的，先收到的（在清單後面）先處理
        // 等稍後提醒的和有星號的是使用者特地留著的，不算在收件夾的上限裡
        var inbox = IndexesWhere(e => e.TrashedAt is null && e.RemindAt is null && !e.IsStarred);
        if (inbox.Count > MaxInbox)
        {
            foreach (var i in inbox.Where(i => !IsKept(i)).OrderBy(i => _entries[i].InboxSince).ThenByDescending(i => i).Take(inbox.Count - MaxInbox))
                _entries[i] = _entries[i] with { TrashedAt = now };
            changed = true;
        }

        if (_entries.RemoveAll(e => e.TrashedAt < cutoff) > 0) changed = true;

        var trash = IndexesWhere(e => e.TrashedAt is not null);
        if (trash.Count > MaxTrash)
        {
            var drop = trash.Where(i => !IsKept(i)).OrderBy(i => _entries[i].TrashedAt).ThenBy(i => _entries[i].InboxSince).ThenByDescending(i => i)
                .Take(trash.Count - MaxTrash).ToHashSet();
            var kept = _entries.Where((_, i) => !drop.Contains(i)).ToList();
            _entries.Clear();
            _entries.AddRange(kept);
            changed = true;
        }

        return changed;
    }

    private List<int> IndexesWhere(Func<Entry, bool> predicate) =>
        [.. Enumerable.Range(0, _entries.Count).Where(i => predicate(_entries[i]))];

    private int IndexOf(string connectionId, string itemId) => _entries.FindIndex(e => e.ConnectionId == connectionId && e.Item.Id == itemId);

    // 以前沒有收過就回傳 true。收過的也移到最後面，插件一直重送的那幾則才不會被後來的擠掉
    private bool Remember(string connectionId, string itemId)
    {
        if (!_received.TryGetValue(connectionId, out var ids)) _received[connectionId] = ids = [];

        var key = ShortId(itemId);
        var isNew = !ids.Remove(key);
        ids.Add(key);
        if (ids.Count > MaxReceivedIds) ids.RemoveAt(0);
        return isNew;
    }

    // Id 可能來自外面，例如信的 Message-ID，太長的只記 SHA-256，檔案才不會一直變大
    private static string ShortId(string itemId)
    {
        // # 開頭的一定是 SHA-256，所以沒有人能取一個 Id，剛好和另一個 Id 的 SHA-256 一樣
        var canBeKept = itemId.Length <= MaxIdLength && !itemId.StartsWith('#')
            // 切到一半的 emoji 存成 JSON 會變成 U+FFFD，重開之後就認不出來
            && Ascii.IsValid(itemId);
        return canBeKept ? itemId : $"#{Convert.ToHexStringLower(SHA256.HashData(MemoryMarshal.AsBytes(itemId.AsSpan())))}";
    }

    // 有 null 的存不進檔案。收進清單的話，之後每一次都存不進去
    private static void ThrowIfIncomplete(NotificationItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (string.IsNullOrEmpty(item.Id))
            throw new ArgumentException("通知的 Id 不能是空的，不然分不出是不是同一則。", nameof(item));
        if (item is not { Title: not null, Body: not null, OpenUri: not null, Kind: { Unit: not null, Name: not null } })
            throw new ArgumentException("通知的每個部分都不能是 null。", nameof(item));
    }

    // 寫壞的插件不能弄壞別人的清單。寫不進去的收進清單，之後每一次都存不了。讀不回來的存進檔案，下次啟動整份都算壞掉，
    // 例如 \\server name 這種相對網址
    private static void ThrowIfUnreadable(Entry entry)
    {
        // 每個字至少 1 byte，所以先比字數，幾百 MB 的文字不用真的寫出來
        var item = entry.Item;
        var length = (long)item.Id.Length + item.Title.Length + item.Body.Length + item.OpenUri.OriginalString.Length + item.Kind.Unit.Length + item.Kind.Name.Length;
        try
        {
            if (length <= MaxEntryBytes && JsonSerializer.SerializeToUtf8Bytes(entry, Options) is { Length: <= MaxEntryBytes } bytes)
            {
                JsonSerializer.Deserialize<Entry>(bytes, Options);
                return;
            }
        }
        // 不只 JsonException。.NET 的 Uri 讀某些文字的時候，丟的是 IndexOutOfRangeException
        catch (Exception ex)
        {
            throw new ArgumentException("通知存了之後讀不回來，可能是網址的格式不對。", "item", ex);
        }

        throw new ArgumentException($"通知太大，存起來最多 {MaxEntryBytes / 1024} KB。", "item");
    }

    // 回傳 null 代表檔案不存在，或壞了
    private Content? Read(string path, out bool wasBroken)
    {
        wasBroken = false;
        try
        {
            var content = _file.Read(Upgrade);
            if (content is null)
            {
                wasBroken = _file.WasBroken;
                return null;
            }

            // RespectNullableAnnotations 不管清單和字典裡面的 null
            if (!HasNull(content)) return content;
        }
        catch (NewerFileVersionException ex)
        {
            // 比較新的格式，其他欄位可能完全不一樣。當成壞掉的話，裝回新版之後清單就不見了
            throw new NotSupportedException(NewerFileMessage, ex);
        }
        // .NET 的 Uri 讀某些文字的時候，丟的是 IndexOutOfRangeException，EncryptedJsonFile 不會當成壞掉的檔案
        catch (IndexOutOfRangeException)
        {
        }

        File.Move(path, BrokenPath(path), overwrite: true);
        wasBroken = true;
        return null;
    }

    private static bool HasNull(Content content) => content.Items.Contains(null!) || content.Received.Values.Any(ids => ids is null || ids.Contains(null!));

    // 第 1 版沒有已讀和回收桶，每一則都是收件夾裡的未讀。轉換的結果要等下一次存檔才寫進檔案
    private static Content Upgrade(int fileVersion, JsonElement root)
    {
        var old = root.Deserialize<ContentV1>(Options) ?? throw new JsonException("檔案的內容是 null。");
        if (old.Items.Contains(null!) || old.Received.Values.Any(ids => ids is null || ids.Contains(null!)))
            throw new JsonException("清單裡有 null。");

        return new Content([.. old.Items.Select(e => new Entry(e.ConnectionId, e.Item, e.ReceivedAt, IsRead: false, InboxSince: e.ReceivedAt, TrashedAt: null))], old.Received);
    }

    private static string BrokenPath(string path) =>
        Path.Combine(Path.GetDirectoryName(path) ?? "", $"{Path.GetFileNameWithoutExtension(path)}.broken{Path.GetExtension(path)}");

    // 檔案的內容，版本由 EncryptedJsonFile 記。以後加欄位一定要有預設值，舊的檔案才讀得進來。舊版會讀錯的改變，要調高 FormatVersion
    private sealed record Content(List<Entry> Items, Dictionary<string, List<string>> Received);

    // 稍後提醒的三個欄位要有預設值，沒有這三個欄位的舊檔才讀得進來
    private sealed record Entry(
        string ConnectionId, NotificationItem Item, DateTimeOffset ReceivedAt, bool IsRead, DateTimeOffset InboxSince, DateTimeOffset? TrashedAt,
        DateTimeOffset? RemindAt = null, bool? WasRead = null, DateTimeOffset? RemindedAt = null, bool IsStarred = false);

    private sealed record ContentV1(List<EntryV1> Items, Dictionary<string, List<string>> Received);

    private sealed record EntryV1(string ConnectionId, NotificationItem Item, DateTimeOffset ReceivedAt);
}
