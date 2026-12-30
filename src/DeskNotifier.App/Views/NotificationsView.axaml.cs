using System.ComponentModel;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskKit.UI;
using DeskKit.UI.Look;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary>「通知」畫面，<c>DataContext</c> 是 <see cref="NotificationsViewModel"/>。</summary>
internal sealed partial class NotificationsView : UserControl
{
    private NotificationsViewModel? _list;

    // 按「復原」時訊息列先關掉，焦點跟著不見，事後看不出是用鍵盤還是滑鼠按的，所以自己記
    private bool _usedKeyboard;

    // Shift + 點勾選框是勾一整段。Click 事件看不到當時按著哪些鍵，所以按下去時自己記
    private bool _extend;

    // 上一次按下滑鼠的時間，系統給的，單位是毫秒
    private ulong _pressedAt;

    // 剛用滑鼠按了「刪除」這類按了就離開清單的按鈕：是那一排的第幾個、在畫面上的位置，和那一則離開之後清單剩幾則
    private (int Index, Rect Place, int Remaining)? _lastLeave;

    private TopLevel? _window;

    // 訊息列開著時，Ctrl+Z 要復原的事，以及復原之後焦點要放的那一則
    private (Action Undo, NotificationItemViewModel Back)? _undoable;

    // 打開閱讀畫面時從哪一則、清單的第幾列、用什麼打開，以及清單捲到哪裡。回到清單時照這個放回去
    private (NotificationItemViewModel? Item, int Row, NavigationMethod Method, Vector Offset)? _readingFrom;

    // 上一次的「全部／未讀／已讀」，換的時候看往哪一邊
    private ReadFilter _filter;

    // 上一次在看的地方。只改了插件的名稱也會通知 Place，要分得出來
    private ListPlace? _place;

    // 正在換地方或換「全部／未讀／已讀」。畫面已經在動，清單整份換掉時不用再淡入一次
    private bool _isSwitching;

    // 這一頁剛從看不到變成看得到，整頁會自己從下面移上來
    private bool _isEntering;

    private Visual? _page;

    // 清單整份換掉之前焦點在哪一則的第幾個按鈕
    private (NotificationItemViewModel Item, int Stop, NavigationMethod Method)? _focusBeforeReplace;

