using DeskKit.Core.Plugins;
using DeskKit.Core.Storage;
using DeskNotifier.Core.Plugins.Packages;
using DeskNotifier.Core.Plugins.Remote;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Core.Plugins;

/// <summary><see cref="PluginLoading.Load"/> 的結果。</summary>
/// <param name="Usable">能用的插件，順序和要載入的插件一樣。</param>
/// <param name="InstallProblems">和 <paramref name="Usable"/> 一一對應：新版為什麼沒有裝上去，用的是新版的話是 null。</param>
/// <param name="Broken">沒有載入的插件，已經併進另外給的沒有安裝的插件，照名稱排好。</param>
/// <param name="Results">每個要載入的插件一筆，順序和要載入的插件一樣。</param>
internal sealed record LoadedPlugins(
    IReadOnlyList<InspectedPlugin> Usable, IReadOnlyList<string?> InstallProblems, IReadOnlyList<BrokenPlugin> Broken, IReadOnlyList<CandidateResult> Results);

/// <summary>
/// 照順序載入插件。新版載入不了的話改用舊版，整理沒有載入的原因給使用者看。
/// 規則寫在 <see cref="PluginManager.LoadAll"/>。
/// </summary>
internal sealed class PluginLoading(IPluginProcessLauncher launcher, TimeProvider time, FileLog log)
{
    /// <summary>載入全部插件。每個插件在自己的插件執行程式裡載入，全部一起開，再依序等它們送出介紹。舊版要用到時才開。</summary>
    /// <param name="candidates">要載入的插件。識別碼重複的留前面的。</param>
    /// <param name="notInstalled">也要放進 <see cref="LoadedPlugins.Broken"/> 的插件，名稱和原因要整理過。</param>
    public LoadedPlugins Load(IReadOnlyList<PluginCandidate> candidates, IReadOnlyList<BrokenPlugin>? notInstalled)
    {
        var usable = new List<InspectedPlugin>();
        var installProblems = new List<string?>();
        var broken = new List<BrokenPlugin>();
        var results = new List<CandidateResult>();
        // 每個插件在自己的插件執行程式裡載入，要等它送出介紹。先全部開起來再一個一個等，總共等的時間才不會一個加一個
        var launches = candidates.Select(c => Start(c, c.First)).ToList();
        foreach (var (candidate, launch) in candidates.Zip(launches))
        {
            var name = PluginInspection.ShownFolder(candidate.Name);
            var firstName = Path.GetFileName(Path.TrimEndingDirectorySeparator(candidate.First.Path));
            var first = Load(launch, usable);
            if (first.Plugin is { } loaded)
            {
                usable.Add(loaded);
                installProblems.Add(null);
                results.Add(new(candidate, true, null, loaded.Info));
                continue;
            }

            var version = candidate.FirstVersion;
            var hasOld = candidate.Fallback is not null;
            var problem = version is null ? null : NotInstalled(name, version, first.Reason, hasOld, candidate.FallbackVersion);
            if (candidate.Fallback is { } fallbackFolder)
            {
                var fallback = Load(Start(candidate, fallbackFolder), usable);
                if (fallback.Plugin is { } old)
                {
                    usable.Add(old);
                    installProblems.Add(problem);
                    results.Add(new(candidate, false, problem, old.Info, first.Reason));
                    continue;
                }

                // 舊版也沒有載入，不能說「現在用的是…」。先講新版被丟掉了，使用者才知道要再裝一次。裝過舊版，所以是「要更新」
                var oldProblem = Shown(fallback.Problem, fallbackFolder);
                // Commit 會拿掉排隊的新版，之後 plugins.json 還記著的是舊版，所以 Folder 要帶舊版的名稱，移除才找得到紀錄
                var oldName = Path.GetFileName(Path.TrimEndingDirectorySeparator(fallbackFolder.Path));
                broken.Add(new(name, version is null ? oldProblem : $"{NotInstalled(name, version, first.Reason, true, null).TrimEnd('。')}。{oldProblem}", oldName, candidate.Id));
            }
            else
            {
                broken.Add(new(name, problem ?? Shown(first.Problem, candidate.First), firstName, candidate.Id));
            }

            results.Add(new(candidate, false, problem, Reason: first.Reason));
        }

        return new(usable, installProblems, WithNotInstalled(broken, notInstalled), results);
    }

    // 從插件檔裝的插件，資料夾裡有插件檔的說明檔，插件本身的識別碼要和它一樣。讀不了說明檔的當作載入失敗，也不開插件執行程式
    private Launch Start(PluginCandidate candidate, PluginFolder folder)
    {
        string? manifestId;
        try
        {
            manifestId = PluginManifest.ReadFrom(folder.Path)?.Id;
        }
        catch (Exception ex) when (ex is PluginPackageException or IOException or UnauthorizedAccessException)
        {
            return new(folder, null, ex, null);
        }

        var request = new PluginHostRequest(PluginManager.SandboxKey(candidate), folder.Path, folder.MainName);

        // 在 thread pool 上開。LoadAll 在畫面執行緒同步等結果，啟動器的程式不能等著回到畫面執行緒
        return new(folder, manifestId, null, Task.Run(() => RemotePlugin.LoadAsync(launcher, request, time, CancellationToken.None)));
    }

