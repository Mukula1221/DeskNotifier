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
        DropExpired(_time.GetUtcNow());
        _items = Snapshot();
    }

    /// <summary>
    /// 建立時讀到的檔案是不是壞的，或金鑰不見了所以打不開。是的話清單從空的開始，舊檔改名成「檔名.broken副檔名」，只留最近一次的。
    /// </summary>
    public bool WasBroken { get; }

    /// <summary>還沒看的通知，依收到的時間排，新的在前。同時收到的，後加入的在前。每次讀都是當下的一份，之後不會變。</summary>
    public IReadOnlyList<UnseenItem> Items => _items;

    /// <summary>
    /// 寫不進檔案。<see cref="Items"/> 已經更新了，下次寫成功時會一起存進去，在那之前關掉程式的話就不見了。
    /// 在呼叫的那個執行緒上觸發，不會占住清單。handler 丟的例外會傳給呼叫的人，也就是插件，所以不要丟。
    /// </summary>
    public event Action<Exception>? SaveFailed;

    /// <summary>加入一則剛收到的通知。</summary>
    /// <param name="connectionId">哪一組連線收到的。</param>
    /// <param name="item">通知的內容，會原樣存起來，所以文字要先整理過。</param>
    /// <returns>加入了就是 true。這組連線以前收過同一個 <see cref="NotificationItem.Id"/> 就是 false，不管使用者看過了沒有。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException"><paramref name="connectionId"/> 或 <see cref="NotificationItem.Id"/> 是空的，或 <paramref name="item"/> 裡有 null。</exception>
    public bool Add(string connectionId, NotificationItem item)
    {
        ArgumentException.ThrowIfNullOrEmpty(connectionId);
        ThrowIfIncomplete(item);

        return Change(() =>
        {
            // 只記得最近的 Id，很久沒看的那一則可能已經不在裡面，所以清單也要找
            if (!Remember(connectionId, item.Id) || IndexOf(connectionId, item.Id) >= 0) return false;

            var now = _time.GetUtcNow();
            DropExpired(now);

            // 先空出位置再加入。電腦的時間被往回調的話，新的這一則會排在最後面，先加入的話會馬上被丟掉
            if (_entries.Count >= MaxItems) _entries.RemoveRange(MaxItems - 1, _entries.Count - MaxItems + 1);
            var index = _entries.FindIndex(e => e.ReceivedAt <= now);
            _entries.Insert(index < 0 ? _entries.Count : index, new Entry(connectionId, item, now));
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

    /// <summary>拿掉全部，包含還沒到 <see cref="UnseenItem.VisibleAt"/> 的。之後再收到也不會加入。</summary>
    public void RemoveAll() => Change(() =>
    {
        _entries.Clear();
        return true;
    });

    /// <summary>
    /// 拿掉一組連線的所有通知，也忘記收過哪些 Id。換了伺服器或帳號時用，因為新的那一邊可能有一樣的 Id。
    /// </summary>
    /// <param name="connectionId">哪一組連線。</param>
    /// <exception cref="ArgumentNullException"><paramref name="connectionId"/> 是 null。</exception>
    public void ForgetConnection(string connectionId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);

        Change(() =>
        {
            _entries.RemoveAll(e => e.ConnectionId == connectionId);
            _received.Remove(connectionId);
            return true;
        });
    }

    // change 回傳 false 代表清單沒有變，不用寫檔案
    private bool Change(Func<bool> change)
    {
        Exception? error;
        lock (_gate)
        {
            if (!change()) return false;

            _items = Snapshot();
            error = TrySave();
        }

        // 在鎖外面：handler 可能會等另一個執行緒，而那個執行緒正在等這個鎖
        if (error is not null) SaveFailed?.Invoke(error);
        return true;
    }

    private Exception? TrySave()
    {
        try
        {
            _file.Write(JsonSerializer.SerializeToUtf8Bytes(new Content(FormatVersion, _entries, _received), Options));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex;
        }
    }

    private IReadOnlyList<UnseenItem> Snapshot() => [.. _entries.Select(e => new UnseenItem(e.ConnectionId, e.Item, e.ReceivedAt + HoldFor(e.Item)))];

    // 補漏的不用等，本來就要等補漏完成才跳
    private static TimeSpan HoldFor(NotificationItem item) =>
        item.IsCatchUp ? TimeSpan.Zero : TimeSpan.FromTicks(Math.Clamp(item.HoldFor.Ticks, 0, LongestHold.Ticks));

    private void DropExpired(DateTimeOffset now) => _entries.RemoveAll(e => now - e.ReceivedAt > KeepFor);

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

    // 回傳 null 代表檔案壞了
    private static Content? TryRead(EncryptedFile file)
    {
        try
        {
            if (file.Read() is not { } bytes) return new Content(FormatVersion, [], []);

            // 比較新的格式，其他欄位可能完全不一樣，所以先只讀版本。當成壞掉的話，裝回新版之後清單就不見了
            if (JsonSerializer.Deserialize<Header>(bytes, Options)?.Version > FormatVersion)
                throw new NotSupportedException("還沒看的通知是比較新的 Desk Notifier 存的，這一版讀不懂。請更新 Desk Notifier。");

            return JsonSerializer.Deserialize<Content>(bytes, Options);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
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
