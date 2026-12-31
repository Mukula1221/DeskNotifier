using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeskKit.Core.Secrets;
using DeskKit.Core.Storage;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Notifications;

/// <summary>
/// 每一則通知的完整內文，一則一個加密檔，放在 <c>contents\連線\Id 的 SHA-256.dat</c>。通知清單只放標題和一行預覽，啟動時不讀這裡。
/// </summary>
/// <remarks>
/// <para>
/// 內文檔跟著 <see cref="NotificationStore"/> 的清單走：新的一則先寫內文檔再加進清單，清單裡不見的（永久刪除、到期）在背景刪內文檔。
/// 「問收過嗎、寫內文檔、加進清單」和背景刪除拿同一把鎖，所以背景刪除不會刪到剛寫、還沒加進清單的檔案。
/// </para>
/// <para>
/// 內文有問題不能擋掉通知：寫不進去、讀不出來、檔案壞了，都當成這一則沒有內文，寫一行 log，不寫 Id 和內容。
/// </para>
/// <para>可以從多個執行緒使用。拿著鎖的時候會呼叫 <see cref="NotificationStore"/>，所以它的 <see cref="NotificationStore.SaveFailed"/> handler 不能等這裡。</para>
/// </remarks>
public sealed class ContentStore
{
    private const int FormatVersion = 1;
    private const int DeleteBatch = 100;
    private const string LogSource = "內文";
    private const string PlainName = "plain";
    private const string MarkdownName = "markdown";
    private const string ImageName = "image";
    private const string VideoName = "video";

    private static readonly JsonSerializerOptions Options = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _folder;
    private readonly byte[] _key;
    private readonly NotificationStore _notifications;
    private readonly FileLog _log;
    private readonly Action<Action> _runInBackground;

    // 包住「問收過嗎、寫內文檔、加進清單」和刪除，背景刪除才不會刪掉剛寫還沒加進清單的檔案
    private readonly object _gate = new();

    private readonly object _queueGate = new();
    private readonly Queue<(string ConnectionId, string ItemId)> _toDelete = new();
    private bool _isDeleting;

    /// <summary>接上通知清單。不會讀寫檔案，資料夾等第一次寫入才建立。</summary>
    /// <param name="folder">放內文檔的資料夾，例如 <c>%LOCALAPPDATA%\DeskNotifier\contents</c>。</param>
    /// <param name="secrets">保管金鑰的地方。和 <see cref="NotificationStore"/> 用同一把 <c>store-key</c>，用途不一樣。</param>
    /// <param name="notifications">通知清單。之後加入通知要透過 <see cref="Add"/>，忘記連線要透過 <see cref="ForgetConnection"/>。</param>
    /// <param name="log">寫不進去、刪不掉的時候寫一行，不寫 Id 和內容。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    /// <exception cref="ArgumentException"><paramref name="folder"/> 是空字串。</exception>
    /// <exception cref="CryptographicException">金鑰存不進 <paramref name="secrets"/>，或存著的格式不對。</exception>
    public ContentStore(string folder, ISecretStore secrets, NotificationStore notifications, FileLog log)
        : this(folder, secrets, notifications, log, work => ThreadPool.QueueUserWorkItem(_ => work()))
    {
    }

    /// <summary>和另一個建構式一樣，但是背景刪除和啟動清理交給 <paramref name="runInBackground"/>。測試用來決定什麼時候做。</summary>
    internal ContentStore(string folder, ISecretStore secrets, NotificationStore notifications, FileLog log, Action<Action> runInBackground)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(runInBackground);

