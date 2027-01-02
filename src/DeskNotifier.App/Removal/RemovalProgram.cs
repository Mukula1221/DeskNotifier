using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using DeskKit.Core.Secrets;
using DeskKit.Platform;
using DeskNotifier.App.Updates;
using DeskNotifier.App.ViewModels;
using DeskNotifier.App.Views;

namespace DeskNotifier.App.Removal;

/// <summary>
/// 移除程式。執行檔就是主程式，檔名是 <c>Uninstall</c> 或帶著 <see cref="Argument"/> 就走這裡。
/// 在程式資料夾裡刪不掉自己，所以先把整個程式資料夾複製到暫存資料夾，由那一份打開視窗，關掉之後再刪掉暫存的那一份。
/// </summary>
internal static class RemovalProgram
{
    /// <summary>打開移除視窗。macOS 沒有另外的執行檔，由主程式帶這個參數啟動自己。</summary>
    internal const string Argument = "--remove";

    /// <summary>暫存資料夾裡的那一份用這個參數知道要移除哪裡，後面接程式的資料夾。</summary>
    internal const string FromArgument = "--remove-from";

    private const string TemporaryPrefix = "DeskNotifier-remove-";

    // 這一份關掉之後還要再刪一次的檔案。macOS 會在程式關掉時寫偏好設定，移除程式和主程式用的是同一個檔案
    private static IReadOnlyList<string> _writtenOnExit = [];

    /// <summary>要打開移除視窗，不是主程式。</summary>
    /// <param name="processPath">執行檔的路徑。</param>
    /// <param name="args">啟動參數。</param>
    internal static bool IsRequested(string? processPath, string[] args) =>
        string.Equals(Path.GetFileName(processPath), RemovalPlace.UninstallerName, StringComparison.OrdinalIgnoreCase) || args.Contains(Argument) || args.Contains(FromArgument);