    private Attempt Load(Launch launch, IReadOnlyList<InspectedPlugin> usable)
    {
        var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(launch.Folder.Path));
        if (launch.ManifestError is { } unreadableManifest)
        {
            var error = new InvalidOperationException($"插件資料夾「{PluginInspection.ShownFolder(folderName)}」沒有載入：讀不了說明檔，詳細內容在 log。", unreadableManifest);
            var (_, unreadable) = PluginInspection.InspectOne(new(folderName, null, error), PluginManager.HostVersion, log, usable, null);
            return new(null, unreadable!, InstallErrors.Reason(unreadableManifest));
        }

        LoadedPlugin<INotifierPlugin> loaded;
        try
        {
            loaded = launch.Loading!.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            // 開插件執行程式時發生沒料到的錯誤。只算這個插件沒有載入，其他插件照樣載入，原因由 InspectOne 寫進 log
            loaded = new(folderName, null, new PluginSandboxException(SandboxProblem.HostFailed, ex));
        }

        var (inspected, problem) = PluginInspection.InspectOne(loaded, PluginManager.HostVersion, log, usable, launch.ManifestId);
        if (problem is null) return new(inspected, "", null);

        // 不能用的插件之後不會再呼叫，馬上關掉它的插件執行程式。在 thread pool 上等，理由和 Start 一樣
        if (loaded.Plugin is IAsyncDisposable unusable) Task.Run(() => unusable.DisposeAsync().AsTask()).GetAwaiter().GetResult();

        // DeskKit 接在中文原因後面的 .NET 訊息是英文，還有完整路徑，只留在 log。插件自己丟的訊息照樣顯示
        // 手動放的資料夾是開發者在用，原因照舊
        if (PluginInstaller.IsInstalledFolder(folderName) && loaded.Error is PluginLoadException { ThrownByPlugin: false } failed)
            problem = PluginInspection.LoadProblem(failed.Reason, failed);
        // 後面會接「。」，插件的訊息常用半形句點結尾
        return new(null, problem, WithoutFolder(problem).TrimEnd('。', '.', ' '));
    }

    // 從插件檔裝的資料夾名稱是 32 個亂碼，使用者看不懂，拿掉。手動放的資料夾名稱對開發者有意義，留著
    private static string Shown(string problem, PluginFolder folder) =>
        PluginInstaller.IsInstalledFolder(Path.GetFileName(Path.TrimEndingDirectorySeparator(folder.Path))) ? WithoutFolder(problem) : problem;

    // DeskKit 的原因開頭是「插件資料夾「{資料夾名稱}」沒有載入：」
    private static string WithoutFolder(string problem)
    {
        const string Start = "插件資料夾「";
        const string End = "」沒有載入：";
        var end = problem.StartsWith(Start, StringComparison.Ordinal) ? problem.IndexOf(End, StringComparison.Ordinal) : -1;
        return end < 0 ? problem : problem[(end + End.Length)..];
    }

    // reason 是 null 代表認不得原因。不知道舊版的版本時，不寫「現在用的是…」
    internal static string NotInstalled(string name, Version version, string? reason, bool hasOld, Version? oldVersion)
    {
        var current = hasOld && oldVersion is not null ? $"現在用的是 {oldVersion}" : null;
        if (reason is null)
        {
            return current is null
                ? $"{name} {version} 的檔案壞了，裝不上去，詳細內容在 log"
                : $"{name} {version} 的檔案壞了，裝不上去，詳細內容在 log。{current}";
        }

        if (!hasOld) return $"{name} {version} 沒有裝上去：{reason}。要安裝請再從檔案安裝一次";
        return current is null
            ? $"{name} {version} 沒有裝上去：{reason}。要更新請再從檔案安裝一次"
            : $"{name} {version} 沒有裝上去：{reason}。{current}，要更新請再從檔案安裝一次";
    }

    // 併進來的照名稱排序
    private static List<BrokenPlugin> WithNotInstalled(IReadOnlyList<BrokenPlugin> broken, IReadOnlyList<BrokenPlugin>? notInstalled) =>
        [.. broken.Concat(notInstalled ?? []).OrderBy(b => b.Name, StringComparer.Ordinal)];

    /// <summary>載入一份插件資料夾的結果。</summary>
    /// <param name="Plugin">能用的插件，載入失敗時是 null。</param>
    /// <param name="Problem">載入失敗時給使用者看的原因，整理過。</param>
    /// <param name="Reason">接在「沒有裝上去：」後面的原因，整理過。認不得原因的話是 null，這時候要請使用者看 log。</param>
    private sealed record Attempt(InspectedPlugin? Plugin, string Problem, string? Reason);

    // 開插件執行程式的那一份，或讀不了說明檔的原因
    private sealed record Launch(PluginFolder Folder, string? ManifestId, Exception? ManifestError, Task<LoadedPlugin<INotifierPlugin>>? Loading);
}
