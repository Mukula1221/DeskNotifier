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
    public NotificationsView() => InitializeComponent();

    // 按了「看過了」，那一則和它的按鈕會從畫面上拿掉，焦點就不見了。移到補上來的那一則，用鍵盤的人才能接著按
    private void OnSeenClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: NotificationItemViewModel seen } button || DataContext is not NotificationsViewModel list) return;

        var items = list.Groups.SelectMany(g => g.Items).ToList();
        var at = items.IndexOf(seen);
        var next = at + 1 < items.Count ? items[at + 1] : at > 0 ? items[at - 1] : null;

        // 用滑鼠按的人不需要看到焦點的外框
        var method = button.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Pointer;

        // Click 比 Command 先執行，清單要等通知中心通知之後才變，所以排在比較後面
        Dispatcher.UIThread.Post(() => FocusOn(next, method), DispatcherPriority.Background);
    }

    private void FocusOn(NotificationItemViewModel? item, NavigationMethod method)
    {
        Control? target = item is null
            ? HeadingFrame
            : this.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("item") && b.DataContext == item);
        target?.Focus(method);
    }
}
