using System.Diagnostics;
using Avalonia;
using Avalonia.Labs.Notifications;
using DeskKit.Core.Storage;
using DeskKit.Platform;
using DeskNotifier.Core;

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

        // 換了資料夾的那一份留下的通知，Windows 會用預設的資料夾叫起來。平常那一份沒用過的話，
        // 接著做下去會建立設定、金鑰、開機啟動和常駐圖示，以後每次登入都多一個空的程式
        if (IsClickBeforeFirstStart(args, folders)) return 0;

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

        int exitCode;
        using (instance)
        {
            if (instance is null) return 0;

            App.Folders = folders;
            App.OpensWindow = OpensWindow(args);
            exitCode = Run(args, folders);
        }

        // 要等 SingleInstance 放掉才啟動，不然新的那一份會以為已經有一份在執行，把視窗交給這一份就結束
        if (App.RestartRequested) StartAgain(Environment.ProcessPath, args, folders);
        return exitCode;
    }

    // Avalonia 的設計工具用這個方法建立程式
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();

    /// <summary>
    /// 這次啟動要不要打開視窗。開機啟動帶 <c>--background</c>，只常駐。程式當掉後使用者點舊的通知，Windows 用 <c>-Embedding</c> 啟動，
    /// 接著觸發點擊，由點擊決定要開網頁還是清單。
    /// </summary>
    internal static bool OpensWindow(string[] args) => !args.Any(HidesWindow);

    /// <summary>重新啟動時給新的那一份的參數：拿掉 <c>-Embedding</c> 和 <c>--background</c>，打開視窗，其他照舊。</summary>
    internal static string[] RestartArguments(string[] args) => [.. args.Where(a => !HidesWindow(a))];

    /// <summary>Windows 因為點了舊的通知而啟動，但是這個資料夾從來沒有啟動過。</summary>
    internal static bool IsClickBeforeFirstStart(string[] args, AppFolders folders) =>
        IsStartedByClick(args) && !File.Exists(AppServices.SettingsFile(folders));

    /// <summary>
    /// 用 <see cref="RestartArguments"/> 啟動新的一份。這一份已經關好了，沒有畫面可以說明，所以啟動失敗只記到 log，不丟例外。
    /// </summary>
    /// <param name="executable">程式的完整路徑，平常是 <see cref="Environment.ProcessPath"/>，可能是 null。</param>
    /// <param name="args">這一份的啟動參數。</param>
    /// <param name="folders">程式的資料夾，log 寫在裡面。</param>
    internal static void StartAgain(string? executable, string[] args, AppFolders folders)
    {
        try
        {
            if (executable is null) throw new InvalidOperationException("不知道程式的位置。");

            var start = new ProcessStartInfo(executable) { UseShellExecute = false };
            foreach (var argument in RestartArguments(args)) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
        }
        catch (Exception error)
        {
            // AppServices 已經收掉了。一個資料夾只能有一個 FileLog，這時候沒有別人在寫
            new FileLog(Path.Combine(folders.Data, "logs"), TimeProvider.System).Write("主程式", $"重新啟動失敗。{ErrorText.WithoutMessages(error)}");
        }
    }

    private static bool IsStartedByClick(string[] args) => args.Any(IsClick);

    private static bool HidesWindow(string argument) => argument == "--background" || IsClick(argument);

    private static bool IsClick(string argument) => argument.Equals("-Embedding", StringComparison.OrdinalIgnoreCase);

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
