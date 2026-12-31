using DeskKit.Core.Text;
using DeskKit.UI;
using DeskNotifier.Core.Notifications;

namespace DeskNotifier.App.ViewModels;

// 一則的操作：清單的每一列和閱讀畫面上的按鈕
public sealed partial class NotificationsViewModel
{
    // 清單點一則：標成已讀，打開閱讀畫面。「打開網頁」在閱讀畫面上
    // 等稍後提醒的不標，標了就等於取消提醒
    internal void Open(NotificationItemViewModel item) => Open(item, step: 0);

    /// <summary>清單上緊鄰的那一則，照畫面上由上到下的順序。沒有，或正在看的那一則已經不在清單上的話是 null。</summary>
    /// <param name="reading">正在看的那一則。</param>
    /// <param name="step">1 是下面那一則，-1 是上面那一則。</param>
    internal NotificationItemViewModel? NeighborOf(ReadingViewModel reading, int step)
    {
        var shown = ShownItems();
        var at = shown.FindIndex(i => i.ConnectionId == reading.ConnectionId && i.ItemId == reading.ItemId);
        return at < 0 ? null : shown.ElementAtOrDefault(at + step);
    }

    /// <summary>「上一則」「下一則」：換成緊鄰的那一則，和從清單點開一樣標成已讀。</summary>
    internal void OpenNeighbor(ReadingViewModel reading, int step)
    {
        if (NeighborOf(reading, step) is { } item) Open(item, step);
    }

    private void Open(NotificationItemViewModel item, int step)
    {
        Keep(item.ConnectionId, item.ItemId);
        if (!item.IsSnoozed) _center.MarkRead(item.ConnectionId, item.ItemId);
        OpenReading(item.ConnectionId, item.ItemId, item, step);
    }

    // 「打開網頁」就算處理過了：標成已讀，等稍後提醒的一起取消提醒
    internal void OpenInBrowser(NotificationItemViewModel item)
    {
        Keep(item.ConnectionId, item.ItemId);
        _center.Open(item.ConnectionId, item.ItemId);
    }

    internal void KeepShown(string connectionId, string itemId) => Keep(connectionId, itemId);

    internal void DeleteReading(ReadingViewModel reading)
    {
        var stored = FindNotInTrash(reading);
        if (stored is null || !_center.MoveToTrash(reading.ConnectionId, reading.ItemId)) return;
        MovedToTrash?.Invoke([CloseReading(reading, stored)]);
    }

    internal IReadOnlyList<SnoozeChoice> SnoozeChoices()
    {
        var rules = _settings.Current.ToastRules;
        return SnoozeTimes.Choices(_time.GetLocalNow(), rules.WorkStartHour, rules.WorkEndHour);
    }

    internal CustomSnoozeViewModel CustomSnooze() => new(_time, _settings.Current.ToastRules.WorkStartHour);

    internal void SnoozeReading(ReadingViewModel reading, DateTimeOffset at)
    {
        var stored = FindNotInTrash(reading);
        if (stored is null) return;

        // 「復原」要回到原本的提醒時間，所以先記下來
        _snoozedBefore[stored.Key] = stored.RemindAt;
        _center.Snooze([stored], at);
        Snoozed?.Invoke([CloseReading(reading, stored)], at);
    }

    /// <summary>右鍵選單的「稍後提醒」：移到稍後提醒，和勾選列的一樣可以復原。清單還沒跟上、已經不在的不做事。</summary>
    internal void Snooze(NotificationItemViewModel item, DateTimeOffset at)
    {
        if (FindNotInTrash(item.ConnectionId, item.ItemId) is not { } stored) return;

        _snoozedBefore[stored.Key] = stored.RemindAt;
        _center.Snooze([stored], at);
        Snoozed?.Invoke([item], at);
    }

    // 正在看的那一則處理完，回到清單。回傳「復原」要用的那一列
    private NotificationItemViewModel CloseReading(ReadingViewModel reading, StoredItem stored)
    {
        // 「復原」只看連線和 Id。那一則不在目前的清單上時（例如從系統通知打開），也要能復原
        var item = FindShown(reading.ConnectionId, reading.ItemId) ?? reading.OpenedFrom ?? new NotificationItemViewModel(stored, LookOf(null), this, _time.GetLocalNow());
        CloseReading();
        return item;
    }

