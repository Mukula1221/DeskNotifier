using System.Runtime.Versioning;
using DeskKit.Core.Storage;
using DeskKit.UI;
using DeskNotifier.Core;
using Microsoft.Win32;

namespace DeskNotifier.App.Updates;

/// <summary>
/// 解除安裝前 Velopack 叫起程式時做的事：清掉開機啟動和系統通知的登記（設計第 15 節）。
/// 資料資料夾、認證管理員的密碼、Windows「通知」設定裡的開關都不動。
/// 同一台電腦的 portable 版用同一個名稱登記，所以只清指到安裝資料夾裡的。
/// </summary>
[SupportedOSPlatform("windows")]
internal static class UninstallHook
{
    private const string LogSource = "解除安裝";
    private const string Startup = "開機啟動";
    private const string Sandboxes = "插件沙箱的登記";

    /// <summary>開機啟動和通知登記在 HKCU 底下的位置。測試換成自己的，才不會動到這台電腦真的登記。</summary>
    /// <param name="RunKey">開機啟動。</param>
    /// <param name="ApprovedKey">工作管理員的啟動開關。</param>
    /// <param name="ClassesKey">通知登記所在的 Classes。</param>
    internal sealed record Places(string RunKey, string ApprovedKey, string ClassesKey)
    {
        /// <summary>Windows 真正的位置，和 <c>WindowsStartup</c>、通知套件寫的一樣。</summary>
        internal static Places Windows { get; } = new(
            @"Software\Microsoft\Windows\CurrentVersion\Run",
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
            @"Software\Classes")
        {
            UninstallKey = $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{Core.Updates.DeskNotifierReleases.PackageId}",
        };

        /// <summary>系統「安裝的應用程式」裡安裝版的那一筆。null 的話不看也不改。</summary>
        internal string? UninstallKey { get; init; }
    }

    /// <summary>清掉平常那一份（預設資料資料夾）的登記。</summary>
    /// <param name="installRoot">Velopack 的安裝資料夾，例如 <c>%LOCALAPPDATA%\DeskNotifierApp</c>。</param>
    internal static void Run(string installRoot)
    {
        var folders = AppFolders.FromArguments([]);
        Run(installRoot, folders.InstanceName, folders.Data, Places.Windows, TimeProvider.System);
    }

    /// <summary>
    /// 開機啟動的程式在 <paramref name="installRoot"/> 裡，或沒有開機啟動時，刪掉開機啟動和工作管理員的開關。
    /// 點通知要啟動的程式在 <paramref name="installRoot"/> 裡時，刪掉通知的兩個登記。
    /// 每一處失敗都只寫 log，接著做下一處，不丟例外。
    /// </summary>
    /// <param name="installRoot">安裝資料夾。</param>
    /// <param name="name">登記用的名稱。</param>
    /// <param name="dataFolder">資料資料夾，log 寫在裡面的 <c>logs</c>。不存在的話不寫 log，也不建立。</param>
    /// <param name="places">registry 的位置。</param>
    /// <param name="time">log 的時間。</param>
    /// <returns>沒有清掉的是哪幾樣，可以直接顯示。都清掉了是空的。</returns>
    internal static IReadOnlyList<string> Run(string installRoot, string name, string dataFolder, Places places, TimeProvider time)
    {
        ArgumentException.ThrowIfNullOrEmpty(installRoot);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(dataFolder);
        ArgumentNullException.ThrowIfNull(places);
        ArgumentNullException.ThrowIfNull(time);

        // FileLog 會建立資料夾。使用者可能已經自己刪掉資料，不能幫他建一個空的回來
        var log = Directory.Exists(dataFolder) ? new FileLog(Path.Combine(dataFolder, DataFiles.Logs), time) : null;

        var left = new List<string>();
        var startupIsOurs = false;
        Try(log, left, Startup, () => startupIsOurs = IsOurs(StartupProgram(places.RunKey, name), installRoot, log, Startup));
        if (startupIsOurs)
        {
            Try(log, left, Startup, () => DeleteValue(places.RunKey, name));
            Try(log, left, "工作管理員的啟動開關", () => DeleteValue(places.ApprovedKey, name));
        }

        Try(log, left, "通知的登記", () => ToastRegistration.Remove(
            name,
            program => program is not null && IsOurs(program, installRoot, log, "點通知要啟動的程式"),
            places.ClassesKey));

        // 插件的 AppContainer 是這個使用者的設定，留著也沒有程式會用
        Try(log, left, Sandboxes, () =>
        {
            if (!Plugins.SandboxedPluginLauncher.DeleteAll(dataFolder, log)) left.Add(Sandboxes);
        });
        return left;
    }

    // 沒有開機啟動時也算：工作管理員的開關少了開機啟動就沒有用，留著只會在清單上多一列
    private static bool IsOurs(string? program, string installRoot, FileLog? log, string what)
    {
        if (program is null || InstallPlace.IsInsideOrSame(program, installRoot)) return true;

        log?.Write(LogSource, $"{what}是 {program}，不在安裝資料夾裡，可能是 portable 版，留著不刪");
        return false;
    }

    /// <summary>開機啟動登記的是哪一支程式，沒有登記是 null。</summary>
    internal static string? StartupProgram(string runKey, string name)
    {
        using var run = Registry.CurrentUser.OpenSubKey(runKey);
        if (run?.GetValue(name) is not string command) return null;

        // WindowsStartup 寫的是 "路徑" 參數
        var trimmed = command.TrimStart();
        if (trimmed.StartsWith('"'))
        {
            var end = trimmed.IndexOf('"', 1);
            return end < 0 ? trimmed[1..] : trimmed[1..end];
        }

        var space = trimmed.IndexOf(' ');
        return space < 0 ? trimmed : trimmed[..space];
    }

    private static void DeleteValue(string keyPath, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }

    // Velopack 只給 30 秒，而且解除安裝不能因為少一個值或一處刪不掉就停下來，所以每一步的任何例外都記下來接著做
    private static void Try(FileLog? log, List<string> left, string what, Action step)
    {
        try
        {
            step();
        }
        catch (Exception error)
        {
            log?.Write(LogSource, error);
            left.Add(what);
        }
    }
}
