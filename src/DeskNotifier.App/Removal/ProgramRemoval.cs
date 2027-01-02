using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security;
using DeskKit.Core.Secrets;
using DeskKit.Platform;
using DeskKit.UI;
using DeskNotifier.App.Updates;
using DeskNotifier.Core;
using Microsoft.Win32;

namespace DeskNotifier.App.Removal;

/// <summary>一樣沒有刪掉的東西。</summary>
/// <param name="What">是什麼，可以直接顯示。</param>
/// <param name="Where">在哪裡：資料夾，或系統裡放密碼和登記的地方。</param>
internal sealed record RemovalFailure(string What, string Where);

/// <summary>移除的結果。</summary>
/// <param name="CouldClose">Desk Notifier 關掉了。false 的話什麼都沒有刪。</param>
/// <param name="Failures">沒有刪掉的，照順序。都刪掉了是空的。</param>
/// <param name="KeptFolders">裡面有使用者自己的檔案，所以留著的資料夾：免安裝版的，和使用者自己選的資料資料夾。沒有留是空的。</param>
internal sealed record RemovalResult(bool CouldClose, IReadOnlyList<RemovalFailure> Failures, IReadOnlyList<string> KeptFolders);

/// <summary>
/// 移除程式，照設計文件「順序」那一節。要從別的資料夾執行，不然刪不掉自己。
/// 有一樣刪不掉時接著刪別的，可以再呼叫一次 <see cref="RunAsync"/>，只會做還沒做完的。
/// </summary>
/// <param name="place">要移除的那一份程式。</param>
/// <param name="folders">那一份的資料夾。</param>
/// <param name="targets">登記和 log 的位置。</param>
/// <param name="secrets">密碼庫。</param>
/// <param name="time">log 的時間。</param>
internal sealed class ProgramRemoval(RemovalPlace place, AppFolders folders, RemovalTargets targets, ISecretStore secrets, TimeProvider time) : IDisposable
{
    private const string RegistryPlace = "登錄檔";

    // 免安裝版解開的檔案，和程式自己放進去的。其他的是使用者的
    private static readonly string[] PortableFiles = ["current", "packages", ".portable", .. RemovalPlace.OutsidePrograms];

    private IDisposable? _instance;
    private bool? _dataIsOurs;

    /// <summary>移除時使用者又打開 Desk Notifier。不會真的啟動，要把移除的視窗叫到前面。在別的執行緒上觸發。</summary>
    internal event Action? StartedAgain;

    /// <summary>關掉這一份的程式，看 <see cref="QuitRequest.CloseAll"/>。</summary>
    internal Func<RemovalPlace, TimeSpan, bool> CloseAll { get; init; } = QuitRequest.CloseAll;

    /// <summary>還有別的資料夾的 Desk Notifier 開著，參數是這一份的資料夾。</summary>
    internal Func<string, bool> AnotherIsOpen { get; init; } = root => OtherCopy.AnyOutside(root, "DeskNotifier");

    /// <summary>這一份現在開機會自動啟動。移除會刪掉登記，所以先看。</summary>
    internal Func<bool> StartsWithSystem { get; init; } = () => false;

    /// <summary>叫安裝工具刪掉安裝資料夾，參數是安裝資料夾和最久等多久。</summary>
    internal Action<string, TimeSpan> Uninstall { get; init; } = RunInstaller;

    /// <summary>做過完整移除。</summary>
    internal bool RemovedEverything { get; private set; }

    /// <summary>移除。在背景執行，不會丟例外。</summary>
    /// <param name="keepData">留著設定、通知、插件和密碼。</param>
    internal Task<RemovalResult> RunAsync(bool keepData) => Task.Run(() => Run(keepData));

    /// <summary>讓 Desk Notifier 又可以打開。</summary>
    public void Dispose() => _instance?.Dispose();

