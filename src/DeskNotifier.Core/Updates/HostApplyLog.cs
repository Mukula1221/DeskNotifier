using DeskKit.Core.Storage;
using DeskNotifier.Core.Plugins.Packages;

namespace DeskNotifier.Core.Updates;

/// <summary>
/// 換主程式版本的紀錄，存在 <c>host-update.json</c> 的 <see cref="HostUpdateState.Apply"/>。
/// 換之前記下目標版本，下次啟動時看目前的版本，換不上去就算一次失敗，同一版失敗 3 次後不再自動換。
/// </summary>
/// <remarks><c>Program.Main</c> 在建立 <see cref="HostUpdates"/> 之前用完，兩邊不會同時開著同一個檔案。</remarks>
public sealed class HostApplyLog
{
    /// <summary>換版本後還是舊版時的原因，接在「上次更新沒有完成：」後面。</summary>
    public const string NotApplied = "新版換不上去，詳細內容在 log";

    /// <summary>自動換版本失敗幾次之後不再自動再試，「版本」區塊改說「上次更新沒有完成」。</summary>
    public const int MaxFailures = 3;

    private readonly JsonStore<HostUpdateState> _store;

    private HostApplyLog(JsonStore<HostUpdateState> store) => _store = store;

    /// <summary>換版本的紀錄，沒有在換也沒有失敗過的話是 null。</summary>
    public HostApply? Apply => _store.Current.Apply;

    /// <summary>讀資料資料夾裡的 <c>host-update.json</c>。壞掉的檔案改名留著，用空的重新開始。</summary>
    /// <exception cref="IOException">讀不了。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限讀。</exception>
    public static HostApplyLog Open(string dataFolder)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataFolder);
        return new(new JsonStore<HostUpdateState>(Path.Combine(dataFolder, HostUpdates.StateFileName), HostUpdateState.Empty));
    }

    /// <summary>備份失敗時的原因，例如「資料備份不了：磁碟空間不夠」。</summary>
    public static string BackupProblem(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return InstallErrors.Reason(error) is { } reason ? $"資料備份不了：{reason}" : "資料備份不了，詳細內容在 log";
    }

    /// <summary>每次啟動時呼叫：已經是目標版本就清掉紀錄；交給 Velopack 換了卻還是舊版，算一次失敗。</summary>
    /// <param name="current">目前的主程式版本。</param>
    /// <exception cref="IOException">存不進去。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限存。</exception>
    public void RecordStart(Version current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var running = ThreePart(current);

        // JsonStore.Update 一定寫檔。第一次安裝時資料資料夾還不存在，在 AppServices 之前不能建立任何檔案
        if (_store.Current.Apply is null) return;

        _store.Update(state => state.Apply switch
        {
            { } apply when running >= apply.Target => state with { Apply = null },
            { InProgress: true } apply => state with
            {
                Apply = apply with { Failures = apply.Failures + 1, Problem = NotApplied, InProgress = false },
            },
            _ => state,
        });
    }

    /// <summary>可不可以換到 <paramref name="pending"/>。使用者按的一定可以；自動的在同一版失敗 3 次後不行。</summary>
    public bool MayApply(Version pending, bool byUser)
    {
        ArgumentNullException.ThrowIfNull(pending);
        return byUser || Apply is not { } apply || apply.Target != pending || apply.Failures < MaxFailures;
    }

    /// <summary>交給 Velopack 換之前呼叫。同一版之前失敗的次數留著。</summary>
    /// <exception cref="IOException">存不進去。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限存。</exception>
    public void MarkApplying(Version target)
    {
        ArgumentNullException.ThrowIfNull(target);
        _store.Update(state => state with
        {
            Apply = state.Apply is { } apply && apply.Target == target ? apply with { InProgress = true } : new HostApply(target, 0, null, true),
        });
    }

    /// <summary>換版本前就失敗了，例如備份不了。</summary>
    /// <param name="target">要換到的版本。</param>
    /// <param name="problem">給使用者看的原因。</param>
    /// <param name="counts">算不算進 3 次。自動換的算，使用者按的不算。</param>
    /// <exception cref="IOException">存不進去。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限存。</exception>
    public void RecordFailure(Version target, string problem, bool counts)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(problem);
        var added = counts ? 1 : 0;
        _store.Update(state => state with
        {
            Apply = state.Apply is { } apply && apply.Target == target
                ? apply with { Failures = apply.Failures + added, Problem = problem, InProgress = false }
                : new HostApply(target, added, problem, false),
        });
    }

    private static Version ThreePart(Version version) => new(version.Major, version.Minor, Math.Max(version.Build, 0));
}
