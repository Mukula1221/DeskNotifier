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

// 存檔和讀檔：背景寫檔、存檔失敗的通知、讀舊格式的檔案、檔案的格式
public sealed partial class NotificationStore
{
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
