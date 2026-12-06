using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Labs.Notifications;
using DeskKit.Core.Storage;
using DeskKit.Platform;
using DeskNotifier.Core;

namespace DeskNotifier.App;

internal static class Program
{
    // 重新啟動時，新的一份用這個參數知道要等哪一份結束
    private const string AfterArgument = "--after";

    private static readonly TimeSpan LongestWaitForPreviousRun = TimeSpan.FromSeconds(10);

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

        WaitForPreviousRun(args, folders, WaitForExit);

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

    /// <summary>
    /// 重新啟動時給新的那一份的參數：拿掉 <c>-Embedding</c> 和 <c>--background</c>，打開視窗。
    /// 上一次重新啟動帶的 <c>--after</c> 和它的值也拿掉，其他照舊。
    /// </summary>
    internal static string[] RestartArguments(string[] args)
    {
        var kept = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == AfterArgument) i++;
            else if (!HidesWindow(args[i])) kept.Add(args[i]);
        }

        return [.. kept];
    }

    /// <summary>啟動新的一份要用的設定：<see cref="RestartArguments"/> 再加上 <c>--after</c> 和這一份的 process id。</summary>
    /// <param name="executable">程式的完整路徑。</param>
    /// <param name="args">這一份的啟動參數。</param>
    internal static ProcessStartInfo RestartStart(string executable, string[] args)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        foreach (var argument in RestartArguments(args)) start.ArgumentList.Add(argument);
        start.ArgumentList.Add(AfterArgument);
        start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        return start;
    }

    /// <summary>
    /// 重新啟動的新一份：等 <c>--after</c> 寫的上一份結束，最多 10 秒，等不到就記到 log 繼續啟動。
    /// 上一份放掉 <see cref="SingleInstance"/> 之後還要一下子才結束，這段時間插件的 DLL 還鎖著，刪不掉換下來的舊資料夾。
    /// 沒有 <c>--after</c>、值不是 process id、或是自己的 id，就不等。只會等，不會對那個程式做任何事。
    /// </summary>
    /// <param name="args">這一份的啟動參數。</param>
    /// <param name="folders">程式的資料夾，log 寫在裡面。</param>
    /// <param name="waitForExit">等某個 process 結束，參數是 id 和最久等多久，結束了回傳 true。平常是 <see cref="WaitForExit"/>。</param>
    internal static void WaitForPreviousRun(string[] args, AppFolders folders, Func<int, TimeSpan, bool> waitForExit)
    {
        var at = Array.IndexOf(args, AfterArgument);
        if (at < 0 || at + 1 >= args.Length) return;
        if (!int.TryParse(args[at + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id == Environment.ProcessId) return;

        // 還沒有 AppServices，而上一份已經收掉它的 FileLog，所以自己開一個
        if (!waitForExit(id, LongestWaitForPreviousRun))
            Log(folders).Write("主程式", $"重新啟動時，上一份 {LongestWaitForPreviousRun.TotalSeconds:0} 秒內沒有結束，不等了。");
    }

    /// <summary>等一個 process 結束。</summary>
    /// <param name="processId">要等的 process id。</param>
    /// <param name="timeout">最久等多久。</param>
    /// <returns>結束了，或是找不到、不能等，都是 true。等到時限還沒結束是 false。</returns>
    internal static bool WaitForExit(int processId, TimeSpan timeout)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.WaitForExit(timeout);
        }
        catch (ArgumentException)
        {
            // 已經結束了
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            // 別的帳號的程式不讓我們等，那不會是上一份
            return true;
        }
    }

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

            using var process = Process.Start(RestartStart(executable, args));
        }
        catch (Exception error)
        {
            // AppServices 已經收掉了。一個資料夾只能有一個 FileLog，這時候沒有別人在寫
            Log(folders).Write("主程式", $"重新啟動失敗。{ErrorText.WithoutMessages(error)}");
        }
    }

    private static FileLog Log(AppFolders folders) => new(Path.Combine(folders.Data, "logs"), TimeProvider.System);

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
