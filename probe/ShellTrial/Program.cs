using Avalonia;
using Avalonia.Controls;
using Avalonia.Labs.Notifications;

namespace DeskNotifier.Trial;

public static class Program
{
    public const string AppId = "DeskNotifier.Trial";

    [STAThread]
    public static void Main(string[] args) =>
        AppBuilder.Configure<TrialApp>()
            .UsePlatformDetect()
            .With(new MacOSPlatformOptions { ShowInDock = false })
            .WithAppNotifications(CreateNotificationOptions())
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);

    private static AppNotificationOptions CreateNotificationOptions() => OperatingSystem.IsWindows()
        ? new AppNotificationOptions { AppName = "Desk Notifier 測試", AppUserModelId = AppId }
        : new AppNotificationOptions();
}