        _folder = folder;
        _key = SecretKey.GetOrCreate(secrets, NotificationStore.KeyName);
        _notifications = notifications;
        _log = log;
        _runInBackground = runInBackground;
    }

    /// <summary>接上的通知清單。</summary>
    public NotificationStore Notifications => _notifications;

    /// <summary>
    /// 先寫內文檔，再把通知加進清單。這個連線收過這個 Id 的話什麼都不做，內文檔也不寫，所以使用者永久刪除的那一則不會帶著內文回來。
    /// </summary>
    /// <param name="connectionId">哪一組連線收到的。</param>
    /// <param name="item">通知，<see cref="NotificationItem.Content"/> 要已經拿掉。</param>
    /// <param name="content">整理好的內文，沒有就是 null。</param>
    /// <returns>加進清單了就是 true，和 <see cref="NotificationStore.Add"/> 一樣。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null，<paramref name="content"/> 除外。</exception>
    /// <exception cref="ArgumentException"><see cref="NotificationStore.Add"/> 不收這一則。剛寫的內文檔已經刪掉。</exception>
    public bool Add(string connectionId, NotificationItem item, StoredContent? content)
    {
        ArgumentException.ThrowIfNullOrEmpty(connectionId);
        ArgumentNullException.ThrowIfNull(item);

        // Id 是 null 的交給 NotificationStore 說明為什麼不收
        if (item.Id is null) return _notifications.Add(connectionId, item);

        lock (_gate)
        {
            if (_notifications.HasReceived(connectionId, item.Id)) return false;

            var folder = FolderOf(connectionId);
            var wrote = folder is not null && TryWrite(folder, item.Id, content);
            bool added;
            try
            {
                added = _notifications.Add(connectionId, item);
            }
            catch
            {
                if (wrote) TryDelete(folder!, item.Id);
                throw;
            }

            if (!added && wrote) TryDelete(folder!, item.Id);
            return added;
        }
    }

    /// <summary>讀出一則的內文。任何執行緒都可以呼叫，會讀檔案，不要在畫面執行緒上做。</summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。</param>
    /// <returns>整理好的內文。沒有內文檔、讀不到、壞了或是比較新的格式，都是 null。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public StoredContent? Read(string connectionId, string itemId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        ArgumentNullException.ThrowIfNull(itemId);

        if (FolderOf(connectionId) is not { } folder) return null;
        try
        {
            return folder.Read(itemId) is { } bytes ? Parse(bytes) : null;
        }
        catch (CryptographicException)
        {
            // 金鑰換過，或檔案被改過、從別則改名過來
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, $"內文檔讀不到（{ex.GetType().Name}）");
            return null;
        }
    }

    /// <summary>
    /// 在背景刪掉這幾則的內文檔，一批最多 100 個。刪之前再看一次清單，已經又在清單裡的不刪，例如換帳號後剛好收到一樣的 Id。
    /// 刪不掉的不重試，寫一行 log，下次啟動的 <see cref="CleanUpLater"/> 再刪。
    /// </summary>
    /// <param name="items">清單裡不見的那幾則。</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public void DeleteLater(IEnumerable<(string ConnectionId, string ItemId)> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        lock (_queueGate)
        {
            foreach (var item in items) _toDelete.Enqueue(item);
            if (_isDeleting || _toDelete.Count == 0) return;
            _isDeleting = true;
        }

        _runInBackground(DeleteQueued);
    }

    /// <summary>
    /// 忘記一組連線：清單裡的通知和收過的 Id（<see cref="NotificationStore.ForgetConnection"/>），以及整個內文資料夾。寫完檔案、刪完才返回。
    /// </summary>
    /// <param name="connectionId">哪一組連線。</param>
    /// <exception cref="ArgumentNullException"><paramref name="connectionId"/> 是 null。</exception>
    public void ForgetConnection(string connectionId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);

        lock (_gate)
        {
            _notifications.ForgetConnection(connectionId);
            if (FolderOf(connectionId) is not { } folder) return;
            try
            {
                folder.DeleteAll();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Write(LogSource, $"內文資料夾刪不掉（{ex.GetType().Name}），下次啟動再刪");
            }
        }
    }

    /// <summary>
    /// 在背景對照清單，刪掉用不到的內文檔：清單裡沒有通知的連線整個資料夾刪掉，不是清單裡任何一則的檔案刪掉，寫到一半留下的暫存檔也刪掉。
    /// 啟動時呼叫一次。插件已經開始送通知也不會刪錯。
    /// </summary>
    public void CleanUpLater() => _runInBackground(CleanUp);

    private void CleanUp()
    {
        var failed = 0;
        lock (_gate)
        {
            if (!Directory.Exists(_folder)) return;

            var listed = _notifications.Items.GroupBy(i => i.ConnectionId).ToDictionary(c => c.Key, c => c.Select(i => i.Item.Id).ToList());
            try
            {
                foreach (var entry in new DirectoryInfo(_folder).EnumerateFileSystemInfos())
                {
                    try
                    {
                        if (entry is DirectoryInfo && listed.TryGetValue(entry.Name, out var ids) && FolderOf(entry.Name) is { } folder)
                            failed += folder.DeleteAllExcept(ids);
                        else if (entry is DirectoryInfo other)
                            other.Delete(recursive: true);
                        else
                            entry.Delete();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        failed++;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Write(LogSource, $"內文資料夾讀不到（{ex.GetType().Name}），下次啟動再清");
                return;
            }
        }

        if (failed > 0) _log.Write(LogSource, $"{failed} 個內文檔刪不掉，下次啟動再刪");
    }

    private void DeleteQueued()
    {
        while (true)
        {
            List<(string ConnectionId, string ItemId)> batch = [];
            lock (_queueGate)
            {
                while (batch.Count < DeleteBatch && _toDelete.TryDequeue(out var item)) batch.Add(item);
                if (batch.Count == 0)
                {
                    _isDeleting = false;
                    return;
                }
            }

            var failed = 0;
            lock (_gate)
            {
                var listed = _notifications.Items.Select(i => i.Key).ToHashSet();
                foreach (var (connectionId, itemId) in batch)
                {
                    if (listed.Contains((connectionId, itemId)) || FolderOf(connectionId) is not { } folder) continue;
                    if (!TryDelete(folder, itemId, log: false)) failed++;
                }
            }

            if (failed > 0) _log.Write(LogSource, $"{failed} 個內文檔刪不掉，下次啟動再刪");
        }
    }

    // 沒有內文也要刪舊檔：當機留下的孤兒檔還沒被啟動清理刪掉的話，會被當成這一則的內文
    private bool TryWrite(EncryptedFolder folder, string itemId, StoredContent? content)
    {
        try
        {
            if (content is null)
            {
                folder.Delete(itemId);
                return false;
            }

            folder.Write(itemId, Serialize(content));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write(LogSource, $"內文檔寫不進去（{ex.GetType().Name}）");
            return false;
        }
    }

    private bool TryDelete(EncryptedFolder folder, string itemId, bool log = true)
    {
        try
        {
            folder.Delete(itemId);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (log) _log.Write(LogSource, $"內文檔刪不掉（{ex.GetType().Name}），下次啟動再刪");
            return false;
        }
    }

    // 連線的 Id 會變成資料夾名稱，格式不對的不存內文
    private EncryptedFolder? FolderOf(string connectionId) =>
        IdFormat.IsValid(connectionId) ? new EncryptedFolder(Path.Combine(_folder, connectionId), $"content|{connectionId}", _key) : null;

    private static byte[] Serialize(StoredContent content) => JsonSerializer.SerializeToUtf8Bytes(
        new ContentFile(
            FormatVersion,
            content.Format == ContentFormat.Markdown ? MarkdownName : PlainName,
            content.Text,
            content.IsTruncated,
            content.AttachmentsTruncated,
            [.. content.Attachments.Select(a => new AttachmentFile(a.Name, a.Size) { Reference = a.Reference, Checksum = a.Checksum is { } c ? new ChecksumFile(c.Algorithm, c.Value) : null })])
        {
            Media = content.Media.Count == 0 ? null : [.. content.Media.Select(m => new MediaFile(m.Address, m.Reference, m.Name, m.Kind == ContentMediaKind.Video ? VideoName : ImageName))],
        },
        Options);

    private static StoredContent? Parse(byte[] bytes)
    {
        ContentFile? file;
        try
        {
            file = JsonSerializer.Deserialize<ContentFile>(bytes, Options);
        }
        catch (JsonException)
        {
            return null;
        }

        if (file is not { Version: FormatVersion } || file.Attachments.Contains(null!) || file.Media?.Contains(null!) == true) return null;

        ContentFormat? format = file.Format switch
        {
            PlainName => ContentFormat.PlainText,
            MarkdownName => ContentFormat.Markdown,
            _ => null,
        };
        return format is { } known
            ? new StoredContent(file.Text, known, [.. file.Attachments.Select(ToAttachment)], file.Truncated, file.AttachmentsTruncated)
            {
                // 以後的版本可能有別的種類，這一版不認得的維持連結
                Media = file.Media is null ? [] : [.. file.Media.Where(m => m.Kind is ImageName or VideoName)
                    .Select(m => new ContentMedia(m.Address, m.Reference, m.Name, m.Kind == VideoName ? ContentMediaKind.Video : ContentMediaKind.Image))],
            }
            : null;
    }

    private static ContentAttachment ToAttachment(AttachmentFile file) => new(file.Name, file.Size)
    {
        Reference = file.Reference, Checksum = file.Checksum is { } c ? new ContentChecksum(c.Algorithm, c.Value) : null,
    };

    // 內文檔解密後的 JSON。1.9.0 以前寫的沒有 media、ref 和 checksum。v 比 FormatVersion 大的當成沒有內文
    private sealed record ContentFile(
        [property: JsonPropertyName("v")] int Version,
        [property: JsonPropertyName("format")] string Format,
        [property: JsonPropertyName("text")] string Text,
        [property: JsonPropertyName("truncated")] bool Truncated,
        [property: JsonPropertyName("attachmentsTruncated")] bool AttachmentsTruncated,
        [property: JsonPropertyName("attachments")] List<AttachmentFile> Attachments)
    {
        [JsonPropertyName("media"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<MediaFile>? Media { get; init; }
    }

    private sealed record AttachmentFile(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("size")] long? Size)
    {
        [JsonPropertyName("ref"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Reference { get; init; }

        [JsonPropertyName("checksum"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ChecksumFile? Checksum { get; init; }
    }

    private sealed record ChecksumFile([property: JsonPropertyName("algorithm")] string Algorithm, [property: JsonPropertyName("value")] string Value);

    private sealed record MediaFile(
        [property: JsonPropertyName("address")] string Address,
        [property: JsonPropertyName("ref")] string Reference,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("kind")] string Kind);
}