    // 收件夾和稍後提醒裡的那一則
    private StoredItem? FindNotInTrash(ReadingViewModel reading) => FindNotInTrash(reading.ConnectionId, reading.ItemId);

    private StoredItem? FindNotInTrash(string connectionId, string itemId) =>
        _center.Inbox.Concat(_center.Snoozed).FirstOrDefault(i => i.ConnectionId == connectionId && i.Item.Id == itemId);

    /// <summary>清單和閱讀畫面的星號按鈕。在回收桶的不改。</summary>
    internal void SetStarred(string connectionId, string itemId, bool starred)
    {
        // 在「已加星號」移除的先留在清單上，離開再回來才不見，清單才不會在滑鼠底下少一則
        if (_place.Kind == ListKind.Starred) _kept.Add((connectionId, itemId));
        if (FindNotInTrash(connectionId, itemId) is { } stored) _center.SetStarred([stored], starred);
    }

    internal void ToggleStar(NotificationItemViewModel item) => SetStarred(item.ConnectionId, item.ItemId, !item.IsStarred);

    internal void CancelSnoozeReading(ReadingViewModel reading)
    {
        if (_center.Snoozed.FirstOrDefault(i => i.ConnectionId == reading.ConnectionId && i.Item.Id == reading.ItemId) is { } stored)
            _center.CancelSnooze([stored]);
        if (ReferenceEquals(Reading, reading)) CloseReading();
    }

    internal async Task<bool> DeleteReadingForeverAsync(ReadingViewModel reading, Func<ConfirmViewModel, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);

        if (!await AskAsync(confirm, new ConfirmViewModel("要永久刪除這則通知嗎？", "刪除後找不回來。", "刪除"))) return false;
        _center.Delete(reading.ConnectionId, reading.ItemId);
        if (ReferenceEquals(Reading, reading)) CloseReading();
        return true;
    }

    internal async Task<bool> OpenLinkAsync(RichLink link, Func<ConfirmViewModel, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(confirm);

        if (LinkCheck.Check(link.Text, link.Target) is not { } decision) return false;
        if (decision.NeedsConfirmation && !await AskAsync(confirm, new ConfirmViewModel(decision.Title!, decision.Details!, "打開"))) return false;

        _openLink(decision.Target);
        return true;
    }

    private void OpenReading(string connectionId, string itemId, NotificationItemViewModel? shown, int step = 0)
    {
        if (FindStored(connectionId, itemId) is not { } stored) return;

        var plugin = _plugins.Plugins.FirstOrDefault(p => p.ConnectionId == connectionId);
        var look = shown?.Look ?? LookOf(plugin);
        var reading = new ReadingViewModel(stored, shown, look, _center, this, step);
        reading.Update(stored, plugin?.DisplayName ?? connectionId, _time.GetLocalNow());
        Reading = reading;
        reading.Load(() => ReferenceEquals(Reading, reading));
    }

    private StoredItem? FindStored(string connectionId, string itemId) =>
        _center.Inbox.Concat(_center.Snoozed).Concat(_center.Trash).FirstOrDefault(i => i.ConnectionId == connectionId && i.Item.Id == itemId);

    private NotificationItemViewModel? FindShown(string connectionId, string itemId) =>
        Groups.SelectMany(g => g.Items).FirstOrDefault(i => i.ConnectionId == connectionId && i.ItemId == itemId);

    internal void ToggleRead(NotificationItemViewModel item)
    {
        Keep(item.ConnectionId, item.ItemId);
        if (item.IsRead) _center.MarkUnread(item.ConnectionId, item.ItemId);
        else _center.MarkRead(item.ConnectionId, item.ItemId);
    }

    internal void Delete(NotificationItemViewModel item)
    {
        // 清單還沒跟上時，那一則可能已經在來源被刪掉，沒有移動就不能說「已移到回收桶」
        if (_center.MoveToTrash(item.ConnectionId, item.ItemId)) MovedToTrash?.Invoke([item]);
    }

    internal void Restore(NotificationItemViewModel item) => _center.Restore(item.ConnectionId, item.ItemId);

    internal void CancelSnooze(NotificationItemViewModel item)
    {
        if (_shown.FirstOrDefault(i => i.ConnectionId == item.ConnectionId && i.Item.Id == item.ItemId) is { } stored) _center.CancelSnooze([stored]);
    }
}
