using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Notifications;

public sealed partial class NotificationCenter
{
    /// <summary>
    /// 使用者在這裡標成已讀。沒跳的不跳，跳過的收回，通知留在原本的地方。真的變成已讀的話觸發 <see cref="ReadChangedHere"/>。
    /// 還在等 <see cref="NotificationItem.HoldFor"/> 的使用者沒看過，直接永久刪除。沒有這一則就不做任何事。
    /// </summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public void MarkRead(string connectionId, string itemId) => ChangeRead([(connectionId, itemId)], true, () => _store.MarkRead(connectionId, itemId));

    /// <summary>
    /// 插件說使用者在別的地方讀過了。規則和 <see cref="MarkRead(string, string)"/> 一樣，只是不觸發 <see cref="ReadChangedHere"/>，
    /// 不然又會送回去給插件。
    /// </summary>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    internal void MarkReadElsewhere(string connectionId, string itemId) => ChangeList(() => _store.MarkRead(connectionId, itemId));

    /// <summary>使用者按了「全部標成已讀」。只動傳進來的，按下去的瞬間剛到的要留著。只寫一次檔案。</summary>
    /// <param name="items">畫面上看得到的，就是畫面上次讀到的 <see cref="Inbox"/>。</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public void MarkAllRead(IReadOnlyCollection<StoredItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        ChangeRead(KeysOf(items), true, () => _store.MarkRead(items));
    }

    /// <summary>標成未讀。不會再跳系統通知。只對收件夾有效，沒有這一則就不做任何事。</summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public void MarkUnread(string connectionId, string itemId) => ChangeRead([(connectionId, itemId)], false, () => _store.MarkUnread(connectionId, itemId));

    /// <summary>「通知」畫面勾了幾則之後按「標成未讀」。規則和一則的一樣，只寫一次檔案。</summary>
    /// <param name="items">勾的那幾則。</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public void MarkUnread(IReadOnlyCollection<StoredItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        ChangeRead(KeysOf(items), false, () => _store.MarkUnread(items));
    }

    private static List<(string ConnectionId, string ItemId)> KeysOf(IReadOnlyCollection<StoredItem> items) => [.. items.Select(i => i.Key)];

    private void ChangeRead(IReadOnlyCollection<(string ConnectionId, string ItemId)> keys, bool isRead, Action change, Action? decide = null) =>
        ChangeAndTell(keys, i => i.IsRead == isRead, change, (connection, ids) =>
        {
            IReadOnlyList<ReadChange> changes = [.. ids.Select(id => new ReadChange(id, isRead))];
            Raise(ReadChangedHere, handler => handler(connection, changes));
        }, decide);

    private void ChangeTrash(IReadOnlyCollection<(string ConnectionId, string ItemId)> keys, bool isTrashed, Action change) =>
        ChangeAndTell(keys, i => i.TrashedAt is not null == isTrashed, change, (connection, ids) =>
        {
            IReadOnlyList<TrashChange> changes = [.. ids.Select(id => new TrashChange(id, isTrashed))];
            Raise(TrashChangedHere, handler => handler(connection, changes));
        });

    // 改之前記下狀態不一樣的，改完在鎖裡比對，現在真的是新狀態的才算。比「store 說有沒有變」準：一次改好幾則時只知道有沒有任何一則變了
    private void ChangeAndTell(
        IReadOnlyCollection<(string ConnectionId, string ItemId)> keys, Func<StoredItem, bool> isDone, Action change, Action<string, IEnumerable<string>> tell, Action? decide = null)
    {
        var wanted = keys.ToHashSet();
        var before = _store.Items.Where(i => wanted.Contains(i.Key) && !isDone(i)).Select(i => i.Key).ToList();
        ChangeList(change, () =>
        {
            decide?.Invoke();
            if (before.Count == 0) return;

            var now = _store.Items.Where(isDone).Select(i => i.Key).ToHashSet();
            foreach (var connection in before.Where(now.Contains).GroupBy(k => k.ConnectionId)) tell(connection.Key, connection.Select(k => k.ItemId));
        });
    }

    /// <summary>從收件夾移進回收桶，跳過的系統通知收回。真的移了的話觸發 <see cref="TrashChangedHere"/>。沒有這一則就不做任何事。</summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。</param>
    /// <returns>真的移進回收桶就是 true。找不到，或已經在回收桶，就是 false。</returns>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public bool MoveToTrash(string connectionId, string itemId)
    {
        var moved = false;
        ChangeTrash([(connectionId, itemId)], true, () => moved = _store.MoveToTrash(connectionId, itemId));
        return moved;
    }

    /// <summary>從回收桶移回收件夾，不會再跳系統通知。真的移了的話觸發 <see cref="TrashChangedHere"/>。沒有這一則就不做任何事。</summary>
    /// <param name="connectionId">哪一組連線的。</param>
    /// <param name="itemId"><see cref="NotificationItem.Id"/>。</param>
    /// <exception cref="ArgumentNullException">任何參數是 null。</exception>
    public void Restore(string connectionId, string itemId) => ChangeTrash([(connectionId, itemId)], false, () => _store.Restore(connectionId, itemId));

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
        ChangeTrash(KeysOf(items), true, () => moved = _store.MoveToTrash(items));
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
        ChangeTrash(KeysOf(items), false, () => count = _store.Restore(items));
        return count;
    }

    /// <summary>
    /// 稍後提醒：到 <paramref name="until"/> 之前從 <see cref="Inbox"/> 移到 <see cref="Snoozed"/>，跳過的系統通知收回。
    /// 時間到了變回未讀，回到收件夾再跳一次。只對收件夾裡的有效，已經在等的只改時間。
    /// </summary>
    /// <param name="items">要設定的。只看 <see cref="StoredItem.ConnectionId"/> 和 <see cref="NotificationItem.Id"/>。</param>
    /// <param name="until">提醒的時間。</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public void Snooze(IReadOnlyCollection<StoredItem> items, DateTimeOffset until)
    {
        ArgumentNullException.ThrowIfNull(items);

        ChangeList(() => _store.Snooze(items, until));
    }

    /// <summary>取消稍後提醒，回到收件夾，已讀狀態照設定提醒之前的，不會再跳系統通知。沒在等的略過。</summary>
    /// <param name="items">要取消的。只看 <see cref="StoredItem.ConnectionId"/> 和 <see cref="NotificationItem.Id"/>。</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public void CancelSnooze(IReadOnlyCollection<StoredItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        ChangeList(() => _store.CancelSnooze(items));
    }

    /// <summary>加星號或移除星號。有星號的不會自動移進回收桶，移除時收件夾的 30 天重新算。在回收桶的略過。</summary>
    /// <param name="items">要改的。只看 <see cref="StoredItem.ConnectionId"/> 和 <see cref="NotificationItem.Id"/>。</param>
    /// <param name="starred">true 是加星號，false 是移除星號。</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> 是 null。</exception>
    public void SetStarred(IReadOnlyCollection<StoredItem> items, bool starred)
    {
        ArgumentNullException.ThrowIfNull(items);

        ChangeList(() => _store.SetStarred(items, starred));
    }

    /// <summary>
    /// 開始處理稍後提醒：已經到時間的馬上提醒，之後時間到就提醒。在這之前到時間的不會提醒，
    /// 所以要等 <see cref="HideContent"/> 這些設定好再呼叫，不然啟動時跳的提醒用的是預設的設定。
    /// 可以重複呼叫，例如電腦醒來時，到時間的會馬上提醒。<see cref="Dispose"/> 之後不做任何事。
    /// </summary>
    public void StartReminders()
    {
        if (_isDisposed) return;

        lock (_gate) _remindersStarted = true;
        CheckReminders(null);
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
}
