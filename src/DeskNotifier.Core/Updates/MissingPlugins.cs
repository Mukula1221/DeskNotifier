using DeskNotifier.Core.Plugins;
using DeskNotifier.Core.Plugins.Packages;

namespace DeskNotifier.Core.Updates;

/// <summary>匯入檔用到、這台電腦沒有的插件，現在能不能裝、裝到哪裡。</summary>
public enum MissingState
{
    /// <summary>正在讀插件索引，還不知道是不是官方的。</summary>
    Reading,

    /// <summary>讀不到插件索引，原因在 <see cref="MissingPlugin.Problem"/>。</summary>
    Unreadable,

    /// <summary>插件索引裡沒有，不能安裝。</summary>
    NotOfficial,

    /// <summary>需要比較新的主程式，不能安裝。</summary>
    NeedsNewerHost,

    /// <summary>裝著但是沒有載入，或連線的識別碼和別的插件撞名，裝了也沒有用。</summary>
    Unusable,

    /// <summary>可以安裝。</summary>
    CanInstall,

    /// <summary>排隊等前一個下載完。</summary>
    Waiting,

    /// <summary>下載中，進度在 <see cref="MissingPlugin.Percent"/>。</summary>
    Downloading,

    /// <summary>下載好了，正在檢查和解壓。</summary>
    Installing,

    /// <summary>準備好了，重新啟動後就能用。</summary>
    Ready,

    /// <summary>這次沒有裝成功，原因在 <see cref="MissingPlugin.Problem"/>。</summary>
    Failed,
}

/// <summary>一個缺的插件。</summary>
/// <param name="Id">插件的識別碼。</param>
/// <param name="Name">官方清單上的名稱，整理過。不是官方插件，或還沒讀到清單是 null。</param>
/// <param name="State">現在的狀態。</param>
/// <param name="Percent">下載中的百分比，不是下載中的話是 null。</param>
/// <param name="Problem">失敗的原因，可以直接顯示。沒有失敗是 null。</param>
public sealed record MissingPlugin(string Id, string? Name, MissingState State, int? Percent, string? Problem);

/// <summary>
/// 匯入設定時，把這台電腦缺的官方插件裝起來。下載和安裝用 <see cref="PluginUpdates"/>，和「可安裝插件」小視窗一樣，這裡只多了一次裝好幾個、可以整批取消。
/// </summary>
/// <remarks>在畫面執行緒上使用。<see cref="Changed"/> 可能在背景執行緒觸發。</remarks>
public sealed class MissingPlugins : IDisposable
{
    private readonly PluginUpdates _updates;
    private readonly PluginInstaller _installer;
    private readonly PluginChangeLock _changeLock;

    // 之前就失敗過的不算這次的失敗，之前就排好的取消時也不能拿掉
    private readonly HashSet<string> _started = new(StringComparer.Ordinal);

    /// <param name="updates">插件索引，和下載、安裝。</param>
    /// <param name="installer">排好等重新啟動的插件。</param>
    /// <param name="changeLock">取消時和別的安裝、移除排隊。</param>
    public MissingPlugins(PluginUpdates updates, PluginInstaller installer, PluginChangeLock changeLock)
    {
        ArgumentNullException.ThrowIfNull(updates);
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(changeLock);
        _updates = updates;
        _installer = installer;
        _changeLock = changeLock;
        _updates.Changed += RaiseChanged;
    }

    /// <summary>讀插件索引、下載或安裝的狀態變了。可能在背景執行緒。</summary>
    public event Action? Changed;

    /// <summary>看一個沒有安裝的插件現在怎麼樣。</summary>
    /// <param name="id">插件的識別碼。</param>
    public MissingPlugin Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (Staged(id) is { } staged) return new(id, staged.Name, MissingState.Ready, null, null);
        if (_updates.Index is not { } index)
        {
            return _updates is { IsChecking: false, CheckProblem: { } problem } ? new(id, null, MissingState.Unreadable, null, problem) : new(id, null, MissingState.Reading, null, null);
        }

        if (index.Plugins.FirstOrDefault(p => p.Id == id) is not { Name: var name }) return new(id, null, MissingState.NotOfficial, null, null);

        // 插件索引有、卻不是可以新裝的：這台電腦已經有這個插件了
        if (_updates.Offers().FirstOrDefault(o => o.Latest.Id == id) is not { Kind: JobKind.Install } offer) return new(id, name, MissingState.Unusable, null, null);
        return offer.State switch
        {
            OfferState.NeedsNewerHost => new(id, name, MissingState.NeedsNewerHost, null, null),
            OfferState.Waiting => new(id, name, MissingState.Waiting, null, null),
            OfferState.Downloading => new(id, name, MissingState.Downloading, offer.Percent, null),
            OfferState.Installing => new(id, name, MissingState.Installing, null, null),
            OfferState.Failed or OfferState.StoppedRetrying when _started.Contains(id) => new(id, name, MissingState.Failed, null, offer.Problem),
            _ => new(id, name, MissingState.CanInstall, null, null),
        };
    }

    /// <summary>讀插件索引。手上已經有的話不重新讀。失敗不丟例外，用 <see cref="Find"/> 看原因。</summary>
    public Task ReadAsync() => _updates.Index is null ? _updates.CheckAsync(byUser: false) : Task.CompletedTask;

    /// <summary>下載這些插件，排好等重新啟動。已經排好的不重做，失敗過的再試一次。</summary>
    /// <param name="ids">插件的識別碼。</param>
    public void Install(IReadOnlyCollection<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        List<string> wanted = [.. ids.Where(id => Staged(id) is null)];
        _started.UnionWith(wanted);
        foreach (var id in wanted) _updates.Download(id);
    }

    /// <summary>停掉 <see cref="Install"/> 開始的下載，已經排好的也拿掉。之前就排好的不動。</summary>
    /// <param name="keep">這些照樣裝。</param>
    /// <exception cref="PluginInstallException">已安裝的插件紀錄存不進去，還有插件會在重新啟動後裝好。</exception>
    public async Task CancelAsync(IReadOnlyCollection<string>? keep = null)
    {
        List<string> cancelled = [.. _started.Except(keep ?? [])];
        if (cancelled.Count == 0) return;
        using (await _changeLock.EnterAsync().ConfigureAwait(true))
        {
            foreach (var id in cancelled) _updates.Forget(id);
            foreach (var staged in _installer.Pending.Where(p => p.IsNew && cancelled.Contains(p.Id))) _installer.MarkRemoved(staged.Folder);
        }

        _started.ExceptWith(cancelled);
    }

    /// <summary>不再通知。下載照常做。</summary>
    public void Dispose() => _updates.Changed -= RaiseChanged;

    private PendingInstall? Staged(string id) => _installer.Pending.FirstOrDefault(p => p.IsNew && p.Id == id);

    private void RaiseChanged() => Changed?.Invoke();
}