    private RemovalResult Run(bool keepData)
    {
        if (!CloseAll(place, targets.LongestClose) || !TakeInstance(mustHave: !keepData)) return new(false, [], []);

        var failures = new List<RemovalFailure>();
        var startsWithSystem = keepData && StartsWithSystem();
        RemoveRegistration(failures);
        var kept = new List<string?> { RemoveProgram(failures) };
        if (!keepData)
        {
            kept.Add(RemoveData(failures));
            RemovedEverything = true;
        }

        if (startsWithSystem) RememberStartup();

        // 兩份共用，開著的那一份會一直拿著 log
        if (!AnotherIsOpen(place.Root)) DeleteAll("安裝工具的紀錄", targets.InstallerFiles, failures);
        return new(true, failures, [.. kept.OfType<string>()]);
    }

    // 拿著之後 Desk Notifier 打不開，移除到一半才不會又寫檔。另一份開著時拿不到，要刪設定的話得先請它結束
    private bool TakeInstance(bool mustHave)
    {
        if (_instance is not null) return true;
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return true;
        var watch = Stopwatch.StartNew();
        do
        {
            if (mustHave) QuitRequest.Ask(folders.InstanceName);
            _instance = SingleInstance.TryStart(folders.InstanceName, () => StartedAgain?.Invoke());
        }
        while (_instance is null && mustHave && watch.Elapsed < targets.LongestClose);

        return _instance is not null || !mustHave;
    }

    private void RemoveRegistration(List<RemovalFailure> failures)
    {
        if (OperatingSystem.IsWindows() && targets.Registry is { } places)
        {
            failures.AddRange(UninstallHook.Run(place.Root, folders.InstanceName, folders.Data, places, time).Select(what => new RemovalFailure(what, RegistryPlace)));
            if (!DeleteNamelessToast(places)) failures.Add(new("通知的登記", RegistryPlace));
        }
        else if (targets.StartupFile is { } file && !DeleteFile(file))
        {
            failures.Add(new("開機啟動", file));
        }
    }

