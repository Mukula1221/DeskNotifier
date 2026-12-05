using Avalonia;
using Avalonia.Labs.Notifications;
using DeskKit.Platform;

namespace DeskNotifier.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // SingleInstance 和 WakeMonitor 只有 Windows 能用，macOS 的系統功能還沒做
        if (!OperatingSystem.IsWindows())
        {
            App.StartProblem = "macOS 版還沒開放";
            return Run(args, folders: null);
        }

        AppFolders folders;
        try
        {
            folders = AppFolders.FromArguments(args);
        }
        catch (ArgumentException error)
        {
            App.StartProblem = error.Message;
            return Run(args, folders: null);
        }

        SingleInstance? instance;
        try
        {
            // 兩個一起執行的話，會互相蓋掉設定，也會各跳一次通知。要在建立 AppBuilder 之前，第二個才能什麼都不準備就結束
            instance = SingleInstance.TryStart(folders.InstanceName, App.ShowWindowFromAnotherStart);
        }
        catch (UnauthorizedAccessException error)
        {
            // 有人用另一個帳號執行了同一支程式。不說的話，使用者只會看到程式打不開
            App.StartProblem = error.Message;
            return Run(args, folders: null);
        }

        using (instance)
        {
            if (instance is null) return 0;

            App.Folders = folders;
            App.OpensWindow = OpensWindow(args);
            return Run(args, folders);
        }
    }

    // Avalonia 的設計工具用這個方法建立程式
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();

    /// <summary>
    /// 這次啟動要不要打開視窗。開機啟動帶 <c>--background</c>，只常駐。程式當掉後使用者點舊的通知，Windows 用 <c>-Embedding</c> 啟動，
    /// 接著觸發點擊，由點擊決定要開網頁還是清單。
    /// </summary>
    internal static bool OpensWindow(string[] args) =>
        !args.Any(a => a == "--background" || a.Equals("-Embedding", StringComparison.OrdinalIgnoreCase));

    private static int Run(string[] args, AppFolders? folders)
    {
        var builder = BuildAvaloniaApp();

        // 不能啟動的時候只顯示原因，不要登記系統通知
        if (folders is not null)
        {
            builder = builder.WithAppNotifications(new AppNotificationOptions
            {
                AppName = "Desk Notifier",
                // Windows 用這個名稱認程式，換了資料夾的那一份要是另一支程式，通知才不會混在一起
                AppUserModelId = folders.InstanceName,
                // 程式結束後，點舊的通知不會有反應，所以不要留下來
                ClearOnAppClose = true,
            });
        }

        return builder.StartWithClassicDesktopLifetime(args);
    }
}
