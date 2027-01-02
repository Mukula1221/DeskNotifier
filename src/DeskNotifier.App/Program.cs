using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Labs.Notifications;
using DeskKit.Core.Storage;
using DeskKit.Platform;
using DeskKit.UI;
using DeskKit.Updates;
using DeskNotifier.App.Removal;
using DeskNotifier.App.Updates;
using DeskNotifier.Core;
using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Updates;
using Velopack;
using Velopack.Locators;

namespace DeskNotifier.App;

internal static class Program
{
    /// <summary>重新啟動時，新的一份用這個參數知道要等哪一份結束。</summary>
    internal const string AfterArgument = "--after";

    private const string UpdateLogSource = "主程式更新";

    private static readonly TimeSpan LongestWaitForPreviousRun = TimeSpan.FromSeconds(10);

    [STAThread]
    public static int Main(string[] args)
    {
        // 移除程式就是這一支換了檔名。Velopack 不會用這個檔名或參數叫起來，所以在它前面分出去，不會碰到主程式的任何東西
        if (RemovalProgram.IsRequested(Environment.ProcessPath, args)) return RemovalProgram.Run(args, () => Run(args, folders: null));

        // Velopack 規定放第一行。安裝、換版本、解除安裝時 Velopack 帶特殊參數叫起來，Run() 做完 hook 就結束程式，
        // 不會往下拿 SingleInstance、建立資料檔。換版本由下面自己決定時機，所以關掉 Velopack 的自動換
        var updateLog = new VelopackLog(DataFolderForLog(args), TimeProvider.System);
        var velopack = VelopackApp.Build().SetAutoApplyOnStartup(false).SetLogger(updateLog);
        if (OperatingSystem.IsWindows()) velopack = velopack.OnBeforeUninstallFastCallback(_ => BeforeUninstall());
        // 設計第 4 節：啟動多花的時間上限 150 毫秒。記下來，驗收時看 log 就量得到真的程式
        // vpk pack 會掃 Main 找直接呼叫的 Run()，找不到就不打包，所以不能把 Run 包成 delegate 傳出去
        var velopackStarted = TimeProvider.System.GetTimestamp();
        velopack.Run();
        UpdateLaunch.LogElapsed("VelopackApp.Run()", velopackStarted, updateLog, TimeProvider.System);

        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
        {
            App.StartProblem = App.NotSupported;
            return Run(args, folders: null);
        }

        if (InstallPlace.IsTemporaryCopy(AppContext.BaseDirectory))
        {
            App.StartProblem = InstallPlace.MoveFirst;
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

        // 從 bin 執行的開發版 Velopack 認不得，root 是 null，不檢查位置也不更新
        var host = VelopackLocator.IsCurrentSet ? new VelopackHost(VelopackLocator.Current, DeskNotifierReleases.PackageId) : null;
        var root = host is { IsInstalled: true } ? host.RootAppDir : null;

        // 要在建立任何資料檔之前擋，不然解除安裝時會連剛建立的資料一起刪掉
        if (root is not null && InstallPlace.Overlaps(root, folders.Data))
        {
            App.StartProblem = InstallPlace.Problem;
            return Run(args, folders: null);
        }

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

        var updates = host is not null && HostUpdatePolicy.IsEnabled(host.IsInstalled, folders);
        int exitCode;
        using (instance)
        {
            if (instance is null)
            {
                // 舊的解壓縮版還開著的話，視窗交給它，使用者看到的會是舊版，不知道為什麼
                if (root is not null && OtherCopy.AnyOutside(root))
                {
                    App.StartProblem = OtherCopy.Problem;
                    return Run(args, folders: null);
                }

                return 0;
            }

            // 拿到 SingleInstance 才換：Velopack 換版本時會結束安裝資料夾裡所有的程式
            if (updates && ApplyAtStart(host!, folders, args)) return 0;

            App.Folders = folders;
            App.OpensWindow = OpensWindow(args);
            App.Host = updates ? host : null;
            App.UpdateLog = updateLog;
            exitCode = Run(args, folders);
        }

        // 要等 SingleInstance 放掉才啟動，不然新的那一份會以為已經有一份在執行，把視窗交給這一份就結束
        if (App.UpdateRequested)
        {
            // 換不了就打開舊版，使用者按了按鈕，不能什麼都沒出現
            if (!ApplyRequested(App.Host, folders, args)) StartAgain(Environment.ProcessPath, args, folders);
        }
        else if (App.RestartRequested)
        {
            StartAgain(Environment.ProcessPath, args, folders);
        }

        return exitCode;
    }

    // Avalonia 的設計工具用這個方法建立程式
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().With(new MacOSPlatformOptions
    {
        // 視窗打開時才出現在 Dock，由 App 決定。選單的英文項目換成 MacMenu
        ShowInDock = false,
        DisableDefaultApplicationMenuItems = true,
    });

    /// <summary>
    /// 這次啟動要不要打開視窗。開機啟動帶 <c>--background</c>，只常駐。程式當掉後使用者點舊的通知，Windows 用 <c>-Embedding</c> 啟動，
    /// 接著觸發點擊，由點擊決定要開網頁還是清單。
    /// </summary>
    internal static bool OpensWindow(string[] args) => !args.Any(HidesWindow);

    /// <summary>
    /// 重新啟動時給新的那一份的參數：拿掉 <c>-Embedding</c> 和 <c>--background</c>，打開視窗。
    /// 上一次重新啟動帶的 <c>--after</c> 和它的值也拿掉，其他照舊。
    /// </summary>
    internal static string[] RestartArguments(string[] args) => [.. UpdateLaunch.StartArguments(args).Where(a => !HidesWindow(a))];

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
            folders.OpenLog(TimeProvider.System).Write("主程式", $"重新啟動時，上一份 {LongestWaitForPreviousRun.TotalSeconds:0} 秒內沒有結束，不等了。");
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
            folders.OpenLog(TimeProvider.System).Write("主程式", $"重新啟動失敗。{ErrorText.WithoutMessages(error)}");
        }
    }

    // 解除安裝前 Velopack 帶特殊參數叫起安裝資料夾 current 裡的這支程式，做完就結束
    private static void BeforeUninstall()
    {
        // Velopack 只在 Windows 呼叫，分析器看不出來
        if (!OperatingSystem.IsWindows()) return;

        // 文件沒寫 hook 執行時 locator 設好了沒有。安裝版的程式一定在「安裝資料夾\current」裡，上一層就是安裝資料夾
        var root = VelopackLocator.IsCurrentSet ? VelopackLocator.Current.RootAppDir : null;
        root ??= Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        if (root is not null) UninstallHook.Run(root);
    }

    // 這時候資料夾的參數還沒檢查，參數錯的話先寫到預設的資料夾，接著會顯示參數的問題
    private static string DataFolderForLog(string[] args)
    {
        try
        {
            return AppFolders.FromArguments(args).Data;
        }
        catch (ArgumentException)
        {
            return AppFolders.FromArguments([]).Data;
        }
    }

    // 設計第 11.4 節 B：拿到 SingleInstance 之後、建立畫面之前
    private static bool ApplyAtStart(VelopackHost host, AppFolders folders, string[] args)
    {
        var log = folders.OpenLog(TimeProvider.System);
        try
        {
            var applyLog = HostApplyLog.Open(folders.Data);
            applyLog.RecordStart(PluginManager.HostVersion);
            var pending = host.Pending;
            return pending is not null
                && UpdateLaunch.ApplyAtStart(args, pending, PluginManager.HostVersion, applyLog)
                && Apply(host, folders, applyLog, pending, UpdateLaunch.StartArguments(args), byUser: false, log);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // host-update.json 讀寫不了，這次照常用舊版啟動，下次再看
            log.Write(UpdateLogSource, ex);
            return false;
        }
    }

    // 設計第 11.4 節 A：使用者按了「重新啟動並更新」，畫面和插件都已經關好
    private static bool ApplyRequested(VelopackHost? host, AppFolders folders, string[] args)
    {
        var log = folders.OpenLog(TimeProvider.System);
        if (host?.Pending is not { } pending)
        {
            log.Write(UpdateLogSource, "按了重新啟動並更新，但是沒有準備好的新版");
            return false;
        }

        try
        {
            // HostUpdates 開著時寫過 host-update.json，要重新讀
            return Apply(host, folders, HostApplyLog.Open(folders.Data), pending, RestartArguments(args), byUser: true, log);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Write(UpdateLogSource, ex);
            return false;
        }
    }

    // 先備份資料檔再交給 Velopack。失敗的原因記在 host-update.json，「版本」區塊看得到
    private static bool Apply(VelopackHost host, AppFolders folders, HostApplyLog applyLog, Version target, string[] restartArgs, bool byUser, FileLog log)
    {
        try
        {
            DataBackup.Create(folders.Data, target, BackedUpData.Files, BackedUpData.Folders, log);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Write(UpdateLogSource, ex);
            applyLog.RecordFailure(target, HostApplyLog.BackupProblem(ex), counts: !byUser);
            return false;
        }

        applyLog.MarkApplying(target);
        try
        {
            host.Apply(target, restartArgs);
        }
        // Velopack 開不了 Update.exe 時丟什麼例外，文件沒有寫，一律當成換不上去，照常用舊版啟動
        catch (Exception ex)
        {
            log.Write(UpdateLogSource, ex);
            applyLog.RecordFailure(target, HostApplyLog.NotApplied, counts: !byUser);
            return false;
        }

        log.Write(UpdateLogSource, $"資料備份好了，交給 Velopack 換到 {target}");
        return true;
    }

    /// <summary>Windows 因為點了舊的通知而啟動，帶 <c>-Embedding</c>，不分大小寫。</summary>
    internal static bool IsStartedByClick(string[] args) => args.Any(IsClick);

    private static bool HidesWindow(string argument) => argument == "--background" || IsClick(argument);

    private static bool IsClick(string argument) => argument.Equals("-Embedding", StringComparison.OrdinalIgnoreCase);

    private static int Run(string[] args, AppFolders? folders)
    {
        var builder = BuildAvaloniaApp();

        // 不能啟動的時候只顯示原因，不要登記系統通知
        if (folders is not null)
        {
            builder = builder.WithToasts(new AppNotificationOptions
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
