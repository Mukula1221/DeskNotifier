using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Notifications;

/// <summary>使用者還沒看的一則通知。</summary>
/// <param name="ConnectionId">哪一組連線收到的。</param>
/// <param name="Item">通知的內容。</param>
/// <param name="VisibleAt">到這個時間才讓使用者看到，是收到的時間加上 <see cref="NotificationItem.HoldFor"/>。</param>
public sealed record UnseenItem(string ConnectionId, NotificationItem Item, DateTimeOffset VisibleAt);

/// <summary>
/// 使用者還沒看的通知，以及每組連線最近收過哪些 Id。存成加密的檔案，所以重開程式之後清單還在，看過的也不會再跳一次。
/// </summary>
/// <remarks>
/// <para>
/// 每次改變都馬上寫進檔案，寫完才返回。寫不進去也不會丟例外，而是觸發 <see cref="SaveFailed"/>，因為呼叫的是插件，丟出去會被當成插件壞掉。
/// 下一次清單真的有變，或呼叫 <see cref="SavePending"/> 時，會再寫一次。什麼都沒有變的呼叫不會寫。
/// </para>
/// <para>清單最多 1000 則，滿了就丟掉最舊的。收到超過 30 天的也會丟掉，在建立和加入新的一則時檢查。丟掉的仍然算收過。</para>
/// <para>可以從多個執行緒使用。一個檔案只能用一個 <see cref="NotificationStore"/>。</para>
/// </remarks>
public sealed class NotificationStore
{
    private const int FormatVersion = 1;
    private const int MaxItems = 1000;
    private const int MaxReceivedIds = 2000;
    private const int MaxIdLength = 200;
    private const int MaxEntryBytes = 20 * 1024;

    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);
    private static readonly TimeSpan LongestHold = TimeSpan.FromMinutes(1);

    private static readonly JsonSerializerOptions Options = new()
    {
        // 少了欄位或有 null 要算檔案壞掉，不能讀成一則沒有標題的通知
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        // 預設會把中文寫成 \uXXXX，變成兩倍大。那是為了安全地放進網頁，這個檔案用不到
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly TimeProvider _time;
    private readonly EncryptedFile _file;
    private readonly object _gate = new();

    // 新的在前
    private readonly List<Entry> _entries;

    // 連線對到收過的 Id，最近收到的在最後
    private readonly Dictionary<string, List<string>> _received;

    // 另外放一份，畫面讀清單時才不用等別人寫完檔案
    private volatile IReadOnlyList<UnseenItem> _items;

    // 清單有改變還沒寫進檔案，因為上次寫檔失敗
    private bool _isUnsaved;

    /// <summary>讀取清單。檔案不存在就是空的。</summary>
    /// <param name="path">檔案的路徑。</param>
    /// <param name="secrets">保管金鑰的地方，金鑰的名稱是 <c>store-key</c>，沒有就產生一把。</param>
    /// <param name="time">收到的時間和過期都看這裡。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> 是空字串。</exception>
    /// <exception cref="IOException">讀不到檔案，例如別的程式正開著，或壞掉的檔案改不了名。檔案沒有變。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限讀取或改名。檔案沒有變。</exception>
    /// <exception cref="NotSupportedException">檔案是比較新的 Desk Notifier 存的。檔案沒有變。</exception>
    /// <exception cref="CryptographicException">金鑰存不進 <paramref name="secrets"/>，或存著的格式不對。看 <see cref="SecretKey.GetOrCreate"/>。</exception>
    /// <exception cref="Exception"><paramref name="secrets"/> 丟的其他例外也會原樣丟出來。</exception>
    public NotificationStore(string path, ISecretStore secrets, TimeProvider time)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(time);

        _time = time;
        _file = new EncryptedFile(path, "notifications", SecretKey.GetOrCreate(secrets, "store-key"));

        var content = TryRead(_file);
        if (content is null)
        {
            File.Move(path, BrokenPath(path), overwrite: true);
            WasBroken = true;
        }

        _entries = content?.Items ?? [];
        _received = content?.Received ?? [];
        AdjustTo(_time.GetUtcNow());
        _items = Snapshot();
    }

    /// <summary>
    /// 建立時讀到的檔案是不是壞的，或金鑰不見了所以打不開。是的話清單從空的開始，舊檔改名成「檔名.broken副檔名」，只留最近一次的。
    /// </summary>
    public bool WasBroken { get; }

    /// <summary>還沒看的通知，依收到的時間排，新的在前。同時收到的，後加入的在前。每次讀都是當下的一份，之後不會變。</summary>
    public IReadOnlyList<UnseenItem> Items => _items;

    /// <summary>
    /// 寫不進檔案。<see cref="Items"/> 已經更新了，之後寫成功時會一起存進去，在那之前關掉程式的話就不見了。
    /// 每次寫失敗都會觸發，包含 <see cref="SavePending"/>。
    /// 在呼叫的那個執行緒上觸發，不會占住清單。handler 丟的例外會傳給呼叫的人，也就是插件，所以不要丟。
    /// </summary>
    public event Action<Exception>? SaveFailed;

    /// <summary>
    /// 寫進檔案了，之前寫失敗的也一起存好了。什麼都沒有變、沒有寫的呼叫不會觸發。
    /// 和 <see cref="SaveFailed"/> 一樣在呼叫的那個執行緒上觸發，handler 不要丟例外。
    /// </summary>
    public event Action? Saved;

    /// <summary>加入一則剛收到的通知。</summary>
    /// <param name="connectionId">哪一組連線收到的。</param>
    /// <param name="item">通知的內容，會原樣存起來，所以文字要先整理過。</param>
    /// <returns>加入了就是 true。這組連線以前收過同一個 <see cref="NotificationItem.Id"/> 就是 false，不管使用者看過了沒有。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="connectionId"/> 或 <see cref="NotificationItem.Id"/> 是空的，<paramref name="item"/> 裡有 null，
    /// 存成 JSON 超過 20 KB，或存了之後讀不回來。清單沒有變，這一則也不算收過。例外裡沒有通知的內容。
    /// </exception>
    public bool Add(string connectionId, NotificationItem item)
    {
        ArgumentException.ThrowIfNullOrEmpty(connectionId);
        ThrowIfIncomplete(item);
        ThrowIfUnreadable(new Entry(connectionId, item, ReceivedAt: default));

        return Change(() =>
        {
            // 只記得最近的 Id，很久沒看的那一則可能已經不在裡面，所以清單也要找
            if (!Remember(connectionId, item.Id) || IndexOf(connectionId, item.Id) >= 0) return false;

            var now = _time.GetUtcNow();
            AdjustTo(now);
            _entries.Insert(0, new Entry(connectionId, item, now));
            if (_entries.Count > MaxItems) _entries.RemoveRange(MaxItems, _entries.Count - MaxItems);
            return true;
        });
    }

    /// <summary>拿掉一則，因為使用者看過了，或在別的地方讀過。之後再收到也不會加入。</summary>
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
    /// 一次拿掉很多則，只寫一次檔案。只拿掉傳進來的，所以使用者按「全部看過了」的時候，傳畫面上看得到的那些，
    /// 剛到的和還沒到 <see cref="UnseenItem.VisibleAt"/> 的才不會跟著不見。之後再收到也不會加入。
    /// </summary>
    /// <param name="items">要拿掉的。只看 <see cref="UnseenItem.ConnectionId"/> 和 <see cref="NotificationItem.Id"/>，已經不在清單裡的會略過。</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public void Remove(IReadOnlyCollection<UnseenItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        // 在鎖外面先讀完，傳進來的清單才不會讓別人等
        var seen = items.Select(i => (i.ConnectionId, i.Item.Id)).ToHashSet();
        Change(() => _entries.RemoveAll(e => seen.Contains((e.ConnectionId, e.Item.Id))) > 0);
    }

    /// <summary>
    /// 拿掉一組連線的所有通知，也忘記收過哪些 Id。換了伺服器或帳號時用，因為新的那一邊可能有一樣的 Id。
    /// 有 <see cref="NotificationCenter"/> 的話，呼叫 <see cref="NotificationCenter.ForgetConnection"/>，跳出來的通知才會一起收回。
    /// </summary>
    /// <remarks>
    /// <b>要先停掉那組連線的插件，等到它真的停下來。</b>還在執行的話，接著送來的是舊帳號的通知，會留在清單裡，
    /// 收過的 Id 也會擋掉新帳號一樣的 Id。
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
        });
    }

    /// <summary>上次寫檔失敗的話再寫一次，不然什麼都不做。定時呼叫，關掉程式之前也呼叫，沒有新通知的時候才不會一直沒有存到。</summary>
    public void SavePending()
    {
        Exception? error;
        lock (_gate)
        {
            if (!_isUnsaved) return;
            error = TrySave();
        }

        Report(error);
    }

    // change 回傳清單有沒有變。沒有變就不寫，上次寫失敗也一樣：檔案被別的程式開著的話，每寫一次要等 0.2 秒
    private bool Change(Func<bool> change)
    {
        Exception? error;
        lock (_gate)
        {
            if (!change()) return false;

            _items = Snapshot();
            error = TrySave();
        }

        Report(error);
        return true;
    }

    // 寫過檔才呼叫。在鎖外面呼叫：handler 可能會等另一個執行緒，而那個執行緒正在等這個鎖
    private void Report(Exception? error)
    {
        if (error is not null) SaveFailed?.Invoke(error);
        else Saved?.Invoke();
    }

    private Exception? TrySave()
    {
        _isUnsaved = true;
        try
        {
            _file.Write(JsonSerializer.SerializeToUtf8Bytes(new Content(FormatVersion, _entries, _received), Options));
            _isUnsaved = false;
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex;
        }
    }

    private IReadOnlyList<UnseenItem> Snapshot() => [.. _entries.Select(e => new UnseenItem(e.ConnectionId, e.Item, VisibleAt(e)))];

    private static DateTimeOffset VisibleAt(Entry entry)
    {
        // 補漏的不用等，本來就要等補漏完成才跳
        var hold = entry.Item.IsCatchUp ? TimeSpan.Zero : TimeSpan.FromTicks(Math.Clamp(entry.Item.HoldFor.Ticks, 0, LongestHold.Ticks));
        return entry.ReceivedAt > DateTimeOffset.MaxValue - hold ? DateTimeOffset.MaxValue : entry.ReceivedAt + hold;
    }

    private void AdjustTo(DateTimeOffset now)
    {
        // 電腦的時間曾經太快的話，那時候收到的改成現在收到的，不然會一直不過期，還排在新的前面
        for (var i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].ReceivedAt > now) _entries[i] = _entries[i] with { ReceivedAt = now };
        }

        _entries.RemoveAll(e => now - e.ReceivedAt > KeepFor);
    }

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

    // 回傳 null 代表檔案壞了
    private static Content? TryRead(EncryptedFile file)
    {
        try
        {
            if (file.Read() is not { } bytes) return new Content(FormatVersion, [], []);

            // 比較新的格式，其他欄位可能完全不一樣，所以先只讀版本。當成壞掉的話，裝回新版之後清單就不見了
            if (JsonSerializer.Deserialize<Header>(bytes, Options)?.Version > FormatVersion)
                throw new NotSupportedException("還沒看的通知是比較新的 Desk Notifier 存的，這一版讀不懂。請更新 Desk Notifier。");

            var content = JsonSerializer.Deserialize<Content>(bytes, Options);

            // RespectNullableAnnotations 不管清單和字典裡面的 null
            return content is null || content.Items.Contains(null!) || content.Received.Values.Any(ids => ids is null || ids.Contains(null!)) ? null : content;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    private static string BrokenPath(string path) =>
        Path.Combine(Path.GetDirectoryName(path) ?? "", $"{Path.GetFileNameWithoutExtension(path)}.broken{Path.GetExtension(path)}");

    private sealed record Header(int Version);

    // 檔案的內容。以後加欄位一定要有預設值，舊的檔案才讀得進來。舊版會讀錯的改變，要調高 FormatVersion
    private sealed record Content(int Version, List<Entry> Items, Dictionary<string, List<string>> Received);

    private sealed record Entry(string ConnectionId, NotificationItem Item, DateTimeOffset ReceivedAt);
}