    // 程式正常結束時，通知套件會刪掉「點通知要啟動哪個程式」，只留下名稱。UninstallHook 看不出是哪一份的，所以留著。
    // 拿得到 SingleInstance 代表沒有別人正在用這個名稱，也沒有登記另一份的話，就是這一份的
    [SupportedOSPlatform("windows")]
    private bool DeleteNamelessToast(UninstallHook.Places places)
    {
        try
        {
            if (RemovalInfo.FindOtherCopy(place, folders.InstanceName, places) is null && _instance is not null)
                ToastRegistration.Remove(folders.InstanceName, program => program is null, places.ClassesKey);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    // 裝回來第一次打開時恢復，看 AppServices.TakeReinstalled
    private void RememberStartup()
    {
        try
        {
            if (Directory.Exists(folders.Data)) File.WriteAllText(Path.Combine(folders.Data, DataFiles.RestoreStartup), "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 記不住的話，裝回來之後要自己到「設定」打開。不影響移除
        }
    }

    private void DeleteAll(string what, IReadOnlyList<string> paths, List<RemovalFailure> failures)
    {
        foreach (var path in paths)
        {
            if (!Delete(path)) failures.Add(new(what, path));
        }
    }

    private string? RemoveProgram(List<RemovalFailure> failures)
    {
        if (!Directory.Exists(place.Root)) return null;
        var failed = new RemovalFailure("程式", place.Root);

        // 資料放在程式資料夾裡面的話，會連資料一起刪掉
        if (InstallPlace.Overlaps(place.Root, folders.Data))
        {
            failures.Add(failed);
            return null;
        }

        if (place.Kind == RemovalKind.Portable) return RemovePortable(failures);
        if (place.Kind == RemovalKind.Installed) Uninstall(place.Root, targets.LongestUninstall);
        else DeleteFolder(place.Root);
        if (Directory.Exists(place.Root)) failures.Add(failed);
        return null;
    }

    private string? RemovePortable(List<RemovalFailure> failures)
    {
        foreach (var path in PortableFiles.Select(name => Path.Combine(place.Root, name)))
        {
            if (!Delete(path)) failures.Add(new("程式", path));
        }

        if (failures.Exists(f => f.Where.StartsWith(place.Root, StringComparison.Ordinal))) return null;
        if (Directory.EnumerateFileSystemEntries(place.Root).Any()) return place.Root;
        if (!DeleteFolder(place.Root)) failures.Add(new("程式的資料夾", place.Root));
        return null;
    }

    private string? RemoveData(List<RemovalFailure> failures)
    {
        const string what = "設定和通知";
        string? kept = null;
        if (Directory.Exists(folders.Data))
        {
            // 啟動參數可能指到別的資料夾。刪到一半再來一次時，認得出來的檔案可能已經刪掉了，所以只看第一次
            _dataIsOurs ??= File.Exists(Path.Combine(folders.Data, DataFiles.Settings)) || File.Exists(Path.Combine(folders.Data, DataFiles.InstalledPlugins));

            // 資料夾是連結的話只會刪掉連結，裡面的東西還在連到的地方
            var target = Directory.ResolveLinkTarget(folders.Data, returnFinalTarget: true)?.FullName;
            if (_dataIsOurs == false) failures.Add(new(what, folders.Data));
            else if (!folders.IsDefaultData && target is null) kept = RemoveOwnData(what, failures);
            else if (!DeleteFolder(folders.Data)) failures.Add(new(what, folders.Data));
            else if (target is not null) failures.Add(new(what, target));
        }

        DeleteAll("系統的偏好設定", targets.SystemFiles, failures);
        if (!SecretNames.DeleteAll(secrets)) failures.Add(new("密碼", SystemText.Current.SecretPlace));
        if (OperatingSystem.IsWindows() && !DeleteToastSwitch()) failures.Add(new("系統「通知」設定裡的開關", RegistryPlace));
        return kept;
    }

    // 使用者自己選的資料夾可能還有別的檔案，只刪這個程式寫的。有剩的話回傳資料夾，留著
    private string? RemoveOwnData(string what, List<RemovalFailure> failures)
    {
        List<string> ours = [.. Directory.EnumerateFileSystemEntries(folders.Data).Where(path => OwnData.Contains(Path.GetFileName(path)))];
        var couldDelete = ours.Count(Delete) == ours.Count;
        if (couldDelete && Directory.EnumerateFileSystemEntries(folders.Data).Any()) return folders.Data;
        if (!couldDelete || !DeleteFolder(folders.Data)) failures.Add(new(what, folders.Data));
        return null;
    }

    [SupportedOSPlatform("windows")]
    private bool DeleteToastSwitch()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree($@"{targets.ToastSettingsKey}\{folders.InstanceName}", throwOnMissingSubKey: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    private bool Delete(string path) => Directory.Exists(path) ? DeleteFolder(path) : DeleteFile(path);

    // Directory.Delete 遇到連結只刪連結本身
    private bool DeleteFolder(string path) => Retry(() =>
    {
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    });

    private bool DeleteFile(string path) => Retry(() =>
    {
        if (File.Exists(path)) File.Delete(path);
    });

    // 刪不掉的最後會列給使用者看，所以這裡只回傳成不成功
    private bool Retry(Action delete)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                delete();
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (watch.Elapsed >= targets.LongestRetry) return false;
                Thread.Sleep(100);
            }
        }
    }

    // Velopack 會刪掉整個安裝資料夾、捷徑和「安裝的應用程式」裡的那一筆。它自己也在資料夾裡，結束之後幾秒才刪得掉，所以還要再等
    private static void RunInstaller(string root, TimeSpan longest)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            using var update = Process.Start(new ProcessStartInfo(Path.Combine(root, "Update.exe"), ["--uninstall", "--silent"]) { WorkingDirectory = Path.GetTempPath(), UseShellExecute = false });
            update?.WaitForExit(longest);
        }
        catch (Win32Exception)
        {
            // 執行不了 Update.exe，例如被防毒擋掉。資料夾還在，會列給使用者看
            return;
        }

        while (Directory.Exists(root) && watch.Elapsed < longest) Thread.Sleep(200);
    }
}
