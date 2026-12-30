using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

// 在一則通知上按右鍵、選單鍵或 Shift+F10 的選單。能做的事和那一則右邊的按鈕、勾選列一樣
internal sealed partial class NotificationsView
{
    // 整個清單共用一份。選單第一次打開之後再加的項目不會出現，所以先把每一項都放好，打開時只換文字和顯示與否
    private readonly MenuFlyout _menu = new();
    private MenuItem _menuOpenWeb = null!;
    private MenuItem _menuStar = null!;
    private MenuItem _menuRead = null!;
    private MenuItem _menuSnooze = null!;
    private MenuItem _menuCancelSnooze = null!;
    private MenuItem _menuRestore = null!;
    private MenuItem _menuDelete = null!;
    private MenuItem _menuDeleteForever = null!;
    private Action _showSnoozeChoices = () => { };

    private MenuTarget? _menuTarget;

    // 選單開著的那一列。滑鼠移到選單上之後還是淡灰底，才看得出選單是哪一則的
    private Control? _menuRow;

    // 最後一次是用什麼按的：滑鼠、手指或筆
    private IPointer? _pressedBy;

    /// <summary>選單要處理的東西。</summary>
    /// <param name="Item">按右鍵的那一則。</param>
    /// <param name="IsSelection">那一則是勾選的，而且勾了不只一則，要對勾選的全部做。</param>
    /// <param name="Back">「永久刪除」或「自訂…」按取消之後焦點要回去的地方。</param>
    /// <param name="Method">用鍵盤還是滑鼠打開的，決定做完之後畫不畫焦點外框。</param>
    private sealed record MenuTarget(NotificationItemViewModel Item, bool IsSelection, Control Back, NavigationMethod Method);

    private void BuildMenu()
    {
        _menuOpenWeb = Add("打開網頁", "OpenIcon", OpenWeb);
        _menuStar = Add("", "StarIcon", t =>
        {
            if (t.IsSelection) _list?.StarSelected();
            else t.Item.ToggleStarCommand.Execute(null);
        });
        _menuRead = Add("", "MarkReadIcon", t =>
        {
            if (t.IsSelection) _list?.MarkSelectedReadOrUnread();
            else t.Item.ToggleReadCommand.Execute(null);
        });
        _menuSnooze = Add("稍後提醒", "ClockIcon", run: null);
        _showSnoozeChoices = SnoozeMenu.Fill(_menuSnooze.Items, () => _list?.SnoozeChoices(), choice =>
        {
            if (FindTarget() is { } target) Snooze(target, choice.At);
        }, CustomSnooze);
        _menuCancelSnooze = Add("取消提醒", "ClockIcon", t => Leave(t, () => t.Item.CancelSnoozeCommand.Execute(null), () => _list?.CancelSnoozeSelected()));
        _menuRestore = Add("移回收件夾", "RestoreIcon", t => Leave(t, () => t.Item.RestoreCommand.Execute(null), () => _list?.RestoreSelected()));
        _menu.Items.Add(new Separator());
        _menuDelete = Add("刪除", "TrashIcon", t => Leave(t, () => t.Item.DeleteCommand.Execute(null), () => _list?.DeleteSelected()));
        _menuDeleteForever = Add("永久刪除", "TrashIcon", DeleteForever);

        _menu.Closed += (_, _) => ReleaseRow();
        List.AddHandler(ContextRequestedEvent, OnContextRequested);

        SnoozeMenu.Fill(RowSnooze, () => _list?.SnoozeChoices(), choice =>
        {
            if (FindTarget() is { } target) Snooze(target, choice.At);
        }, CustomSnooze);
        RowSnooze.Opening += OnRowSnoozeOpening;
        RowSnooze.Closed += (_, _) => ReleaseRow();

        // run 是 null 的那一項只打開下一層
        MenuItem Add(string text, string icon, Action<MenuTarget>? run)
        {
            var item = new MenuItem { Header = text, Icon = new LineIcon { Data = IconOf(icon) } };
            item.Click += (_, _) =>
            {
                if (run is not null && FindTarget() is { } target) run(target);
            };
            _menu.Items.Add(item);
            return item;
        }
    }

    private MenuFlyout RowSnooze => (MenuFlyout)Resources["RowSnoozeMenu"]!;

    // 按了一則右邊的「稍後提醒」。就算那一則是勾選的，也只處理那一則，和旁邊的「刪除」一樣
    private void OnRowSnoozeOpening(object? sender, EventArgs e)
    {
        if (RowSnooze.Target is not Button { DataContext: NotificationItemViewModel item } button || List.ContainerFromItem(item) is not { } container) return;

        _menuTarget = new MenuTarget(item, IsSelection: false, button, Focusing.MethodOf(button));
        HoldRow(container, "snoozing");
    }

