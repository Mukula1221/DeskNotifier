using Avalonia;
using Avalonia.Controls;
using Avalonia.Labs.Notifications;
using Avalonia.Threading;

namespace DeskNotifier.Trial;

public static class Program
{
    public const string AppId = "DeskNotifier.Trial";

    [STAThread]
    public static void Main(string[] args)
    {
        using var instance = SingleInstance.TryStart(AppId, () => Dispatcher.UIThread.Post(ShowRunningWindow));
        if (instance is null)
        {
            return;
        }

        AppBuilder.Configure<TrialApp>()
            .UsePlatformDetect()
            .With(new MacOSPlatformOptions { ShowInDock = false })
            .WithAppNotifications(CreateNotificationOptions())
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    private static void ShowRunningWindow() => (Application.Current as TrialApp)?.ShowStartWindow();

    private static AppNotificationOptions CreateNotificationOptions() => OperatingSystem.IsWindows()
        ? new AppNotificationOptions { AppName = "Desk Notifier 測試", AppUserModelId = AppId }
        : new AppNotificationOptions();
}