    public NotificationsView()
    {
        InitializeComponent();
        UndoBar.ActionTip = SystemText.Current.UndoKeys;
        SnoozeMenu.Fill((MenuFlyout)SnoozeSelectedButton.Flyout!, () => _list?.SnoozeChoices(), choice => SnoozeSelected(choice.At), CustomSnoozeSelected);
        BuildMenu();

        // Tunnel 才會在按鈕之前收到
        AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            _usedKeyboard = true;
            _extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        }, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnArrowKeyDown, RoutingStrategies.Tunnel);
        List.AddHandler(GotFocusEvent, OnListGotFocus);
    }

    // 從側邊第一個按鈕按 Shift+Tab 會繞到視窗最後面進清單，那次按鍵不會經過這個畫面，所以掛在整個視窗上
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this);
        _window?.AddHandler(KeyDownEvent, OnTabKeyDown, RoutingStrategies.Tunnel);
        _window?.AddHandler(KeyDownEvent, OnUndoKeyDown);
        _window?.AddHandler(KeyDownEvent, OnFindKeyDown);

        // 換頁時 MainWindow 藏起來、放出來的是外面那一層
        _page = this.GetVisualParent();
        if (_page is not null) _page.PropertyChanged += OnPagePropertyChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _window?.RemoveHandler(KeyDownEvent, OnTabKeyDown);
        _window?.RemoveHandler(KeyDownEvent, OnUndoKeyDown);
        _window?.RemoveHandler(KeyDownEvent, OnFindKeyDown);
        _window = null;
        if (_page is not null) _page.PropertyChanged -= OnPagePropertyChanged;
        _page = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_list is not null)
        {
            _list.MovedToTrash -= OnMovedToTrash;
            _list.Snoozed -= OnSnoozed;
            _list.RowsReplacing -= OnRowsReplacing;
            _list.RowsReplaced -= OnRowsReplaced;
            _list.PropertyChanged -= OnListPropertyChanged;
        }

        _list = DataContext as NotificationsViewModel;
        if (_list is not null)
        {
            _filter = _list.Filter;
            _place = _list.Place;
            _list.MovedToTrash += OnMovedToTrash;
            _list.Snoozed += OnSnoozed;
            _list.RowsReplacing += OnRowsReplacing;
            _list.RowsReplaced += OnRowsReplaced;
            _list.PropertyChanged += OnListPropertyChanged;
        }

        base.OnDataContextChanged(e);
    }

    private void OnPagePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty || !e.GetNewValue<bool>()) return;
        _isEntering = true;
        Dispatcher.UIThread.Post(() => _isEntering = false, DispatcherPriority.Normal);
    }

    private void OnListPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NotificationsViewModel.Filter) && _list is not null)
        {
            SlideInFilter(_list.Filter);
            return;
        }

        if (e.PropertyName == nameof(NotificationsViewModel.Place) && _list is not null)
        {
            MoveInPlace(_list.Place);
            return;
        }

        if (e.PropertyName is nameof(NotificationsViewModel.HasSelection) or nameof(NotificationsViewModel.Reading)) PlaceUndoBar();
        if (e.PropertyName != nameof(NotificationsViewModel.Reading) || _list is null) return;

        if (_list.Reading is { } reading)
        {
            // 換一則時還是第一次打開時的那一則，回去時回到清單上原本的位置
            var method = _usedKeyboard ? NavigationMethod.Tab : NavigationMethod.Pointer;
            _readingFrom ??= (reading.OpenedFrom, reading.OpenedFrom is { } from ? _list.Rows.IndexOf(from) : -1, method, ListScroll.Offset);
            Dispatcher.UIThread.Post(() => Reading.FocusHeader(method), DispatcherPriority.Loaded);

            // 點一則是進到下一層。從別頁打開的（例如點系統通知）整頁已經在動，不用再動一次
            if (!_isEntering) SlideIn(Reading, EntranceKind.FromRight);
            return;
        }

        if (_readingFrom is not { } back) return;
        _readingFrom = null;

        // 點左側選單換到別的地方也會關掉閱讀畫面，那時清單已經從下面移上來了
        if (!_isSwitching && IsEffectivelyVisible) SlideIn(ListArea, EntranceKind.FromLeft, () => ListScroll.Offset = back.Offset);

        // 在閱讀畫面刪掉的那一則，清單要等通知中心的事件才拿掉。Background 排在那之後，才不會把焦點放回要拿掉的那一則
        Dispatcher.UIThread.Post(() => ComeBack(back.Item, back.Row, back.Method, back.Offset), DispatcherPriority.Background);
    }

    // 這時候畫面還沒換過來，所以排在後面，但是要在畫下一格之前。先排好再開始動，不會動到一半跳一下
    private void SlideIn(Control screen, EntranceKind kind, Action? prepare = null) => Dispatcher.UIThread.Post(() =>
    {
        prepare?.Invoke();
        UpdateLayout();
        Entrance.Play(screen, kind);
    }, DispatcherPriority.Normal);

    // 回到打開之前的捲動位置。那一則還在就把焦點放回去，不在了就放在原本位置的下一則，清單是空的放在標題
    private void ComeBack(NotificationItemViewModel? item, int row, NavigationMethod method, Vector offset)
    {
        if (_list is null) return;

        ListScroll.Offset = offset;
        var target = (item is null ? null : FindShown(item))
            ?? _list.Rows.Skip(Math.Max(0, row)).OfType<NotificationItemViewModel>().FirstOrDefault()
            ?? _list.Rows.OfType<NotificationItemViewModel>().LastOrDefault();
        FocusOn(target, method);
    }

    private void OnRowsReplacing()
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        _focusBeforeReplace = ItemOf(focused) is { } item && focused is Control control && List.ContainerFromItem(item) is { } row
            ? (item, TabStops(row).IndexOf(control), Focusing.MethodOf(control))
            : null;
    }

    // 「全部／未讀／已讀」換到右邊的，清單從右邊滑進來，換到左邊的從左邊
    private void SlideInFilter(ReadFilter filter)
    {
        var kind = filter > _filter ? EntranceKind.FromRight : EntranceKind.FromLeft;
        _filter = filter;
        PlayAfterRefresh(() =>
        {
            Entrance.Play(ListScroll, kind);
            Entrance.Play(Empty, kind);
        });
    }

    // 左側選單換了地方：標題、篩選和清單一起從下面移上來，和換到「插件」「設定」一樣。兩邊的內容一樣或都是空的，也看得出換了
    private void MoveInPlace(ListPlace place)
    {
        var isMoving = place.Kind != _place?.Kind || place.ConnectionId != _place?.ConnectionId;
        _place = place;

        // 換地方會清掉勾選，選取列上的按鈕也馬上換成新地方的，不能讓它慢慢收起來
        if (isMoving) SelectionBar.IsVisible = false;

        // 從「插件」「設定」回來時這一頁還看不到，整頁會自己移上來
        if (isMoving && IsEffectivelyVisible) PlayAfterRefresh(() => Entrance.Play(ListArea, EntranceKind.Up));
    }

    // Filter 和 Place 改了之後清單才重排，所以排在後面，但是要在畫下一格之前。先把新的清單排好再開始動，列多的時候才不會掉格
    private void PlayAfterRefresh(Action play)
    {
        _isSwitching = true;
        Dispatcher.UIThread.Post(() =>
        {
            _isSwitching = false;
            UpdateLayout();
            play();
        }, DispatcherPriority.Normal);
    }

    private void OnRowsReplaced()
    {
        // 清掉搜尋、一次進來一大批時，整份清單換掉，淡入才看得出換了
        if (!_isSwitching) Entrance.Play(List, EntranceKind.Fade);

        // 那一則還在清單裡才放回去，已經不在的話焦點就跟著那一則不見，和一列一列拿掉時一樣
        if (_focusBeforeReplace is not { } before || _list is null) return;
        _focusBeforeReplace = null;
        var (item, stop, method) = before;
        if (!_list.Rows.Contains(item) || ScrollIntoRow(item) is not { } row) return;

        var stops = TabStops(row);
        if (stop >= 0 && stop < stops.Count) stops[stop].Focus(method);
    }

    // 方向鍵、Home、End 本來就不會移動焦點，但是 ItemsControl 會一列一列往下找能給焦點的列
    // 只建看得到的列之後，每找一列就建一列，兩千則要好幾百 ms，所以在清單裡直接攔掉。PageUp、PageDown 照舊交給 ScrollViewer 捲一頁
    private void OnArrowKeyDown(object? sender, KeyEventArgs e)
    {
        if (_list is { IsReading: true }) return;
        if (e.Key is Key.Up or Key.Down or Key.Home or Key.End && ItemOf(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement()) is not null)
            e.Handled = true;
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _usedKeyboard = false;
        _extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        _pressedBy = e.Pointer;

        var isQuick = e.Timestamp - _pressedAt <= Application.Current?.PlatformSettings?.GetDoubleTapTime(PointerType.Mouse).TotalMilliseconds;
        _pressedAt = e.Timestamp;
        var at = e.GetPosition(this);
        if (isQuick && _lastLeave is { } last && last.Place.Contains(at) && IsLeftClickOnList(e))
        {
            // 下一則已經補到滑鼠底下，通知很多時會停在原地一直點，每一下都要算
            // 不讓 Avalonia 找按到哪個按鈕：清單剛重排、畫面還沒畫好時，它照上一次畫的找，會落空，或按到整則而打開
            e.Handled = true;

            // 上一下的清單重排也在排隊，優先權比 Input 高，所以輪到這裡時已經排好了
            Dispatcher.UIThread.Post(() => LeaveNext(at), DispatcherPriority.Input);
            return;
        }

        _lastLeave = null;

        // 按了還留在原地的，連點兩下的第二下也點在同一則上：點開的網頁會開兩次，「標成已讀」會變成「標成未讀」
        if (e.ClickCount > 1 && (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is { } button
            && (button.Classes.Contains("item") || button.Parent is Panel { Name: "Actions" }))
            e.Handled = true;
    }

    // 觸控按下去可能是要捲動清單，不能當成點了一下
    private bool IsLeftClickOnList(PointerPressedEventArgs e) =>
        e.Pointer.Type == PointerType.Mouse && e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed
        && e.Source is Visual source && (ReferenceEquals(source, ListScroll.Presenter) || List.IsVisualAncestorOf(source));

    // 停在原地又點了一下：按補上來那一則的同一個按鈕。那個按鈕不在滑鼠底下的話（例如補上來的是分段標題）不做事
    private void LeaveNext(Point at)
    {
        // 數目對不上，代表這段時間有新通知進來，或別的地方動到清單。滑鼠底下可能是沒看過的那一則，停一下再點才算
        if (_lastLeave is not { } last || CountItems() != last.Remaining) return;

        List.UpdateLayout();
        var button = List.GetRealizedContainers()
            .SelectMany(row => row.GetVisualDescendants().OfType<Panel>().Where(p => p.Name == "Actions"))
            .Select(actions => actions.Children[last.Index]).OfType<Button>()
            .FirstOrDefault(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled && PlaceOf(b).Contains(at));
        if (button is not null) ControlAutomationPeer.CreatePeerForElement(button).GetProvider<IInvokeProvider>()?.Invoke();
    }

    private int CountItems() => _list?.Groups.Sum(g => g.Items.Count) ?? 0;

    // 照排版算的位置，畫面還沒畫好時和看到的不一樣
    private Rect PlaceOf(Visual control) => control.TranslatePoint(default, this) is { } corner ? new Rect(corner, control.Bounds.Size) : default;

    // 按了「刪除」或「移回收件夾」，那一則和它的按鈕會從畫面上拿掉，焦點就不見了。移到補上來的那一則，用鍵盤的人才能接著按
    private void OnLeaveClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: NotificationItemViewModel leaving, Parent: Panel actions } button) return;

        _lastLeave = _usedKeyboard ? null : (actions.Children.IndexOf(button), PlaceOf(button), CountItems() - 1);
        FocusNextAfter(leaving, Focusing.MethodOf(button));
    }

    // 等稍後提醒的打開網頁之後提醒就取消了，也會離開清單。不記 _lastLeave：連點兩下不能把下一則的網頁也打開
    private void OnOpenInBrowserClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: NotificationItemViewModel { IsSnoozed: true } leaving } button) FocusNextAfter(leaving, Focusing.MethodOf(button));
    }

    // Click 比 Command 先執行，清單要等通知中心通知之後才變，所以排在比較後面
    // 用滑鼠按的不能捲動清單：最下面只露出一半的列會往上移，下一則的按鈕就不在滑鼠底下，再點會按到整則而打開
    private void FocusNextAfter(NotificationItemViewModel leaving, NavigationMethod method)
    {
        var next = NextAfter(leaving);
        Dispatcher.UIThread.Post(() => FocusOn(next, method, scrolls: method != NavigationMethod.Pointer), DispatcherPriority.Background);
    }

    private async void OnDeleteForeverClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: NotificationItemViewModel item } button) await DeleteForeverAsync(item, button, Focusing.MethodOf(button));
    }

    // back 是按「取消」之後焦點要回去的地方
    private async Task DeleteForeverAsync(NotificationItemViewModel item, Control back, NavigationMethod method)
    {
        if (_list is not { } list || TopLevel.GetTopLevel(this) is not Window owner) return;

        NotificationItemViewModel? next = null;
        var deleted = false;
        await list.DeleteForeverAsync(item, async question =>
        {
            deleted = await new ConfirmDialog(question, list.Appearance).ShowDialog<bool>(owner);

            // 問的時候清單可能變了，例如插件說那一則在來源被刪掉了，所以關掉視窗之後才找下一則
            if (deleted) next = NextAfter(item);
            return deleted;
        });

        if (deleted)
        {
            // 清單要等通知中心通知之後才變，所以排在比較後面
            Dispatcher.UIThread.Post(() => FocusOn(next, method), DispatcherPriority.Background);
        }
        else if (ReferenceEquals(back.DataContext, item))
        {
            // 確認視窗關掉後焦點不一定回到主視窗原本的地方，用鍵盤的人要回到原本的「永久刪除」
            back.Focus(method);
        }
    }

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

    // 勾選的一起離開清單後要給焦點的：最後一個勾選的後面第一則沒勾的，後面都勾了就往前找，都沒有是 null
    private NotificationItemViewModel? NextAfterSelected()
    {
        if (_list is null) return null;

        var items = _list.Groups.SelectMany(g => g.Items).ToList();
        var last = items.FindLastIndex(i => i.IsSelected);
        if (last < 0) return null;
        return items.Skip(last + 1).FirstOrDefault(i => !i.IsSelected) ?? items.Take(last).LastOrDefault(i => !i.IsSelected);
    }

    private async void OnEmptyTrashClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || _list is not { } list || TopLevel.GetTopLevel(this) is not Window owner) return;

        var method = Focusing.MethodOf(button);
        var emptied = false;
        await list.EmptyTrashAsync(async question => emptied = await new ConfirmDialog(question, list.Appearance).ShowDialog<bool>(owner));

        // 清空之後「清空回收桶」跟著提示一起不見，焦點改到標題
        if (emptied) Dispatcher.UIThread.Post(() => FocusOn(null, method), DispatcherPriority.Background);
        else button.Focus(method);
    }

    // 全部標完就沒有未讀，「全部標成已讀」跟著藏起來，焦點就不見了，下一次 Tab 會從視窗最前面開始。用鍵盤的人改到第一則，清單是空的就到搜尋框
    private void OnMarkAllReadClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || Focusing.MethodOf(button) != NavigationMethod.Tab) return;

        // Click 比 Command 先執行，按鈕要等清單重算之後才藏起來，所以排在比較後面
        Dispatcher.UIThread.Post(() =>
        {
            if (button.IsEffectivelyVisible || _list is null) return;
            if (_list.Rows.OfType<NotificationItemViewModel>().FirstOrDefault() is { } first) FocusOn(first, NavigationMethod.Tab);
            else Search.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Background);
    }

    // 那一則離開清單後要給焦點的：下一則，最後一則的話是上一則，都沒有是 null
    private NotificationItemViewModel? NextAfter(NotificationItemViewModel leaving)
    {
        if (_list is null) return null;

        var items = _list.Groups.SelectMany(g => g.Items).ToList();
        var at = items.IndexOf(leaving);
        return at + 1 < items.Count ? items[at + 1] : at > 0 ? items[at - 1] : null;
    }

    private void OnMovedToTrash(IReadOnlyList<NotificationItemViewModel> items)
    {
        var list = _list;
        var text = items.Count == 1 ? "已移到回收桶" : $"已將 {items.Count} 則移到回收桶";
        OfferUndo(text, () => list?.Undo(items), items[0]);
    }

    private void OnSnoozed(IReadOnlyList<NotificationItemViewModel> items, DateTimeOffset at)
    {
        if (_list is not { } list) return;
        var text = items.Count == 1 ? list.RemindText(at) : $"{items.Count} 則{list.RemindText(at)}";
        OfferUndo(text, () => list.UndoSnooze(items), items[0]);
    }

    private void OfferUndo(string text, Action undo, NotificationItemViewModel back)
    {
        _undoable = (undo, back);
        UndoBar.Show(text, "復原", () => Undo(undo, back, _usedKeyboard ? NavigationMethod.Tab : NavigationMethod.Pointer));
        PlaceUndoBar();
    }

    // 選取列也在下面的時候，訊息列讓到選取列上面。閱讀畫面沒有選取列
    private void PlaceUndoBar() => UndoBar.Classes.Set("above", UndoBar.IsOpen && _list is { HasSelection: true, IsReading: false });

    private void Undo(Action undo, NotificationItemViewModel back, NavigationMethod method)
    {
        undo();

        // 清單要等通知中心通知之後才有移回來的那幾則，所以排在比較後面
        Dispatcher.UIThread.Post(() => FocusOn(FindShown(back), method), DispatcherPriority.Background);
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

    private NotificationItemViewModel? ItemOf(object? focused) =>
        focused is Control { DataContext: NotificationItemViewModel item } control && List.IsVisualAncestorOf(control) ? item : null;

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

    // 清單只建看得到的列，那一則在畫面外的話還沒有按鈕，要先捲進來才建得出來
    private Control? ScrollIntoRow(NotificationItemViewModel item)
    {
        List.ScrollIntoView(item);
        var row = List.ContainerFromItem(item);

        // 只捲到剛好看得到的話，最下面那一則會在選取列後面。用滑鼠的不捲，不然滑鼠底下會換成別則
        if (_usedKeyboard && _list is { HasSelection: true } && row?.TranslatePoint(new Point(0, row.Bounds.Height), ListScroll) is { } bottom)
        {
            var hidden = bottom.Y - (ListScroll.Viewport.Height - List.Margin.Bottom);
            if (hidden > 0) ListScroll.Offset += new Vector(0, hidden);
        }

        return row;
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || DataContext is not NotificationsViewModel list) return;
        list.ClearSearch();
        e.Handled = true;
    }

    // 移回來的那一則在清單上是新建的物件，不是刪除時的那一個，要用 Id 找
    private NotificationItemViewModel? FindShown(NotificationItemViewModel item) =>
        _list?.Groups.SelectMany(g => g.Items).FirstOrDefault(i => i.ConnectionId == item.ConnectionId && i.ItemId == item.ItemId);

    private void FocusOn(NotificationItemViewModel? item, NavigationMethod method, bool scrolls = true)
    {
        var row = item is null ? null : scrolls ? ScrollIntoRow(item) : List.ContainerFromItem(item);
        Control? target = item is null ? HeadingFrame : row?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("item"));
        target?.Focus(method);
    }
}
