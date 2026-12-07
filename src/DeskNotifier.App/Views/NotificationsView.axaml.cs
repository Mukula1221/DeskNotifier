using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskNotifier.App.ViewModels;

namespace DeskNotifier.App.Views;

/// <summary>「通知」畫面，<c>DataContext</c> 是 <see cref="NotificationsViewModel"/>。</summary>
internal sealed partial class NotificationsView : UserControl
{
    private NotificationsViewModel? _list;

    // 按「復原」時訊息列先關掉，焦點跟著不見，事後看不出是用鍵盤還是滑鼠按的，所以自己記
    private bool _usedKeyboard;

    public NotificationsView()
    {
        InitializeComponent();

        // Tunnel 才會在按鈕之前收到
        AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, _) => _usedKeyboard = true, RoutingStrategies.Tunnel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_list is not null) _list.MovedToTrash -= OnMovedToTrash;
        _list = DataContext as NotificationsViewModel;
        if (_list is not null) _list.MovedToTrash += OnMovedToTrash;
        base.OnDataContextChanged(e);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _usedKeyboard = false;

        // 點開的那一則留在原地，連點兩下的第二下也點在它上面，網頁會開兩次
        // 圖示按鈕的第二下來的時候清單可能已經重排：「刪除」會按到補上來那一則，「標成已讀」會變成「標成未讀」
        if (e.ClickCount > 1 && (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is { } button
            && (button.Classes.Contains("item") || button.Classes.Contains("icon")))
            e.Handled = true;
    }

    // 按了「刪除」，那一則和它的按鈕會從畫面上拿掉，焦點就不見了。移到補上來的那一則，用鍵盤的人才能接著按
    private void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: NotificationItemViewModel deleted } button || DataContext is not NotificationsViewModel list) return;

        var items = list.Groups.SelectMany(g => g.Items).ToList();
        var at = items.IndexOf(deleted);
        var next = at + 1 < items.Count ? items[at + 1] : at > 0 ? items[at - 1] : null;

        // 用滑鼠按的人不需要看到焦點的外框
        var method = button.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Pointer;

        // Click 比 Command 先執行，清單要等通知中心通知之後才變，所以排在比較後面
        Dispatcher.UIThread.Post(() => FocusOn(next, method), DispatcherPriority.Background);
    }

    private void OnMovedToTrash(NotificationItemViewModel item)
    {
        var list = _list;
        UndoBar.Show("已移到回收桶", "復原", () =>
        {
            list?.Undo(item);

            // 清單要等通知中心通知之後才有移回來的那一則，所以排在比較後面
            var method = _usedKeyboard ? NavigationMethod.Tab : NavigationMethod.Pointer;
            Dispatcher.UIThread.Post(() => FocusOn(FindShown(item), method), DispatcherPriority.Background);
        });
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

    private void FocusOn(NotificationItemViewModel? item, NavigationMethod method)
    {
        Control? target = item is null
            ? HeadingFrame
            : this.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("item") && b.DataContext == item);
        target?.Focus(method);
    }
}
