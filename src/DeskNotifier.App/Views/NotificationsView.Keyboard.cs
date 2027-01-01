using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

// 鍵盤：清單的快速鍵、Ctrl+Z、Ctrl+F，和 Tab 在清單裡照看到的順序走
internal sealed partial class NotificationsView
{
    // 方向鍵、Home、End 本來就不會移動焦點，但是 ItemsControl 會一列一列往下找能給焦點的列
    // 只建看得到的列之後，每找一列就建一列，兩千則要好幾百 ms，所以在清單裡直接攔掉。PageUp、PageDown 照舊交給 ScrollViewer 捲一頁
    private void OnArrowKeyDown(object? sender, KeyEventArgs e)
    {
        if (_list is { IsReading: true }) return;
        if (e.Key is Key.Up or Key.Down or Key.Home or Key.End && ItemOf(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement()) is not null)
            e.Handled = true;
    }

    // 清單、「全選」和選取列上的快速鍵：Ctrl+A 全選，Esc 取消勾選，Delete 處理勾選的，沒有勾選就處理焦點那一則
    // 回收桶裡的 Delete 是永久刪除，和按鈕一樣要先問
    private async void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_list is not { IsReading: false } list) return;

        var fromBar = ReferenceEquals(sender, SelectionBar);
        if (e.Key == Key.A && e.KeyModifiers == Shortcuts.Command)
        {
            e.Handled = true;
            list.SelectAll();

            // 選取列出現時可能會蓋到焦點那一則
            if (ItemOf(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement()) is { } at) ScrollIntoRow(at);
        }
        else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && list.HasSelection)
        {
            e.Handled = true;
            if (fromBar) ClearSelectionFromBar(NavigationMethod.Tab);
            else list.ClearSelection();
        }
        else if (Shortcuts.IsDelete(e.Key) && e.KeyModifiers == KeyModifiers.None
                 && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control focused)
        {
            e.Handled = true;
            if (list.HasSelection)
            {
                if (list.IsTrash) await DeleteSelectedForeverAsync(focused, NavigationMethod.Tab);
                else LeaveSelected(list.DeleteSelected, NavigationMethod.Tab);
            }
            else if (!fromBar && ItemOf(focused) is { } item)
            {
                if (list.IsTrash) await DeleteForeverAsync(item, focused, NavigationMethod.Tab);
                else
                {
                    var next = NextAfter(item);
                    item.DeleteCommand.Execute(null);
                    Dispatcher.UIThread.Post(() => FocusOn(next, NavigationMethod.Tab), DispatcherPriority.Background);
                }
            }
        }
    }

    // 清單一長，用 Tab 走到清單下面的「復原」要按上百下，5 秒內走不到，所以訊息列開著時 Ctrl+Z 等於按「復原」
    // 焦點在左側選單時也要能用，所以掛在整個視窗上
    private void OnUndoKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Z || e.KeyModifiers != Shortcuts.Command || !UndoBar.IsOpen || !IsEffectivelyVisible
            || _undoable is not (var undo, var back)) return;

        // 搜尋框自己的 Ctrl+Z 是復原打的字
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        if (focused?.FindAncestorOfType<TextBox>(includeSelf: true) is not null) return;

        UndoBar.Close();
        Undo(undo, back, NavigationMethod.Tab);
        e.Handled = true;
    }

    // 焦點在左側選單時也要能用，所以和 Ctrl+Z 一樣掛在整個視窗上。閱讀畫面開著或有勾選時搜尋框不能用，不做事
    private void OnFindKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.F || e.KeyModifiers != Shortcuts.Command || !Search.IsEffectivelyVisible || !Search.IsEffectivelyEnabled) return;

        Search.Focus(NavigationMethod.Tab);
        Search.SelectAll();
        e.Handled = true;
    }

    // 焦點在哪裡都能用。正在看一則時也可以，新的會出現在後面的清單
    private void OnRefreshKeyDown(object? sender, KeyEventArgs e)
    {
        if (!Shortcuts.IsRefresh(e) || _list is null || !IsEffectivelyVisible) return;
        _list.RefreshCommand.Execute(null);
        e.Handled = true;
    }

    // 清單只建看得到的列，新建和重複使用的列不一定照順序排在畫面物件裡，Avalonia 的 Tab 卻照畫面物件的順序走
    // 所以清單裡的 Tab 自己照清單的順序找
    private void OnTabKeyDown(object? sender, KeyEventArgs e)
    {
        // 閱讀畫面開著時清單藏起來了，Tab 照 Avalonia 原本的順序走，內文的連結自己處理 Tab
        if (e.Key != Key.Tab || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift) || _list is null or { IsReading: true }) return;
        var focusManager = TopLevel.GetTopLevel(this)?.FocusManager;
        if (focusManager?.GetFocusedElement() is not { } focused) return;

        var back = e.KeyModifiers == KeyModifiers.Shift;
        IInputElement? target;
        if (ItemOf(focused) is { } item)
        {
            // 焦點那一列捲到畫面外時是靠 TabOnceActiveElement 留著的，在同一列裡換按鈕會改掉它，那一列就被拿去重複使用，所以先捲回來
            List<IInputElement> stops = ScrollIntoRow(item) is { } row ? TabStops(row) : [];
            var at = stops.IndexOf(focused) + (back ? -1 : 1);
            target = at >= 0 && at < stops.Count ? stops[at] : NextRow(item, back) ?? OutOfList(focusManager, back);
        }
        else
        {
            // Avalonia 12.2.1 的 FindNextElement 在 TabNavigation 是 Once 的容器裡往回找，會找到同一個容器的最後一個，真的按 Shift+Tab 卻會離開容器。
            // 改從容器外面往回找才一樣，例如從左側選單按 Shift+Tab 會繞到清單最後
            var options = new FindNextElementOptions { FocusedElement = back ? OutsideTabOnce(focused) : focused };
            var usual = focusManager.FindNextElement(back ? NavigationDirection.Previous : NavigationDirection.Next, options) as Visual;
            if (usual is null || !List.IsVisualAncestorOf(usual)) return;
            target = EndOfList(last: back);
        }

        if (target is null) return;
        target.Focus(NavigationMethod.Tab, e.KeyModifiers);
        e.Handled = true;
    }

    private static IInputElement OutsideTabOnce(IInputElement focused) =>
        (focused as Visual)?.GetVisualAncestors().FirstOrDefault(v => v is InputElement e && KeyboardNavigation.GetTabNavigation(e) == KeyboardNavigationMode.Once)
            ?.GetVisualParent() as IInputElement ?? focused;

    // 清單捲動時，VirtualizingStackPanel 會留住 TabOnceActiveElement 那一列，不拿去重複使用，焦點才不會跟著不見
    // ItemsControl 自己記的是有焦點的按鈕，不是整列，所以改成記整列
    private void OnListGotFocus(object? sender, FocusChangedEventArgs e)
    {
        // 用滑鼠點過的那一則，滑鼠移開後要看得到時間和圖示。只有用鍵盤走到的才一直顯示勾選框和按鈕
        List.Classes.Set("keyboard", e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional);

        if (ItemOf(e.Source) is { } item && List.ContainerFromItem(item) is { } row)
            KeyboardNavigation.SetTabOnceActiveElement(List, row);
    }

    private static List<IInputElement> TabStops(Control row) =>
        [.. row.GetVisualDescendants().OfType<InputElement>().Where(i => i.Focusable && i.IsTabStop && i.IsEffectivelyVisible && i.IsEffectivelyEnabled)];

    // 往下走是下一則的第一個按鈕，往上走是上一則的最後一個按鈕
    private IInputElement? NextRow(NotificationItemViewModel from, bool back)
    {
        var at = _list?.Rows.IndexOf(from) ?? -1;
        if (_list is null || at < 0) return null;

        var step = back ? -1 : 1;
        for (var i = at + step; i >= 0 && i < _list.Rows.Count; i += step)
        {
            if (_list.Rows[i] is NotificationItemViewModel item) return EdgeOf(item, last: back);
        }

        return null;
    }

    // 從上面進清單是第一則，從下面進清單是最後一則，和全部建出來時一樣
    private IInputElement? EndOfList(bool last)
    {
        if (_list is null) return null;

        var rows = _list.Rows;
        var item = last ? rows.LastOrDefault(r => r is NotificationItemViewModel) : rows.FirstOrDefault(r => r is NotificationItemViewModel);
        return item is NotificationItemViewModel shown ? EdgeOf(shown, last) : null;
    }

    // Avalonia 從一列的第一個按鈕往前找會繞回同一列的最後一個按鈕，從清單本身往前找也會找進清單裡，所以往前從包住清單的 ScrollViewer 找
    // 往後從清單裡畫面物件順序的最後一個按鈕找，找到的就是清單外面的下一個
    private IInputElement? OutOfList(IFocusManager focusManager, bool back)
    {
        IInputElement? from = back ? List.FindAncestorOfType<ScrollViewer>() : FocusManager.FindLastFocusableElement(List);
        var direction = back ? NavigationDirection.Previous : NavigationDirection.Next;
        var found = from is null ? null : focusManager.FindNextElement(direction, new FindNextElementOptions { FocusedElement = from });
        return found is Visual visual && List.IsVisualAncestorOf(visual) ? null : found;
    }

    private IInputElement? EdgeOf(NotificationItemViewModel item, bool last) =>
        ScrollIntoRow(item) is { } row && TabStops(row) is { Count: > 0 } stops ? last ? stops[^1] : stops[0] : null;

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || DataContext is not NotificationsViewModel list) return;
        list.ClearSearch();
        e.Handled = true;
    }
}
