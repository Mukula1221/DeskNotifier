using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DeskKit.UI;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

// 勾選一則、全選，和選取列上每一顆按鈕
internal sealed partial class NotificationsView
{
    private void OnSelectClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: NotificationItemViewModel item } box || _list is null) return;

        _list.Select(item, box.IsChecked == true, _extend);

        // 清單還沒跟上時，按到的那一則可能已經不在清單上，沒有勾起來。勾選框要和實際的一樣
        box.SetCurrentValue(ToggleButton.IsCheckedProperty, item.IsSelected);

        // 用鍵盤勾最下面那一則，選取列會出現在上面
        if (_usedKeyboard) ScrollIntoRow(item);
    }

    // 勾選框旁邊的空白，和點勾選框一樣
    private void OnGutterTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: NotificationItemViewModel item }) _list?.Select(item, !item.IsSelected, _extend);
    }

    // 已經全選時是全部取消，其他時候是全選
    private void OnSelectAllClick(object? sender, RoutedEventArgs e)
    {
        if (_list is not { } list) return;

        if (list.AllSelected == true) list.ClearSelection();
        else list.SelectAll();
        ListSelectAll.SetCurrentValue(ToggleButton.IsCheckedProperty, list.AllSelected);
    }

    private void OnStarSelectedClick(object? sender, RoutedEventArgs e) => _list?.StarSelected();

    private void SnoozeSelected(DateTimeOffset at)
    {
        var method = Focusing.MethodOf(SnoozeSelectedButton);
        LeaveSelected(() => _list?.SnoozeSelected(at), method);
    }

    private async void CustomSnoozeSelected()
    {
        if (_list is not { } list || TopLevel.GetTopLevel(this) is not Window owner) return;

        var method = Focusing.MethodOf(SnoozeSelectedButton);
        var at = await new SnoozeDialog(list.CustomSnooze(), list.Appearance).ShowDialog<DateTimeOffset?>(owner);
        if (at is { } when) LeaveSelected(() => list.SnoozeSelected(when), method);
        else SnoozeSelectedButton.Focus(method);
    }

    private void OnMarkSelectedClick(object? sender, RoutedEventArgs e) => _list?.MarkSelectedReadOrUnread();

    private void OnDeleteSelectedClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button) LeaveSelected(() => _list?.DeleteSelected(), Focusing.MethodOf(button));
    }

    private void OnCancelSnoozeSelectedClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button) LeaveSelected(() => _list?.CancelSnoozeSelected(), Focusing.MethodOf(button));
    }

    private void OnRestoreSelectedClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button) LeaveSelected(() => _list?.RestoreSelected(), Focusing.MethodOf(button));
    }

    private async void OnDeleteSelectedForeverClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button) await DeleteSelectedForeverAsync(button, Focusing.MethodOf(button));
    }

    private void OnClearSelectionClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button) ClearSelectionFromBar(Focusing.MethodOf(button));
    }

    // 勾選的一起離開清單，選取列跟著收起來，焦點就不見了。移到補上來的那一則，用鍵盤的人才能接著按
    private void LeaveSelected(Action leave, NavigationMethod method)
    {
        // 選取列收起來的途中還按得到，連點兩下的第二下不算
        if (_list is not { HasSelection: true }) return;

        var next = NextAfterSelected();
        leave();

        // 清單要等通知中心通知之後才變，所以排在比較後面
        Dispatcher.UIThread.Post(() => FocusOn(next, method), DispatcherPriority.Background);
    }

    // back 是按「取消」之後焦點要回去的地方
    private async Task DeleteSelectedForeverAsync(Control back, NavigationMethod method)
    {
        if (_list is not { HasSelection: true } list || TopLevel.GetTopLevel(this) is not Window owner) return;

        NotificationItemViewModel? next = null;
        var deleted = await list.DeleteSelectedForeverAsync(async question =>
        {
            var yes = await new ConfirmDialog(question, list.Appearance).ShowDialog<bool>(owner);

            // 問的時候清單可能變了，所以關掉視窗之後才找下一則
            if (yes) next = NextAfterSelected();
            return yes;
        });

        if (deleted) Dispatcher.UIThread.Post(() => FocusOn(next, method), DispatcherPriority.Background);
        else if (back.IsEffectivelyVisible) back.Focus(method);
    }

    // 選取列跟著勾選一起收起來，焦點就不見了。移到原本勾的第一則
    private void ClearSelectionFromBar(NavigationMethod method)
    {
        if (_list is not { HasSelection: true } list) return;

        var first = list.Groups.SelectMany(g => g.Items).FirstOrDefault(i => i.IsSelected);
        list.ClearSelection();
        FocusOn(first, method);
    }

    // 勾選的一起離開清單後要給焦點的：最後一個勾選的後面第一則沒勾的，後面都勾了就往前找，都沒有是 null
    private NotificationItemViewModel? NextAfterSelected()
    {
        if (_list is null) return null;

        var items = _list.Groups.SelectMany(g => g.Items).ToList();
        var last = items.FindLastIndex(i => i.IsSelected);
        if (last < 0) return null;
        return items.Skip(last + 1).FirstOrDefault(i => !i.IsSelected) ?? items.Take(last).LastOrDefault(i => !i.IsSelected);
    }
}
