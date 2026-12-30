using DeskKit.UI;
using DeskNotifier.Core.Notifications;

namespace DeskNotifier.App.ViewModels;

// 勾選列：勾選、全選，對勾的那幾則一起標已讀、加星號、稍後提醒、刪除、還原
public sealed partial class NotificationsViewModel
{
    /// <summary>選取列上的「已選 3 則」。取消勾選之後照舊，選取列還在收起來，不能先變成「已選 0 則」。下面三個也是。</summary>
    public string SelectionText { get; private set; } = "";

    /// <summary>收件夾選取列上的按鈕：勾的裡面有未讀的是「標成已讀」，全是已讀是「標成未讀」。</summary>
    public string MarkSelectedText => MarksSelectedUnread ? "標成未讀" : "標成已讀";

    /// <summary><see cref="MarkSelectedText"/> 是「標成未讀」。</summary>
    public bool MarksSelectedUnread { get; private set; }

    /// <summary>選取列的「加星號」或「移除星號」：勾的有一則沒有星號就是「加星號」。</summary>
    public string StarSelectedText { get; private set; } = "加星號";

    /// <summary>「全選」勾選框：清單上看得到的全部勾了是 true，一則都沒勾是 false，勾了一部分是 null。</summary>
    public bool? AllSelected => _selected.Count == 0 ? false : _selected.Count == _shown.Count ? true : null;

    /// <summary>勾選或取消一則。清單上看不到的不理。</summary>
    /// <param name="item">那一則。</param>
    /// <param name="selected">要勾起還是取消。</param>
    /// <param name="extend">Shift + 點：從上一次點的那一則到這一則，整段都照 <paramref name="selected"/>。</param>
    /// <exception cref="ArgumentNullException"><paramref name="item"/> 是 null。</exception>
    public void Select(NotificationItemViewModel item, bool selected, bool extend)
    {
        ArgumentNullException.ThrowIfNull(item);

        var items = ShownItems();
        var at = items.IndexOf(item);
        if (at < 0) return;

        var from = extend && _anchor is { } anchor ? items.FindIndex(i => (i.ConnectionId, i.ItemId) == anchor) : -1;
        if (from < 0) from = at;
        for (var i = Math.Min(from, at); i <= Math.Max(from, at); i++)
        {
            if (selected) _selected.Add(KeyOf(items[i]));
            else _selected.Remove(KeyOf(items[i]));
        }

        _anchor = KeyOf(item);
        ShowSelection();
    }

    /// <summary>勾起清單上看得到的每一則，搜尋和「未讀」「已讀」篩過之後的。</summary>
    public void SelectAll()
    {
        foreach (var item in _shown) _selected.Add(item.Key);
        ShowSelection();
    }

    /// <summary>全部取消勾選。</summary>
    public void ClearSelection()
    {
        _selected.Clear();
        _anchor = null;
        ShowSelection();
    }

    /// <summary>
    /// 收件夾的「刪除」：勾選的一次移到回收桶，只寫一次檔案，然後清掉勾選。真的移進去的交給 <see cref="MovedToTrash"/>。
    /// 按下去的當下勾著的才算，之後清單再變也不會多刪。
    /// </summary>
    public void DeleteSelected()
    {
        if (IsTrash) return;

        var chosen = SelectedItems();
        var stored = SelectedStored();
        ClearSelection();
        if (stored.Count == 0) return;

        // 清單還沒跟上時，有的可能已經在來源被刪掉，只說真的移進去的
        var moved = _center.MoveToTrash(stored).Select(i => i.Key).ToHashSet();
        List<NotificationItemViewModel> items = [.. chosen.Where(i => moved.Contains(KeyOf(i)))];
        if (items.Count > 0) MovedToTrash?.Invoke(items);
    }

    /// <summary>
    /// 收件夾選取列的「標成已讀」或「標成未讀」，看 <see cref="MarkSelectedText"/>。只寫一次檔案，勾選留著，方便接著刪除。
    /// 選了「未讀」或「已讀」時，按下去的那幾則先留在清單上，和一則一則按的一樣。
    /// </summary>
    public void MarkSelectedReadOrUnread()
    {
        var stored = SelectedStored();
        if (!IsInbox || stored.Count == 0) return;

        foreach (var item in stored) Keep(item.ConnectionId, item.Item.Id);
        if (stored.Any(i => !i.IsRead)) _center.MarkAllRead(stored);
        else _center.MarkUnread(stored);
    }

