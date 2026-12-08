using DeskKit.Core.Storage;
using DeskNotifier.Core.Plugins.Packages;

namespace DeskNotifier.Core.Plugins;

/// <summary><see cref="PluginRemover.RemoveAsync"/> 做了什麼。</summary>
public enum RemoveResult
{
    /// <summary>排定移除，設定、密碼和通知都刪掉了。插件的檔案下次啟動刪。</summary>
    Removed,

    /// <summary>排定移除，設定和通知刪掉了，但有些密碼刪不掉，原因記在 log。插件的檔案下次啟動刪。</summary>
    SecretsLeft,

    /// <summary>只有排隊的新版，已經刪掉，等於取消安裝。設定、密碼和通知都沒有動。</summary>
    InstallCancelled,
}

/// <summary>
/// 移除插件：先在 <c>plugins.json</c> 記成排定移除，存好之後才停插件，刪掉它的設定、密碼和通知。
/// 插件的檔案被這個程式鎖住，下次啟動才刪。
/// </summary>
/// <remarks>所有成員都可以從多個執行緒呼叫。</remarks>
public sealed class PluginRemover
{
    private const string LogSource = "移除插件";

    private readonly PluginInstaller _installer;
    private readonly PluginManager _plugins;
    private readonly FileLog _log;
    private readonly PluginChangeLock _changeLock;

    /// <summary>準備好移除插件。</summary>
    /// <param name="installer">記著 <c>plugins.json</c>，排定移除記在這裡。</param>
    /// <param name="plugins">停插件，刪設定、密碼和通知。</param>
    /// <param name="log">記錄設定檔存不進去的情況。</param>
    /// <param name="changeLock">和安裝、匯入、下載好的插件排隊。null 的話用自己的，只和自己排隊。</param>
    /// <exception cref="ArgumentNullException"><paramref name="installer"/>、<paramref name="plugins"/> 或 <paramref name="log"/> 是 null。</exception>
    public PluginRemover(PluginInstaller installer, PluginManager plugins, FileLog log, PluginChangeLock? changeLock = null)
    {
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(plugins);
        ArgumentNullException.ThrowIfNull(log);

        _installer = installer;
        _plugins = plugins;
        _log = log;
        _changeLock = changeLock ?? new PluginChangeLock();
    }

    /// <summary>
    /// 排定移除或取消安裝之後、放開插件異動鎖之前呼叫，帶插件的識別碼。不知道識別碼時不呼叫。
    /// 用來一起拿掉這個插件的下載工作，不然下載工作可能在移除之後才裝回去。
    /// </summary>
    public Action<string>? Removing { get; init; }

    /// <summary>
    /// 移除一個插件。先用 <see cref="PluginInstaller.MarkRemoved"/> 記成排定移除，存不進去就停下來，什麼都不刪。
    /// 排定移除之後，<paramref name="pluginId"/> 不是 null 的話，用 <see cref="PluginManager.ForgetPluginAsync"/> 停插件，刪掉設定、密碼和通知。
    /// 只有排隊的新版時，等於取消安裝，不動設定、密碼和通知。
    /// <c>plugins.json</c> 沒有記著這個資料夾時（<see cref="PluginInstaller.IsRecorded"/>），例如新裝的插件載入失敗、紀錄已經拿掉，
    /// 不排定移除，照樣刪設定、密碼和通知，回傳 <see cref="RemoveResult.Removed"/> 或 <see cref="RemoveResult.SecretsLeft"/>。
    /// </summary>
    /// <param name="folder">插件現在用或排隊那一份的資料夾名稱，例如 <see cref="PluginEntry.FolderName"/> 或 <see cref="BrokenPlugin.Folder"/>。</param>
    /// <param name="pluginId">插件的識別碼。手動放的資料夾還沒載入過、不知道識別碼時是 null，這時候只排定刪資料夾。</param>
    /// <returns>做了什麼。</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="folder"/> 是 null 或空字串，<paramref name="pluginId"/> 是空字串，或這個資料夾已經排定移除、只記在重新啟動時要刪的資料夾裡。什麼都沒有變。
    /// </exception>
    /// <exception cref="PluginInstallException">
    /// <c>plugins.json</c> 存不進去，或還沒重建好，<see cref="Exception.Message"/> 可以直接顯示，原因已經記到 log。什麼都沒有變。
    /// </exception>
    /// <exception cref="IOException">
    /// 已經排定移除，但設定檔存不進去，設定檔裡還留著這個插件的連線。其他都已經做完：插件停下來，密碼和通知已經刪了。已經記到 log。
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// 已經排定移除，但沒有權限寫設定檔，設定檔裡還留著這個插件的連線。其他都已經做完：插件停下來，密碼和通知已經刪了。已經記到 log。
    /// </exception>
    /// <exception cref="ObjectDisposedException">已經呼叫過 <see cref="PluginManager.DisposeAsync"/>。</exception>
    public async Task<RemoveResult> RemoveAsync(string folder, string? pluginId)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        if (pluginId is { Length: 0 }) throw new ArgumentException("插件的識別碼不能是空字串。", nameof(pluginId));

        // 新裝的插件載入失敗時，Commit 已經拿掉那一筆、刪掉資料夾，沒有東西可以排定移除，只剩設定、密碼和通知要刪。
        // 從插件檔裝的資料夾還在、只是沒有紀錄的話，下次啟動 Prepare 本來就會刪掉
        using var held = await _changeLock.EnterAsync().ConfigureAwait(false);
        var mark = _installer.IsRecorded(folder) ? _installer.MarkRemoved(folder) : RemoveMark.Removed;
        if (pluginId is not null) Removing?.Invoke(pluginId);
        if (mark == RemoveMark.InstallCancelled) return RemoveResult.InstallCancelled;
        if (pluginId is null) return RemoveResult.Removed;

        bool allDeleted;
        try
        {
            allDeleted = await _plugins.ForgetPluginAsync(pluginId).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // plugins.json 已經記成排定移除，再按一次移除會找不到這個資料夾，留下紀錄才查得到設定為什麼還在
            _log.Write(LogSource, $"插件 {pluginId} 已經排定移除，但設定檔存不進去，設定檔裡還留著它的連線");
            _log.Write(LogSource, ex);
            throw;
        }

        return allDeleted ? RemoveResult.Removed : RemoveResult.SecretsLeft;
    }
}