    /// <summary>從主程式打開移除視窗，例如「設定」畫面的按鈕。</summary>
    /// <param name="place">要移除的那一份，也就是現在這一份。</param>
    /// <param name="folders">現在這一份的資料夾。換過的話要帶給移除程式，不然移除的會是平常那一份的設定。</param>
    /// <exception cref="Win32Exception">打不開。</exception>
    internal static void Open(RemovalPlace place, AppFolders folders)
    {
        var program = place.Kind == RemovalKind.Mac ? Environment.ProcessPath! : Path.Combine(place.Root, "current", RemovalPlace.UninstallerName);

        // 開機啟動的參數裡有 --background，其他的是換過的資料夾和 Releases
        using var started = Process.Start(new ProcessStartInfo(program, [Argument, .. folders.StartupArgumentList.Where(a => a != "--background")]) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
    }

    /// <summary>執行移除程式，做完才回來。</summary>
    /// <param name="args">啟動參數。</param>
    /// <param name="showWindow">打開 <see cref="App.Removal"/> 或 <see cref="App.StartProblem"/> 的視窗，關掉才回來。</param>
    internal static int Run(string[] args, Func<int> showWindow)
    {
        AppFolders folders;
        try
        {
            folders = AppFolders.FromArguments(args);
        }
        catch (ArgumentException error)
        {
            App.StartProblem = error.Message;
            return showWindow();
        }

        var at = Array.IndexOf(args, FromArgument);
        if (at < 0) return StartCopy(args, showWindow);
        try
        {
            return ShowRemoval(at + 1 < args.Length ? args[at + 1] : "", folders, showWindow);
        }
        finally
        {
            // 取消、已經有別的移除視窗，或找不到要移除的，也都要刪掉暫存的這一份
            DeleteThisCopy();
        }
    }

    private static int StartCopy(string[] args, Func<int> showWindow)
    {
        if (RemovalPlace.Find(AppContext.BaseDirectory) is not { } place)
        {
            App.StartProblem = "這一份 Desk Notifier 不是安裝的，也不是解壓縮出來的，不能自動移除。";
            return showWindow();
        }

        string? copy = null;
        try
        {
            copy = Directory.CreateTempSubdirectory(TemporaryPrefix).FullName;
            var program = place.Kind == RemovalKind.Mac ? CopyMac(place.Root, copy) : CopyWindows(Path.Combine(place.Root, "current"), copy);

            // 工作資料夾不能留在程式資料夾，不然刪不掉
            using var started = Process.Start(new ProcessStartInfo(program, [.. args.Where(a => a != Argument), FromArgument, place.Root]) { UseShellExecute = false, WorkingDirectory = copy });
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            if (copy is not null) Delete(copy, []);
            App.StartProblem = $"移除程式打不開，什麼都沒有刪除。\n\n{error.Message}";
            return showWindow();
        }
    }

    private static int ShowRemoval(string root, AppFolders folders, Func<int> showWindow)
    {
        if (root.Length == 0 || RemovalPlace.At(root) is not { } place)
        {
            App.StartProblem = "找不到要移除的 Desk Notifier，可能已經移除了。";
            return showWindow();
        }

        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return showWindow();

        // 只開一個移除視窗，再打開一次就把它叫到前面
        using var only = SingleInstance.TryStart($"{folders.InstanceName}-remove", App.ShowWindowFromAnotherStart);
        if (only is null) return 0;

        var targets = RemovalTargets.ForThisSystem(folders.InstanceName);
        ISecretStore secrets = OperatingSystem.IsWindows() ? new WindowsSecretStore(folders.InstanceName) : new MacSecretStore(folders.InstanceName);
        using var removal = new ProgramRemoval(place, folders, targets, secrets, TimeProvider.System) { StartsWithSystem = () => StartsWithSystem(place, folders) };
        removal.StartedAgain += App.ShowWindowFromAnotherStart;

        var info = RemovalInfo.Read(folders);
        var other = OperatingSystem.IsWindows() ? RemovalInfo.FindOtherCopy(place, folders.InstanceName, UninstallHook.Places.Windows) : null;
        App.Removal = () => new RemovalWindow(
            new RemovalViewModel(removal.RunAsync, info.Connections, other, ManualSteps.For(folders, targets.ToastSettingsKey), Path.Combine(folders.Data, ManualSteps.FileName)), info.Appearance);
        var exitCode = showWindow();
        if (removal.RemovedEverything) _writtenOnExit = targets.SystemFiles;
        return exitCode;
    }

    private static bool StartsWithSystem(RemovalPlace place, AppFolders folders)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return new WindowsStartup(folders.InstanceName, Path.Combine(place.Root, "current", "DeskNotifier.exe"), folders.StartupArguments).IsEnabled;
            return OperatingSystem.IsMacOS() && new MacStartup(PlatformServices.MacStartupLabel(folders.InstanceName), Path.Combine(place.Root, "Contents", "MacOS", "DeskNotifier"), folders.StartupArgumentList).IsEnabled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // 讀不到就當成沒有開，裝回來之後可以自己打開
            return false;
        }
    }

    private static string CopyWindows(string programFolder, string copy)
    {
        foreach (var folder in Directory.EnumerateDirectories(programFolder, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(copy, Path.GetRelativePath(programFolder, folder)));
        foreach (var file in Directory.EnumerateFiles(programFolder, "*", SearchOption.AllDirectories)) File.Copy(file, Path.Combine(copy, Path.GetRelativePath(programFolder, file)));
        return Path.Combine(copy, RemovalPlace.UninstallerName);
    }

    // .app 裡有連結和執行權限，.NET 的複製不會保留，所以用系統的 cp
    private static string CopyMac(string app, string copy)
    {
        using var copying = Process.Start(new ProcessStartInfo("/bin/cp", ["-R", app, copy]) { UseShellExecute = false })!;
        copying.WaitForExit();
        if (copying.ExitCode != 0) throw new IOException($"cp 失敗（{copying.ExitCode}）");
        return Path.Combine(copy, Path.GetFileName(app), "Contents", "MacOS", "DeskNotifier");
    }

    private static void DeleteThisCopy()
    {
        var temporary = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        var copy = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        while (copy is not null && !copy.Name.StartsWith(TemporaryPrefix, StringComparison.Ordinal)) copy = copy.Parent;

        // macOS 的 /var 是連到 /private/var 的連結，執行檔的路徑會是後者
        if (copy?.Parent is { } parent && (InstallPlace.IsInsideOrSame(parent.FullName, temporary) || InstallPlace.IsInsideOrSame(parent.FullName, "/private" + temporary)))
            Delete(copy.FullName, _writtenOnExit);
    }

    // 程式結束之後才刪得掉自己，所以交給系統的 shell，每秒試一次，最多 30 次。路徑用環境變數或參數傳，不用擔心裡面有特殊的字。
    // cmd 和 ping 要寫完整路徑：Windows 會先找目前的資料夾，也就是誰都能放檔案的暫存資料夾
    internal static ProcessStartInfo DeleteLater(string copy, IReadOnlyList<string> files)
    {
        var delete = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            {
                Arguments = $"/d /c for /l %i in (1,1,30) do @(rmdir /s /q \"%DESKNOTIFIER_COPY%\" 2>nul & if not exist \"%DESKNOTIFIER_COPY%\" (exit) else (\"{Path.Combine(Environment.SystemDirectory, "PING.EXE")}\" -n 2 127.0.0.1 >nul))",
            }
            : new ProcessStartInfo("/bin/sh", ["-c", "for i in $(seq 30); do sleep 1; rm -rf \"$@\" && exit; done", "sh", copy, .. files]);
        delete.UseShellExecute = false;
        delete.CreateNoWindow = true;
        delete.WorkingDirectory = Path.GetTempPath();
        delete.Environment["DESKNOTIFIER_COPY"] = copy;
        return delete;
    }

    private static void Delete(string copy, IReadOnlyList<string> files)
    {
        try
        {
            using var started = Process.Start(DeleteLater(copy, files));
        }
        catch (Win32Exception)
        {
            // 留在暫存資料夾，系統清暫存檔時會清掉。不影響移除的結果，不用讓使用者看到錯誤
        }
    }
}
