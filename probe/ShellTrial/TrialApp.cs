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
    private const string NotificationsUnavailable = "系統通知沒有啟動。";

    private readonly TrayIcon _tray = new() { ToolTipText = "Desk Notifier 測試" };
    private INativeNotification? _notification;
    private StartWindow? _startWindow;
    private bool _isAlert;

    public StartWindow StartWindow => _startWindow ?? throw new InvalidOperationException("程式還沒啟動完成");

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        IReadOnlyList<(string Text, Action Run)> actions =
        [
            ("跳一則通知", ShowNotification),
            ("更新同一則通知", UpdateNotification),
            ("收回通知", CloseNotification),
            ("切換成異常圖示", ToggleAlert),
            ("打開介面樣張", () => new LookWindow().Show()),
            ("結束", Quit),
        ];

        _tray.Icon = new WindowIcon(TrayIconImages.Normal());
        _tray.Menu = CreateMenu(actions);
        _tray.Clicked += (_, _) => ShowStartWindow();
        TrayIcon.SetIcons(this, [_tray]);

        // 系統會把新的常駐圖示收起來，所以一定要開視窗，不然看起來像沒有執行
        _startWindow = new StartWindow(actions) { Icon = new WindowIcon(TrayIconImages.Normal()) };
        ShowStartWindow();

        // macOS 沒有包成 .app 時，通知套件不會啟動，也不會報錯
        if (NativeNotificationManager.Current is { } manager)
        {
            manager.NotificationCompleted += (_, e) => Dispatcher.UIThread.Post(() => OnNotificationCompleted(e));
        }
        else
        {
            StartWindow.ShowStatus(NotificationsUnavailable);
        }

        base.OnFrameworkInitializationCompleted();
    }

    public void ShowStartWindow()
    {
        StartWindow.Show();
        StartWindow.WindowState = WindowState.Normal;

        // Windows 不讓背景程式搶到最前面，先設成最上層再取消，視窗才會出現在其他視窗上面
        StartWindow.Topmost = true;
        StartWindow.Activate();
        StartWindow.Topmost = false;
    }

    private static NativeMenu CreateMenu(IReadOnlyList<(string Text, Action Run)> actions)
    {
        var menu = new NativeMenu();
        foreach (var (text, run) in actions)
        {
            var item = new NativeMenuItem(text);
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }

        return menu;
    }

    private void ShowNotification()
    {
        _notification = NativeNotificationManager.Current?.CreateNotification(null);
        if (_notification is null)
        {
            StartWindow.ShowStatus(NotificationsUnavailable);
            return;
        }

        _notification.Tag = "trial-1";
        _notification.Title = "同事 A 私訊你";
        _notification.Message = "測試環境好了，可以看了";
        _notification.Show();
        StartWindow.ShowStatus("已經跳出一則通知。沒看到的話，檢查系統有沒有開勿擾。");
    }

    private void UpdateNotification()
    {
        if (_notification is null)
        {
            StartWindow.ShowStatus("請先按「跳一則通知」。");
            return;
        }

        _notification.Title = "Mattermost 有 4 則新訊息";
        _notification.Message = "這是更新後的同一則通知，應該只有一則";
        _notification.Show();
        StartWindow.ShowStatus("已經更新。通知中心裡應該還是只有一則。");
    }

    private void CloseNotification()
    {
        if (_notification is null)
        {
            StartWindow.ShowStatus("請先按「跳一則通知」。");
            return;
        }

        _notification.Close();
        StartWindow.ShowStatus("已經收回。通知中心裡應該看不到了。");
    }

    private void OnNotificationCompleted(NativeNotificationCompletedEventArgs e)
    {
        if (!e.IsActivated)
        {
            return;
        }

        StartWindow.ShowStatus($"收到了你點通知的動作（{e.NotificationTag}），應該已經打開瀏覽器。");
        Process.Start(new ProcessStartInfo("https://example.com") { UseShellExecute = true });
    }

    private void ToggleAlert()
    {
        _isAlert = !_isAlert;
        _tray.Icon = new WindowIcon(_isAlert ? TrayIconImages.Alert() : TrayIconImages.Normal());
        StartWindow.ShowStatus(_isAlert ? "圖示變成橘色驚嘆號了。" : "圖示恢復成綠色鈴鐺了。");
    }

    private void Quit()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }
}