    // 選單開著時滑鼠在選單上，那一則要看得出來是它的選單
    private void HoldRow(Control container, params string[] classes)
    {
        ReleaseRow();
        _menuRow = container.GetVisualDescendants().OfType<Grid>().First(g => g.Classes.Contains("row"));
        _menuRow.Classes.Add("menu");
        _menuRow.Classes.AddRange(classes);
    }

    private void ReleaseRow()
    {
        _menuRow?.Classes.RemoveAll(["menu", "snoozing"]);
        _menuRow = null;
    }

    private static Geometry IconOf(string key) =>
        Application.Current?.FindResource(key) as Geometry ?? throw new InvalidOperationException($"找不到圖示 {key}。");

    // 滑鼠右鍵、觸控長按、選單鍵和 Shift+F10 都是這個事件，用鍵盤的沒有位置
    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_list is not { } list || ItemOf(e.Source) is not { } item || List.ContainerFromItem(item) is not { } container) return;

        e.Handled = true;

        // 還開在別則上的先關掉，不然下面打開時會觸發 Closed，把新的這一則的淡灰底拿掉
        _menu.Hide();

        // 手指按住也會打開選單。取消那次按下去，放開手指時才不會又打開那一則
        if (_pressedBy is { Type: not PointerType.Mouse } finger) finger.Capture(null);

        var isPointer = e.TryGetPosition(container, out _);
        var isSelection = item.IsSelected && list.SelectedCount > 1;
        var back = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        _menuTarget = new MenuTarget(item, isSelection, back ?? container, isPointer ? NavigationMethod.Pointer : NavigationMethod.Tab);

        _menuOpenWeb.IsVisible = !isSelection && item.CanOpenInBrowser;
        _menuStar.IsVisible = !list.IsTrash;
        _menuStar.Header = isSelection ? list.StarSelectedText : item.StarText;
        _menuRead.IsVisible = list.IsInbox;
        _menuRead.Header = isSelection ? list.MarkSelectedText : item.ReadToggleText;
        ((LineIcon)_menuRead.Icon!).Data = IconOf(_menuRead.Header as string == "標成已讀" ? "MarkReadIcon" : "MarkUnreadIcon");
        _menuSnooze.IsVisible = list.IsInbox;
        _menuCancelSnooze.IsVisible = list.IsSnoozed;
        _menuRestore.IsVisible = list.IsTrash;
        _menuDelete.IsVisible = !list.IsTrash;
        _menuDeleteForever.IsVisible = list.IsTrash;
        _showSnoozeChoices();

        HoldRow(container);
        _menu.Placement = isPointer ? PlacementMode.Pointer : PlacementMode.BottomEdgeAlignedLeft;
        _menu.ShowAt(container, showAtPointer: isPointer);
    }

    // 選單開著時清單可能變了，例如在來源被刪掉。那一則已經不在這裡就什麼都不做，才不會動到補上來的那一則
    private MenuTarget? FindTarget()
    {
        if (_menuTarget is not { } target || _list is not { } list) return null;
        if (target.IsSelection) return list.HasSelection ? target : null;
        return FindShown(target.Item) is { } item ? target with { Item = item } : null;
    }

    private void Leave(MenuTarget target, Action one, Action selected)
    {
        if (target.IsSelection)
        {
            LeaveSelected(selected, target.Method);
            return;
        }

        FocusNextAfter(target.Item, target.Method);
        one();
    }

    // 等稍後提醒的打開網頁之後提醒就取消了，也會離開清單
    private void OpenWeb(MenuTarget target)
    {
        if (target.Item.IsSnoozed) FocusNextAfter(target.Item, target.Method);
        target.Item.OpenInBrowserCommand.Execute(null);
    }

    private void Snooze(MenuTarget target, DateTimeOffset at) => Leave(target, () => _list?.Snooze(target.Item, at), () => _list?.SnoozeSelected(at));

    private async void CustomSnooze()
    {
        if (_list is not { } list || FindTarget() is null || TopLevel.GetTopLevel(this) is not Window owner) return;

        var at = await new SnoozeDialog(list.CustomSnooze(), list.Appearance).ShowDialog<DateTimeOffset?>(owner);

        // 小視窗開著時清單也可能變了，所以關掉之後再找一次
        if (FindTarget() is not { } target) return;
        if (at is { } when) Snooze(target, when);
        else if (ReferenceEquals(target.Back.DataContext, target.Item)) target.Back.Focus(target.Method);
    }

    private async void DeleteForever(MenuTarget target)
    {
        if (target.IsSelection) await DeleteSelectedForeverAsync(target.Back, target.Method);
        else await DeleteForeverAsync(target.Item, target.Back, target.Method);
    }
}