    /// <summary>
    /// 選取列的「加星號」或「移除星號」，看 <see cref="StarSelectedText"/>。只寫一次檔案，勾選留著。
    /// 在「已加星號」移除的那幾則先留在清單上，離開再回來才不見，和一則一則按的一樣。
    /// </summary>
    public void StarSelected()
    {
        var stored = SelectedStored();
        if (IsTrash || stored.Count == 0) return;

        if (_place.Kind == ListKind.Starred) foreach (var item in stored) _kept.Add(item.Key);
        _center.SetStarred(stored, stored.Any(i => !i.IsStarred));
    }

    /// <summary>收件夾選取列的「稍後提醒」：勾選的一次移到稍後提醒，只寫一次檔案，然後清掉勾選。移走的那幾則交給 <see cref="Snoozed"/>。</summary>
    /// <param name="at">提醒的時間。</param>
    public void SnoozeSelected(DateTimeOffset at)
    {
        if (!IsInbox) return;

        var chosen = SelectedItems();
        var stored = SelectedStored();
        ClearSelection();
        if (stored.Count == 0) return;

        foreach (var item in stored) _snoozedBefore[item.Key] = item.RemindAt;
        _center.Snooze(stored, at);
        Snoozed?.Invoke(chosen, at);
    }

    /// <summary>稍後提醒的「取消提醒」：勾選的一次回到收件夾，已讀或未讀照設定提醒之前的，然後清掉勾選。</summary>
    public void CancelSnoozeSelected()
    {
        if (!IsSnoozed) return;

        var stored = SelectedStored();
        ClearSelection();
        if (stored.Count > 0) _center.CancelSnooze(stored);
    }

    /// <summary>回收桶的「移回收件夾」：勾選的一次移回，已讀或未讀不變，然後清掉勾選。</summary>
    public void RestoreSelected()
    {
        if (!IsTrash) return;

        var stored = SelectedStored();
        ClearSelection();
        if (stored.Count > 0) _center.Restore(stored);
    }

    /// <summary>
    /// 回收桶的「永久刪除」：用 <paramref name="confirm"/> 問過，按了「刪除」才永久刪除問的時候勾著、而且還在回收桶的那幾則。
    /// 按「取消」的話勾選留著。確認視窗已經開著的話什麼都不做。
    /// </summary>
    /// <param name="confirm">顯示確認視窗，使用者按「刪除」時回傳 true。</param>
    /// <returns>真的刪了。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="confirm"/> 是 null。</exception>
    public async Task<bool> DeleteSelectedForeverAsync(Func<ConfirmViewModel, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);

        var asked = SelectedStored();
        if (!IsTrash || asked.Count == 0) return false;
        if (!await AskAsync(confirm, new ConfirmViewModel($"要永久刪除選取的 {asked.Count} 則通知嗎？", "刪除後找不回來。", "刪除"))) return false;

        _center.EmptyTrash(asked);
        ClearSelection();
        return true;
    }

    private List<NotificationItemViewModel> SelectedItems() => [.. ShownItems().Where(i => _selected.Contains(KeyOf(i)))];

    private List<StoredItem> SelectedStored() => [.. _shown.Where(i => _selected.Contains(i.Key))];

    private void ShowSelection()
    {
        foreach (var item in Groups.SelectMany(g => g.Items)) item.IsSelected = _selected.Contains(KeyOf(item));
        if (HasSelection)
        {
            var stored = SelectedStored();
            SelectionText = $"已選 {_selected.Count} 則";
            MarksSelectedUnread = stored.All(i => i.IsRead);
            StarSelectedText = stored.Any(i => !i.IsStarred) ? "加星號" : "移除星號";
        }

        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(AllSelected));
        OnPropertyChanged(nameof(MarkSelectedText));
        OnPropertyChanged(nameof(MarksSelectedUnread));
        OnPropertyChanged(nameof(StarSelectedText));
    }
}
