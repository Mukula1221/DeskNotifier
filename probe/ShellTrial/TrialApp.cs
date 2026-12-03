using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Labs.Notifications;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using DeskNotifier.Trial.Look;

namespace DeskNotifier.Trial;

public sealed class TrialApp : Application
{
    private readonly TrayIcon _tray = new() { ToolTipText = "Desk Notifier 測試" };
    private INativeNotification? _notification;
    private bool _isAlert;

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        _tray.Icon = new WindowIcon(TrayIconImages.Normal());
        _tray.Menu = CreateMenu();
        TrayIcon.SetIcons(this, [_tray]);

        // macOS 沒有包成 .app 時，通知套件不會啟動，也不會報錯
        if (NativeNotificationManager.Current is { } manager)
        {
            manager.NotificationCompleted += (_, e) => Dispatcher.UIThread.Post(() => OnNotificationCompleted(e));
        }
        else
        {
            ShowMessage("系統通知沒有啟動");
        }

        base.OnFrameworkInitializationCompleted();
    }

    private NativeMenu CreateMenu() =>
    [
        MenuItem("跳一則通知", ShowNotification),
        MenuItem("更新同一則通知", UpdateNotification),
        MenuItem("收回通知", () => _notification?.Close()),
        new NativeMenuItemSeparator(),
        MenuItem("切換成異常圖示", ToggleAlert),
        MenuItem("打開介面樣張", () => new LookWindow().Show()),
        new NativeMenuItemSeparator(),
        MenuItem("結束", Quit),
    ];

    private static NativeMenuItem MenuItem(string text, Action action)
    {
        var item = new NativeMenuItem(text);
        item.Click += (_, _) => action();
        return item;
    }

    private void ShowNotification()
    {
        _notification = NativeNotificationManager.Current?.CreateNotification(null);
        if (_notification is null)
        {
            ShowMessage("系統通知沒有啟動");
            return;
        }

        _notification.Tag = "trial-1";
        _notification.Title = "同事 A 私訊你";
        _notification.Message = "測試環境好了，可以看了";
        _notification.Show();
    }

    private void UpdateNotification()
    {
        if (_notification is null)
        {
            ShowMessage("請先按「跳一則通知」");
            return;
        }

        _notification.Title = "Mattermost 有 4 則新訊息";
        _notification.Message = "這是更新後的同一則通知，應該只有一則";
        _notification.Show();
    }

    private void OnNotificationCompleted(NativeNotificationCompletedEventArgs e)
    {
        if (!e.IsActivated)
        {
            return;
        }

        _tray.ToolTipText = $"點到了：{e.NotificationTag}";
        Process.Start(new ProcessStartInfo("https://example.com") { UseShellExecute = true });
    }

    private void ToggleAlert()
    {
        _isAlert = !_isAlert;
        _tray.Icon = new WindowIcon(_isAlert ? TrayIconImages.Alert() : TrayIconImages.Normal());
    }

    private void Quit()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }

    private static void ShowMessage(string text) => new Window
    {
        Title = "Desk Notifier 測試",
        Width = 360,
        Height = 140,
        WindowStartupLocation = WindowStartupLocation.CenterScreen,
        Content = new TextBlock { Text = text, Margin = new Thickness(24), FontSize = 15 },
    }.Show();
}
